namespace TMS.Api.DTOs.SuperAdmin;

public sealed class ReassignTeamResultDto
{
    public required Guid TeamId { get; init; }
    public required Guid NewAdminId { get; init; }
    public required int TasksReassigned { get; init; }
}
