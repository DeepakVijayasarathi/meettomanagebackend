using iucs.meettomanage.api.Controllers;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class AcademyHealthAdvancedTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    private async Task<(Batch batch, TeacherProfile teacher)> SeedBaseAsync()
    {
        var u = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var teacher = new TeacherProfile { UserId = u.Id };
        var cat = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
        var course = new Course { CourseCategory = cat, Name = "Phonics", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 10, DepartmentId = WellKnownDepartments.Phonics };
        var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch A", Capacity = 5, Status = BatchStatus.Active };
        _db.Context.AddRange(teacher, cat, course, batch);
        await _db.Context.SaveChangesAsync();
        return (batch, teacher);
    }

    private ClassSession Session(Batch b, TeacherProfile t, SessionStatus st, DateTime start, int startedLateMin = 0, int minutes = 60, bool started = true)
    {
        var s = new ClassSession { Batch = b, TeacherProfile = t, Type = SessionType.Regular, Status = st, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(minutes) };
        if (started) { s.ActualStartAtUtc = start.AddMinutes(startedLateMin); s.ActualEndAtUtc = start.AddMinutes(minutes); }
        _db.Context.Add(s);
        return s;
    }

    private void Event(ClassSession s, ClassSessionEventType type, string name, DateTime at, ParticipantType pt = ParticipantType.Student)
        => _db.Context.Add(new ClassSessionEventLog { ClassSession = s, EventType = type, ParticipantType = pt, ParticipantName = name, OccurredAtUtc = at, Detail = "d" });

    [Fact]
    public async Task Ten_day_old_data_shows_only_in_30d_and_buckets_are_zero_filled()
    {
        var (b, t) = await SeedBaseAsync();
        var now = DateTime.UtcNow;
        var old = Session(b, t, SessionStatus.Completed, now.AddDays(-10));
        var recent = Session(b, t, SessionStatus.Completed, now.AddHours(-3));
        Event(old, ClassSessionEventType.StudentDisconnected, "OLDKID", now.AddDays(-10));
        Event(recent, ClassSessionEventType.StudentDisconnected, "NEWKID", now.AddHours(-3));
        await _db.Context.SaveChangesAsync();
        var svc = new AcademyHealthService(_db.UnitOfWork);

        var d1 = await svc.GetAsync("24h"); var d7 = await svc.GetAsync("7d"); var d30 = await svc.GetAsync("30d");
        Assert.Single(d1.Classes); Assert.Single(d7.Classes); Assert.Equal(2, d30.Classes.Count);
        Assert.DoesNotContain(d7.Students, s => s.Name == "OLDKID");
        Assert.Contains(d30.Students, s => s.Name == "OLDKID");
        Assert.Equal(["hour", "day", "day"], new[] { d1.Trends.Granularity, d7.Trends.Granularity, d30.Trends.Granularity });
        Assert.Equal([24, 7, 30], new[] { d1.Trends.Buckets.Count, d7.Trends.Buckets.Count, d30.Trends.Buckets.Count });
        Assert.Equal(1, d1.Trends.Buckets.Sum(x => x.ClassesHeld));
        Assert.Equal(2, d30.Trends.Buckets.Sum(x => x.ClassesHeld));
        Assert.True(d30.Trends.Buckets.Count(x => x.ClassesHeld == 0) >= 28);
        Assert.Contains("last 30 days", d30.Checks.Single(c => c.Key == "connections").Title);
        Assert.Contains(d30.Checks, c => c.Key == "notifications");
        Assert.Equal(2, d30.Capacity.ClassesHeld);
        Assert.Equal(120, d30.Capacity.TotalHeldMinutes);
    }

    [Fact]
    public async Task Teachers_are_ranked_by_reliability_and_incidents_are_classified()
    {
        var (b, t) = await SeedBaseAsync();
        var (b2, t2) = await SeedBaseAsync();
        var now = DateTime.UtcNow;
        Session(b, t, SessionStatus.Completed, now.AddHours(-10));
        Session(b, t, SessionStatus.Completed, now.AddHours(-8), startedLateMin: 12);
        Session(b, t, SessionStatus.TeacherNoShow, now.AddHours(-6), started: false);
        Session(b2, t2, SessionStatus.Completed, now.AddHours(-5));
        var held = Session(b2, t2, SessionStatus.Completed, now.AddHours(-4));
        held.ActualEndAtUtc = held.ActualStartAtUtc!.Value.AddMinutes(10); // ended early
        for (var i = 0; i < 3; i++) Event(held, ClassSessionEventType.StudentDisconnected, "HRIDA", now.AddHours(-4).AddMinutes(i));
        Event(held, ClassSessionEventType.StudentJoined, "HRIDA", now.AddHours(-4));
        Event(held, ClassSessionEventType.StudentRejoined, "HRIDA", now.AddHours(-4).AddMinutes(5));
        await _db.Context.SaveChangesAsync();

        var r = await new AcademyHealthService(_db.UnitOfWork).GetAsync("7d");

        Assert.Equal(2, r.Teachers.Count);
        Assert.Equal(3, r.Teachers[0].Scheduled); Assert.Equal(2, r.Teachers[0].Started); Assert.Equal(1, r.Teachers[0].TeacherNoShows);
        Assert.Equal(1, r.Teachers[0].LateStarts); Assert.Equal(12, r.Teachers[0].AvgLateMinutes); Assert.Equal(33, r.Teachers[0].ReliabilityPct);
        Assert.Equal(100, r.Teachers[1].ReliabilityPct);
        var types = r.Incidents.GroupBy(i => i.Type).ToDictionary(g => g.Key, g => g.First().Severity);
        Assert.Equal("bad", types["teacher_no_show"]);
        Assert.Equal("warn", types["late_start"]);
        Assert.Equal("warn", types["connection_drop"]);
        Assert.Equal("warn", types["missing_recording"]);
        Assert.Equal("info", types["class_ended_early"]);
        Assert.True(r.Incidents.Zip(r.Incidents.Skip(1)).All(p => p.First.AtUtc >= p.Second.AtUtc));
        var st = Assert.Single(r.Students);
        Assert.Equal((3, 1, 1, "Phonics"), (st.Drops, st.Rejoins, st.ClassesJoined, st.WorstClass));
        Assert.Equal("warn", r.Checks.Single(c => c.Key == "punctuality").Status); // avg 12 min > 10
        Assert.Equal(1, r.Classes.Single(c => c.SessionId == held.Id).StudentJoins);
        Assert.Equal(3, r.Classes.Single(c => c.SessionId == held.Id).Drops);
    }

    [Fact]
    public async Task Timeline_is_ordered_and_unknown_session_is_null()
    {
        var (b, t) = await SeedBaseAsync();
        var now = DateTime.UtcNow;
        var s = Session(b, t, SessionStatus.Completed, now.AddHours(-2));
        Event(s, ClassSessionEventType.ClassEnded, "T", now.AddHours(-1), ParticipantType.Teacher);
        Event(s, ClassSessionEventType.TeacherStarted, "T", now.AddHours(-2), ParticipantType.Teacher);
        Event(s, ClassSessionEventType.StudentJoined, "K", now.AddMinutes(-110));
        await _db.Context.SaveChangesAsync();
        var svc = new AcademyHealthService(_db.UnitOfWork);

        var tl = await svc.GetTimelineAsync(s.Id);
        Assert.NotNull(tl);
        Assert.Equal(["TeacherStarted", "StudentJoined", "ClassEnded"], tl!.Events.Select(e => e.Type));
        Assert.Equal("Teacher", tl.Events[0].Role);
        Assert.Null(await svc.GetTimelineAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Controller_rejects_bad_range_and_404s_unknown_session()
    {
        var c = new AcademyHealthController(new AcademyHealthService(_db.UnitOfWork));
        Assert.IsType<BadRequestObjectResult>((await c.Get("90d", default)).Result);
        Assert.IsType<OkObjectResult>((await c.Get(null, default)).Result);
        Assert.IsType<NotFoundObjectResult>((await c.Timeline(Guid.NewGuid(), default)).Result);
    }
}
