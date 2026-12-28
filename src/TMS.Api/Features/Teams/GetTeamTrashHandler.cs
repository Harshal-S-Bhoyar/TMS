using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

public sealed class GetTeamTrashHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetTeamTrashHandler(AppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<List<DeletedTeamDto>>> HandleAsync(Guid? adminId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return Result<List<DeletedTeamDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (!_currentUser.Role.HasValue || _currentUser.Role.Value != SystemRole.SuperAdmin)
        {
            return Result<List<DeletedTeamDto>>.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        IQueryable<Team> query = _db.Teams
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .AsNoTracking()
            .Where(t => t.DeletedAt != null);

        if (adminId.HasValue && adminId.Value != Guid.Empty)
        {
            query = query.Where(t => t.AdminId == adminId.Value);
        }

        // Keep "Admin" filter active; bypass only "SoftDelete" to include soft-deleted teams
        List<DeletedTeamDto> teams = await query
            .OrderByDescending(t => t.DeletedAt)
            .Select(t => new DeletedTeamDto
            {
                Id = t.Id,
                Name = t.Name,
                AdminId = t.AdminId,
                AdminEmail = t.Admin.Email,
                AdminIsActive = t.Admin.IsActive,
                DeletedById = t.DeletedById,
                DeletedByEmail = t.DeletedBy != null ? t.DeletedBy.Email : null,
                DeletedAt = t.DeletedAt!.Value,
                TaskCount = t.Tasks.Count
            })
            .ToListAsync(ct);

        return Result<List<DeletedTeamDto>>.Ok(teams);
    }
}
