namespace TMS.Api.DTOs.SuperAdmin;

public sealed class AdminDto
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public required bool IsActive { get; init; }
    public required int TeamCount { get; init; }
    public required int ActiveUserCount { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
