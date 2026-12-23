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

public sealed class ChangePasswordHandler
{
    private readonly AppDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<ChangePasswordHandler> _logger;

    public ChangePasswordHandler(
        AppDbContext db,
        IPasswordHasher<User> passwordHasher,
        SecurityStampValidator stampValidator,
        ConnectionTracker tracker,
        ILogger<ChangePasswordHandler> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _stampValidator = stampValidator;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result<AuthSessionResult>> HandleAsync(
        Guid userId,
        ChangePasswordRequest request,
        CancellationToken ct)
    {
        // Strict check order: active user (401) -> wrong current (400) -> PasswordRules (400) -> unchanged (422)
        User? user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user == null || !user.IsActive)
        {
            return Result<AuthSessionResult>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        PasswordVerificationResult verifyResult = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.CurrentPassword);

        if (verifyResult == PasswordVerificationResult.Failed)
        {
            return Result<AuthSessionResult>.Fail(StatusCodes.Status400BadRequest, "Current password is incorrect.");
        }

        if (!PasswordRules.IsValid(request.NewPassword))
        {
            return Result<AuthSessionResult>.Fail(StatusCodes.Status400BadRequest, PasswordRules.ValidationErrorMessage);
        }

        if (string.Equals(request.CurrentPassword, request.NewPassword, StringComparison.Ordinal))
        {
            return Result<AuthSessionResult>.Fail(
                StatusCodes.Status422UnprocessableEntity,
                "New password must differ from current password.");
        }

        string oldHash = user.PasswordHash;
        Guid oldStamp = user.SecurityStamp;
        string newHash = _passwordHasher.HashPassword(user, request.NewPassword);
        Guid newStamp = Guid.NewGuid();

        // Lock order: PasswordResetOtps -> Users (matches ResetPasswordHandler and AdminResetPasswordHandler)
        await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(ct);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _db.PasswordResetOtps
            .Where(x => x.UserId == userId && x.UsedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.UsedAt, now), ct);

        int updated = await _db.Users
            .Where(u => u.Id == userId &&
                        u.IsActive &&
                        u.PasswordHash == oldHash &&
                        u.SecurityStamp == oldStamp)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(u => u.PasswordHash, newHash)
                    .SetProperty(u => u.MustChangePassword, false)
                    .SetProperty(u => u.SecurityStamp, newStamp),
                ct);

        if (updated != 1)
        {
            await transaction.RollbackAsync(ct);
            _stampValidator.Evict(user.Id);
            return Result<AuthSessionResult>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        await transaction.CommitAsync(ct);

        _stampValidator.Evict(user.Id);
        _tracker.AbortUserConnections(user.Id);
        _logger.LogInformation("Password changed for user {UserId}", user.Id);

        var session = new AuthSessionResult
        {
            Id = user.Id,
            Email = user.Email,
            Role = user.Role,
            AdminId = user.AdminId,
            SecurityStamp = newStamp
        };
        return Result<AuthSessionResult>.Ok(session);
    }
}
