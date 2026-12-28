using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Tasks;

public sealed class DeletedTaskDto
{
    public Guid Id { get; set; }
    public Guid TeamId { get; set; }
    public required string Title { get; set; }
    public WorkStatus Status { get; set; }
    public TaskPriority Priority { get; set; }
    public Guid? AssigneeId { get; set; }
    public string? AssigneeEmail { get; set; }
    public bool AssigneeIsActive { get; set; }
    public Guid? DeletedById { get; set; }
    public string? DeletedByEmail { get; set; }
    public DateTimeOffset DeletedAt { get; set; }
}
