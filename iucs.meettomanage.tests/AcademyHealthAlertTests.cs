using iucs.meettomanage.application.Services;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class AcademyHealthAlertTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 6, 10, 9, 0, 0, DateTimeKind.Utc); // 14:30 IST
    private readonly TestDatabase _db = new();
    private readonly FakeEmailSender _email = new();
    private readonly FakePushSender _push = new();
    public void Dispose() => _db.Dispose();

    private static AcademyHealthAlertSettingsDto On() => new() { Enabled = true };

    private static HealthClassDto Cls(string status, DateTime start, int late = 0, bool recorded = true, DateTime? end = null) => new()
    {
        SessionId = Guid.NewGuid(), ClassName = "Phonics", Teacher = "Asha", Status = status, ScheduledStartUtc = start,
        ActualStartUtc = status == "TeacherNoShow" ? null : start.AddMinutes(late), ActualEndUtc = end, LateStartMinutes = late, HasRecording = recorded,
    };

    // ---- pure rules
    [Fact]
    public void Rules_flag_each_incident_type_inside_the_two_hour_window()
    {
        // A morning class marked at midnight is still alerted the next morning, but not a day later.
        var midnight = iucs.meettomanage.application.Common.ClassDay.EndOfDayUtc(Now);
        var missedAt5am = new[] { Cls("TeacherNoShow", midnight.AddHours(-19)) };
        var settings = new AcademyHealthAlertSettingsDto { Enabled = true };
        Assert.Single(AcademyHealthAlertRules.Evaluate(settings, missedAt5am, [], midnight.AddMinutes(5)));
        Assert.Single(AcademyHealthAlertRules.Evaluate(settings, missedAt5am, [], midnight.AddHours(7)));
        Assert.Empty(AcademyHealthAlertRules.Evaluate(settings, missedAt5am, [], midnight.AddHours(13)));

        var noShow = Cls("TeacherNoShow", Now.AddMinutes(-30));
        var old = Cls("TeacherNoShow", Now.AddHours(-3));
        var norec = Cls("Completed", Now.AddHours(-1.5), recorded: false, end: Now.AddMinutes(-40));
        var justEnded = Cls("Completed", Now.AddHours(-1), recorded: false, end: Now.AddMinutes(-5));
        var warn = new ConnectionDropDto { SessionId = Guid.NewGuid(), Participant = "Hrida", Role = "Student", Drops = 3, LastDropAtUtc = Now.AddMinutes(-20), ClassName = "Phonics" };
        var crit = new ConnectionDropDto { SessionId = Guid.NewGuid(), Participant = "Ravi", Role = "Student", Drops = 6, LastDropAtUtc = Now.AddMinutes(-20), ClassName = "Phonics" };
        var two = new ConnectionDropDto { SessionId = Guid.NewGuid(), Participant = "Mia", Role = "Student", Drops = 2, LastDropAtUtc = Now.AddMinutes(-20), ClassName = "Phonics" };

        var found = AcademyHealthAlertRules.Evaluate(On(), [noShow, old, norec, justEnded], [warn, crit, two], Now);

        Assert.Single(found, f => f.Rule == AcademyHealthAlertRules.NoShow);
        Assert.Single(found, f => f.Rule == AcademyHealthAlertRules.Recording);
        Assert.Equal(2, found.Count(f => f.Rule == AcademyHealthAlertRules.Drops));
        Assert.Contains(found, f => f.Rule == AcademyHealthAlertRules.Drops && f.Severity == "critical");
        Assert.Contains(found, f => f.Rule == AcademyHealthAlertRules.Drops && f.Severity == "warn");
        Assert.All(found, f => Assert.True(f.Key.Length <= 100));
    }

    [Fact]
    public void Three_late_starts_today_raise_one_daily_alert_but_two_do_not()
    {
        var late = Enumerable.Range(0, 3).Select(i => Cls("Completed", Now.AddHours(-1 - i * 0.1), late: 12)).ToList();
        Assert.Single(AcademyHealthAlertRules.Evaluate(On(), late, [], Now), f => f.Rule == AcademyHealthAlertRules.Late);
        Assert.DoesNotContain(AcademyHealthAlertRules.Evaluate(On(), late.Take(2).ToList(), [], Now), f => f.Rule == AcademyHealthAlertRules.Late);
    }

    [Fact]
    public void Per_rule_switches_and_the_master_switch_are_respected()
    {
        var c = new[] { Cls("TeacherNoShow", Now.AddMinutes(-30)) };
        Assert.Empty(AcademyHealthAlertRules.Evaluate(new AcademyHealthAlertSettingsDto(), c, [], Now)); // default off
        Assert.Empty(AcademyHealthAlertRules.Evaluate(new AcademyHealthAlertSettingsDto { Enabled = true, TeacherNoShow = false }, c, [], Now));
    }

    [Theory]
    [InlineData("22:00", "07:00", 16, 30, true)]  // 22:00 IST -> 16:30 UTC
    [InlineData("22:00", "07:00", 9, 0, false)]   // 14:30 IST
    [InlineData("22:00", "07:00", 20, 0, true)]   // 01:30 IST next day, wraps midnight
    [InlineData("13:00", "15:00", 9, 0, true)]    // same-day window
    [InlineData("10:00", "10:00", 9, 0, false)]   // equal = no window
    public void Quiet_hours_are_evaluated_in_india_time(string start, string end, int h, int m, bool quiet)
    {
        var s = new AcademyHealthAlertSettingsDto { Enabled = true, QuietHoursEnabled = true, QuietStart = start, QuietEnd = end };
        Assert.Equal(quiet, AcademyHealthAlertRules.IsQuiet(s, new DateTime(2026, 6, 10, h, m, 0, DateTimeKind.Utc)));
    }

    // ---- service against SQLite
    private AcademyHealthAlertService Svc()
    {
        var templates = new EmailTemplateService(_db.UnitOfWork, new AuditLogService(_db.UnitOfWork, _db.CurrentUser), new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
        var notifications = new NotificationService(_db.UnitOfWork, _email, templates, _push, NullLogger<NotificationService>.Instance);
        return new AcademyHealthAlertService(_db.UnitOfWork, new AcademyHealthService(_db.UnitOfWork), notifications);
    }

    private async Task<User> SeedNoShowAsync(string adminEmail)
    {
        var admin = await _db.SeedUserAsync(adminEmail, "x", UserRole.Admin);
        var tUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var teacher = new TeacherProfile { UserId = tUser.Id };
        var cat = new CourseCategory { Name = $"C-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
        var course = new Course { CourseCategory = cat, Name = "Phonics", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 10, DepartmentId = WellKnownDepartments.Phonics };
        var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "B", Capacity = 5, Status = BatchStatus.Active };
        var now = DateTime.UtcNow;
        _db.Context.AddRange(teacher, cat, course, batch, new ClassSession
        {
            Batch = batch, TeacherProfile = teacher, Type = SessionType.Regular, Status = SessionStatus.TeacherNoShow,
            ScheduledStartAtUtc = now.AddMinutes(-30), ScheduledEndAtUtc = now.AddMinutes(15),
        });
        await _db.Context.SaveChangesAsync();
        return admin;
    }

    [Fact]
    public async Task Alerts_are_off_by_default_so_nothing_is_sent()
    {
        await SeedNoShowAsync("boss@school.in");
        Assert.Equal(0, await Svc().EvaluateAsync(DateTime.UtcNow));
        Assert.Empty(_email.Sent);
        Assert.Empty(_push.Sent);
        Assert.Empty(await _db.Context.Notifications.ToListAsync());
    }

    [Fact]
    public async Task An_incident_alerts_the_admin_once_and_a_second_run_sends_nothing()
    {
        var admin = await SeedNoShowAsync("boss@school.in");
        var svc = Svc();
        await svc.UpdateAsync(On());

        Assert.Equal(1, await svc.EvaluateAsync(DateTime.UtcNow));
        Assert.Single(_email.Sent);
        Assert.Contains(_push.Sent, p => p.UserId == admin.Id);
        var sentBefore = _db.Context.Notifications.Count();

        Assert.Equal(0, await svc.EvaluateAsync(DateTime.UtcNow));
        Assert.Single(_email.Sent);
        Assert.Equal(sentBefore, _db.Context.Notifications.Count());

        var recent = (await svc.GetAsync()).Recent;
        Assert.Single(recent);
        Assert.Equal(AcademyHealthAlertRules.NoShow, recent[0].Rule);
    }

    [Fact]
    public async Task Test_addresses_get_the_in_app_alert_but_never_an_email()
    {
        await SeedNoShowAsync("demo.admin@example.com");
        var svc = Svc();
        await svc.UpdateAsync(On());

        Assert.Equal(1, await svc.EvaluateAsync(DateTime.UtcNow));
        Assert.Empty(_email.Sent);
        Assert.Single(_db.Context.Notifications.Where(n => n.Channel == NotificationChannel.InApp));
    }

    [Fact]
    public async Task Quiet_hours_hold_alerts_back_then_release_them_afterwards()
    {
        await SeedNoShowAsync("boss@school.in");
        var svc = Svc();
        var quiet = On();
        quiet.QuietHoursEnabled = true; quiet.QuietStart = "00:00"; quiet.QuietEnd = "23:59";
        await svc.UpdateAsync(quiet);
        Assert.Equal(0, await svc.EvaluateAsync(DateTime.UtcNow));
        Assert.Empty(_email.Sent);

        quiet.QuietHoursEnabled = false;
        await svc.UpdateAsync(quiet);
        Assert.Equal(1, await svc.EvaluateAsync(DateTime.UtcNow));
    }

    [Fact]
    public async Task Settings_round_trip_and_are_validated()
    {
        var svc = Svc();
        Assert.False((await svc.GetAsync()).Settings.Enabled);
        var saved = await svc.UpdateAsync(new AcademyHealthAlertSettingsDto { Enabled = true, LateStarts = false, QuietHoursEnabled = true, QuietStart = "21:30", QuietEnd = "06:15" });
        Assert.True(saved.Settings.Enabled);
        Assert.False(saved.Settings.LateStarts);
        Assert.Equal("21:30", saved.Settings.QuietStart);
        await Assert.ThrowsAsync<DomainValidationException>(() => svc.UpdateAsync(new AcademyHealthAlertSettingsDto { QuietStart = "25:00" }));
        await Assert.ThrowsAsync<DomainValidationException>(() => svc.UpdateAsync(new AcademyHealthAlertSettingsDto { QuietEnd = "7am" }));
    }
}
