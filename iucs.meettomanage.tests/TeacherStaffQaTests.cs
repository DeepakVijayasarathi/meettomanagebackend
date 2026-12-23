using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Academics;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests;

/// <summary>
/// QA gaps for the Teachers &amp; staff module: staff leave self-review, class-wise teacher leave on
/// classes that already started, and month/year validation on the teacher earnings summary.
/// </summary>
public sealed class TeacherStaffQaTests : IDisposable
{
    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private StaffLeaveService StaffLeave() => new(
        _db.UnitOfWork,
        new AuditLogService(_db.UnitOfWork, _db.CurrentUser),
        null!,   // notifications are best-effort and wrapped in try/catch inside the service
        null!,   // configuration is only read inside the best-effort alert block
        NullLogger<StaffLeaveService>.Instance);

    [Fact]
    public async Task StaffMemberCannotApproveTheirOwnLeave()
    {
        var manager = await _db.SeedUserAsync($"m-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
        var leave = new StaffLeaveRequest
        {
            UserId = manager.Id,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
            EndDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(4)),
            Reason = "QA-TEST personal",
        };
        _db.Context.Add(leave);
        await _db.Context.SaveChangesAsync();

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            StaffLeave().ReviewAsync(manager.Id, leave.Id, new iucs.meettomanage.application.Dto.Users.ReviewStaffLeaveRequest { Approve = true }));

        var stillPending = await _db.Context.Set<StaffLeaveRequest>().AsNoTracking().FirstAsync(l => l.Id == leave.Id);
        Assert.Equal(LeaveStatus.Pending, stillPending.Status);
    }

    [Fact]
    public async Task AnotherReviewerCanStillDecideAStaffMembersLeave()
    {
        var staff = await _db.SeedUserAsync($"s-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
        var reviewer = await _db.SeedUserAsync($"r-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
        var leave = new StaffLeaveRequest
        {
            UserId = staff.Id,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
            EndDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
            Reason = "QA-TEST appointment",
        };
        _db.Context.Add(leave);
        await _db.Context.SaveChangesAsync();

        var result = await StaffLeave().ReviewAsync(reviewer.Id, leave.Id, new iucs.meettomanage.application.Dto.Users.ReviewStaffLeaveRequest { Approve = true });

        Assert.Equal(LeaveStatus.Approved, result.Status);
    }

    [Fact]
    public async Task TeacherCannotCancelAClassThatAlreadyStartedThroughClassWiseLeave()
    {
        var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var teacher = new TeacherProfile { UserId = teacherUser.Id };
        var cat = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
        var course = new Course { CourseCategory = cat, Name = "Phonics", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 10, DepartmentId = WellKnownDepartments.Phonics };
        var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch QA", Capacity = 5, Status = BatchStatus.Active };
        _db.Context.AddRange(teacher, cat, course, batch);
        await _db.Context.SaveChangesAsync();

        var started = DateTime.UtcNow.AddMinutes(-20);
        var session = new ClassSession
        {
            Batch = batch,
            TeacherProfile = teacher,
            Type = SessionType.Regular,
            Status = SessionStatus.Scheduled,
            ScheduledStartAtUtc = started,
            ScheduledEndAtUtc = started.AddMinutes(45),
        };
        _db.Context.Add(session);
        await _db.Context.SaveChangesAsync();

        // Only the started-class guard is reached before any other collaborator is used.
        var ops = new AcademicOpsService(_db.UnitOfWork, new AuditLogService(_db.UnitOfWork, _db.CurrentUser),
            null!, _db.CurrentUser, null!, null!, null!, null!);

        await Assert.ThrowsAsync<DomainValidationException>(() => ops.SubmitLeaveAsync(teacherUser.Id,
            new SubmitLeaveRequest { SessionIds = [session.Id], Reason = "QA-TEST sick" }));

        var unchanged = await _db.Context.Set<ClassSession>().AsNoTracking().FirstAsync(s => s.Id == session.Id);
        Assert.Equal(SessionStatus.Scheduled, unchanged.Status);
    }

    [Theory]
    [InlineData(0, 2026)]
    [InlineData(13, 2026)]
    [InlineData(6, 1999)]
    public async Task TeacherEarningsSummaryRejectsAnImpossibleMonthOrYear(int month, int year)
    {
        var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        _db.Context.Add(new TeacherProfile { UserId = teacherUser.Id });
        await _db.Context.SaveChangesAsync();

        var payouts = new PayoutService(_db.UnitOfWork, new AuditLogService(_db.UnitOfWork, _db.CurrentUser), null!, null!);

        await Assert.ThrowsAsync<DomainValidationException>(() =>
            payouts.GetMyEarningsSummaryAsync(teacherUser.Id, year, month));
    }
}
