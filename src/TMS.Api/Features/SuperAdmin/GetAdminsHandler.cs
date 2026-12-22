using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.SuperAdmin;

namespace TMS.Api.Features.SuperAdmin;

public sealed class GetAdminsHandler
{
    private readonly AppDbContext _db;

    public GetAdminsHandler(AppDbContext db)
    {
        _db = db;
    }

    public async Task<Result<List<AdminDto>>> HandleAsync(CancellationToken ct)
    {
        List<AdminDto> admins = await _db.Users
            .AsNoTracking()
            .Where(u => u.Role == SystemRole.Admin)
            .OrderBy(u => u.Email)
            .Select(admin => new AdminDto
            {
                Id = admin.Id,
                Email = admin.Email,
                IsActive = admin.IsActive,
                TeamCount = _db.Teams.Count(t => t.AdminId == admin.Id),
                ActiveUserCount = _db.Users.Count(u =>
                    u.Role == SystemRole.Standard &&
                    u.IsActive &&
                    u.AdminId == admin.Id),
                CreatedAt = admin.CreatedAt
            })
            .ToListAsync(ct);

        return Result<List<AdminDto>>.Ok(admins);
    }
}
