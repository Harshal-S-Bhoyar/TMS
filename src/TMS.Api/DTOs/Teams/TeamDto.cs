namespace TMS.Api.DTOs.Teams;

public sealed class TeamDto
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required Guid AdminId { get; init; }
    public required string AdminEmail { get; init; }
    public Guid? LeadUserId { get; init; }
    public string? LeadEmail { get; init; }
    public required int MemberCount { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
