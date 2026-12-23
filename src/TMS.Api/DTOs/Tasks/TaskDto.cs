using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Tasks;

public sealed class TaskDto
{
    public Guid Id { get; init; }
    public Guid TeamId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public WorkStatus Status { get; init; }
    public TaskPriority Priority { get; init; }
    public Guid? AssigneeId { get; init; }
    public string? AssigneeEmail { get; init; }
    public Guid CreatedById { get; init; }
    public string CreatedByEmail { get; init; } = string.Empty;
    public DateTimeOffset? DueDate { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public Guid? LastStatusChangedById { get; init; }
    public string? LastStatusChangedByEmail { get; init; }
    public WorkStatus? LastStatusChangedFrom { get; init; }
    public DateTimeOffset? LastStatusChangedAt { get; init; }
    public byte[] RowVersion { get; init; } = [];
}
