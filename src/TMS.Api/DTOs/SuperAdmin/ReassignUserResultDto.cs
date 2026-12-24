namespace TMS.Api.DTOs.SuperAdmin;

public sealed class ReassignUserResultDto
{
    public required Guid UserId { get; init; }
    public required Guid OldAdminId { get; init; }
    public required Guid NewAdminId { get; init; }
    public required int TasksUnassigned { get; init; }
}
