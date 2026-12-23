using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Users;
using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;

namespace TMS.Api.Features.Users;

public sealed class AdminResetPasswordHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<AdminResetPasswordHandler> _logger;

    public AdminResetPasswordHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        IPasswordHasher<User> passwordHasher,
        SecurityStampValidator stampValidator,
        ConnectionTracker tracker,
        ILogger<AdminResetPasswordHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _passwordHasher = passwordHasher;
        _stampValidator = stampValidator;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(
        Guid userId,
        AdminResetPasswordRequest request,
        CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        Guid currentUserId = _currentUser.UserId.Value;
        SystemRole currentRole = _currentUser.Role.Value;
        Guid? currentAdminId = _currentUser.AdminId;

        if (currentRole != SystemRole.SuperAdmin && !currentAdminId.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        // Check target visibility before PasswordRules so cross-Admin probes always return 404
        User? target = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (target == null)
        {
            return Result.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        if (currentRole == SystemRole.Admin)
        {
            if (target.Role != SystemRole.Standard || target.AdminId != currentAdminId)
            {
                return Result.Fail(StatusCodes.Status404NotFound, "User not found.");
            }
        }
        else if (currentRole == SystemRole.SuperAdmin)
        {
            if (target.Id == currentUserId)
            {
                return Result.Fail(
                    StatusCodes.Status400BadRequest,
                    "Cannot reset your own password here. Use change password.");
            }

            if (target.Role == SystemRole.SuperAdmin)
            {
                return Result.Fail(
                    StatusCodes.Status403Forbidden,
                    "Cannot reset another Super Admin's password.");
            }
        }

        if (!target.IsActive)
        {
            return Result.Fail(
                StatusCodes.Status422UnprocessableEntity,
                "Cannot reset password for an inactive user.");
        }

        if (!PasswordRules.IsValid(request.NewPassword))
        {
            return Result.Fail(StatusCodes.Status400BadRequest, PasswordRules.ValidationErrorMessage);
        }

        string newHash = _passwordHasher.HashPassword(target, request.NewPassword);
        Guid newStamp = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Lock order: PasswordResetOtps -> Users (matches ResetPasswordHandler and ChangePasswordHandler)
        await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(ct);

        await _db.PasswordResetOtps
            .Where(o => o.UserId == userId && o.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(o => o.UsedAt, now), ct);

        // Explicit AdminId branch avoids relying on EF translating NULL == NULL
        IQueryable<User> targetQuery = _db.Users
            .Where(u => u.Id == userId && u.IsActive && u.Role == target.Role);

        if (target.AdminId.HasValue)
        {
            Guid expectedAdminId = target.AdminId.Value;
            targetQuery = targetQuery.Where(u => u.AdminId == expectedAdminId);
        }
        else
        {
            targetQuery = targetQuery.Where(u => u.AdminId == null);
        }

        int updated = await targetQuery.ExecuteUpdateAsync(
            setters => setters
                .SetProperty(u => u.PasswordHash, newHash)
                .SetProperty(u => u.MustChangePassword, true)
                .SetProperty(u => u.SecurityStamp, newStamp),
            ct);

        if (updated != 1)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(
                StatusCodes.Status409Conflict,
                "Concurrent modification conflict. Please retry.");
        }

        await transaction.CommitAsync(ct);

        // Evict cached stamp only after commit so concurrent requests never reload stale auth state
        _stampValidator.Evict(target.Id);
        _tracker.AbortUserConnections(target.Id);
        _logger.LogInformation("Password reset for user {TargetUserId} by {ActorUserId}", target.Id, currentUserId);

        return Result.Ok();
    }
}
