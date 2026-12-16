namespace iucs.meettomanage.application.Common.Interfaces
{
    /// <summary>Sends a push notification to every device a user has subscribed. Never throws: push is a
    /// companion to the in-app notification and must not fail the business operation.</summary>
    public interface IPushSender
    {
        Task SendToUserAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string>? data = null, CancellationToken cancellationToken = default);
    }
}
