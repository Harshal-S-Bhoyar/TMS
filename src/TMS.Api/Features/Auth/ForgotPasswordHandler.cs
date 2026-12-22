using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Email;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Features.Auth;

public sealed class ForgotPasswordHandler
{
    public const string GenericResponseMessage =
        "If an account exists for that email, a verification code has been sent.";

    private static readonly TimeSpan CooldownWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HourlyWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan DailyWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(10);
    private const int MaxOtpsPerHour = 3;
    private const int MaxOtpsPerDay = 10;

    private readonly AppDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly OtpEmailQueue _emailQueue;
    private readonly ILogger<ForgotPasswordHandler> _logger;

    public ForgotPasswordHandler(
        AppDbContext db,
        IPasswordHasher<User> passwordHasher,
        OtpEmailQueue emailQueue,
        ILogger<ForgotPasswordHandler> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _emailQueue = emailQueue;
        _logger = logger;
    }

    public async Task<Result<ForgotPasswordDto>> HandleAsync(ForgotPasswordRequest request, CancellationToken ct)
    {
        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        User? user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct);

        if (user == null || !user.IsActive)
        {
            RunDummyHash();
            return BuildGenericOk();
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset cooldownCutoff = now - CooldownWindow;

        bool isInCooldown = await _db.PasswordResetOtps
            .AsNoTracking()
            .AnyAsync(x => x.UserId == user.Id && x.CreatedAt > cooldownCutoff, ct);

        if (isInCooldown)
        {
            RunDummyHash();
            return BuildGenericOk();
        }

        DateTimeOffset hourlyCutoff = now - HourlyWindow;
        int hourlyCount = await _db.PasswordResetOtps
            .AsNoTracking()
            .CountAsync(x => x.UserId == user.Id && x.CreatedAt > hourlyCutoff, ct);

        if (hourlyCount >= MaxOtpsPerHour)
        {
            RunDummyHash();
            return BuildGenericOk();
        }

        DateTimeOffset dailyCutoff = now - DailyWindow;
        int dailyCount = await _db.PasswordResetOtps
            .AsNoTracking()
            .CountAsync(x => x.UserId == user.Id && x.CreatedAt > dailyCutoff, ct);

        if (dailyCount >= MaxOtpsPerDay)
        {
            RunDummyHash();
            return BuildGenericOk();
        }

        string otpCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        string otpHash = _passwordHasher.HashPassword(user, otpCode);
        var otpRow = new PasswordResetOtp
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            OtpHash = otpHash,
            FailedAttempts = 0,
            ExpiresAt = now + OtpLifetime,
            CreatedAt = now
        };

        bool inserted = await TryCreateOtpRowAsync(user.Id, otpRow, now, cooldownCutoff, ct);
        if (!inserted)
        {
            return BuildGenericOk();
        }

        // Queue asynchronously so no Brevo HTTP call runs on the request thread
        var workItem = new OtpEmailWorkItem(otpRow.Id, user.Id, user.Email, otpCode);
        if (!_emailQueue.TryEnqueue(workItem))
        {
            _logger.LogError("OTP email queue is full; dropping unsent row {OtpRowId} for user {UserId}", otpRow.Id, user.Id);
            await OtpEmailWorker.DeleteUnsentRowAsync(_db, otpRow.Id, user.Id, _logger);
            return BuildGenericOk();
        }

        _logger.LogInformation("Password reset OTP requested for user {UserId} (row {OtpRowId})", user.Id, otpRow.Id);
        return BuildGenericOk();
    }

    private async Task<bool> TryCreateOtpRowAsync(
        Guid userId,
        PasswordResetOtp otpRow,
        DateTimeOffset now,
        DateTimeOffset cooldownCutoff,
        CancellationToken ct)
    {
        try
        {
            await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(ct);

            // Cooldown predicate prevents concurrent post-cooldown requests from retiring a brand-new row
            await _db.PasswordResetOtps
                .Where(x => x.UserId == userId && x.UsedAt == null && x.CreatedAt <= cooldownCutoff)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.UsedAt, now), ct);

            _db.PasswordResetOtps.Add(otpRow);
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (GlobalExceptionHandler.IsUniqueConstraintViolation(ex))
        {
            _db.Entry(otpRow).State = EntityState.Detached;
            // Parallel forgot-password race hit UX_PasswordResetOtps_OneActivePerUser; return generic 200
            _logger.LogInformation("Concurrent OTP request suppressed for user {UserId}", userId);
            return false;
        }
    }

    private void RunDummyHash()
    {
        var dummyUser = new User
        {
            Email = "dummy@example.com",
            PasswordHash = string.Empty
        };
        _passwordHasher.HashPassword(dummyUser, "000000");
    }

    private static Result<ForgotPasswordDto> BuildGenericOk()
    {
        var dto = new ForgotPasswordDto
        {
            Message = GenericResponseMessage
        };
        return Result<ForgotPasswordDto>.Ok(dto);
    }
}
