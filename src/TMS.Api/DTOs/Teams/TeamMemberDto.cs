using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Teams;

public sealed class TeamMemberDto
{
    public required Guid UserId { get; init; }
    public required string Email { get; init; }
    public required bool IsActive { get; init; }
    public required TeamRole Role { get; init; }
    public required DateTimeOffset JoinedAt { get; init; }
}
