namespace iucs.meettomanage.application.Common.Interfaces
{
    /// <summary>
    /// Transport for outbound email. Sprint 1 ships a logging stub in the API layer;
    /// a real SMTP/provider implementation replaces it when credentials are available.
    /// </summary>
    public interface IEmailSender
    {
        /// <returns>False when nothing was sent (no deliverable address, or email isn't set up). Throws if the provider refuses.</returns>
        Task<bool> SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default);
    }
}
