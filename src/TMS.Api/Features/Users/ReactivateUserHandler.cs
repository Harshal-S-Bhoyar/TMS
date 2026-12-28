using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Users;

namespace TMS.Api.Features.Users;

public sealed class ReactivateUserHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ILogger<ReactivateUserHandler> _logger;

    public ReactivateUserHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        SecurityStampValidator stampValidator,
        ILogger<ReactivateUserHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _stampValidator = stampValidator;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(
        Guid userId,
        ReactivateUserRequest? request,
        CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (_currentUser.Role != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        Guid? requestedTargetAdminId = request?.TargetAdminId;
        if (requestedTargetAdminId.HasValue && requestedTargetAdminId.Value == Guid.Empty)
        {
            requestedTargetAdminId = null;
        }

        // Hint-read Owner AdminId without lock so all involved User rows can be locked in global ascending Guid order
        UserOwnerHint? userHint = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserOwnerHint(u.Id, u.AdminId))
            .FirstOrDefaultAsync(ct);

        if (userHint == null)
        {
            return Result.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        var idsToLock = new List<Guid> { userId };
        if (userHint.AdminId.HasValue && !idsToLock.Contains(userHint.AdminId.Value))
        {
            idsToLock.Add(userHint.AdminId.Value);
        }

        if (requestedTargetAdminId.HasValue && !idsToLock.Contains(requestedTargetAdminId.Value))
        {
            idsToLock.Add(requestedTargetAdminId.Value);
        }

        idsToLock.Sort((left, right) => left.CompareTo(right));

        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var lockedUsers = new Dictionary<Guid, User?>();
        foreach (Guid lockId in idsToLock)
        {
            IQueryable<User> lockQuery = _db.Users
                .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {lockId}");

            if (lockId != userId)
            {
                lockQuery = lockQuery.AsNoTracking();
            }

            User? lockedUser = await lockQuery.FirstOrDefaultAsync(ct);
            lockedUsers[lockId] = lockedUser;
        }

        lockedUsers.TryGetValue(userId, out User? user);
        if (user == null)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        // Return 404 for cross-silo or non-Standard targets before any 409 to prevent ID enumeration
        if (_currentUser.Role == SystemRole.Admin &&
            (user.Role != SystemRole.Standard || user.AdminId != _currentUser.AdminId))
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        if (user.AdminId != userHint.AdminId)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status409Conflict, "User changed concurrently. Please retry.");
        }

        if (user.Role == SystemRole.SuperAdmin)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status409Conflict, "The Super Admin account cannot be reactivated here.");
        }

        if (user.Role == SystemRole.Standard && !user.AdminId.HasValue)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status409Conflict, "User is missing an owning Admin.");
        }

        if (user.IsActive)
        {
            if (user.Role == SystemRole.Admin && requestedTargetAdminId.HasValue)
            {
                await transaction.RollbackAsync(ct);
                return Result.Fail(StatusCodes.Status400BadRequest, "Target Admin ID is only valid for Standard users.");
            }

            if (user.Role == SystemRole.Standard &&
                requestedTargetAdminId.HasValue &&
                requestedTargetAdminId.Value != user.AdminId!.Value)
            {
                await transaction.RollbackAsync(ct);
                return Result.Fail(StatusCodes.Status400BadRequest, "User is already active. Use reassign user to move them.");
            }

            await transaction.RollbackAsync(ct);
            _stampValidator.Evict(userId);
            return Result.Ok();
        }

        bool ownerChanged = false;

        if (user.Role == SystemRole.Admin)
        {
            if (requestedTargetAdminId.HasValue)
            {
                await transaction.RollbackAsync(ct);
                return Result.Fail(StatusCodes.Status400BadRequest, "Target Admin ID is only valid for Standard users.");
            }

            user.IsActive = true;
        }
        else
        {
            lockedUsers.TryGetValue(user.AdminId!.Value, out User? ownerAdmin);
            bool ownerIsActive = ownerAdmin != null && ownerAdmin.IsActive && ownerAdmin.Role == SystemRole.Admin;

            if (ownerIsActive)
            {
                if (requestedTargetAdminId.HasValue && requestedTargetAdminId.Value != ownerAdmin!.Id)
                {
                    await transaction.RollbackAsync(ct);
                    return Result.Fail(
                        StatusCodes.Status400BadRequest,
                        "User's owning Admin is active. Use reassign user to move them.");
                }

                user.IsActive = true;
            }
            else
            {
                if (!requestedTargetAdminId.HasValue)
                {
                    await transaction.RollbackAsync(ct);
                    return Result.Fail(
                        StatusCodes.Status409Conflict,
                        "Select an active target Admin to reactivate this user.");
                }

                lockedUsers.TryGetValue(requestedTargetAdminId.Value, out User? targetAdmin);
                if (targetAdmin == null || !targetAdmin.IsActive || targetAdmin.Role != SystemRole.Admin)
                {
                    await transaction.RollbackAsync(ct);
                    return Result.Fail(
                        StatusCodes.Status422UnprocessableEntity,
                        "Target Admin must be an active Admin account.");
                }

                user.AdminId = targetAdmin.Id;
                user.IsActive = true;
                ownerChanged = true;
            }
        }

        user.SecurityStamp = Guid.NewGuid();
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        _stampValidator.Evict(userId);
        _logger.LogInformation(
            "User {UserId} reactivated by {ActorId} (ownerChanged={OwnerChanged})",
            userId,
            _currentUser.UserId.Value,
            ownerChanged);

        return Result.Ok();
    }

    private sealed record UserOwnerHint(Guid Id, Guid? AdminId);
}
