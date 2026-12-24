namespace TMS.Api.DTOs.Teams;

public sealed class DeletedTeamDto
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required Guid AdminId { get; init; }
    public required string AdminEmail { get; init; }
    public required bool AdminIsActive { get; init; }
    public Guid? DeletedById { get; init; }
    public string? DeletedByEmail { get; init; }
    public required DateTimeOffset DeletedAt { get; init; }
    public required int TaskCount { get; init; }
}
