using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.SuperAdmin;

public sealed class ReassignUserRequest
{
    [Required]
    public Guid? TargetAdminId { get; set; }
}
