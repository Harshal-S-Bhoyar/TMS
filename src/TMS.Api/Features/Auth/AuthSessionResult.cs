using TMS.Api.DTOs.Auth;

namespace TMS.Api.Features.Auth;

public sealed class AuthSessionResult
{
    public required UserDto User { get; init; }
    public required Guid SecurityStamp { get; init; }
}
