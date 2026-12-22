using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Features.Auth;

public sealed class VerifyResetOtpHandler
{
    public const string InvalidOtpMessage = "Invalid or expired verification code.";
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan ResetTokenLifetime = TimeSpan.FromMinutes(5);

    private readonly AppDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly ILogger<VerifyResetOtpHandler> _logger;

    public VerifyResetOtpHandler(
        AppDbContext db,
        IPasswordHasher<User> passwordHasher,
        ILogger<VerifyResetOtpHandler> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    public async Task<Result<ResetTokenDto>> HandleAsync(VerifyResetOtpRequest request, CancellationToken ct)
    {
        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        string otpCode = request.Otp.Trim();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        User? user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct);

        if (user == null || !user.IsActive)
        {
            RunDummyVerify(otpCode);
            return Result<ResetTokenDto>.Fail(StatusCodes.Status400BadRequest, InvalidOtpMessage);
        }

        PasswordResetOtp? otpRow = await _db.PasswordResetOtps
            .AsNoTracking()
            .Where(x => x.UserId == user.Id && x.UsedAt == null && x.ResetTokenHash == null && x.ExpiresAt > now)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (otpRow == null)
        {
            RunDummyVerify(otpCode);
            return Result<ResetTokenDto>.Fail(StatusCodes.Status400BadRequest, InvalidOtpMessage);
        }

        // Atomic attempt claim prevents parallel requests from bypassing the 5-attempt limit
        int claimed = await _db.PasswordResetOtps
            .Where(x => x.Id == otpRow.Id &&
                        x.UsedAt == null &&
                        x.ResetTokenHash == null &&
                        x.ExpiresAt > now &&
                        x.FailedAttempts < MaxFailedAttempts)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.FailedAttempts, x => x.FailedAttempts + 1),
                ct);

        if (claimed == 0)
        {
            RunDummyVerify(otpCode);
            return Result<ResetTokenDto>.Fail(StatusCodes.Status400BadRequest, InvalidOtpMessage);
        }

        PasswordVerificationResult verifyResult = _passwordHasher.VerifyHashedPassword(user, otpRow.OtpHash, otpCode);
        if (verifyResult == PasswordVerificationResult.Failed)
        {
            await _db.PasswordResetOtps
                .Where(x => x.Id == otpRow.Id &&
                            x.ResetTokenHash == null &&
                            x.UsedAt == null &&
                            x.FailedAttempts >= MaxFailedAttempts)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.UsedAt, now), ct);

            return Result<ResetTokenDto>.Fail(StatusCodes.Status400BadRequest, InvalidOtpMessage);
        }

        string resetToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string resetTokenHash = AuthCrypto.HashResetToken(resetToken);
        DateTimeOffset tokenExpiresAt = now + ResetTokenLifetime;

        int updated = await _db.PasswordResetOtps
            .Where(x => x.Id == otpRow.Id &&
                        x.UsedAt == null &&
                        x.ResetTokenHash == null &&
                        x.ExpiresAt > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.ResetTokenHash, resetTokenHash)
                    .SetProperty(x => x.ExpiresAt, tokenExpiresAt),
                ct);

        if (updated == 0)
        {
            return Result<ResetTokenDto>.Fail(StatusCodes.Status400BadRequest, InvalidOtpMessage);
        }

        _logger.LogInformation("Password reset OTP verified for user {UserId}", user.Id);
        var dto = new ResetTokenDto
        {
            ResetToken = resetToken
        };
        return Result<ResetTokenDto>.Ok(dto);
    }

    private void RunDummyVerify(string otpCode)
    {
        var dummyUser = new User
        {
            Email = "dummy@example.com",
            PasswordHash = AuthCrypto.DummyHash
        };
        _passwordHasher.VerifyHashedPassword(dummyUser, AuthCrypto.DummyHash, otpCode);
    }
}
