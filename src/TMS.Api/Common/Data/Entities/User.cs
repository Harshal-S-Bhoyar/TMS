namespace TMS.Api.Common.Data.Entities;

public sealed class User
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public SystemRole Role { get; set; }
    public Guid? AdminId { get; set; }
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; } = true;
    public Guid SecurityStamp { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public User? Admin { get; set; }
    public ICollection<TeamMembership> Memberships { get; set; } = [];
}
