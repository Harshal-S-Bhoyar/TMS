using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Users;

public sealed class ManagedUserDto
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public required SystemRole Role { get; init; }
    public required Guid AdminId { get; init; }
    public required string AdminEmail { get; init; }
    public required bool AdminIsActive { get; init; }
    public required bool IsActive { get; init; }
    public required bool MustChangePassword { get; init; }
    public required bool IsTeamLead { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
