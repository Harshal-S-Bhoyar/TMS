using System.ComponentModel.DataAnnotations;

namespace TMS.Api.DTOs.Users;

public sealed class CreateUserRequest
{
    [Required]
    [EmailAddress]
    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required]
    [MaxLength(256)]
    public string Password { get; set; } = string.Empty;

    public Guid? AdminId { get; set; }
}
