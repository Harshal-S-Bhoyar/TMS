using System.Security.Claims;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Auth;

public sealed class CurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CurrentUser(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public bool IsAuthenticated
    {
        get
        {
            HttpContext? context = _httpContextAccessor.HttpContext;
            if (context == null || context.User.Identity == null)
            {
                return false;
            }

            return context.User.Identity.IsAuthenticated;
        }
    }

    public Guid? UserId
    {
        get
        {
            if (!IsAuthenticated)
            {
                return null;
            }

            string? rawUserId = _httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (Guid.TryParse(rawUserId, out Guid userId))
            {
                return userId;
            }

            return null;
        }
    }

    public SystemRole? Role
    {
        get
        {
            if (!IsAuthenticated)
            {
                return null;
            }

            string? rawRole = _httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.Role);
            if (Enum.TryParse<SystemRole>(rawRole, out SystemRole role) &&
                Enum.IsDefined(role) &&
                string.Equals(role.ToString(), rawRole, StringComparison.Ordinal))
            {
                return role;
            }

            return null;
        }
    }

    public Guid? AdminId
    {
        get
        {
            if (!IsAuthenticated)
            {
                return null;
            }

            SystemRole? role = Role;
            if (role == SystemRole.Admin)
            {
                return UserId;
            }

            if (role != SystemRole.Standard)
            {
                return null;
            }

            // Fail-closed: Standard user with missing or invalid admin_id claim sees 0 rows
            string? rawAdminId = _httpContextAccessor.HttpContext?.User.FindFirstValue(AuthClaims.AdminIdClaim);
            if (Guid.TryParse(rawAdminId, out Guid adminId))
            {
                return adminId;
            }

            return null;
        }
    }
}
