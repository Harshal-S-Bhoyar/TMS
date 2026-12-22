using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.SuperAdmin;

public sealed class ReassignTeamRequest
{
    // Nullable so omitted JSON body fails model binding with 400 instead of defaulting to Guid.Empty
    [Required]
    public Guid? TargetAdminId { get; set; }
}
