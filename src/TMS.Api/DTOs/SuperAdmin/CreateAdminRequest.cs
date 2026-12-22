using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.SuperAdmin;

public sealed class CreateAdminRequest
{
    [Required]
    [EmailAddress]
    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required]
    [MaxLength(256)]
    public string Password { get; set; } = string.Empty;
}
