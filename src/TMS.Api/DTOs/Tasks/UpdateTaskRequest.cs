using System.ComponentModel.DataAnnotations;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Tasks;

public sealed class UpdateTaskRequest
{
    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string? Description { get; set; }

    [Required]
    public TaskPriority? Priority { get; set; }

    public Guid? AssigneeId { get; set; }

    public DateTimeOffset? DueDate { get; set; }

    [Required]
    public byte[]? RowVersion { get; set; }
}
