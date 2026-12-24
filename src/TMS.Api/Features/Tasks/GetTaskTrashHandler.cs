using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Features.Tasks;

public sealed class GetTaskTrashHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetTaskTrashHandler(AppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<List<DeletedTaskDto>>> HandleAsync(Guid teamId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<List<DeletedTaskDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        // Verify active team exists (and belongs to caller silo) before exposing trashed tasks
        bool teamExists = await _db.Teams
            .AsNoTracking()
            .AnyAsync(t => t.Id == teamId, ct);

        if (!teamExists)
        {
            return Result<List<DeletedTaskDto>>.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        // Keep "Admin" filter active; only bypass "SoftDelete" when reading Trash
        List<DeletedTaskDto> items = await _db.Tasks
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .AsNoTracking()
            .Where(t => t.TeamId == teamId && t.DeletedAt != null)
            .OrderByDescending(t => t.DeletedAt)
            .Select(t => new DeletedTaskDto
            {
                Id = t.Id,
                TeamId = t.TeamId,
                Title = t.Title,
                Status = t.Status,
                Priority = t.Priority,
                AssigneeId = t.AssigneeId,
                AssigneeEmail = t.Assignee != null ? t.Assignee.Email : null,
                AssigneeIsActive = t.Assignee != null && t.Assignee.IsActive,
                DeletedById = t.DeletedById,
                DeletedByEmail = t.DeletedBy != null ? t.DeletedBy.Email : null,
                DeletedAt = t.DeletedAt!.Value
            })
            .ToListAsync(ct);

        return Result<List<DeletedTaskDto>>.Ok(items);
    }
}
