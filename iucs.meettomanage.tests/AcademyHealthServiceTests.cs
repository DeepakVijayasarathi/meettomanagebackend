using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>Runs the academy health queries against a real (SQLite) database, so the EF translation is proven, not assumed.</summary>
public sealed class AcademyHealthServiceTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task An_empty_academy_is_all_clear()
    {
        var r = await new AcademyHealthService(_db.UnitOfWork).GetAsync();
        Assert.Equal("healthy", r.Overall);
        Assert.Empty(r.Drops);
    }

    [Fact]
    public async Task No_show_missing_recording_and_repeated_drops_are_all_reported_for_this_academy()
    {
        var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var teacher = new TeacherProfile { UserId = teacherUser.Id };
        var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
        var course = new Course { CourseCategory = category, Name = "Phonics", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 10, DepartmentId = WellKnownDepartments.Phonics };
        var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch A", Capacity = 5, Status = BatchStatus.Active };
        var now = DateTime.UtcNow;
        var noShow = new ClassSession { Batch = batch, TeacherProfile = teacher, Type = SessionType.Regular, Status = SessionStatus.TeacherNoShow, ScheduledStartAtUtc = now.AddMinutes(-30), ScheduledEndAtUtc = now.AddMinutes(15) };
        var held = new ClassSession { Batch = batch, TeacherProfile = teacher, Type = SessionType.Regular, Status = SessionStatus.Completed, ScheduledStartAtUtc = now.AddHours(-3), ScheduledEndAtUtc = now.AddHours(-2), ActualStartAtUtc = now.AddHours(-3), ActualEndAtUtc = now.AddHours(-2) };
        _db.Context.AddRange(teacher, category, course, batch, noShow, held);
        await _db.Context.SaveChangesAsync();
        for (var i = 0; i < 3; i++)
            _db.Context.Add(new ClassSessionEventLog { ClassSessionId = held.Id, EventType = ClassSessionEventType.StudentDisconnected, ParticipantType = ParticipantType.Student, ParticipantName = "HRIDA", OccurredAtUtc = now.AddHours(-2).AddMinutes(-i) });
        await _db.Context.SaveChangesAsync();

        var r = await new AcademyHealthService(_db.UnitOfWork).GetAsync();

        Assert.Equal("critical", r.Overall);
        Assert.Equal("bad", r.Checks.Single(c => c.Key == "classes").Status);
        Assert.Equal("warn", r.Checks.Single(c => c.Key == "connections").Status);
        Assert.Equal("warn", r.Checks.Single(c => c.Key == "recordings").Status);
        var drop = Assert.Single(r.Drops);
        Assert.Equal("HRIDA", drop.Participant);
        Assert.Equal(3, drop.Drops);
        Assert.Equal("Phonics", drop.ClassName);
    }
}
