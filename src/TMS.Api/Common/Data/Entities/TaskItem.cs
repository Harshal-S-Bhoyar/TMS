namespace TMS.Api.Common.Data.Entities;

public sealed class TaskItem
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid AdminId { get; set; }
    public Guid TeamId { get; set; }
    public Guid? AssigneeId { get; set; }
    public Guid CreatedById { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }
    public WorkStatus Status { get; set; } = WorkStatus.ToDo;
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;
    public DateTimeOffset? DueDate { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedById { get; set; }
    public Guid? LastStatusChangedById { get; set; }
    public DateTimeOffset? LastStatusChangedAt { get; set; }
    public WorkStatus? LastStatusChangedFrom { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public User Admin { get; set; } = null!;
    public Team Team { get; set; } = null!;
    public User? Assignee { get; set; }
    public User CreatedBy { get; set; } = null!;
    public User? DeletedBy { get; set; }
    public User? LastStatusChangedBy { get; set; }
}
