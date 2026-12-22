namespace TMS.Api.Common.Data.Entities;

// ponytail: Expired rows accumulate without a cleanup job; add a periodic delete of ExpiresAt < UtcNow - 1d if table growth matters.
public sealed class PasswordResetOtp
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public required string OtpHash { get; set; }
    public string? ResetTokenHash { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public User? User { get; set; }
}
