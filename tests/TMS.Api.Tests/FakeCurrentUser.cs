using TMS.Api.Common.Auth;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Tests;

public sealed class FakeCurrentUser : ICurrentUser
{
    public Guid? UserId { get; set; }
    public Guid? AdminId { get; set; }
    public SystemRole? Role { get; set; }
    public bool IsAuthenticated { get; set; }
}
