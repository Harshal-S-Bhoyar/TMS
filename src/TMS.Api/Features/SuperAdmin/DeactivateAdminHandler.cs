using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;

namespace TMS.Api.Features.SuperAdmin;

public sealed class DeactivateAdminHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<DeactivateAdminHandler> _logger;

    public DeactivateAdminHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        SecurityStampValidator stampValidator,
        ConnectionTracker tracker,
        ILogger<DeactivateAdminHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _stampValidator = stampValidator;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(Guid adminId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (adminId == _currentUser.UserId.Value)
        {
            return Result.Fail(StatusCodes.Status400BadRequest, "You cannot deactivate your own account.");
        }

        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        User? admin = await _db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {adminId}")
            .FirstOrDefaultAsync(ct);

        if (admin == null)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "Admin not found.");
        }

        if (admin.Role != SystemRole.Admin)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "Admin not found.");
        }

        if (!admin.IsActive)
        {
            await transaction.RollbackAsync(ct);
            _stampValidator.Evict(adminId);
            _tracker.AbortUserConnections(adminId);
            _logger.LogInformation("Idempotent deactivate retry for inactive Admin {AdminId} by {ActorId}", adminId, _currentUser.UserId.Value);
            return Result.Ok();
        }

        int teamCount = await _db.Teams.CountAsync(t => t.AdminId == adminId, ct);
        int activeUserCount = await _db.Users.CountAsync(
            u => u.AdminId == adminId && u.Role == SystemRole.Standard && u.IsActive,
            ct);

        if (teamCount > 0 || activeUserCount > 0)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(
                StatusCodes.Status409Conflict,
                "Reassign all teams and deactivate all active users before deactivating this Admin.");
        }

        admin.IsActive = false;
        admin.SecurityStamp = Guid.NewGuid();
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        _stampValidator.Evict(adminId);
        _tracker.AbortUserConnections(adminId);

        _logger.LogInformation("Admin {AdminId} deactivated by {ActorId}", adminId, _currentUser.UserId.Value);
        return Result.Ok();
    }
}
