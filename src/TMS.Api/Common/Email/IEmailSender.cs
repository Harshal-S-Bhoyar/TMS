namespace TMS.Api.Common.Email;

public interface IEmailSender
{
    Task SendPasswordResetOtpAsync(string toEmail, string otpCode, CancellationToken ct);
}
