namespace TMS.Api.DTOs.Users;

public sealed class ReactivateUserRequest
{
    public Guid? TargetAdminId { get; init; }
}
