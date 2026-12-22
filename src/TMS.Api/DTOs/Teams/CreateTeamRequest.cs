using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.Teams;

public sealed class CreateTeamRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public Guid? AdminId { get; set; }
}
