namespace TMS.Api.DTOs.Teams;

public sealed class AssigneeOptionDto
{
    public Guid UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string RoleLabel { get; init; } = string.Empty;
}
