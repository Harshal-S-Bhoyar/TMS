using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Auth;

public sealed class UserDto
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public required SystemRole Role { get; init; }
    public Guid? AdminId { get; init; }
    public required bool MustChangePassword { get; init; }
    public required bool IsTeamLead { get; init; }
    public required string DefaultRoute { get; init; }
}
