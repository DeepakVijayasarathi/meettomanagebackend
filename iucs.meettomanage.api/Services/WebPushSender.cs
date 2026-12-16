using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Communication;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Services
{
    /// <summary>Standard Web Push to browsers and installed web apps. Never fails the business operation.</summary>
    public class WebPushSender
    {
        // Only real browser push services: the endpoint is client-supplied, so anything else could aim our
        // server at an internal address.
        private static readonly string[] PushHosts =
            ["fcm.googleapis.com", "push.services.mozilla.com", "push.apple.com", "notify.windows.com"];
        private static readonly Guid KeyId = new("6f1b7c1e-2d4a-4f5b-9a3e-0d8c5b7a1e42");

        private readonly MeetToManageDbContext _db;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<WebPushSender> _logger;

        public WebPushSender(MeetToManageDbContext db, IHttpClientFactory httpClientFactory, ILogger<WebPushSender> logger)
        {
            _db = db;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public static bool IsAllowedEndpoint(string? endpoint) =>
            Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
            && PushHosts.Any(h => uri.Host == h || uri.Host.EndsWith("." + h, StringComparison.Ordinal));

        public static string Hash(string endpoint) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint)));

        public async Task<WebPushKey> GetKeyAsync(CancellationToken ct)
        {
            var key = await _db.WebPushKeys.AsNoTracking().FirstOrDefaultAsync(x => x.Id == KeyId, ct);
            if (key is not null) return key;

            using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var p = ec.ExportParameters(true);
            key = new WebPushKey
            {
                Id = KeyId,
                PublicKey = Base64Url([4, .. p.Q.X!, .. p.Q.Y!]),
                PrivateKey = Base64Url(p.D!),
            };
            _db.WebPushKeys.Add(key);
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Another request created it first.
                _db.Entry(key).State = EntityState.Detached;
                key = await _db.WebPushKeys.AsNoTracking().FirstAsync(x => x.Id == KeyId, ct);
            }
            return key;
        }

        public async Task SendToUserAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string>? data, CancellationToken ct)
        {
            try
            {
                var subscriptions = await _db.WebPushSubscriptions.Where(x => x.UserId == userId).ToListAsync(ct);
                if (subscriptions.Count == 0) return;

                var key = await GetKeyAsync(ct);
                var client = new PushServiceClient(_httpClientFactory.CreateClient(nameof(WebPushSender)))
                {
                    DefaultAuthentication = new VapidAuthentication(key.PublicKey, key.PrivateKey) { Subject = "https://meettomanage.cloud" },
                };
                var tag = data is not null && data.TryGetValue("notificationId", out var id) ? id : null;
                // Where a tap should go; the web app turns this into the right page for the reader's role.
                string? url = null;
                if (data is not null && data.TryGetValue("targetType", out var target))
                    url = data.TryGetValue("targetId", out var targetId) ? $"/open/{target}/{targetId}" : $"/open/{target}";
                var payload = JsonSerializer.Serialize(new { title, body, tag, url });
                var gone = false;
                foreach (var row in subscriptions)
                {
                    var subscription = new PushSubscription { Endpoint = row.Endpoint };
                    subscription.SetKey(PushEncryptionKeyName.P256DH, row.P256dh);
                    subscription.SetKey(PushEncryptionKeyName.Auth, row.Auth);
                    try
                    {
                        await client.RequestPushMessageDeliveryAsync(subscription,
                            new PushMessage(payload) { TimeToLive = 24 * 3600, Urgency = PushMessageUrgency.High }, ct);
                    }
                    catch (PushServiceClientException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    {
                        _db.WebPushSubscriptions.Remove(row);
                        gone = true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Web push delivery failed for user {UserId}", userId);
                    }
                }
                if (gone) await _db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Web push failed for user {UserId}", userId);
            }
        }

        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Sends each notification to both the native app (Firebase) and web/PWA subscribers.</summary>
    public class CombinedPushSender(FcmPushSender native, WebPushSender web, MeetToManageDbContext db, ILogger<CombinedPushSender> logger) : IPushSender
    {
        public async Task SendToUserAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string>? data = null, CancellationToken cancellationToken = default)
        {
            try
            {
                if (!await PushPreferences.AllowsAsync(db, userId, data, DateTime.UtcNow, cancellationToken)) return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Push never fails the business operation; unreadable settings fall back to the default (send).
                logger.LogWarning(ex, "Could not read push settings for user {UserId}", userId);
            }

            await native.SendToUserAsync(userId, title, body, data, cancellationToken);
            await web.SendToUserAsync(userId, title, body, data, cancellationToken);
        }
    }
}
