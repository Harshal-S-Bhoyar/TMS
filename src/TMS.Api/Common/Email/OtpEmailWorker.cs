using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Data;

namespace TMS.Api.Common.Email;

public sealed class OtpEmailWorker : BackgroundService
{
    private readonly OtpEmailQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OtpEmailWorker> _logger;

    public OtpEmailWorker(
        OtpEmailQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<OtpEmailWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (OtpEmailWorkItem item in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                await ProcessItemAsync(item, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown
        }
    }

    private async Task ProcessItemAsync(OtpEmailWorkItem item, CancellationToken stoppingToken)
    {
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            IEmailSender emailSender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
            await emailSender.SendPasswordResetOtpAsync(item.ToEmail, item.OtpCode, stoppingToken);
            _logger.LogInformation("Password reset OTP email dispatched for user {UserId} (row {OtpRowId})", item.UserId, item.OtpRowId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            int? statusCode = null;
            if (ex.StatusCode.HasValue)
            {
                statusCode = (int)ex.StatusCode.Value;
            }

            if (statusCode == 401 || statusCode == 403)
            {
                _logger.LogError(
                    "Password reset OTP email rejected by Brevo for user {UserId} (row {OtpRowId}) with HTTP status {StatusCode}",
                    item.UserId,
                    item.OtpRowId,
                    statusCode);
            }
            else
            {
                _logger.LogWarning(
                    "Password reset OTP email failed for user {UserId} (row {OtpRowId}) with HTTP status {StatusCode}",
                    item.UserId,
                    item.OtpRowId,
                    statusCode);
            }

            await DeleteUnsentRowAsync(item);
        }
        catch (Exception ex)
        {
            // Log exception type only so malformed config/header values can never leak into logs
            _logger.LogError(
                "Password reset OTP email failed for user {UserId} (row {OtpRowId}) ({ExceptionType})",
                item.UserId,
                item.OtpRowId,
                ex.GetType().Name);
            await DeleteUnsentRowAsync(item);
        }
    }

    public static async Task DeleteUnsentRowAsync(
        AppDbContext db,
        Guid otpRowId,
        Guid userId,
        ILogger logger)
    {
        try
        {
            await db.PasswordResetOtps
                .Where(x => x.Id == otpRowId && x.UsedAt == null && x.ResetTokenHash == null)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Failed to delete unsent OTP row {OtpRowId} for user {UserId}",
                otpRowId,
                userId);
        }
    }

    private async Task DeleteUnsentRowAsync(OtpEmailWorkItem item)
    {
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await DeleteUnsentRowAsync(db, item.OtpRowId, item.UserId, _logger);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to create scope to delete unsent OTP row {OtpRowId} for user {UserId}",
                item.OtpRowId,
                item.UserId);
        }
    }
}
