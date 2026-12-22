namespace TMS.Api.Common.Data.Entities;

public sealed class TeamMembership
{
    public Guid TeamId { get; set; }
    public Guid UserId { get; set; }
    public TeamRole Role { get; set; }
    public DateTimeOffset JoinedAt { get; init; } = DateTimeOffset.UtcNow;

    public Team Team { get; set; } = null!;
    public User User { get; set; } = null!;
}
