using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Auth;

public static class UserRouteHelper
{
    public const string SuperAdminRoute = "/super-admin";
    public const string AdminRoute = "/admin";
    public const string TeamLeadRoute = "/team-lead";
    public const string MemberRoute = "/member";

    public static async Task<bool> IsTeamLeadAsync(
        AppDbContext db,
        Guid userId,
        SystemRole role,
        CancellationToken ct)
    {
        if (role != SystemRole.Standard)
        {
            return false;
        }

        return await db.TeamMemberships
            .AsNoTracking()
            .AnyAsync(m => m.UserId == userId && m.Role == TeamRole.TeamLead, ct);
    }

    public static string ResolveDefaultRoute(SystemRole role, bool isTeamLead)
    {
        if (role == SystemRole.SuperAdmin)
        {
            return SuperAdminRoute;
        }

        if (role == SystemRole.Admin)
        {
            return AdminRoute;
        }

        if (isTeamLead)
        {
            return TeamLeadRoute;
        }

        return MemberRoute;
    }
}
