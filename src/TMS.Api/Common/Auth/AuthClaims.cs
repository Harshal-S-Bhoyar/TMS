using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Common.Auth;

public static class AuthClaims
{
    public const string AdminIdClaim = "admin_id";
    public const string SecurityStampClaim = "security_stamp";

    public static ClaimsPrincipal CreatePrincipal(UserDto user, Guid securityStamp)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(SecurityStampClaim, securityStamp.ToString("D"))
        };

        if (user.AdminId.HasValue)
        {
            claims.Add(new Claim(AdminIdClaim, user.AdminId.Value.ToString("D")));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }
}
