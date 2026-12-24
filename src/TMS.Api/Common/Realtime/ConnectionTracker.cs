using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Realtime;

public sealed class ConnectionTracker
{
    private readonly object _sync = new object();
    private readonly Dictionary<string, TrackedConnection> _connections = new Dictionary<string, TrackedConnection>(StringComparer.Ordinal);
    private readonly Dictionary<Guid, SemaphoreSlim> _teamLocks = new Dictionary<Guid, SemaphoreSlim>();
    private readonly ILogger<ConnectionTracker>? _logger;

    public ConnectionTracker()
    {
        _logger = null;
    }

    public ConnectionTracker(ILogger<ConnectionTracker> logger)
    {
        _logger = logger;
    }

    // Serializes group add/evict/broadcast per team to prevent transient TOCTOU cross-silo leaks
    public SemaphoreSlim GetTeamLock(Guid teamId)
    {
        lock (_sync)
        {
            if (!_teamLocks.TryGetValue(teamId, out SemaphoreSlim? teamLock))
            {
                teamLock = new SemaphoreSlim(1, 1);
                _teamLocks[teamId] = teamLock;
            }

            return teamLock;
        }
    }

    public void Track(string connectionId, Guid userId, SystemRole role, Action abort)
    {
        lock (_sync)
        {
            _connections[connectionId] = new TrackedConnection(userId, role, abort, new HashSet<Guid>());
        }
    }

    public void Untrack(string connectionId)
    {
        lock (_sync)
        {
            _connections.Remove(connectionId);
        }
    }

    public bool TryAddConnectionToTeam(string connectionId, Guid teamId)
    {
        lock (_sync)
        {
            if (!_connections.TryGetValue(connectionId, out TrackedConnection? entry))
            {
                return false;
            }

            entry.TeamIds.Add(teamId);
            return true;
        }
    }

    public void RemoveConnectionFromTeam(string connectionId, Guid teamId)
    {
        lock (_sync)
        {
            if (_connections.TryGetValue(connectionId, out TrackedConnection? entry))
            {
                entry.TeamIds.Remove(teamId);
            }
        }
    }

    public bool HasConnectionInTeam(string connectionId, Guid teamId)
    {
        lock (_sync)
        {
            if (!_connections.TryGetValue(connectionId, out TrackedConnection? entry))
            {
                return false;
            }

            return entry.TeamIds.Contains(teamId);
        }
    }

    public IReadOnlyList<string> AddUserToTeam(Guid userId, Guid teamId)
    {
        var matched = new List<string>();
        lock (_sync)
        {
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                if (pair.Value.UserId == userId)
                {
                    pair.Value.TeamIds.Add(teamId);
                    matched.Add(pair.Key);
                }
            }
        }

        return matched;
    }

    public IReadOnlyList<string> AddScopeConnectionsToTeam(Guid adminId, Guid teamId)
    {
        var matched = new List<string>();
        lock (_sync)
        {
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                bool isOwner = pair.Value.UserId == adminId;
                bool isSuperAdmin = pair.Value.Role == SystemRole.SuperAdmin;
                if (isOwner || isSuperAdmin)
                {
                    pair.Value.TeamIds.Add(teamId);
                    matched.Add(pair.Key);
                }
            }
        }

        return matched;
    }

    public IReadOnlyList<string> RemoveUserFromTeam(Guid userId, Guid teamId)
    {
        var evicted = new List<string>();
        lock (_sync)
        {
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                if (pair.Value.UserId == userId && pair.Value.TeamIds.Remove(teamId))
                {
                    evicted.Add(pair.Key);
                }
            }
        }

        return evicted;
    }

    public IReadOnlyList<string> EvictTeamExceptSuperAdmins(Guid teamId)
    {
        var evicted = new List<string>();
        lock (_sync)
        {
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                if (pair.Value.Role == SystemRole.SuperAdmin)
                {
                    continue;
                }

                if (pair.Value.TeamIds.Remove(teamId))
                {
                    evicted.Add(pair.Key);
                }
            }
        }

        return evicted;
    }

    public IReadOnlyList<string> GetUserTeamConnectionIds(Guid userId, Guid teamId)
    {
        var matched = new List<string>();
        lock (_sync)
        {
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                if (pair.Value.UserId == userId && pair.Value.TeamIds.Contains(teamId))
                {
                    matched.Add(pair.Key);
                }
            }
        }

        return matched;
    }

    public IReadOnlyList<string> GetNonSuperAdminTeamConnectionIds(Guid teamId)
    {
        var matched = new List<string>();
        lock (_sync)
        {
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                if (pair.Value.Role == SystemRole.SuperAdmin)
                {
                    continue;
                }

                if (pair.Value.TeamIds.Contains(teamId))
                {
                    matched.Add(pair.Key);
                }
            }
        }

        return matched;
    }

    public IReadOnlyList<string> GetAllTeamConnectionIds(Guid teamId)
    {
        var matched = new List<string>();
        lock (_sync)
        {
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                if (pair.Value.TeamIds.Contains(teamId))
                {
                    matched.Add(pair.Key);
                }
            }
        }

        return matched;
    }

    public void AbortAndUntrackConnection(string connectionId, Guid teamId)
    {
        Action? abort = null;
        Guid userId = Guid.Empty;
        lock (_sync)
        {
            if (_connections.TryGetValue(connectionId, out TrackedConnection? entry))
            {
                abort = entry.Abort;
                userId = entry.UserId;
                _connections.Remove(connectionId);
            }
        }

        if (abort == null)
        {
            return;
        }

        try
        {
            abort();
        }
        catch (Exception ex)
        {
            if (_logger != null)
            {
                _logger.LogError(
                    ex,
                    "Failed to abort SignalR connection {ConnectionId} for user {UserId} after eviction failure on team {TeamId}",
                    connectionId,
                    userId,
                    teamId);
            }
        }
    }

    public void AbortUserConnections(Guid userId)
    {
        var abortTargets = new List<(string ConnectionId, Action Abort)>();

        // Remove matching entries under lock so concurrent AddUserToTeam calls cannot match revoked sockets
        lock (_sync)
        {
            var keysToRemove = new List<string>();
            foreach (KeyValuePair<string, TrackedConnection> pair in _connections)
            {
                if (pair.Value.UserId == userId)
                {
                    keysToRemove.Add(pair.Key);
                    abortTargets.Add((pair.Key, pair.Value.Abort));
                }
            }

            foreach (string key in keysToRemove)
            {
                _connections.Remove(key);
            }
        }

        int failedCount = 0;
        foreach ((string connectionId, Action abort) in abortTargets)
        {
            try
            {
                abort();
            }
            catch (Exception ex)
            {
                failedCount++;
                if (_logger != null)
                {
                    _logger.LogError(
                        ex,
                        "Failed to abort SignalR connection {ConnectionId} for user {UserId} ({FailedCount}/{TotalCount})",
                        connectionId,
                        userId,
                        failedCount,
                        abortTargets.Count);
                }
            }
        }
    }

    private sealed record TrackedConnection(
        Guid UserId,
        SystemRole Role,
        Action Abort,
        HashSet<Guid> TeamIds);
}
