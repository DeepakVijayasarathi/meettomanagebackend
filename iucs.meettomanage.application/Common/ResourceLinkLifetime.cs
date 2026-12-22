namespace iucs.meettomanage.application.Common
{
    /// <summary>
    /// How long a signed view link for a stored file stays valid. The link is the only permission the
    /// file endpoint checks, so anyone who is handed a copy can open the file until it expires: documents
    /// and images (opened once, immediately) get a short window; audio and video keep a long one because
    /// the player keeps requesting byte ranges with the same link while the person watches.
    /// </summary>
    public static class ResourceLinkLifetime
    {
        public static readonly TimeSpan Document = TimeSpan.FromMinutes(15);

        public static readonly TimeSpan Media = TimeSpan.FromHours(4);

        public static TimeSpan For(string? mimeType) =>
            mimeType is not null
            && (mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                || mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                ? Media
                : Document;
    }
}
