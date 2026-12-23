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

namespace TMS.Api.Features.Tasks;

public sealed class CreateTaskHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TeamAccessHelper _teamAccessHelper;
    private readonly ValidAssigneePool _validAssigneePool;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ILogger<CreateTaskHandler> _logger;

    public CreateTaskHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        TeamAccessHelper teamAccessHelper,
        ValidAssigneePool validAssigneePool,
        IHubContext<TaskHub> hubContext,
        ILogger<CreateTaskHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _teamAccessHelper = teamAccessHelper;
        _validAssigneePool = validAssigneePool;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<Result<TaskDto>> HandleAsync(
        Guid teamId,
        CreateTaskRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Title is required.");
        }

        string trimmedTitle = request.Title.Trim();

        if (!request.Priority.HasValue)
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Priority is required.");
        }

        if (!Enum.IsDefined(request.Priority.Value))
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Invalid priority.");
        }

        string? trimmedDescription = null;
        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            trimmedDescription = request.Description.Trim();
        }

        // Lock order: Teams -> TeamMemberships -> Tasks (READ COMMITTED + UPDLOCK/HOLDLOCK)
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Result<TeamAccess> accessResult = await _teamAccessHelper.GetTeamAccessAsync(
            _db,
            _currentUser,
            teamId,
            forUpdate: true,
            ct);

        if (!accessResult.IsSuccess || accessResult.Value == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(
                accessResult.StatusCode,
                accessResult.Error ?? "Access denied.");
        }

        if (!accessResult.Value.IsLeadOrHigher)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(
                StatusCodes.Status403Forbidden,
                "Only a TeamLead, Admin, or SuperAdmin can create tasks.");
        }

        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        Guid teamAdminId = accessResult.Value.Team.AdminId;
        if (request.AssigneeId.HasValue)
        {
            bool isValid = await _validAssigneePool.IsValidAssigneeAsync(
                _db,
                teamId,
                teamAdminId,
                _currentUser.Role.Value,
                request.AssigneeId.Value,
                ct);

            if (!isValid)
            {
                await transaction.RollbackAsync(ct);
                return Result<TaskDto>.Fail(
                    StatusCodes.Status422UnprocessableEntity,
                    "Selected assignee is not eligible for this team.");
            }
        }

        Guid currentUserId = _currentUser.UserId.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var task = new TaskItem
        {
            Id = Guid.CreateVersion7(),
            AdminId = teamAdminId,
            TeamId = teamId,
            Title = trimmedTitle,
            Description = trimmedDescription,
            // Force initial status to ToDo regardless of caller input
            Status = WorkStatus.ToDo,
            Priority = request.Priority.Value,
            AssigneeId = request.AssigneeId,
            DueDate = request.DueDate?.ToUniversalTime(),
            CreatedById = currentUserId,
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.Tasks.Add(task);
        await _db.SaveChangesAsync(ct);

        // Project inside the transaction while Teams lock is held to avoid post-commit reassignment race
        TaskDto dto = await _db.Tasks
            .AsNoTracking()
            .Where(t => t.Id == task.Id)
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
            .SingleAsync(ct);

        await transaction.CommitAsync(ct);

        try
        {
            await _hubContext.Clients
                .Group(TaskHub.TeamGroupName(teamId))
                .SendAsync("TaskCreated", dto, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast TaskCreated for task {TaskId} in team {TeamId}", task.Id, teamId);
        }

        _logger.LogInformation("Task {TaskId} created in team {TeamId}", task.Id, teamId);

        return Result<TaskDto>.Ok(dto, StatusCodes.Status201Created);
    }
}
