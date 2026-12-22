using System.Net.Http.Json;

namespace TMS.Api.Common.Email;

public sealed class BrevoEmailSender : IEmailSender
{
    private const string BrevoEndpoint = "https://api.brevo.com/v3/smtp/email";

    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;

    public BrevoEmailSender(HttpClient httpClient, IConfiguration configuration)
    {
        _httpClient = httpClient;
        _configuration = configuration;
    }

    public async Task SendPasswordResetOtpAsync(string toEmail, string otpCode, CancellationToken ct)
    {
        // Validate lazily so Testing hosts boot cleanly without Brevo secrets
        string? apiKey = _configuration["Brevo:ApiKey"];
        string? senderEmail = _configuration["Brevo:SenderEmail"];
        string? senderName = _configuration["Brevo:SenderName"];

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Brevo:ApiKey must be configured.");
        }

        if (string.IsNullOrWhiteSpace(senderEmail))
        {
            throw new InvalidOperationException("Brevo:SenderEmail must be configured.");
        }

        if (string.IsNullOrWhiteSpace(senderName))
        {
            senderName = "TMS";
        }

        var payload = new BrevoEmailPayload
        {
            Sender = new BrevoSender
            {
                Email = senderEmail.Trim(),
                Name = senderName.Trim()
            },
            To = new List<BrevoRecipient>
            {
                new BrevoRecipient
                {
                    Email = toEmail
                }
            },
            Subject = "Your TMS password reset code",
            TextContent = $"Your password reset code is {otpCode}. It expires in 10 minutes. If you did not request this, you can ignore this email."
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, BrevoEndpoint);
        request.Headers.Add("api-key", apiKey.Trim());
        request.Content = JsonContent.Create(payload);

        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            ct);
        if (!response.IsSuccessStatusCode)
        {
            // Never read/log raw 4xx/5xx body, api-key, email, or OTP
            throw new HttpRequestException(
                "Brevo email delivery failed.",
                null,
                response.StatusCode);
        }
    }

    private sealed class BrevoEmailPayload
    {
        public required BrevoSender Sender { get; init; }
        public required List<BrevoRecipient> To { get; init; }
        public required string Subject { get; init; }
        public required string TextContent { get; init; }
    }

    private sealed class BrevoSender
    {
        public required string Email { get; init; }
        public required string Name { get; init; }
    }

    private sealed class BrevoRecipient
    {
        public required string Email { get; init; }
    }
}
