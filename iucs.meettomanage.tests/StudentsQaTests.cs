using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Admission;
using iucs.meettomanage.application.Dto.Billing;
using iucs.meettomanage.application.Dto.Enrollment;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests
{
    /// <summary>QA pass (students / enrolment module): regressions for the gaps found in the 2026-12 run.</summary>
    public class StudentsQaTests : IDisposable
    {
        private readonly TestDatabase _db = new();
        private readonly FakeEmailSender _email = new();
        private readonly AuditLogService _audit;
        private readonly NotificationService _notifications;
        private readonly FakeBulkFileReader _bulk = new();

        public StudentsQaTests()
        {
            _audit = new AuditLogService(_db.UnitOfWork, _db.CurrentUser);
            var templates = new EmailTemplateService(_db.UnitOfWork, _audit, new MemoryCache(new MemoryCacheOptions()));
            _notifications = new NotificationService(_db.UnitOfWork, _email, templates, new FakePushSender(), NullLogger<NotificationService>.Instance);
        }

        private EnrollmentService Enrollment() => new(
            _db.UnitOfWork, _audit,
            new BillingService(_db.UnitOfWork, _audit, new FakePaymentGateway(), _notifications, _db.CurrentUser, _bulk, new FakeInvoicePdfGenerator()),
            new BatchService(_db.UnitOfWork, _audit, _notifications), _bulk, _notifications);

        private async Task<(User User, ParentProfile Profile)> SeedParentAsync()
        {
            var user = await _db.SeedUserAsync($"qa-{Guid.NewGuid():N}@example.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = user.Id };
            _db.Context.ParentProfiles.Add(profile);
            await _db.Context.SaveChangesAsync();
            return (user, profile);
        }

        [Theory]
        [InlineData("2020-02-29", "2025-02-27", 4)] // leap-day child: birthday observed 28 Feb
        [InlineData("2020-02-29", "2025-02-28", 5)]
        [InlineData("2019-12-31", "2024-12-30", 4)]
        [InlineData("2019-12-31", "2024-12-31", 5)]
        [InlineData("2026-06-01", "2026-05-01", 0)] // never negative
        public void AgeInYears_IsCalendarCorrect(string dob, string today, int expected) =>
            Assert.Equal(expected, EnrollmentService.AgeInYears(DateOnly.Parse(dob), DateOnly.Parse(today)));

        [Fact]
        public async Task RemoveChild_WithOutstandingInvoice_DoesNotWithdrawBatchesBeforeRefusing()
        {
            var (_, profile) = await SeedParentAsync();
            var teacher = new TeacherProfile { UserId = (await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@example.com", "x", UserRole.Teacher)).Id };
            var cat = new CourseCategory { Name = "C", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course { CourseCategory = cat, Name = "QA-TEST", Type = CourseType.Group, DurationMinutes = 30, Price = 10, TotalSessions = 1, DepartmentId = WellKnownDepartments.Phonics };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "QA-TEST", Capacity = 5 };
            var child = new Child { ParentProfileId = profile.Id, FirstName = "QA-TEST", LastName = "Kid", IsActive = true };
            var account = new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" };
            _db.Context.AddRange(teacher, cat, course, batch, child, account);
            await _db.Context.SaveChangesAsync();
            _db.Context.Invoices.Add(new Invoice
            {
                InvoiceNumber = "QA-1", ParentProfileId = profile.Id, ChildId = child.Id, Amount = 50, Status = InvoiceStatus.Pending,
                PaymentAccountId = account.Id, DepartmentId = WellKnownDepartments.Phonics, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
            });
            _db.Context.BatchEnrollments.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            await Assert.ThrowsAsync<DomainValidationException>(() => Enrollment().RemoveChildAsync(child.Id, withdrawFromBatches: true));

            // The refused delete must leave the child fully intact (previously the batch seat was already gone).
            Assert.Equal(EnrollmentStatus.Active, (await _db.Context.BatchEnrollments.AsNoTracking().SingleAsync()).Status);
            Assert.NotNull(await _db.Context.Children.FirstOrDefaultAsync(c => c.Id == child.Id));
        }

        [Fact]
        public async Task Approval_SeedsSchedulePreferenceFromWizardAnswers_SoDashboardDoesNotAskAgain()
        {
            var (user, _) = await SeedParentAsync();
            var svc = Enrollment();
            const string answers = "{\"childName\":\"QA-TEST Asha\",\"dob\":\"2019-05-01\",\"grade\":\"2\",\"courseInterest\":\"Phonics\"," +
                "\"daysPerWeek\":2,\"preferredDays\":[\"Thu\",\"Mon\"],\"dayTimes\":{\"Mon\":\"16:00\",\"Thu\":\"18:00,19:00\"},\"startDate\":\"2027-01-10\",\"schoolName\":\"QA School\"}";
            var form = await svc.SubmitAsync(user.Id, new SubmitEnrollmentFormRequest { FormDataJson = answers });

            var approved = await svc.ReviewAsync(form.Id, new ReviewEnrollmentFormRequest { Approve = true, ChildDateOfBirth = new DateOnly(2019, 5, 1) });

            var pref = await _db.Context.Set<ChildSchedulePreference>().AsNoTracking().SingleAsync(p => p.ChildId == approved.ChildId);
            Assert.Equal("Mon,Thu", pref.PreferredDays);
            Assert.Equal(2, pref.DaysPerWeek);
            Assert.Equal(new DateOnly(2027, 1, 10), pref.PreferredStartDate);
            Assert.Equal("QA School", pref.SchoolName);
            Assert.Contains("18:00,19:00", pref.DayTimesJson);
        }

        [Fact]
        public async Task Approval_WithIncompleteOrInvalidSchedule_DoesNotSeedAPreference_AndStillApproves()
        {
            var (user, _) = await SeedParentAsync();
            var svc = Enrollment();
            const string answers = "{\"childName\":\"QA-TEST Bo\",\"dob\":\"2019-05-01\",\"grade\":\"2\",\"courseInterest\":\"c\"," +
                "\"preferredDays\":[\"Mon\",\"Funday\"],\"dayTimes\":{\"Mon\":\"25:99\"}}";
            var form = await svc.SubmitAsync(user.Id, new SubmitEnrollmentFormRequest { FormDataJson = answers });
            var approved = await svc.ReviewAsync(form.Id, new ReviewEnrollmentFormRequest { Approve = true, ChildDateOfBirth = new DateOnly(2019, 5, 1) });
            Assert.Equal(EnrollmentFormStatus.Approved, approved.Status);
            Assert.False(await _db.Context.Set<ChildSchedulePreference>().AnyAsync());
        }

        [Fact]
        public async Task Approval_ForExistingChildWithSavedPreference_KeepsTheParentsSavedPreference()
        {
            var (user, profile) = await SeedParentAsync();
            var child = new Child { ParentProfileId = profile.Id, FirstName = "QA-TEST", LastName = "Keep" };
            _db.Context.Children.Add(child);
            _db.Context.Set<ChildSchedulePreference>().Add(new ChildSchedulePreference
            {
                ChildId = child.Id, DaysPerWeek = 1, PreferredDays = "Fri", DayTimesJson = "{\"Fri\":\"10:00\"}", SubmittedAtUtc = DateTime.UtcNow,
            });
            await _db.Context.SaveChangesAsync();
            var svc = Enrollment();
            var form = await svc.SubmitAsync(user.Id, new SubmitEnrollmentFormRequest
            {
                ChildId = child.Id,
                FormDataJson = "{\"childName\":\"QA-TEST Keep\",\"dob\":\"2019-05-01\",\"grade\":\"2\",\"courseInterest\":\"c\",\"preferredDays\":[\"Mon\"],\"dayTimes\":{\"Mon\":\"16:00\"}}",
            });
            await svc.ReviewAsync(form.Id, new ReviewEnrollmentFormRequest { Approve = true });
            Assert.Equal("Fri", (await _db.Context.Set<ChildSchedulePreference>().AsNoTracking().SingleAsync()).PreferredDays);
        }

        [Fact]
        public async Task Review_RejectsImplausibleDateOfBirth()
        {
            var (user, _) = await SeedParentAsync();
            var svc = Enrollment();
            var form = await svc.SubmitAsync(user.Id, new SubmitEnrollmentFormRequest
            {
                FormDataJson = "{\"childName\":\"QA-TEST Old\",\"dob\":\"x\",\"grade\":\"2\",\"courseInterest\":\"c\"}",
            });
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                svc.ReviewAsync(form.Id, new ReviewEnrollmentFormRequest { Approve = true, ChildDateOfBirth = default(DateOnly) }));
            Assert.False(await _db.Context.Children.AnyAsync());
        }

        [Fact]
        public async Task StudentDirectory_ShowsActiveCourse_NotAWithdrawnOne()
        {
            var (_, profile) = await SeedParentAsync();
            var teacher = new TeacherProfile { UserId = (await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@example.com", "x", UserRole.Teacher)).Id };
            var cat = new CourseCategory { Name = "C", DepartmentId = WellKnownDepartments.Phonics };
            Course MakeCourse(string n) => new() { CourseCategory = cat, Name = n, Type = CourseType.Group, DurationMinutes = 30, Price = 1, TotalSessions = 1, DepartmentId = WellKnownDepartments.Phonics };
            var oldCourse = MakeCourse("QA-OLD"); var newCourse = MakeCourse("QA-NEW");
            var oldBatch = new Batch { Course = oldCourse, TeacherProfile = teacher, Name = "old", Capacity = 5 };
            var newBatch = new Batch { Course = newCourse, TeacherProfile = teacher, Name = "new", Capacity = 5 };
            var child = new Child { ParentProfileId = profile.Id, FirstName = "QA-TEST", LastName = "Move" };
            _db.Context.AddRange(teacher, cat, oldCourse, newCourse, oldBatch, newBatch, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.BatchEnrollments.AddRange(
                new BatchEnrollment { BatchId = oldBatch.Id, ChildId = child.Id, Status = EnrollmentStatus.Withdrawn },
                new BatchEnrollment { BatchId = newBatch.Id, ChildId = child.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            var row = (await Enrollment().ListAllStudentsAsync()).Single();
            Assert.Equal("QA-NEW", row.CourseName);
        }

        [Fact]
        public async Task BulkImport_RejectsFutureDob_AndTrimsDoubleSpacedNames()
        {
            var (user, _) = await SeedParentAsync();
            var email = (await _db.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).Email;
            _bulk.Rows =
            [
                new() { ["ParentEmail"] = email, ["StudentFullName"] = "QA-TEST  Spaced", ["DateOfBirth"] = "2019-01-01" },
                new() { ["ParentEmail"] = email, ["StudentFullName"] = "QA-TEST Future", ["DateOfBirth"] = "2999-01-01" },
            ];
            var result = await Enrollment().BulkImportStudentsAsync(new MemoryStream(), "x.csv");
            Assert.Equal(1, result.SucceededCount);
            Assert.Equal(1, result.FailedCount);
            var child = await _db.Context.Children.AsNoTracking().SingleAsync();
            Assert.Equal("QA-TEST", child.FirstName);
            Assert.Equal("Spaced", child.LastName);
        }

        public void Dispose() => _db.Dispose();
    }
}
