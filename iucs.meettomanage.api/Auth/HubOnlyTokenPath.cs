namespace iucs.meettomanage.api.Auth
{
    /// <summary>
    /// The recording-observer and guest-classroom tokens carry a throwaway subject and skip the
    /// live account check in OnTokenValidated, so they are only accepted on the SignalR hubs
    /// (including /hubs/*/negotiate). Anywhere else they would satisfy any plain [Authorize].
    /// </summary>
    public static class HubOnlyTokenPath
    {
        public static bool IsAllowed(PathString path) => path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase);
    }
}
