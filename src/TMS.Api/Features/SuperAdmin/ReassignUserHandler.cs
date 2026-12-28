using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.SuperAdmin;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Features.SuperAdmin;

public sealed class ReassignUserHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ConnectionTracker _tracker;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ILogger<ReassignUserHandler> _logger;

    public ReassignUserHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        SecurityStampValidator stampValidator,
        ConnectionTracker tracker,
        IHubContext<TaskHub> hubContext,
        ILogger<ReassignUserHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _stampValidator = stampValidator;
        _tracker = tracker;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<Result<ReassignUserResultDto>> HandleAsync(
        Guid userId,
        ReassignUserRequest request,
        CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return Result<ReassignUserResultDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (_currentUser.Role != SystemRole.SuperAdmin)
        {
            return Result<ReassignUserResultDto>.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        if (!request.TargetAdminId.HasValue || request.TargetAdminId.Value == Guid.Empty)
        {
            return Result<ReassignUserResultDto>.Fail(StatusCodes.Status400BadRequest, "Target Admin ID is required.");
        }

        Guid targetAdminId = request.TargetAdminId.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var updatedTasks = new List<TaskDto>();
        int tasksUnassigned = 0;

        // Lock order: Users (sorted by ID) -> TeamMemberships -> Tasks (matches DeactivateUserHandler)
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Guid firstId = userId.CompareTo(targetAdminId) <= 0 ? userId : targetAdminId;
        Guid secondId = userId.CompareTo(targetAdminId) <= 0 ? targetAdminId : userId;

        User? firstUser = await _db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {firstId}")
            .FirstOrDefaultAsync(ct);

        User? secondUser;
        if (secondId != firstId)
        {
            secondUser = await _db.Users
                .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {secondId}")
                .FirstOrDefaultAsync(ct);
        }
        else
        {
            secondUser = firstUser;
        }

        User? user = userId == firstId ? firstUser : secondUser;
        User? targetAdmin = targetAdminId == firstId ? firstUser : secondUser;

        if (user == null || user.Role != SystemRole.Standard || !user.AdminId.HasValue)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignUserResultDto>.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        if (!user.IsActive)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignUserResultDto>.Fail(StatusCodes.Status409Conflict, "Inactive users cannot be reassigned.");
        }

        Guid oldAdminId = user.AdminId.Value;
        if (targetAdminId == oldAdminId)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignUserResultDto>.Fail(StatusCodes.Status400BadRequest, "User already belongs to this Admin.");
        }

        if (targetAdmin == null || !targetAdmin.IsActive || targetAdmin.Role != SystemRole.Admin)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignUserResultDto>.Fail(
                StatusCodes.Status422UnprocessableEntity,
                "Target Admin must be an active Admin account.");
        }

        // Delete memberships first to free any TeamLead slot before unassigning open tasks
        await _db.TeamMemberships
            .Where(m => m.UserId == userId)
            .ExecuteDeleteAsync(ct);

        List<Guid> affectedTaskIds = await _db.Tasks
            .AsNoTracking()
            .Where(t => t.AssigneeId == userId &&
                        t.AdminId == oldAdminId &&
                        t.Status != WorkStatus.Done &&
                        t.DeletedAt == null)
            .Select(t => t.Id)
            .ToListAsync(ct);

        if (affectedTaskIds.Count > 0)
        {
            // Re-apply all predicates to avoid clobbering concurrent task updates
            tasksUnassigned = await _db.Tasks
                .Where(t => affectedTaskIds.Contains(t.Id) &&
                            t.AssigneeId == userId &&
                            t.AdminId == oldAdminId &&
                            t.Status != WorkStatus.Done &&
                            t.DeletedAt == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(t => t.AssigneeId, (Guid?)null)
                        .SetProperty(t => t.UpdatedAt, now),
                    ct);

            // Re-read only rows actually updated by this statement (UpdatedAt matches SQL datetimeoffset(7))
            updatedTasks = await _db.Tasks
                .AsNoTracking()
                .Where(t => affectedTaskIds.Contains(t.Id) &&
                            t.AdminId == oldAdminId &&
                            t.AssigneeId == null &&
                            t.UpdatedAt == now &&
                            t.Status != WorkStatus.Done &&
                            t.DeletedAt == null)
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

        // Clear assignees on soft-deleted non-Done tasks to prevent cross-silo email leaks in Trash
        await _db.Tasks
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .Where(t => t.AssigneeId == userId &&
                        t.AdminId == oldAdminId &&
                        t.Status != WorkStatus.Done &&
                        t.DeletedAt != null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.AssigneeId, (Guid?)null)
                    .SetProperty(t => t.UpdatedAt, now),
                ct);

        user.AdminId = targetAdminId;
        user.SecurityStamp = Guid.NewGuid();
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        // Revoke auth cookie cache and SignalR sockets strictly after DB commit
        _stampValidator.Evict(userId);
        _tracker.AbortUserConnections(userId);

        foreach (TaskDto dto in updatedTasks)
        {
            SemaphoreSlim teamLock = _tracker.GetTeamLock(dto.TeamId);
            await teamLock.WaitAsync(CancellationToken.None);
            try
            {
                // Keep SoftDeleteFilter active so broadcasts skip soft-deleted teams
                bool stillOwned = await _db.Teams
                    .IgnoreQueryFilters([AppDbContext.AdminFilter])
                    .AsNoTracking()
                    .AnyAsync(t => t.Id == dto.TeamId && t.AdminId == oldAdminId, CancellationToken.None);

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

        _logger.LogInformation(
            "User {UserId} reassigned from Admin {OldAdminId} to Admin {NewAdminId} ({TasksUnassigned} tasks unassigned)",
            userId,
            oldAdminId,
            targetAdminId,
            tasksUnassigned);

        var result = new ReassignUserResultDto
        {
            UserId = userId,
            OldAdminId = oldAdminId,
            NewAdminId = targetAdminId,
            TasksUnassigned = tasksUnassigned
        };
        return Result<ReassignUserResultDto>.Ok(result);
    }
}
