using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Realtime;

[Authorize]
public sealed class TaskHub : Hub
{
    private readonly AppDbContext _db;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<TaskHub> _logger;

    public TaskHub(
        AppDbContext db,
        SecurityStampValidator stampValidator,
        ConnectionTracker tracker,
        ILogger<TaskHub> logger)
    {
        _db = db;
        _stampValidator = stampValidator;
        _tracker = tracker;
        _logger = logger;
    }

    public static string TeamGroupName(Guid teamId)
    {
        return $"team-{teamId:D}";
    }

    public override async Task OnConnectedAsync()
    {
        if (!TryReadValidatedClaims(Context.User, out Guid userId, out SystemRole role, out Guid securityStamp, out Guid adminId))
        {
            _logger.LogWarning("TaskHub rejected connection {ConnectionId}: invalid claims", Context.ConnectionId);
            Context.Abort();
            return;
        }

        CancellationToken ct = Context.ConnectionAborted;
        UserAuthState? state = await _stampValidator.GetOrLoadAsync(_db, userId, ct);
        if (!IsAllowedAuthState(state, securityStamp))
        {
            _logger.LogInformation("TaskHub rejected connection {ConnectionId} for user {UserId}: auth state invalid", Context.ConnectionId, userId);
            Context.Abort();
            return;
        }

        _tracker.Track(Context.ConnectionId, userId, role, Context.Abort);

        var joinedCount = 0;
        try
        {
            // Re-check after Track to close the race where password reset ran between check and Track
            UserAuthState? postTrackState = await _stampValidator.GetOrLoadAsync(_db, userId, ct);
            if (!IsAllowedAuthState(postTrackState, securityStamp))
            {
                _logger.LogInformation("TaskHub aborted connection {ConnectionId} for user {UserId}: post-track auth state invalid", Context.ConnectionId, userId);
                _tracker.Untrack(Context.ConnectionId);
                Context.Abort();
                return;
            }

            List<Guid> initialTeamIds = await GetAuthorizedTeamIdsAsync(userId, role, adminId, ct);
            foreach (Guid teamId in initialTeamIds)
            {
                if (role == SystemRole.SuperAdmin)
                {
                    // SuperAdmin is never evicted by team reassignment or member removal
                    if (!_tracker.TryAddConnectionToTeam(Context.ConnectionId, teamId))
                    {
                        _logger.LogInformation("TaskHub aborted connection {ConnectionId} for user {UserId}: tracker entry removed during setup", Context.ConnectionId, userId);
                        Context.Abort();
                        return;
                    }

                    await Groups.AddToGroupAsync(Context.ConnectionId, TeamGroupName(teamId), ct);
                    joinedCount++;
                    continue;
                }

                SemaphoreSlim teamLock = _tracker.GetTeamLock(teamId);
                await teamLock.WaitAsync(ct);
                try
                {
                    // Re-verify authorization under the per-team lock so concurrent removal/reassignment cannot race
                    bool authorized = await IsAuthorizedForTeamAsync(teamId, userId, role, adminId, ct);
                    if (!authorized)
                    {
                        continue;
                    }

                    if (!_tracker.TryAddConnectionToTeam(Context.ConnectionId, teamId))
                    {
                        _logger.LogInformation("TaskHub aborted connection {ConnectionId} for user {UserId}: tracker entry removed during setup", Context.ConnectionId, userId);
                        Context.Abort();
                        return;
                    }

                    string groupName = TeamGroupName(teamId);
                    await Groups.AddToGroupAsync(Context.ConnectionId, groupName, ct);
                    joinedCount++;
                }
                finally
                {
                    teamLock.Release();
                }
            }
        }
        catch
        {
            _tracker.Untrack(Context.ConnectionId);
            throw;
        }

        _logger.LogInformation("TaskHub connected user {UserId} ({Role}) to {TeamCount} teams", userId, role, joinedCount);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _tracker.Untrack(Context.ConnectionId);
        if (exception != null)
        {
            _logger.LogWarning(exception, "TaskHub disconnected {ConnectionId} with error", Context.ConnectionId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    private async Task<bool> IsAuthorizedForTeamAsync(
        Guid teamId,
        Guid userId,
        SystemRole role,
        Guid adminId,
        CancellationToken ct)
    {
        if (role == SystemRole.SuperAdmin)
        {
            return await _db.Teams
                .AsNoTracking()
                .AnyAsync(t => t.Id == teamId, ct);
        }

        if (role == SystemRole.Admin)
        {
            return await _db.Teams
                .AsNoTracking()
                .AnyAsync(t => t.Id == teamId && t.AdminId == userId, ct);
        }

        return await _db.TeamMemberships
            .AsNoTracking()
            .AnyAsync(m => m.TeamId == teamId && m.UserId == userId && m.Team.AdminId == adminId, ct);
    }

    private async Task<List<Guid>> GetAuthorizedTeamIdsAsync(
        Guid userId,
        SystemRole role,
        Guid adminId,
        CancellationToken ct)
    {
        if (role == SystemRole.SuperAdmin)
        {
            return await _db.Teams
                .AsNoTracking()
                .Select(t => t.Id)
                .ToListAsync(ct);
        }

        if (role == SystemRole.Admin)
        {
            return await _db.Teams
                .AsNoTracking()
                .Where(t => t.AdminId == userId)
                .Select(t => t.Id)
                .ToListAsync(ct);
        }

        return await _db.TeamMemberships
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.Team.AdminId == adminId)
            .Select(m => m.TeamId)
            .ToListAsync(ct);
    }

    private static bool IsAllowedAuthState(UserAuthState? state, Guid claimStamp)
    {
        if (state == null)
        {
            return false;
        }

        if (!state.IsActive)
        {
            return false;
        }

        if (state.MustChangePassword)
        {
            return false;
        }

        if (state.SecurityStamp != claimStamp)
        {
            return false;
        }

        return true;
    }

    private static bool TryReadValidatedClaims(
        ClaimsPrincipal? principal,
        out Guid userId,
        out SystemRole role,
        out Guid securityStamp,
        out Guid adminId)
    {
        userId = Guid.Empty;
        role = default;
        securityStamp = Guid.Empty;
        adminId = Guid.Empty;

        if (principal == null)
        {
            return false;
        }

        string? rawUserId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(rawUserId, out userId) || userId == Guid.Empty)
        {
            return false;
        }

        string? rawRole = principal.FindFirstValue(ClaimTypes.Role);
        if (!Enum.TryParse<SystemRole>(rawRole, out role) ||
            !Enum.IsDefined(role) ||
            !string.Equals(role.ToString(), rawRole, StringComparison.Ordinal))
        {
            return false;
        }

        string? rawStamp = principal.FindFirstValue(AuthClaims.SecurityStampClaim);
        if (!Guid.TryParse(rawStamp, out securityStamp) || securityStamp == Guid.Empty)
        {
            return false;
        }

        if (role == SystemRole.Standard)
        {
            string? rawAdminId = principal.FindFirstValue(AuthClaims.AdminIdClaim);
            if (!Guid.TryParse(rawAdminId, out adminId) || adminId == Guid.Empty)
            {
                return false;
            }
        }

        return true;
    }
}
