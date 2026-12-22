using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Auth;

public static class AuthClaims
{
    public const string AdminIdClaim = "admin_id";
    public const string SecurityStampClaim = "security_stamp";

    public static ClaimsPrincipal CreatePrincipal(
        Guid id,
        string email,
        SystemRole role,
        Guid? adminId,
        Guid securityStamp)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, id.ToString("D")),
            new Claim(ClaimTypes.Email, email),
            new Claim(ClaimTypes.Role, role.ToString()),
            new Claim(SecurityStampClaim, securityStamp.ToString("D"))
        };

        if (adminId.HasValue)
        {
            claims.Add(new Claim(AdminIdClaim, adminId.Value.ToString("D")));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }
}
