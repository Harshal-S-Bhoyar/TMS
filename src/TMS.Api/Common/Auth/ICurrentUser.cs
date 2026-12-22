using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Auth;

public interface ICurrentUser
{
    Guid? UserId { get; }
    Guid? AdminId { get; }
    SystemRole? Role { get; }
    bool IsAuthenticated { get; }
}
