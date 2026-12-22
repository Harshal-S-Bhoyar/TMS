namespace TMS.Api.DTOs.Auth;

public sealed class AntiforgeryTokenDto
{
    public required string Token { get; init; }
}
