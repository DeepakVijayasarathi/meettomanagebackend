using System.Globalization;

namespace iucs.meettomanage.application.Services
{
    public sealed class HealthCapacityDto
    {
        public int PeakConcurrentClasses { get; set; }
        public DateTime? PeakAtUtc { get; set; }
        public int ClassesHeld { get; set; }
        public int TotalHeldMinutes { get; set; }
    }

    public sealed class HealthTrendBucketDto
    {
        public DateTime StartUtc { get; set; }
        public string Label { get; set; } = "";
        public int ClassesHeld { get; set; }
        public int TeacherNoShows { get; set; }
        public int StudentNoShows { get; set; }
        public int Drops { get; set; }
        public int UniqueStudents { get; set; }
    }

    public sealed class HealthTrendsDto
    {
        /// <summary>hour | day</summary>
        public string Granularity { get; set; } = "hour";
        public List<HealthTrendBucketDto> Buckets { get; set; } = [];
    }

    public sealed class TeacherHealthDto
    {
        public Guid TeacherId { get; set; }
        public string Name { get; set; } = "";
        public int Scheduled { get; set; }
        public int Started { get; set; }
        public int TeacherNoShows { get; set; }
        public int LateStarts { get; set; }
        public double AvgLateMinutes { get; set; }
        public int Drops { get; set; }
        public int ReliabilityPct { get; set; }
    }

    public sealed class StudentHealthDto
    {
        public string Name { get; set; } = "";
        public int ClassesJoined { get; set; }
        public int Drops { get; set; }
        public int Rejoins { get; set; }
        public string WorstClass { get; set; } = "";
    }

    public sealed class HealthIncidentDto
    {
        public DateTime AtUtc { get; set; }
        /// <summary>bad | warn | info</summary>
        public string Severity { get; set; } = "info";
        public string Type { get; set; } = "";
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public Guid SessionId { get; set; }
    }

    public sealed class HealthClassDto
    {
        public Guid SessionId { get; set; }
        public string ClassName { get; set; } = "";
        public string Teacher { get; set; } = "";
        public DateTime ScheduledStartUtc { get; set; }
        public string Status { get; set; } = "";
        public DateTime? ActualStartUtc { get; set; }
        public DateTime? ActualEndUtc { get; set; }
        public int ScheduledMinutes { get; set; }
        public int HeldMinutes { get; set; }
        public int LateStartMinutes { get; set; }
        public int StudentJoins { get; set; }
        public int Drops { get; set; }
        public bool HasRecording { get; set; }
    }

    public sealed class TimelineEventDto
    {
        public DateTime AtUtc { get; set; }
        public string Type { get; set; } = "";
        public string Participant { get; set; } = "";
        public string Role { get; set; } = "";
        public string Detail { get; set; } = "";
    }

    public sealed class SessionTimelineDto
    {
        public Guid SessionId { get; set; }
        public string ClassName { get; set; } = "";
        public string Teacher { get; set; } = "";
        public string Status { get; set; } = "";
        public DateTime ScheduledStartUtc { get; set; }
        public List<TimelineEventDto> Events { get; set; } = [];
    }

    public sealed record HealthRange(string Key, string Label, string Granularity, int Buckets);

    /// <summary>Numbers the extra checks need beyond <see cref="AcademyHealthInput"/>.</summary>
    public sealed record AcademyHealthExtras(
        int LateStarts, double WorstTeacherAvgLateMinutes, int PeakConcurrent, int ClassesHeld, int HeldMinutes,
        int NotificationsSent, int NotificationsFailed);

    /// <summary>Pure rules for the advanced academy monitor: no database, fully unit-testable.</summary>
    public static class AcademyHealthAnalytics
    {
        public const double LateGraceMinutes = 5;
        public const int LateWarnMinutes = 10;
        public static readonly TimeSpan IstOffset = TimeSpan.FromMinutes(330);

        public static bool TryParseRange(string? raw, out HealthRange range)
        {
            switch ((raw ?? "24h").Trim().ToLowerInvariant())
            {
                case "24h": range = new("24h", "last 24 hours", "hour", 24); return true;
                case "7d": range = new("7d", "last 7 days", "day", 7); return true;
                case "30d": range = new("30d", "last 30 days", "day", 30); return true;
                default: range = new("24h", "last 24 hours", "hour", 24); return false;
            }
        }

        /// <summary>Hour buckets end with the current IST hour; day buckets end with today (IST). Oldest first, zero-filled.</summary>
        public static List<HealthTrendBucketDto> BuildBuckets(HealthRange r, DateTime nowUtc)
        {
            var ist = nowUtc + IstOffset;
            var hourly = r.Granularity == "hour";
            var first = hourly
                ? new DateTime(ist.Year, ist.Month, ist.Day, ist.Hour, 0, 0, DateTimeKind.Utc).AddHours(-(r.Buckets - 1))
                : DateTime.SpecifyKind(ist.Date, DateTimeKind.Utc).AddDays(-(r.Buckets - 1));
            var list = new List<HealthTrendBucketDto>(r.Buckets);
            for (var i = 0; i < r.Buckets; i++)
            {
                var istStart = hourly ? first.AddHours(i) : first.AddDays(i);
                list.Add(new HealthTrendBucketDto
                {
                    StartUtc = DateTime.SpecifyKind(istStart - IstOffset, DateTimeKind.Utc),
                    Label = hourly ? istStart.ToString("HH:00", CultureInfo.InvariantCulture) : istStart.ToString("dd MMM", CultureInfo.InvariantCulture),
                });
            }
            return list;
        }

        /// <summary>Index of the bucket holding <paramref name="t"/>, or -1 when outside the range.</summary>
        public static int BucketIndex(IReadOnlyList<HealthTrendBucketDto> buckets, string granularity, DateTime t)
        {
            if (buckets.Count == 0) return -1;
            var step = granularity == "hour" ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
            var idx = (int)Math.Floor((t - buckets[0].StartUtc).Ticks / (double)step.Ticks);
            return idx >= 0 && idx < buckets.Count ? idx : -1;
        }

        public static double LateMinutes(DateTime scheduledStart, DateTime? actualStart)
            => actualStart is null ? 0 : Math.Max(0, (actualStart.Value - scheduledStart).TotalMinutes);

        public static bool IsLateStart(DateTime scheduledStart, DateTime? actualStart) => LateMinutes(scheduledStart, actualStart) > LateGraceMinutes;

        public static int ReliabilityPct(int scheduled, int started, int lateStarts)
            => scheduled <= 0 ? 0 : Math.Clamp((int)Math.Round(100.0 * (started - lateStarts) / scheduled, MidpointRounding.AwayFromZero), 0, 100);

        public static string LateSeverity(double lateMinutes) => lateMinutes >= LateWarnMinutes ? "warn" : "info";

        public static string DropSeverity(int dropsByOnePersonInClass) => dropsByOnePersonInClass >= 3 ? "warn" : "info";

        public static bool EndedEarly(int heldMinutes, int scheduledMinutes) => scheduledMinutes > 0 && heldMinutes < scheduledMinutes * 0.5;

        /// <summary>Peak number of classes running at once, and when that peak began.</summary>
        public static (int Peak, DateTime? At) PeakConcurrent(IEnumerable<(DateTime Start, DateTime End)> intervals)
        {
            var points = new List<(DateTime At, int Delta)>();
            foreach (var (s, e) in intervals) { points.Add((s, 1)); points.Add((e < s ? s : e, -1)); }
            // Ends sort before starts at the same instant so back-to-back classes don't count as overlapping.
            points.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : a.Delta.CompareTo(b.Delta));
            int cur = 0, peak = 0; DateTime? at = null;
            foreach (var p in points)
            {
                cur += p.Delta;
                if (cur > peak) { peak = cur; at = p.At; }
            }
            return (peak, at);
        }

        public static HealthCheckDto Punctuality(AcademyHealthExtras x, string label)
        {
            var warn = x.LateStarts >= 3 || x.WorstTeacherAvgLateMinutes > 10;
            return new HealthCheckDto
            {
                Key = "punctuality", Title = $"Teacher punctuality ({label})", Status = warn ? "warn" : "ok",
                Summary = x.LateStarts == 0 ? "Every class started on time."
                    : warn ? $"{x.LateStarts} class{(x.LateStarts == 1 ? "" : "es")} started more than 5 minutes late."
                    : $"{x.LateStarts} class{(x.LateStarts == 1 ? "" : "es")} started a little late.",
                Hint = warn ? "Check the Teachers table below to see who is starting late, and have a word with them." : null,
                Metrics =
                [
                    new() { Label = "Late starts", Value = x.LateStarts.ToString() },
                    new() { Label = "Worst average lateness", Value = $"{Math.Round(x.WorstTeacherAvgLateMinutes, 1).ToString(CultureInfo.InvariantCulture)} min" },
                ],
            };
        }

        public static HealthCheckDto Capacity(AcademyHealthExtras x, string label) => new()
        {
            Key = "capacity", Title = $"Class load ({label})", Status = "info",
            Summary = x.ClassesHeld == 0 ? "No classes were held." : $"Up to {x.PeakConcurrent} class{(x.PeakConcurrent == 1 ? "" : "es")} ran at the same time; {x.HeldMinutes} class minutes in total.",
            Metrics =
            [
                new() { Label = "Peak classes at once", Value = x.PeakConcurrent.ToString() },
                new() { Label = "Classes held", Value = x.ClassesHeld.ToString() },
                new() { Label = "Total class minutes", Value = x.HeldMinutes.ToString() },
            ],
        };

        public static HealthCheckDto Notifications(AcademyHealthExtras x, string label)
        {
            var total = x.NotificationsSent + x.NotificationsFailed;
            var warn = x.NotificationsFailed > 0 && x.NotificationsFailed * 10 > total;
            return new HealthCheckDto
            {
                Key = "notifications", Title = $"Messages and emails ({label})", Status = warn ? "warn" : "ok",
                Summary = total == 0 ? "No messages were sent."
                    : x.NotificationsFailed == 0 ? $"{x.NotificationsSent} message{(x.NotificationsSent == 1 ? "" : "s")} delivered."
                    : $"{x.NotificationsFailed} of {total} messages failed to send.",
                Hint = warn ? "Check the email settings, or that parents' email addresses are correct." : null,
                Metrics =
                [
                    new() { Label = "Sent", Value = x.NotificationsSent.ToString() },
                    new() { Label = "Failed", Value = x.NotificationsFailed.ToString() },
                ],
            };
        }
    }
}
