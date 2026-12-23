using System.ComponentModel.DataAnnotations;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.DTOs.Tasks;

public sealed class UpdateTaskStatusRequest
{
    [Required]
    public WorkStatus? Status { get; set; }

    [Required]
    public byte[]? RowVersion { get; set; }
}
