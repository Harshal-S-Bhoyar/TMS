using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Auth;
using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;

namespace TMS.Api.Features.Auth;

public sealed class ResetPasswordHandler
{
    public const string InvalidResetSessionMessage = "Invalid or expired reset session.";
    public const string InvalidResetSessionCode = "RESET_SESSION_INVALID";

    private readonly AppDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<ResetPasswordHandler> _logger;

    public ResetPasswordHandler(
        AppDbContext db,
        IPasswordHasher<User> passwordHasher,
        SecurityStampValidator stampValidator,
        ConnectionTracker tracker,
        ILogger<ResetPasswordHandler> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _stampValidator = stampValidator;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(ResetPasswordRequest request, CancellationToken ct)
    {
        // Validate password policy before consuming the resetToken so users can fix typos and retry
        if (!PasswordRules.IsValid(request.NewPassword))
        {
            return Result.Fail(StatusCodes.Status400BadRequest, PasswordRules.ValidationErrorMessage);
        }

        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        string normalizedToken = request.ResetToken.Trim().ToUpperInvariant();
        string incomingTokenHash = AuthCrypto.HashResetToken(normalizedToken);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(ct);

        User? user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct);
        if (user == null || !user.IsActive)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status400BadRequest, InvalidResetSessionMessage, InvalidResetSessionCode);
        }

        PasswordResetOtp? otpRow = await _db.PasswordResetOtps
            .AsNoTracking()
            .Where(x => x.UserId == user.Id && x.UsedAt == null && x.ResetTokenHash != null && x.ExpiresAt > now)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (otpRow == null || otpRow.ResetTokenHash == null)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status400BadRequest, InvalidResetSessionMessage, InvalidResetSessionCode);
        }

        if (!HashesMatch(otpRow.ResetTokenHash, incomingTokenHash))
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status400BadRequest, InvalidResetSessionMessage, InvalidResetSessionCode);
        }

        int consumed = await _db.PasswordResetOtps
            .Where(x => x.Id == otpRow.Id &&
                        x.UserId == user.Id &&
                        x.UsedAt == null &&
                        x.ResetTokenHash == otpRow.ResetTokenHash &&
                        x.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.UsedAt, now), ct);

        if (consumed != 1)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status400BadRequest, InvalidResetSessionMessage, InvalidResetSessionCode);
        }

        string newHash = _passwordHasher.HashPassword(user, request.NewPassword);
        Guid newStamp = Guid.NewGuid();
        int updated = await _db.Users
            .Where(u => u.Id == user.Id && u.IsActive)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(u => u.PasswordHash, newHash)
                    .SetProperty(u => u.MustChangePassword, false)
                    .SetProperty(u => u.SecurityStamp, newStamp),
                ct);

        if (updated != 1)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status400BadRequest, InvalidResetSessionMessage, InvalidResetSessionCode);
        }

        await transaction.CommitAsync(ct);

        _stampValidator.Evict(user.Id);
        _tracker.AbortUserConnections(user.Id);
        _logger.LogInformation("Password reset completed for user {UserId}", user.Id);
        return Result.Ok(StatusCodes.Status204NoContent);
    }

    private static bool HashesMatch(string expectedHex, string actualHex)
    {
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expectedHex);
        byte[] actualBytes = Encoding.ASCII.GetBytes(actualHex);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
