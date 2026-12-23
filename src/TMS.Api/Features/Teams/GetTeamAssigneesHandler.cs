using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

public sealed class GetTeamAssigneesHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TeamAccessHelper _teamAccessHelper;
    private readonly ValidAssigneePool _validAssigneePool;

    public GetTeamAssigneesHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        TeamAccessHelper teamAccessHelper,
        ValidAssigneePool validAssigneePool)
    {
        _db = db;
        _currentUser = currentUser;
        _teamAccessHelper = teamAccessHelper;
        _validAssigneePool = validAssigneePool;
    }

    public async Task<Result<List<AssigneeOptionDto>>> HandleAsync(
        Guid teamId,
        CancellationToken ct)
    {
        Result<TeamAccess> accessResult = await _teamAccessHelper.GetTeamAccessAsync(
            _db,
            _currentUser,
            teamId,
            forUpdate: false,
            ct);

        if (!accessResult.IsSuccess || accessResult.Value == null)
        {
            return Result<List<AssigneeOptionDto>>.Fail(
                accessResult.StatusCode,
                accessResult.Error ?? "Access denied.");
        }

        List<AssigneeOptionDto> assignees = await _validAssigneePool.GetAssignableUsersAsync(
            _db,
            teamId,
            accessResult.Value.Team.AdminId,
            ct);

        return Result<List<AssigneeOptionDto>>.Ok(assignees);
    }
}
