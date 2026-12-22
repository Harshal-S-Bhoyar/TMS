using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Features.Auth;

public sealed class GetMeHandler
{
    private readonly AppDbContext _db;
    private readonly SecurityStampValidator _stampValidator;

    public GetMeHandler(AppDbContext db, SecurityStampValidator stampValidator)
    {
        _db = db;
        _stampValidator = stampValidator;
    }

    public async Task<Result<UserDto>> HandleAsync(Guid userId, CancellationToken ct)
    {
        UserAuthState? state = await _stampValidator.GetOrLoadAsync(_db, userId, ct);
        if (state == null || !state.IsActive)
        {
            return Result<UserDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        var row = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.Role,
                u.AdminId
            })
            .FirstOrDefaultAsync(ct);

        if (row == null)
        {
            return Result<UserDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        bool isTeamLead = await UserRouteHelper.IsTeamLeadAsync(_db, row.Id, row.Role, ct);
        string defaultRoute = UserRouteHelper.ResolveDefaultRoute(row.Role, isTeamLead);

        var user = new UserDto
        {
            Id = row.Id,
            Email = row.Email,
            Role = row.Role,
            AdminId = row.AdminId,
            MustChangePassword = state.MustChangePassword,
            IsTeamLead = isTeamLead,
            DefaultRoute = defaultRoute
        };

        return Result<UserDto>.Ok(user);
    }
}
