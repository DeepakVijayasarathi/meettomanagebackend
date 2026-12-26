using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Sends real email over SMTP using the credentials the admin configured in
    /// Settings → Integrations (the "email" record). Reads config live from the DB
    /// so a rebranding/mail-account change needs no redeploy. Falls back to logging
    /// (and never throws) when the integration is disabled or unconfigured, so
    /// account creation and other flows keep working in dev without a mail server.
    /// When SMTP isn't configured but the platform has a Resend API key (Resend:ApiKey,
    /// set as an environment variable), mail goes out through Resend's HTTP API instead,
    /// so nothing is silently dropped. An academy's own SMTP settings always win.
    /// </summary>
    public class SmtpEmailSender : IEmailSender
    {
        private const string EmailIntegrationKey = "email";

        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<SmtpEmailSender> _logger;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;

        public SmtpEmailSender(IUnitOfWork unitOfWork, ILogger<SmtpEmailSender> logger, IHttpClientFactory httpClientFactory, IConfiguration configuration)
        {
            _unitOfWork = unitOfWork;
            _logger = logger;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
        }

        private string? ResendApiKey => _configuration["Resend:ApiKey"] is { Length: > 0 } key ? key : null;

        public async Task<bool> SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
        {
            // A parent with no email (demo booked by phone, or a no-email account's internal
            // login key) has nothing to deliver to — skip quietly rather than bounce or fail the
            // caller's own action. They're reached on WhatsApp instead.
            if (!application.Common.ParentLogin.IsDeliverable(toEmail))
            {
                return false;
            }

            // Demo and seed accounts use example.com-style addresses; providers reject them (Resend
            // returns 422), which only filled the error log. Nothing can be delivered there anyway.
            if (application.Common.ParentLogin.IsReservedTestAddress(toEmail))
            {
                _logger.LogDebug("Skipping email to reserved test domain for {Subject}", subject);
                return false;
            }

            // MailMessage splits a comma/semicolon-separated "to" into several recipients, and the
            // reserved-domain check above only looks at the LAST '@' — so "x@example.com,real@gmail.com"
            // (or one with CR/LF) would otherwise slip through to a real third party.
            if (!IsSingleMailbox(toEmail))
            {
                throw new FormatException("The recipient is not a single valid email address.");
            }

            var integration = await _unitOfWork.Repository<Integration>().Query()
                .FirstOrDefaultAsync(i => i.Key == EmailIntegrationKey, cancellationToken);

            var config = DecodeConfig(integration?.ConfigJson);
            var host = Value(config, "smtpHost");

            if (integration is null || !integration.IsEnabled || string.IsNullOrWhiteSpace(host))
            {
                if (ResendApiKey is not null)
                {
                    await SendViaResendAsync(toEmail, subject, body, cancellationToken);
                    return true;
                }
                // Never log the rendered body: it routinely carries a temporary password
                // (welcome-credentials), review notes, or other content not meant for the
                // log aggregator — subject/recipient is enough to see delivery was skipped.
                _logger.LogInformation(
                    "EMAIL (not sent — SMTP integration disabled or unconfigured) to {To} | {Subject}",
                    toEmail, subject);
                return false;
            }

            var fromAddress = Value(config, "fromAddress") ?? Value(config, "username") ?? "no-reply@meettomanage.cloud";
            var username = Value(config, "username");
            var password = Value(config, "password");
            var port = int.TryParse(Value(config, "smtpPort"), out var parsedPort) ? parsedPort : 587;
            // Default to TLS on; only an explicit "false" disables it.
            var useTls = !string.Equals(Value(config, "use_tls"), "false", StringComparison.OrdinalIgnoreCase);

            using var message = new MailMessage(fromAddress, toEmail, subject, body) { IsBodyHtml = true };
            using var client = new SmtpClient(host, port)
            {
                EnableSsl = useTls,
                Timeout = 15000,
            };
            if (!string.IsNullOrWhiteSpace(username))
            {
                client.Credentials = new NetworkCredential(username, password);
            }

            await client.SendMailAsync(message, cancellationToken);
            _logger.LogInformation("EMAIL sent to {To} via {Host}:{Port} | {Subject}", toEmail, host, port, subject);
            return true;
        }

        /// <summary>Resend HTTP API (https://resend.com/docs/api-reference/emails/send-email). Throws on a refused send.</summary>
        private async Task SendViaResendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken)
        {
            var from = _configuration["Resend:From"] is { Length: > 0 } f ? f : "Meet to Manage <notifications@meettomanage.cloud>";
            var client = _httpClientFactory.CreateClient(nameof(SmtpEmailSender));
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
            {
                Content = JsonContent.Create(new { from, to = new[] { toEmail }, subject, html = body }),
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ResendApiKey);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new InvalidOperationException($"Resend refused the email ({(int)response.StatusCode}): {detail[..Math.Min(detail.Length, 300)]}");
            }
            _logger.LogInformation("EMAIL sent to {To} via Resend | {Subject}", toEmail, subject);
        }

        /// <summary>
        /// Settings → "Send test email": the same delivery as SendAsync, but it reports every problem
        /// instead of quietly skipping. Reported live: parents never received their PIN-reset email,
        /// and nothing showed why — SendAsync deliberately never fails (a disabled or half-configured
        /// integration is only logged), so the email log still said "sent". Returns null on success,
        /// else a plain explanation of what's wrong.
        /// </summary>
        public async Task<string?> SendTestAsync(string toEmail, CancellationToken cancellationToken = default)
        {
            var integration = await _unitOfWork.Repository<Integration>().Query()
                .FirstOrDefaultAsync(i => i.Key == EmailIntegrationKey, cancellationToken);
            var smtpReady = integration is { IsEnabled: true } && Value(DecodeConfig(integration.ConfigJson), "smtpHost") is not null;
            if (!smtpReady && ResendApiKey is not null)
            {
                // No SMTP of its own: this tenant's mail goes through the platform's Resend account.
                try
                {
                    await SendAsync(toEmail, "Meet to Manage — test email",
                        "<p>This is a test email from the Meet to Manage portal. If you can read this, email delivery is working.</p>",
                        cancellationToken);
                    return null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Test email to {To} via Resend failed", toEmail);
                    return $"The email service refused the email: {ex.GetBaseException().Message}";
                }
            }
            if (integration is null)
            {
                return "There is no Email integration set up. Add it in Settings → Integrations.";
            }
            if (!integration.IsEnabled)
            {
                return "The Email integration is turned off, so no email is being sent (including PIN resets). Turn it on in Settings → Integrations.";
            }

            var config = DecodeConfig(integration.ConfigJson);
            var host = Value(config, "smtpHost");
            if (string.IsNullOrWhiteSpace(host))
            {
                return "The Email integration has no SMTP host, so no email is being sent. Fill in the SMTP settings.";
            }
            if (Value(config, "fromAddress") is null)
            {
                return "No \"From\" address is set, so emails go out from no-reply@meettomanage.cloud, which Gmail and others often reject or send to spam. Set a From address on your own domain.";
            }

            try
            {
                await SendAsync(toEmail, "Meet to Manage — test email",
                    "<p>This is a test email from the Meet to Manage portal. If you can read this, email delivery is working.</p>",
                    cancellationToken);
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Test email to {To} failed", toEmail);
                return $"The mail server refused the email: {ex.GetBaseException().Message}";
            }
        }

        public static bool IsSingleMailbox(string? email) =>
            !string.IsNullOrWhiteSpace(email)
            && email.IndexOfAny([',', ';', '\r', '\n', '<', '>']) < 0
            && MailAddress.TryCreate(email.Trim(), out var parsed)
            && string.Equals(parsed.Address, email.Trim(), StringComparison.OrdinalIgnoreCase);

        private static Dictionary<string, string?> DecodeConfig(string? configJson) =>
            string.IsNullOrWhiteSpace(configJson)
                ? new Dictionary<string, string?>()
                : JsonSerializer.Deserialize<Dictionary<string, string?>>(configJson) ?? new Dictionary<string, string?>();

        private static string? Value(Dictionary<string, string?> config, string key) =>
            config.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
    }
}
