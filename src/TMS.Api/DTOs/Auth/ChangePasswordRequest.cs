using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.Auth;

public sealed class ChangePasswordRequest
{
    [Required]
    [MaxLength(256)]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required]
    [MaxLength(256)]
    public string NewPassword { get; set; } = string.Empty;
}
