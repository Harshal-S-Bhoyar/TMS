using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Features.Users;

public sealed class DeactivateUserHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ConnectionTracker _tracker;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ILogger<DeactivateUserHandler> _logger;

    public DeactivateUserHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        SecurityStampValidator stampValidator,
        ConnectionTracker tracker,
        IHubContext<TaskHub> hubContext,
        ILogger<DeactivateUserHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _stampValidator = stampValidator;
        _tracker = tracker;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(Guid userId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (_currentUser.Role != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (userId == _currentUser.UserId.Value)
        {
            return Result.Fail(StatusCodes.Status400BadRequest, "You cannot deactivate your own account.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var updatedTasks = new List<TaskDto>();

        // Lock order: Users -> TeamMemberships -> Tasks (READ COMMITTED + UPDLOCK/HOLDLOCK).
        // Opposite Teams -> Users flows rely on GlobalExceptionHandler mapping SQL Server deadlock 1205 to 409 Conflict.
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        User? user = await _db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {userId}")
            .FirstOrDefaultAsync(ct);

        if (user == null)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        // Return 404 for cross-silo targets, Admins, or SuperAdmin before checking role-specific conflicts
        if (_currentUser.Role == SystemRole.Admin &&
            (user.Role != SystemRole.Standard || user.AdminId != _currentUser.AdminId))
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        if (user.Role == SystemRole.SuperAdmin)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status409Conflict, "The Super Admin account cannot be deactivated.");
        }

        if (!user.IsActive)
        {
            await transaction.RollbackAsync(ct);
            _stampValidator.Evict(userId);
            _tracker.AbortUserConnections(userId);
            _logger.LogInformation("Idempotent deactivate retry for inactive user {UserId} by {ActorId}", userId, _currentUser.UserId.Value);
            return Result.Ok();
        }

        if (user.Role == SystemRole.Admin)
        {
            int teamCount = await _db.Teams.CountAsync(t => t.AdminId == userId, ct);
            int activeUserCount = await _db.Users.CountAsync(
                u => u.AdminId == userId && u.Role == SystemRole.Standard && u.IsActive,
                ct);

            if (teamCount > 0 || activeUserCount > 0)
            {
                await transaction.RollbackAsync(ct);
                return Result.Fail(
                    StatusCodes.Status409Conflict,
                    "Reassign all teams and deactivate all active users before deactivating this Admin.");
            }
        }
        else
        {
            // Delete memberships first to free any TeamLead slot before unassigning open tasks
            await _db.TeamMemberships
                .Where(m => m.UserId == userId)
                .ExecuteDeleteAsync(ct);

            List<Guid> affectedTaskIds = await _db.Tasks
                .AsNoTracking()
                .Where(t => t.AssigneeId == userId && t.Status != WorkStatus.Done && t.DeletedAt == null)
                .Select(t => t.Id)
                .ToListAsync(ct);

            if (affectedTaskIds.Count > 0)
            {
                // Re-apply status/assignee/soft-delete predicates to avoid clobbering concurrent changes
                await _db.Tasks
                    .Where(t => affectedTaskIds.Contains(t.Id) &&
                                t.AssigneeId == userId &&
                                t.Status != WorkStatus.Done &&
                                t.DeletedAt == null)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(t => t.AssigneeId, (Guid?)null)
                            .SetProperty(t => t.UpdatedAt, now),
                        ct);

                updatedTasks = await _db.Tasks
                    .AsNoTracking()
                    .Where(t => affectedTaskIds.Contains(t.Id))
                    .Select(t => new TaskDto
                    {
                        Id = t.Id,
                        TeamId = t.TeamId,
                        Title = t.Title,
                        Description = t.Description,
                        Status = t.Status,
                        Priority = t.Priority,
                        AssigneeId = t.AssigneeId,
                        AssigneeEmail = t.Assignee != null ? t.Assignee.Email : null,
                        CreatedById = t.CreatedById,
                        CreatedByEmail = t.CreatedBy.Email,
                        DueDate = t.DueDate,
                        CreatedAt = t.CreatedAt,
                        UpdatedAt = t.UpdatedAt,
                        LastStatusChangedById = t.LastStatusChangedById,
                        LastStatusChangedByEmail = t.LastStatusChangedBy != null ? t.LastStatusChangedBy.Email : null,
                        LastStatusChangedFrom = t.LastStatusChangedFrom,
                        LastStatusChangedAt = t.LastStatusChangedAt,
                        RowVersion = t.RowVersion
                    })
                    .ToListAsync(ct);
            }
        }

        user.IsActive = false;
        user.SecurityStamp = Guid.NewGuid();
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        // Revoke auth state and SignalR connections strictly after DB commit
        _stampValidator.Evict(userId);
        _tracker.AbortUserConnections(userId);

        foreach (TaskDto dto in updatedTasks)
        {
            SemaphoreSlim teamLock = _tracker.GetTeamLock(dto.TeamId);
            await teamLock.WaitAsync(CancellationToken.None);
            try
            {
                // Verify the team still belongs to the deactivated user's Admin scope before broadcasting
                bool stillOwned = await _db.Teams
                    .IgnoreQueryFilters([AppDbContext.AdminFilter])
                    .AsNoTracking()
                    .AnyAsync(t => t.Id == dto.TeamId && t.AdminId == user.AdminId, CancellationToken.None);

                if (stillOwned)
                {
                    await _hubContext.Clients
                        .Group(TaskHub.TeamGroupName(dto.TeamId))
                        .SendAsync("TaskUpdated", dto, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to broadcast TaskUpdated for task {TaskId} in team {TeamId}", dto.Id, dto.TeamId);
            }
            finally
            {
                teamLock.Release();
            }
        }

        _logger.LogInformation("User {UserId} deactivated by {ActorId}", userId, _currentUser.UserId.Value);
        return Result.Ok();
    }
}
