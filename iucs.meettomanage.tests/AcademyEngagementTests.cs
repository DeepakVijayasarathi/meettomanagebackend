using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class AcademyEngagementRulesTests
{
    [Theory]
    [InlineData(3, 3, 0, "high")]
    [InlineData(0, 4, 49, "high")]
    [InlineData(2, 5, 60, "medium")]
    [InlineData(0, 5, 65, "medium")]
    public void Assess_classifies(int streak, int classes, double rate, string risk)
        => Assert.Equal(risk, AcademyEngagementRules.Assess(streak, classes, rate)!.Value.Risk);

    [Fact] public void Assess_healthy_student_is_not_at_risk() => Assert.Null(AcademyEngagementRules.Assess(1, 10, 90));
    [Fact] public void Few_classes_with_low_rate_is_only_medium() => Assert.Equal("medium", AcademyEngagementRules.Assess(0, 3, 33)!.Value.Risk);

    [Theory]
    [InlineData(null, true, "30d")] [InlineData("7d", true, "7d")] [InlineData("90D", true, "90d")] [InlineData("1y", false, "30d")]
    public void Range_parsing(string? raw, bool ok, string key)
    {
        Assert.Equal(ok, AcademyEngagementRules.TryParseRange(raw, out var k, out _));
        Assert.Equal(key, k);
    }

    [Fact]
    public void Compute_counts_streaks_trend_and_ignores_unrecorded_classes()
    {
        var now = new DateTime(2026, 6, 30, 12, 0, 0, DateTimeKind.Utc);
        var b = Guid.NewGuid(); var a = Guid.NewGuid(); var z = Guid.NewGuid();
        var sessions = Enumerable.Range(0, 4).Select(i => new EngSession(Guid.NewGuid(), b, now.AddDays(-i - 1))).ToList();
        var unrecorded = new EngSession(Guid.NewGuid(), b, now.AddDays(-9));
        var old = new EngSession(Guid.NewGuid(), b, now.AddDays(-12)); // previous period (7d)
        var enr = new[] { new EngEnrollment(b, a, "Asha", now.AddYears(-1)), new EngEnrollment(b, z, "Zed", now.AddYears(-1)) };
        var marks = sessions.Concat([old]).Select(s => new EngMark(s.Id, z, false, false)).ToList();
        marks.AddRange(sessions.Take(3).Select(s => new EngMark(s.Id, a, true, false)));  // Asha absent 3 latest
        marks.Add(new EngMark(sessions[3].Id, a, false, true));
        marks.Add(new EngMark(old.Id, a, false, false));

        var r = AcademyEngagementRules.Compute("30d", 7 + 0, now, [new EngBatch(b, "B", "Phonics")], [.. sessions, unrecorded, old], enr, marks);

        Assert.Equal(8, r.Overall.StudentSlots); // 4 classes x 2 students; unrecorded + previous excluded
        Assert.Equal(1, r.Overall.Late);
        var risk = Assert.Single(r.AtRisk);
        Assert.Equal("Asha", risk.FirstName); Assert.Equal("high", risk.Risk); Assert.Equal(3, risk.ConsecutiveAbsences);
        Assert.Equal(62.5, r.Batches.Single().AttendanceRatePct);
        Assert.Equal(-37.5, r.Batches.Single().TrendVsPrevious);
        Assert.Equal("Zed", r.Batches.Single().LowestStudents.Last().ChildFirstName);
    }

    [Fact]
    public void Empty_data_gives_zeroes_and_buckets()
    {
        var r = AcademyEngagementRules.Compute("7d", 7, DateTime.UtcNow, [], [], [], []);
        Assert.Equal(0, r.Overall.AttendanceRatePct); Assert.Empty(r.AtRisk); Assert.Equal(8, r.Trend.Buckets.Count);
    }
}

public sealed class AcademyEngagementServiceTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Reports_at_risk_by_first_name_and_skips_cancelled_and_future_classes()
    {
        var tu = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var teacher = new TeacherProfile { UserId = tu.Id };
        var cat = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
        var course = new Course { CourseCategory = cat, Name = "Phonics", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 10, DepartmentId = WellKnownDepartments.Phonics };
        var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch A", Capacity = 5, Status = BatchStatus.Active };
        var pu = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
        var pp = new ParentProfile { UserId = pu.Id };
        var asha = new Child { ParentProfile = pp, FirstName = "Asha", LastName = "Secretname" };
        var ravi = new Child { ParentProfile = pp, FirstName = "Ravi", LastName = "Secretname" };
        _db.Context.AddRange(teacher, cat, course, batch, pp, asha, ravi);
        await _db.Context.SaveChangesAsync();
        var enrolments = new[] { asha, ravi }.Select(c => new BatchEnrollment { BatchId = batch.Id, ChildId = c.Id }).ToList();
        _db.Context.AddRange(enrolments);
        await _db.Context.SaveChangesAsync();
        foreach (var e in enrolments) e.CreatedAtUtc = DateTime.UtcNow.AddYears(-1);
        await _db.Context.SaveChangesAsync();

        var now = DateTime.UtcNow;
        ClassSession S(int daysAgo, SessionStatus st) => new() { Batch = batch, TeacherProfile = teacher, Type = SessionType.Regular, Status = st, ScheduledStartAtUtc = now.AddDays(-daysAgo), ScheduledEndAtUtc = now.AddDays(-daysAgo).AddHours(1) };
        var held = new[] { S(1, SessionStatus.Completed), S(2, SessionStatus.Completed), S(3, SessionStatus.Completed) };
        var cancelled = S(4, SessionStatus.Cancelled);
        var future = S(-2, SessionStatus.Scheduled);
        _db.Context.AddRange(held); _db.Context.AddRange(cancelled, future);
        await _db.Context.SaveChangesAsync();
        foreach (var s in held)
        {
            _db.Context.Add(new SessionAttendance { ClassSessionId = s.Id, ParticipantType = ParticipantType.Student, ChildId = asha.Id, Status = AttendanceStatus.Absent });
            _db.Context.Add(new SessionAttendance { ClassSessionId = s.Id, ParticipantType = ParticipantType.Student, ChildId = ravi.Id, Status = AttendanceStatus.Present });
        }
        _db.Context.Add(new SessionAttendance { ClassSessionId = cancelled.Id, ParticipantType = ParticipantType.Student, ChildId = ravi.Id, Status = AttendanceStatus.Absent });
        await _db.Context.SaveChangesAsync();

        var r = await new AcademyEngagementService(_db.UnitOfWork).GetAsync("30d");

        Assert.Equal(3, r.Overall.ClassesHeld);
        Assert.Equal(6, r.Overall.StudentSlots);
        Assert.Equal(50, r.Overall.AttendanceRatePct);
        var risk = Assert.Single(r.AtRisk);
        Assert.Equal("Asha", risk.FirstName); Assert.Equal("high", risk.Risk);
        Assert.Equal("Batch A", r.Batches.Single().Name);
        Assert.DoesNotContain("Secretname", System.Text.Json.JsonSerializer.Serialize(r));
    }

    [Fact]
    public async Task Empty_academy_is_all_zero()
    {
        var r = await new AcademyEngagementService(_db.UnitOfWork).GetAsync("7d");
        Assert.Equal(0, r.Overall.StudentSlots); Assert.Empty(r.Batches);
    }
}
