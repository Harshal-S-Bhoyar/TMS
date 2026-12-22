using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.Users;

public sealed class AdminResetPasswordRequest
{
    [Required]
    [MaxLength(256)]
    public string NewPassword { get; set; } = string.Empty;
}
