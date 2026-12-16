using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Services;

/// <summary>One kind of app. Installs cover the 90-day retention window; the other figures say how many days they cover.</summary>
public sealed record AppAdoptionChannel(int Installs, int ActiveInstalls30d, int NotificationOptIns30d, int ActiveUsers24h, int ActiveUsers7d, int ActiveUsers30d);

/// <summary>Counts only: no names, user ids, installation ids or push tokens may be added here.</summary>
public sealed record AppAdoption(AppAdoptionChannel Web, AppAdoptionChannel Native, int ActiveUsers30d, int WebPushUsers, int EligibleUsers);

/// <summary>
/// App adoption for the one academy whose database is passed in. The installed web app reports the "web" platform,
/// the native app "android" or "ios".
/// </summary>
public static class AppAdoptionStats
{
    public const string WebPlatform = "web";

    private sealed record Row(Guid UserId, string Platform, bool NotificationsEnabled, DateTime LastSeenAtUtc);

    public static async Task<AppAdoption> ComputeAsync(MeetToManageDbContext db, DateTime nowUtc, CancellationToken ct = default)
    {
        var retained = nowUtc.AddDays(-90);
        var rows = await db.MobileAppInstallations.AsNoTracking().Where(x => x.LastSeenAtUtc >= retained)
            .Select(x => new Row(x.UserId, x.Platform, x.NotificationsEnabled, x.LastSeenAtUtc))
            .ToListAsync(ct);
        var since30 = nowUtc.AddDays(-30);
        // Browser push covers browser tabs as well as the installed web app, so it is reported on its own.
        var webPushUsers = await db.WebPushSubscriptions.Select(x => x.UserId).Distinct().CountAsync(ct);
        var eligible = await db.Users.CountAsync(x => x.Status == UserStatus.Active && x.Role != UserRole.Marketing, ct);

        return new AppAdoption(
            Channel(rows.Where(x => x.Platform == WebPlatform).ToList(), nowUtc),
            Channel(rows.Where(x => x.Platform != WebPlatform).ToList(), nowUtc),
            // One person using both apps counts once.
            rows.Where(x => x.LastSeenAtUtc >= since30).Select(x => x.UserId).Distinct().Count(),
            webPushUsers,
            eligible);
    }

    private static AppAdoptionChannel Channel(IReadOnlyList<Row> rows, DateTime nowUtc)
    {
        int Users(int days) => rows.Where(x => x.LastSeenAtUtc >= nowUtc.AddDays(-days)).Select(x => x.UserId).Distinct().Count();
        var recent = rows.Where(x => x.LastSeenAtUtc >= nowUtc.AddDays(-30)).ToList();
        return new AppAdoptionChannel(rows.Count, recent.Count, recent.Count(x => x.NotificationsEnabled), Users(1), Users(7), Users(30));
    }
}
