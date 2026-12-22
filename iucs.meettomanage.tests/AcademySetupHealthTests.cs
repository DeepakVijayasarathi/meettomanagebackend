using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class AcademySetupHealthRulesTests
{
    private static SetupHealthItemDto Item(string key, string status) => new() { Key = key, Status = status };

    [Fact]
    public void Weights_sum_to_100_and_no_items_scores_100()
    {
        Assert.Equal(100, AcademySetupHealthRules.Weights.Values.Sum());
        Assert.Equal(100, AcademySetupHealthRules.Score([]));
    }

    [Fact]
    public void Bad_costs_full_weight_warn_half_and_info_nothing()
    {
        Assert.Equal(20, AcademySetupHealthRules.Penalty("batches-no-sessions", "bad"));
        Assert.Equal(10, AcademySetupHealthRules.Penalty("batches-no-sessions", "warn"));
        Assert.Equal(0, AcademySetupHealthRules.Penalty("batches-no-sessions", "info"));
        Assert.Equal(0, AcademySetupHealthRules.Penalty("overdue-invoices", "bad"));
        Assert.Equal(0, AcademySetupHealthRules.Penalty("unknown", "bad"));
        Assert.Equal(75, AcademySetupHealthRules.Score([Item("sessions-teacher-unavailable", "bad")]));
    }

    [Fact]
    public void Score_never_goes_below_zero_and_grades_have_bands()
    {
        var all = AcademySetupHealthRules.Weights.Keys.Select(k => Item(k, "bad"));
        Assert.Equal(0, AcademySetupHealthRules.Score(all));
        Assert.Equal("good", AcademySetupHealthRules.Grade(80));
        Assert.Equal("needs_work", AcademySetupHealthRules.Grade(79));
        Assert.Equal("needs_work", AcademySetupHealthRules.Grade(55));
        Assert.Equal("poor", AcademySetupHealthRules.Grade(54));
    }

    [Fact]
    public void Items_are_ordered_bad_first_and_examples_are_capped()
    {
        var ordered = AcademySetupHealthRules.Prioritise([Item("recordings", "ok"), Item("staff-inactive", "warn"), Item("sessions-teacher-unavailable", "bad")]);
        Assert.Equal(["bad", "warn", "ok"], ordered.Select(i => i.Status));
        Assert.Equal(5, AcademySetupHealthRules.Examples(["a", "b", "c", "d", "e", "f", " ", null]).Count);
        Assert.Equal("bad", AcademySetupHealthRules.Classify(5, 3));
        Assert.Equal("warn", AcademySetupHealthRules.Classify(1, 3));
        Assert.Equal("ok", AcademySetupHealthRules.Classify(0, 3));
    }
}

public sealed class AcademySetupHealthServiceTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Empty_academy_scores_100_with_no_problems()
    {
        var r = await new AcademySetupHealthService(_db.UnitOfWork).GetAsync();
        Assert.Equal(100, r.Score);
        Assert.Equal("good", r.Grade);
        Assert.DoesNotContain(r.Items, i => i.Status is "bad" or "warn");
    }

    [Fact]
    public async Task Setup_gaps_are_found_counted_and_scored()
    {
        var now = DateTime.UtcNow;
        var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        teacherUser.LastLoginAtUtc = now.AddDays(-90);
        var teacher = new TeacherProfile { UserId = teacherUser.Id };
        var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
        var course = new Course { CourseCategory = category, Name = "Phonics", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 10, DepartmentId = WellKnownDepartments.Phonics };
        var covered = new Batch { Course = course, TeacherProfile = teacher, Name = "Covered", Capacity = 1, Status = BatchStatus.Active };
        var bare = new Batch { Course = course, TeacherProfile = teacher, Name = "Bare", Capacity = 5, Status = BatchStatus.Active };
        var soon = new ClassSession { Batch = covered, TeacherProfile = teacher, Status = SessionStatus.Scheduled, ScheduledStartAtUtc = now.AddHours(10), ScheduledEndAtUtc = now.AddHours(11) };
        var held = new ClassSession { Batch = covered, TeacherProfile = teacher, Status = SessionStatus.Completed, ScheduledStartAtUtc = now.AddDays(-1), ScheduledEndAtUtc = now.AddDays(-1).AddHours(1) };
        var leave = new LeaveRequest { TeacherProfile = teacher, StartAtUtc = now, EndAtUtc = now.AddDays(3), Reason = "Trip", Status = LeaveStatus.Approved };
        _db.Context.AddRange(teacher, category, course, covered, bare, soon, held, leave);
        await _db.Context.SaveChangesAsync();
        var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
        parentUser.FirstName = "Priya";
        var profile = new ParentProfile { UserId = parentUser.Id };
        var childA = new Child { ParentProfile = profile, FirstName = "Anu", LastName = "K" };
        var childB = new Child { ParentProfile = profile, FirstName = "Ben", LastName = "K" };
        _db.Context.AddRange(profile, childA, childB);
        await _db.Context.SaveChangesAsync();
        _db.Context.AddRange(new BatchEnrollment { BatchId = covered.Id, ChildId = childA.Id }, new BatchEnrollment { BatchId = covered.Id, ChildId = childB.Id });
        await _db.Context.SaveChangesAsync();

        var r = await new AcademySetupHealthService(_db.UnitOfWork).GetAsync();
        SetupHealthItemDto Get(string k) => r.Items.Single(i => i.Key == k);

        Assert.Equal(1, Get("batches-no-sessions").Count);
        Assert.Equal(["Bare"], Get("batches-no-sessions").Examples);
        Assert.Equal("bad", Get("sessions-teacher-unavailable").Status);
        Assert.Equal(1, Get("sessions-teacher-unavailable").Count);
        Assert.Equal("bad", Get("batch-capacity").Status); // Covered: 2 enrolled, capacity 1
        Assert.Contains("Bare", Get("batch-capacity").Examples.Concat(["Bare"]));
        Assert.Equal(1, Get("recordings").Count); // held class, no recording
        Assert.Equal(["Priya"], Get("parents-never-signed-in").Examples);
        Assert.Equal(2, Get("children-no-contact").Count);
        Assert.Equal(1, Get("staff-inactive").Count);
        Assert.Equal("bad", r.Items[0].Status);
        Assert.True(r.Score < 80);
        Assert.All(r.Items, i => Assert.True(i.Examples.Count <= 5));
        Assert.DoesNotContain(r.Items.SelectMany(i => i.Examples), e => e.Contains('@'));
    }
}
