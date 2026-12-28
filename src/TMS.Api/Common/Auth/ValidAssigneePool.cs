using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Common.Auth;

public sealed class ValidAssigneePool
{
    public async Task<bool> IsValidAssigneeAsync(
        AppDbContext db,
        Guid teamId,
        Guid teamAdminId,
        SystemRole callerRole,
        Guid assigneeId,
        CancellationToken ct)
    {
        bool canAssignAdmin = callerRole == SystemRole.Admin || callerRole == SystemRole.SuperAdmin;

        // Hold an update lock on the assignee row inside write transactions so deactivation serializes cleanly
        User? candidate = await db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {assigneeId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (candidate == null || !candidate.IsActive)
        {
            return false;
        }

        if (canAssignAdmin && candidate.Role == SystemRole.Admin && candidate.Id == teamAdminId)
        {
            return true;
        }

        if (candidate.Role != SystemRole.Standard || candidate.AdminId != teamAdminId)
        {
            return false;
        }

        return await db.TeamMemberships
            .AsNoTracking()
            .AnyAsync(m => m.TeamId == teamId && m.UserId == assigneeId, ct);
    }

    public async Task<List<AssigneeOptionDto>> GetAssignableUsersAsync(
        AppDbContext db,
        Guid teamId,
        Guid teamAdminId,
        bool includeAdmin,
        CancellationToken ct)
    {
        List<AssigneeOptionDto> members = await db.TeamMemberships
            .AsNoTracking()
            .Where(m => m.TeamId == teamId &&
                        m.User.IsActive &&
                        m.User.Role == SystemRole.Standard &&
                        m.User.AdminId == teamAdminId)
            .Select(m => new AssigneeOptionDto
            {
                UserId = m.UserId,
                Email = m.User.Email,
                RoleLabel = m.Role == TeamRole.TeamLead ? "TeamLead" : "Member"
            })
            .ToListAsync(ct);

        var combined = new List<AssigneeOptionDto>(members.Count + 1);
        combined.AddRange(members);

        if (includeAdmin)
        {
            AssigneeOptionDto? owningAdmin = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == teamAdminId &&
                            u.Role == SystemRole.Admin &&
                            u.IsActive)
                .Select(u => new AssigneeOptionDto
                {
                    UserId = u.Id,
                    Email = u.Email,
                    RoleLabel = "Admin"
                })
                .FirstOrDefaultAsync(ct);

            if (owningAdmin != null)
            {
                combined.Add(owningAdmin);
            }
        }

        return combined
            .OrderBy(a => RoleSortOrder(a.RoleLabel))
            .ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int RoleSortOrder(string roleLabel)
    {
        if (roleLabel == "TeamLead")
        {
            return 1;
        }

        if (roleLabel == "Member")
        {
            return 2;
        }

        return 3;
    }
}
