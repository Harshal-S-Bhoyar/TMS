using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.Auth;

public sealed class ResetPasswordRequest
{
    [Required]
    [EmailAddress]
    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required]
    [MaxLength(64)]
    [RegularExpression(@"^[0-9a-fA-F]{64}$", ErrorMessage = "Invalid reset token format.")]
    public string ResetToken { get; set; } = string.Empty;

    [Required]
    [MaxLength(256)]
    public string NewPassword { get; set; } = string.Empty;
}
