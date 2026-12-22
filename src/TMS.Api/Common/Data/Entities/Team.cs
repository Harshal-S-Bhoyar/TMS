namespace TMS.Api.Common.Data.Entities;

public sealed class Team
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public Guid AdminId { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public User Admin { get; set; } = null!;
    public ICollection<TeamMembership> Memberships { get; set; } = [];
    public ICollection<TaskItem> Tasks { get; set; } = [];
}
