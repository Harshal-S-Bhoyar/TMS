using TMS.Api.Common.Data.Entities;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Features.Auth;

public sealed class AuthSessionResult
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public required SystemRole Role { get; init; }
    public Guid? AdminId { get; init; }
    public required Guid SecurityStamp { get; init; }
    public UserDto? User { get; init; }
}
