using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Settings;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    /// <summary>
    /// An academy's alert preferences. Stored as one JSON value in the existing AppSetting table
    /// (key <see cref="AcademyHealthAlertService.SettingKey"/>), so there is no schema change.
    /// Everything is OFF until an admin switches <see cref="Enabled"/> on.
    /// </summary>
    public sealed class AcademyHealthAlertSettingsDto
    {
        public bool Enabled { get; set; }
        public bool TeacherNoShow { get; set; } = true;
        public bool RepeatedDrops { get; set; } = true;
        public bool MissingRecording { get; set; } = true;
        public bool LateStarts { get; set; } = true;
        /// <summary>Also email the admins (never to example/test addresses). In-app alerts are always sent when enabled.</summary>
        public bool EmailEnabled { get; set; } = true;
        public bool QuietHoursEnabled { get; set; }
        /// <summary>HH:mm, India time.</summary>
        public string QuietStart { get; set; } = "22:00";
        public string QuietEnd { get; set; } = "07:00";
    }

    public sealed class SentAlertDto
    {
        public string Rule { get; set; } = "";
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public DateTime SentAtUtc { get; set; }
    }

    public sealed class AcademyHealthAlertsDto
    {
        public AcademyHealthAlertSettingsDto Settings { get; set; } = new();
        public List<SentAlertDto> Recent { get; set; } = [];
    }

    /// <summary>One thing worth telling the admin about. <see cref="Key"/> is deterministic so the same incident is never alerted twice.</summary>
    public sealed record AlertCandidate(string Key, string Rule, string Severity, string Title, string Detail);

    /// <summary>Pure rules over the last two hours of an academy's health data. No database, clock or sender in here.</summary>
    public static class AcademyHealthAlertRules
    {
        public const string NoShow = "teacher_no_show";
        public const string Drops = "repeated_drops";
        public const string Recording = "missing_recording";
        public const string Late = "late_starts";

        public const int DropsWarn = 3;
        public const int DropsCritical = 6;
        public const int LateStartsToday = 3;
        public static readonly TimeSpan Window = TimeSpan.FromHours(2);
        /// <summary>A teacher no-show is only marked at midnight (ClassDay), long after a morning class started,
        /// so it stays alertable this long after that midnight -- enough to outlast overnight quiet hours.</summary>
        public static readonly TimeSpan NoShowAlertAfterMidnight = TimeSpan.FromHours(12);
        /// <summary>A recording can still be processing just after a class ends, so it is only "missing" after this long.</summary>
        public static readonly TimeSpan RecordingGrace = TimeSpan.FromMinutes(15);

        public static string Prefix => "ahalert:";

        public static IReadOnlyList<AlertCandidate> Evaluate(
            AcademyHealthAlertSettingsDto s, IReadOnlyList<HealthClassDto> classes, IReadOnlyList<ConnectionDropDto> drops, DateTime nowUtc)
        {
            var found = new List<AlertCandidate>();
            if (!s.Enabled) return found;
            var since = nowUtc - Window;

            if (s.TeacherNoShow)
                foreach (var c in classes.Where(c => c.Status == nameof(SessionStatus.TeacherNoShow) && c.ScheduledStartUtc <= nowUtc
                    && (c.ScheduledStartUtc >= since || JustExpired(c.ScheduledStartUtc, nowUtc))))
                    found.Add(new(Key(NoShow, c.SessionId.ToString("N")), NoShow, "critical",
                        $"Teacher did not join: {c.ClassName}", $"{c.Teacher} did not join the {c.ClassName} class that was due at {Ist(c.ScheduledStartUtc)} India time."));

            if (s.RepeatedDrops)
                foreach (var d in drops.Where(d => d.Drops >= DropsWarn && d.LastDropAtUtc >= since))
                {
                    var critical = d.Drops >= DropsCritical;
                    var tier = critical ? "c" : "w";
                    found.Add(new(Key(Drops, d.SessionId.ToString("N"), Hash(d.Participant), tier), Drops, critical ? "critical" : "warn",
                        $"{d.Participant} keeps dropping out: {d.Drops} times",
                        $"{d.Role} {d.Participant} lost connection {d.Drops} times in {d.ClassName}. This is usually their own network: ask them to use Wi-Fi and close other video apps."));
                }

            if (s.MissingRecording)
                foreach (var c in classes.Where(c => c.ActualStartUtc != null && c.Status != nameof(SessionStatus.InProgress) && !c.HasRecording
                    && c.ActualEndUtc is { } end && end >= since && end <= nowUtc - RecordingGrace))
                    found.Add(new(Key(Recording, c.SessionId.ToString("N")), Recording, "warn",
                        $"No recording for {c.ClassName}", $"The {c.ClassName} class with {c.Teacher} finished without a recording."));

            if (s.LateStarts)
            {
                var dayStart = (nowUtc + AcademyHealthAnalytics.IstOffset).Date - AcademyHealthAnalytics.IstOffset;
                var late = classes.Where(c => c.ScheduledStartUtc >= dayStart && c.ActualStartUtc != null && c.LateStartMinutes > AcademyHealthAnalytics.LateGraceMinutes).ToList();
                if (late.Count >= LateStartsToday)
                    found.Add(new(Key(Late, dayStart.ToString("yyyyMMdd")), Late, "warn",
                        $"{late.Count} classes started late today",
                        $"{late.Count} classes today started more than {AcademyHealthAnalytics.LateGraceMinutes:0} minutes after their scheduled time. Open Academy health to see which teachers."));
            }
            return found;
        }

        private static bool JustExpired(DateTime startUtc, DateTime nowUtc)
        {
            var midnight = ClassDay.EndOfDayUtc(startUtc);
            return midnight <= nowUtc && midnight >= nowUtc - NoShowAlertAfterMidnight;
        }

        /// <summary>True while it is inside the academy's quiet hours (India time). Equal start and end means no quiet window.</summary>
        public static bool IsQuiet(AcademyHealthAlertSettingsDto s, DateTime nowUtc)
        {
            if (!s.QuietHoursEnabled || !TryMinutes(s.QuietStart, out var a) || !TryMinutes(s.QuietEnd, out var b) || a == b) return false;
            var t = (int)(nowUtc + AcademyHealthAnalytics.IstOffset).TimeOfDay.TotalMinutes;
            return a < b ? t >= a && t < b : t >= a || t < b;
        }

        public static bool TryMinutes(string? hhmm, out int minutes)
        {
            minutes = 0;
            if (hhmm is null || hhmm.Length != 5 || hhmm[2] != ':') return false;
            if (!int.TryParse(hhmm.AsSpan(0, 2), out var h) || !int.TryParse(hhmm.AsSpan(3, 2), out var m)) return false;
            if (h is < 0 or > 23 || m is < 0 or > 59) return false;
            minutes = h * 60 + m;
            return true;
        }

        /// <summary>Deterministic key stored in Notification.TemplateKey (max 100 chars).</summary>
        public static string Key(string rule, params string[] parts) => $"{Prefix}{rule}:{string.Join(':', parts)}";

        private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Trim().ToLowerInvariant())))[..10];

        private static string Ist(DateTime utc) => (utc + AcademyHealthAnalytics.IstOffset).ToString("h:mm tt");
    }

    public interface IAcademyHealthAlertService
    {
        Task<AcademyHealthAlertsDto> GetAsync(CancellationToken ct = default);
        Task<AcademyHealthAlertsDto> UpdateAsync(AcademyHealthAlertSettingsDto settings, CancellationToken ct = default);
        /// <summary>One evaluation cycle for the current academy. Returns how many new alerts were raised.</summary>
        Task<int> EvaluateAsync(DateTime nowUtc, CancellationToken ct = default);
    }

    public sealed class AcademyHealthAlertService(
        IUnitOfWork unitOfWork, IAcademyHealthService health, INotificationService notifications) : IAcademyHealthAlertService
    {
        public const string SettingKey = "alerts.academyHealth";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web);

        public async Task<AcademyHealthAlertsDto> GetAsync(CancellationToken ct = default) =>
            new() { Settings = await LoadAsync(ct), Recent = await RecentAsync(ct) };

        public async Task<AcademyHealthAlertsDto> UpdateAsync(AcademyHealthAlertSettingsDto s, CancellationToken ct = default)
        {
            if (s is null) throw new DomainValidationException("Alert settings are required.");
            if (!AcademyHealthAlertRules.TryMinutes(s.QuietStart, out _) || !AcademyHealthAlertRules.TryMinutes(s.QuietEnd, out _))
                throw new DomainValidationException("Quiet hours must be times like 22:00 and 07:00.");
            var repo = unitOfWork.Repository<AppSetting>();
            var row = await repo.TrackedQuery().FirstOrDefaultAsync(x => x.Key == SettingKey, ct);
            var value = JsonSerializer.Serialize(s, Json);
            if (row is null)
                await repo.AddAsync(new AppSetting { Key = SettingKey, Value = value, Category = SettingCategory.Notifications, IsPublic = false }, ct);
            else
            {
                row.Value = value;
                repo.Update(row);
            }
            await unitOfWork.SaveChangesAsync(ct);
            return await GetAsync(ct);
        }

        public async Task<int> EvaluateAsync(DateTime nowUtc, CancellationToken ct = default)
        {
            var settings = await LoadAsync(ct);
            // Opt-in: nothing is even computed until an admin turns alerts on.
            if (!settings.Enabled || AcademyHealthAlertRules.IsQuiet(settings, nowUtc)) return 0;

            var snapshot = await health.GetAsync("24h", ct);
            var classes = snapshot.Classes.ToList();
            // Quiet hours can hold a midnight no-show until the class is more than 24h old, outside the
            // snapshot above. Only those missed classes are added, so the other rules see the same data.
            if (settings.QuietHoursEnabled && settings.TeacherNoShow)
            {
                var seen = classes.Select(c => c.SessionId).ToHashSet();
                classes.AddRange((await health.GetAsync("7d", ct)).Classes
                    .Where(c => c.Status == nameof(SessionStatus.TeacherNoShow) && !seen.Contains(c.SessionId)));
            }
            var candidates = AcademyHealthAlertRules.Evaluate(settings, classes, snapshot.Drops, nowUtc);
            if (candidates.Count == 0) return 0;

            var admins = await unitOfWork.Repository<User>().Query()
                .Where(u => u.Role == UserRole.Admin && u.Status == UserStatus.Active).ToListAsync(ct);
            if (admins.Count == 0) return 0;

            var keys = candidates.Select(c => c.Key).ToList();
            var done = (await unitOfWork.Repository<Notification>().Query()
                    .Where(n => n.TemplateKey != null && keys.Contains(n.TemplateKey))
                    .Select(n => new { n.RecipientUserId, n.TemplateKey }).ToListAsync(ct))
                .Select(n => (n.RecipientUserId, n.TemplateKey!)).ToHashSet();

            var raised = 0;
            foreach (var c in candidates)
            {
                var any = false;
                foreach (var admin in admins.Where(a => !done.Contains((a.Id, c.Key))))
                {
                    await NotifyAsync(admin, c, settings.EmailEnabled, ct);
                    any = true;
                }
                if (any) raised++;
            }
            return raised;
        }

        private async Task NotifyAsync(User admin, AlertCandidate c, bool email, CancellationToken ct)
        {
            await notifications.NotifyInAppAsync(admin.Id, c.Rule == AcademyHealthAlertRules.NoShow ? NotificationType.NoShowAlert : NotificationType.General,
                c.Title, c.Detail, NotificationTargets.Home, null, ct);
            // The in-app row doubles as the dedupe marker: its (otherwise unused) TemplateKey carries the incident key.
            var row = await unitOfWork.Repository<Notification>().TrackedQuery()
                .Where(n => n.RecipientUserId == admin.Id && n.Channel == NotificationChannel.InApp && n.TemplateKey == null && n.Subject == c.Title)
                .OrderByDescending(n => n.CreatedAtUtc).FirstOrDefaultAsync(ct);
            if (row is not null)
            {
                row.TemplateKey = c.Key;
                await unitOfWork.SaveChangesAsync(ct);
            }

            // Same guard the real sender applies, checked here too so test/placeholder addresses are never even attempted.
            if (email && ParentLogin.IsDeliverable(admin.Email) && !ParentLogin.IsReservedTestAddress(admin.Email))
                await notifications.SendEmailAsync(admin.Id, admin.Email, NotificationType.General, c.Title,
                    $"<h2>{WebUtility.HtmlEncode(c.Title)}</h2><p>{WebUtility.HtmlEncode(c.Detail)}</p><p>Open Academy health in your admin portal for the full picture.</p>",
                    null, ct);
        }

        private async Task<AcademyHealthAlertSettingsDto> LoadAsync(CancellationToken ct)
        {
            var raw = await unitOfWork.Repository<AppSetting>().Query().Where(x => x.Key == SettingKey).Select(x => x.Value).FirstOrDefaultAsync(ct);
            if (string.IsNullOrWhiteSpace(raw)) return new AcademyHealthAlertSettingsDto();
            try { return JsonSerializer.Deserialize<AcademyHealthAlertSettingsDto>(raw, Json) ?? new(); }
            catch (JsonException) { return new AcademyHealthAlertSettingsDto(); }
        }

        private async Task<List<SentAlertDto>> RecentAsync(CancellationToken ct)
        {
            var rows = await unitOfWork.Repository<Notification>().Query()
                .Where(n => n.Channel == NotificationChannel.InApp && n.TemplateKey != null && n.TemplateKey.StartsWith(AcademyHealthAlertRules.Prefix))
                .OrderByDescending(n => n.CreatedAtUtc).Take(200)
                .Select(n => new { n.TemplateKey, n.Subject, n.Body, n.CreatedAtUtc }).ToListAsync(ct);
            return rows.GroupBy(r => r.TemplateKey).Select(g => g.First()).Take(15)
                .Select(r => new SentAlertDto
                {
                    Rule = r.TemplateKey![AcademyHealthAlertRules.Prefix.Length..].Split(':')[0],
                    Title = r.Subject ?? "", Detail = r.Body, SentAtUtc = r.CreatedAtUtc,
                }).ToList();
        }
    }
}
