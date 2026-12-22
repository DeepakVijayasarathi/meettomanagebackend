using iucs.meettomanage.application.Services;
using Xunit;

namespace iucs.meettomanage.tests;

public class AcademyHealthAnalyticsTests
{
    // 2026-12-22 12:00 UTC = 17:30 IST
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null, "24h", true)] [InlineData("7d", "7d", true)] [InlineData("30D", "30d", true)] [InlineData("90d", "24h", false)] [InlineData("abc", "24h", false)]
    public void Range_parsing(string? raw, string key, bool ok)
    {
        Assert.Equal(ok, AcademyHealthAnalytics.TryParseRange(raw, out var r));
        Assert.Equal(key, r.Key);
    }

    [Fact]
    public void Hour_buckets_are_24_oldest_first_and_end_with_the_current_ist_hour()
    {
        AcademyHealthAnalytics.TryParseRange("24h", out var r);
        var b = AcademyHealthAnalytics.BuildBuckets(r, Now);
        Assert.Equal(24, b.Count);
        Assert.Equal("17:00", b[^1].Label);
        Assert.Equal("18:00", b[0].Label);
        Assert.Equal(new DateTime(2026, 12, 22, 11, 30, 0), b[^1].StartUtc);
        Assert.All(b, x => Assert.Equal(0, x.ClassesHeld));
    }

    [Theory]
    [InlineData("7d", 7)] [InlineData("30d", 30)]
    public void Day_buckets_use_ist_day_labels(string range, int n)
    {
        AcademyHealthAnalytics.TryParseRange(range, out var r);
        var b = AcademyHealthAnalytics.BuildBuckets(r, Now);
        Assert.Equal(n, b.Count);
        Assert.Equal("22 Dec", b[^1].Label);
        Assert.Equal(new DateTime(2026, 12, 21, 18, 30, 0), b[^1].StartUtc);
    }

    [Fact]
    public void Bucket_index_finds_the_bucket_or_minus_one()
    {
        AcademyHealthAnalytics.TryParseRange("7d", out var r);
        var b = AcademyHealthAnalytics.BuildBuckets(r, Now);
        Assert.Equal(6, AcademyHealthAnalytics.BucketIndex(b, "day", Now));
        Assert.Equal(-1, AcademyHealthAnalytics.BucketIndex(b, "day", Now.AddDays(-10)));
    }

    [Theory]
    [InlineData(10, 10, 0, 100)] [InlineData(10, 8, 2, 60)] [InlineData(0, 0, 0, 0)] [InlineData(3, 0, 0, 0)] [InlineData(3, 1, 3, 0)]
    public void Reliability(int sched, int started, int late, int pct) => Assert.Equal(pct, AcademyHealthAnalytics.ReliabilityPct(sched, started, late));

    [Fact]
    public void Late_start_rules()
    {
        var s = Now;
        Assert.False(AcademyHealthAnalytics.IsLateStart(s, s.AddMinutes(5)));
        Assert.True(AcademyHealthAnalytics.IsLateStart(s, s.AddMinutes(6)));
        Assert.False(AcademyHealthAnalytics.IsLateStart(s, null));
        Assert.Equal("info", AcademyHealthAnalytics.LateSeverity(9));
        Assert.Equal("warn", AcademyHealthAnalytics.LateSeverity(10));
        Assert.Equal("info", AcademyHealthAnalytics.DropSeverity(2));
        Assert.Equal("warn", AcademyHealthAnalytics.DropSeverity(3));
        Assert.True(AcademyHealthAnalytics.EndedEarly(20, 60));
        Assert.False(AcademyHealthAnalytics.EndedEarly(30, 60));
    }

    [Fact]
    public void Peak_concurrency_treats_back_to_back_classes_as_one_at_a_time()
    {
        var a = Now;
        var (peak, at) = AcademyHealthAnalytics.PeakConcurrent([(a, a.AddHours(1)), (a.AddHours(1), a.AddHours(2)), (a.AddHours(3), a.AddHours(4)), (a.AddHours(3.5), a.AddHours(5)), (a.AddHours(3.6), a.AddHours(4))]);
        Assert.Equal(3, peak);
        Assert.Equal(a.AddHours(3.6), at);
        Assert.Equal((0, (DateTime?)null), AcademyHealthAnalytics.PeakConcurrent([]));
    }

    [Fact]
    public void Punctuality_and_notification_checks()
    {
        var ok = new AcademyHealthExtras(2, 8, 1, 5, 100, 10, 0);
        Assert.Equal("ok", AcademyHealthAnalytics.Punctuality(ok, "x").Status);
        Assert.Equal("warn", AcademyHealthAnalytics.Punctuality(ok with { LateStarts = 3 }, "x").Status);
        Assert.Equal("warn", AcademyHealthAnalytics.Punctuality(ok with { WorstTeacherAvgLateMinutes = 11 }, "x").Status);
        Assert.Equal("info", AcademyHealthAnalytics.Capacity(ok, "x").Status);
        Assert.Equal("ok", AcademyHealthAnalytics.Notifications(ok with { NotificationsSent = 95, NotificationsFailed = 5 }, "x").Status);
        Assert.Equal("warn", AcademyHealthAnalytics.Notifications(ok with { NotificationsSent = 80, NotificationsFailed = 20 }, "x").Status);
    }

    [Fact]
    public void Evaluate_with_extras_adds_the_new_checks_and_range_titles()
    {
        var r = AcademyHealthRules.Evaluate(new(120, true, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), Now, "7d", new AcademyHealthExtras(0, 0, 0, 0, 0, 0, 0));
        Assert.Equal(["app", "classes", "connections", "recordings", "punctuality", "capacity", "notifications"], r.Checks.Select(c => c.Key));
        Assert.Contains("last 7 days", r.Checks.Single(c => c.Key == "connections").Title);
        Assert.Equal("7d", r.Range);
    }
}
