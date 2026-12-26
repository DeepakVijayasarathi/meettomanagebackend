using iucs.meettomanage.application.Common.Interfaces;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Development transport: writes outbound mail to the log instead of sending.
    /// Swap for an SMTP/provider implementation once client mail credentials arrive.
    /// </summary>
    public class LoggingEmailSender : IEmailSender
    {
        private readonly ILogger<LoggingEmailSender> _logger;

        public LoggingEmailSender(ILogger<LoggingEmailSender> logger)
        {
            _logger = logger;
        }

        public Task<bool> SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
        {
            if (!application.Common.ParentLogin.IsDeliverable(toEmail))
            {
                return Task.FromResult(false); // no-email parent — see SmtpEmailSender
            }

            _logger.LogInformation("EMAIL to {To} | {Subject}\n{Body}", toEmail, subject, body);
            return Task.FromResult(true);
        }
    }
}
