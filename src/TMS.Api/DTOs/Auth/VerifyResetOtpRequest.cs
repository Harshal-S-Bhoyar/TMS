using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.Auth;

public sealed class VerifyResetOtpRequest
{
    [Required]
    [EmailAddress]
    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required]
    [MaxLength(6)]
    [RegularExpression(@"^\d{6}$", ErrorMessage = "Verification code must be 6 digits.")]
    public string Otp { get; set; } = string.Empty;
}
