using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TMS.Api.Common.Data;

namespace TMS.Api.Common.Auth;

public sealed record UserAuthState(Guid SecurityStamp, bool IsActive, bool MustChangePassword);

public sealed class SecurityStampValidator
{
    private readonly IMemoryCache _cache;
    private readonly ILogger<SecurityStampValidator> _logger;
    private readonly object _epochLock = new object();
    private long _cacheEpoch;

    public SecurityStampValidator(IMemoryCache cache, ILogger<SecurityStampValidator> logger)
    {
        _cache = cache;
        _logger = logger;
    }

    public static MemoryCacheEntryOptions CreateCacheOptions()
    {
        return new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(5),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15)
        };
    }

    public async Task<UserAuthState?> GetOrLoadAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        string cacheKey = BuildCacheKey(userId);
        if (_cache.TryGetValue(cacheKey, out UserAuthState? cachedState) && cachedState != null)
        {
            return cachedState;
        }

        // Snapshot epoch before querying so an intervening Set/Evict wins the race
        long observedEpoch;
        lock (_epochLock)
        {
            observedEpoch = _cacheEpoch;
        }

        UserAuthState? dbState = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserAuthState(u.SecurityStamp, u.IsActive, u.MustChangePassword))
            .FirstOrDefaultAsync(ct);

        if (dbState == null)
        {
            return null;
        }

        lock (_epochLock)
        {
            if (_cacheEpoch == observedEpoch)
            {
                _cache.Set(cacheKey, dbState, CreateCacheOptions());
            }
        }

        return dbState;
    }

    public void Evict(Guid userId)
    {
        string cacheKey = BuildCacheKey(userId);
        lock (_epochLock)
        {
            _cacheEpoch++;
            _cache.Remove(cacheKey);
        }
    }

    public async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        ClaimsPrincipal? principal = context.Principal;
        if (principal == null)
        {
            await RejectAsync(context, null, "missing_principal");
            return;
        }

        string? rawUserId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        string? rawStamp = principal.FindFirstValue(AuthClaims.SecurityStampClaim);

        if (!Guid.TryParse(rawUserId, out Guid userId) || userId == Guid.Empty)
        {
            await RejectAsync(context, null, "invalid_user_id_claim");
            return;
        }

        if (!Guid.TryParse(rawStamp, out Guid claimStamp) || claimStamp == Guid.Empty)
        {
            await RejectAsync(context, userId, "invalid_stamp_claim");
            return;
        }

        AppDbContext db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        CancellationToken ct = context.HttpContext.RequestAborted;
        UserAuthState? state = await GetOrLoadAsync(db, userId, ct);

        if (state == null)
        {
            await RejectAsync(context, userId, "user_not_found");
            return;
        }

        if (!state.IsActive)
        {
            await RejectAsync(context, userId, "user_inactive");
            return;
        }

        if (state.SecurityStamp != claimStamp)
        {
            await RejectAsync(context, userId, "stamp_mismatch");
        }
    }

    private async Task RejectAsync(CookieValidatePrincipalContext context, Guid? userId, string reason)
    {
        _logger.LogInformation("Principal rejected for user {UserId}: {Reason}", userId, reason);
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static string BuildCacheKey(Guid userId)
    {
        return $"auth-state:{userId:D}";
    }
}
