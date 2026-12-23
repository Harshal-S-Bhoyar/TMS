using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Features.Tasks;

public sealed class GetTeamTasksHandler
{
    private const int MaxPageSize = 100;
    private const int MaxSearchLength = 200;

    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TeamAccessHelper _teamAccessHelper;

    public GetTeamTasksHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        TeamAccessHelper teamAccessHelper)
    {
        _db = db;
        _currentUser = currentUser;
        _teamAccessHelper = teamAccessHelper;
    }

    public async Task<Result<PagedTasksDto>> HandleAsync(
        Guid teamId,
        WorkStatus? status,
        TaskPriority? priority,
        Guid? assigneeId,
        string? search,
        string? sortBy,
        string? sortDir,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        if (status.HasValue && !Enum.IsDefined(status.Value))
        {
            return Result<PagedTasksDto>.Fail(StatusCodes.Status400BadRequest, "Invalid status filter.");
        }

        if (priority.HasValue && !Enum.IsDefined(priority.Value))
        {
            return Result<PagedTasksDto>.Fail(StatusCodes.Status400BadRequest, "Invalid priority filter.");
        }

        string? trimmedSearch = null;
        if (!string.IsNullOrWhiteSpace(search))
        {
            trimmedSearch = search.Trim();
            if (trimmedSearch.Length > MaxSearchLength)
            {
                return Result<PagedTasksDto>.Fail(
                    StatusCodes.Status400BadRequest,
                    "Search query must be 200 characters or fewer.");
            }
        }

        Result<TeamAccess> accessResult = await _teamAccessHelper.GetTeamAccessAsync(
            _db,
            _currentUser,
            teamId,
            forUpdate: false,
            ct);

        if (!accessResult.IsSuccess || accessResult.Value == null)
        {
            return Result<PagedTasksDto>.Fail(
                accessResult.StatusCode,
                accessResult.Error ?? "Access denied.");
        }

        Guid teamAdminId = accessResult.Value.Team.AdminId;

        int safePage = page;
        if (safePage < 1)
        {
            safePage = 1;
        }

        int safePageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        // Query 1: whole-team non-deleted counts, explicit AdminId lets SuperAdmin seek IX_Tasks_Team_Status_DueDate
        var rawCounts = await _db.Tasks
            .AsNoTracking()
            .Where(t => t.AdminId == teamAdminId && t.TeamId == teamId)
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int toDoCount = 0;
        int inProgressCount = 0;
        int doneCount = 0;
        foreach (var row in rawCounts)
        {
            if (row.Status == WorkStatus.ToDo)
            {
                toDoCount = row.Count;
            }
            else if (row.Status == WorkStatus.InProgress)
            {
                inProgressCount = row.Count;
            }
            else if (row.Status == WorkStatus.Done)
            {
                doneCount = row.Count;
            }
        }

        IQueryable<TaskItem> filtered = _db.Tasks
            .AsNoTracking()
            .Where(t => t.AdminId == teamAdminId && t.TeamId == teamId);

        if (status.HasValue)
        {
            filtered = filtered.Where(t => t.Status == status.Value);
        }

        if (priority.HasValue)
        {
            filtered = filtered.Where(t => t.Priority == priority.Value);
        }

        if (assigneeId.HasValue)
        {
            filtered = filtered.Where(t => t.AssigneeId == assigneeId.Value);
        }

        if (trimmedSearch != null)
        {
            filtered = filtered.Where(t => t.Title.Contains(trimmedSearch));
        }

        // Query 2: filtered total count
        int totalCount = await filtered.CountAsync(ct);

        // Query 3: sorted, paginated DTO projection (use long to prevent int overflow on large page numbers)
        long skip = (long)(safePage - 1) * safePageSize;
        List<TaskDto> items;
        if (totalCount == 0 || skip >= totalCount)
        {
            items = [];
        }
        else
        {
            IOrderedQueryable<TaskItem> ordered = ApplySorting(filtered, sortBy, sortDir);
            items = await ordered
                .Skip((int)skip)
                .Take(safePageSize)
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

        var paged = new PagedTasksDto
        {
            Items = items,
            TotalCount = totalCount,
            Page = safePage,
            PageSize = safePageSize,
            StatusCounts = new TaskStatusCountsDto
            {
                ToDo = toDoCount,
                InProgress = inProgressCount,
                Done = doneCount
            }
        };

        return Result<PagedTasksDto>.Ok(paged);
    }

    private static IOrderedQueryable<TaskItem> ApplySorting(
        IQueryable<TaskItem> query,
        string? sortBy,
        string? sortDir)
    {
        string normalizedSortBy = NormalizeSortBy(sortBy);
        bool descending = string.Equals(sortDir?.Trim(), "desc", StringComparison.OrdinalIgnoreCase);

        if (normalizedSortBy == "priority")
        {
            // Boolean keys keep SQL translation readable without nested ternaries or switch expressions
            if (descending)
            {
                return query
                    .OrderByDescending(t => t.Priority == TaskPriority.High)
                    .ThenByDescending(t => t.Priority == TaskPriority.Medium)
                    .ThenBy(t => t.Id);
            }

            return query
                .OrderBy(t => t.Priority == TaskPriority.High)
                .ThenBy(t => t.Priority == TaskPriority.Medium)
                .ThenBy(t => t.Id);
        }

        if (normalizedSortBy == "status")
        {
            if (descending)
            {
                return query
                    .OrderByDescending(t => t.Status == WorkStatus.Done)
                    .ThenByDescending(t => t.Status == WorkStatus.InProgress)
                    .ThenBy(t => t.Id);
            }

            return query
                .OrderBy(t => t.Status == WorkStatus.Done)
                .ThenBy(t => t.Status == WorkStatus.InProgress)
                .ThenBy(t => t.Id);
        }

        if (normalizedSortBy == "title")
        {
            if (descending)
            {
                return query.OrderByDescending(t => t.Title).ThenBy(t => t.Id);
            }

            return query.OrderBy(t => t.Title).ThenBy(t => t.Id);
        }

        if (normalizedSortBy == "createdAt")
        {
            if (descending)
            {
                return query.OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id);
            }

            return query.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id);
        }

        if (normalizedSortBy == "updatedAt")
        {
            if (descending)
            {
                return query.OrderByDescending(t => t.UpdatedAt).ThenBy(t => t.Id);
            }

            return query.OrderBy(t => t.UpdatedAt).ThenBy(t => t.Id);
        }

        // Default: dueDate with NULL values always sorted last
        if (descending)
        {
            return query
                .OrderBy(t => t.DueDate == null)
                .ThenByDescending(t => t.DueDate)
                .ThenBy(t => t.Id);
        }

        return query
            .OrderBy(t => t.DueDate == null)
            .ThenBy(t => t.DueDate)
            .ThenBy(t => t.Id);
    }

    private static string NormalizeSortBy(string? sortBy)
    {
        if (string.IsNullOrWhiteSpace(sortBy))
        {
            return "dueDate";
        }

        string trimmed = sortBy.Trim();
        if (string.Equals(trimmed, "priority", StringComparison.OrdinalIgnoreCase))
        {
            return "priority";
        }
        if (string.Equals(trimmed, "status", StringComparison.OrdinalIgnoreCase))
        {
            return "status";
        }
        if (string.Equals(trimmed, "title", StringComparison.OrdinalIgnoreCase))
        {
            return "title";
        }
        if (string.Equals(trimmed, "createdAt", StringComparison.OrdinalIgnoreCase))
        {
            return "createdAt";
        }
        if (string.Equals(trimmed, "updatedAt", StringComparison.OrdinalIgnoreCase))
        {
            return "updatedAt";
        }

        return "dueDate";
    }
}
