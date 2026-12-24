using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

public sealed class CreateTeamHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<CreateTeamHandler> _logger;

    public CreateTeamHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        IHubContext<TaskHub> hubContext,
        ConnectionTracker tracker,
        ILogger<CreateTeamHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result<TeamDto>> HandleAsync(CreateTeamRequest request, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<TeamDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        string trimmedName = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            return Result<TeamDto>.Fail(StatusCodes.Status400BadRequest, "Team name is required.");
        }

        Guid targetAdminId;
        if (_currentUser.Role == SystemRole.SuperAdmin)
        {
            if (!request.AdminId.HasValue || request.AdminId.Value == Guid.Empty)
            {
                return Result<TeamDto>.Fail(StatusCodes.Status400BadRequest, "Target Admin ID is required.");
            }

            targetAdminId = request.AdminId.Value;
        }
        else
        {
            if (!_currentUser.AdminId.HasValue)
            {
                return Result<TeamDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
            }

            // Admin callers ignore request.AdminId and stamp their own scope
            targetAdminId = _currentUser.AdminId.Value;
        }

        // Lock target Admin row so concurrent deactivation cannot leave an orphaned team
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        User? targetAdmin = await _db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {targetAdminId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (targetAdmin == null || !targetAdmin.IsActive || targetAdmin.Role != SystemRole.Admin)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamDto>.Fail(
                StatusCodes.Status422UnprocessableEntity,
                "Target Admin must be an active Admin account.");
        }

        // SQL Server CI collation enforces case-insensitive uniqueness under targetAdminId
        bool duplicateExists = await _db.Teams
            .AsNoTracking()
            .AnyAsync(t => t.AdminId == targetAdminId && t.Name == trimmedName, ct);

        if (duplicateExists)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamDto>.Fail(
                StatusCodes.Status409Conflict,
                "A team with this name already exists for this Admin.");
        }

        var team = new Team
        {
            Id = Guid.CreateVersion7(),
            Name = trimmedName,
            AdminId = targetAdminId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.Teams.Add(team);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        SemaphoreSlim teamLock = _tracker.GetTeamLock(team.Id);
        await teamLock.WaitAsync(CancellationToken.None);
        try
        {
            // Verify ownership under the per-team lock so a concurrent reassignment cannot race
            bool stillOwned = await _db.Teams
                .AsNoTracking()
                .AnyAsync(t => t.Id == team.Id && t.AdminId == targetAdminId, CancellationToken.None);

            if (stillOwned)
            {
                string groupName = TaskHub.TeamGroupName(team.Id);
                IReadOnlyList<string> connectionIds = _tracker.AddScopeConnectionsToTeam(targetAdminId, team.Id);
                foreach (string connectionId in connectionIds)
                {
                    try
                    {
                        await _hubContext.Groups.AddToGroupAsync(connectionId, groupName, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _tracker.RemoveConnectionFromTeam(connectionId, team.Id);
                        _logger.LogError(ex, "Failed to add connection {ConnectionId} to SignalR group for team {TeamId}", connectionId, team.Id);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to sync SignalR group for newly created team {TeamId}", team.Id);
        }
        finally
        {
            teamLock.Release();
        }

        _logger.LogInformation("Team {TeamId} created under Admin {AdminId}", team.Id, targetAdminId);

        var dto = new TeamDto
        {
            Id = team.Id,
            Name = team.Name,
            AdminId = team.AdminId,
            AdminEmail = targetAdmin.Email,
            LeadUserId = null,
            LeadEmail = null,
            MemberCount = 0,
            CreatedAt = team.CreatedAt
        };
        return Result<TeamDto>.Ok(dto);
    }
}
