using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

public sealed class UpsertTeamMemberHandler
{
    private const string DuplicateLeadMessage = "Team already has a Team Lead. Demote the current Lead first.";
    private const string DuplicateMemberMessage = "User is already a member of this team.";
    private const string ConcurrentConflictMessage = "Concurrent modification conflict. Please retry.";

    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<UpsertTeamMemberHandler> _logger;

    public UpsertTeamMemberHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        IHubContext<TaskHub> hubContext,
        ConnectionTracker tracker,
        ILogger<UpsertTeamMemberHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result<TeamMemberDto>> HandleAsync(
        Guid teamId,
        Guid userId,
        UpsertTeamMemberRequest request,
        CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<TeamMemberDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        SystemRole currentRole = _currentUser.Role.Value;
        if (currentRole != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue)
        {
            return Result<TeamMemberDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (!request.Role.HasValue || !Enum.IsDefined(request.Role.Value))
        {
            return Result<TeamMemberDto>.Fail(StatusCodes.Status400BadRequest, "A valid team role is required.");
        }

        TeamRole desiredRole = request.Role.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Lock order: Teams -> TeamMemberships (READ COMMITTED + UPDLOCK/HOLDLOCK)
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Team? team = await _db.Teams
            .FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (team == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamMemberDto>.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        // Hold an update lock on target user so concurrent deactivation serializes before membership work
        User? user = await _db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {userId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (user == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamMemberDto>.Fail(StatusCodes.Status404NotFound, "User not found.");
        }

        if (currentRole == SystemRole.Admin)
        {
            // Admin gets 404 for cross-Admin users, Admin, or SuperAdmin to avoid ID enumeration
            if (user.Role != SystemRole.Standard || user.AdminId != team.AdminId)
            {
                await transaction.RollbackAsync(ct);
                return Result<TeamMemberDto>.Fail(StatusCodes.Status404NotFound, "User not found.");
            }
        }
        else if (currentRole == SystemRole.SuperAdmin)
        {
            if (user.Role == SystemRole.Standard && user.AdminId != team.AdminId)
            {
                await transaction.RollbackAsync(ct);
                return Result<TeamMemberDto>.Fail(StatusCodes.Status404NotFound, "User not found.");
            }

            if (user.Role != SystemRole.Standard)
            {
                await transaction.RollbackAsync(ct);
                return Result<TeamMemberDto>.Fail(
                    StatusCodes.Status422UnprocessableEntity,
                    "Only standard users can be added to a team roster.");
            }
        }

        if (!user.IsActive)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamMemberDto>.Fail(
                StatusCodes.Status422UnprocessableEntity,
                "Inactive users cannot be added to a team.");
        }

        if (desiredRole == TeamRole.TeamLead)
        {
            bool anotherLeadExists = await _db.TeamMemberships
                .AsNoTracking()
                .AnyAsync(
                    m => m.TeamId == teamId && m.Role == TeamRole.TeamLead && m.UserId != userId,
                    ct);

            if (anotherLeadExists)
            {
                await transaction.RollbackAsync(ct);
                return Result<TeamMemberDto>.Fail(StatusCodes.Status409Conflict, DuplicateLeadMessage);
            }
        }

        TeamMembership? membership = await _db.TeamMemberships
            .FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == userId, ct);

        bool isNewMember = membership == null;
        if (membership == null)
        {
            membership = new TeamMembership
            {
                TeamId = teamId,
                UserId = userId,
                Role = desiredRole,
                JoinedAt = now
            };
            _db.TeamMemberships.Add(membership);
        }
        else
        {
            // Preserve original JoinedAt when updating an existing member's role
            membership.Role = desiredRole;
        }

        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (GlobalExceptionHandler.IsUniqueConstraintViolation(ex))
        {
            await transaction.RollbackAsync(ct);
            string conflictMessage = MapUniqueConstraintMessage(ex);
            return Result<TeamMemberDto>.Fail(StatusCodes.Status409Conflict, conflictMessage);
        }

        if (isNewMember)
        {
            SemaphoreSlim teamLock = _tracker.GetTeamLock(teamId);
            await teamLock.WaitAsync(CancellationToken.None);
            try
            {
                // Verify membership under the per-team lock so a concurrent removal cannot race
                bool stillMember = await _db.TeamMemberships
                    .AsNoTracking()
                    .AnyAsync(m => m.TeamId == teamId && m.UserId == userId && m.Team.AdminId == team.AdminId, CancellationToken.None);

                if (stillMember)
                {
                    string groupName = TaskHub.TeamGroupName(teamId);
                    IReadOnlyList<string> connectionIds = _tracker.AddUserToTeam(userId, teamId);
                    foreach (string connectionId in connectionIds)
                    {
                        try
                        {
                            await _hubContext.Groups.AddToGroupAsync(connectionId, groupName, CancellationToken.None);
                        }
                        catch (Exception ex)
                        {
                            _tracker.RemoveConnectionFromTeam(connectionId, teamId);
                            _logger.LogError(ex, "Failed to add connection {ConnectionId} for user {UserId} to team {TeamId}", connectionId, userId, teamId);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to sync SignalR group for user {UserId} in team {TeamId}", userId, teamId);
            }
            finally
            {
                teamLock.Release();
            }
        }

        _logger.LogInformation(
            "User {UserId} upserted in team {TeamId} with role {TeamRole}",
            userId,
            teamId,
            desiredRole);

        var dto = new TeamMemberDto
        {
            UserId = user.Id,
            Email = user.Email,
            IsActive = user.IsActive,
            Role = membership.Role,
            JoinedAt = membership.JoinedAt
        };
        return Result<TeamMemberDto>.Ok(dto);
    }

    private string MapUniqueConstraintMessage(DbUpdateException exception)
    {
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Exception>();
        pending.Push(exception);
        int? lastSqlErrorNumber = null;

        while (pending.Count > 0)
        {
            Exception current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current is SqlException sqlException)
            {
                lastSqlErrorNumber = sqlException.Number;
                foreach (SqlError error in sqlException.Errors)
                {
                    if (error.Message.Contains("UX_TeamMemberships_OneLeadPerTeam", StringComparison.OrdinalIgnoreCase))
                    {
                        return DuplicateLeadMessage;
                    }

                    if (error.Message.Contains("PK_TeamMemberships", StringComparison.OrdinalIgnoreCase))
                    {
                        return DuplicateMemberMessage;
                    }
                }
            }

            if (current is AggregateException aggregateException)
            {
                foreach (Exception inner in aggregateException.InnerExceptions)
                {
                    pending.Push(inner);
                }
            }
            else if (current.InnerException != null)
            {
                pending.Push(current.InnerException);
            }
        }

        _logger.LogWarning(
            exception,
            "Unmatched unique constraint conflict when upserting team member (SQL error {SqlErrorNumber})",
            lastSqlErrorNumber);
        return ConcurrentConflictMessage;
    }
}
