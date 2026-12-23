using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Academics;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Entities.Admission;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using iucs.meettomanage.application.Helper;
using Xunit;
using iucs.meettomanage.application.Dto.Admission;

namespace iucs.meettomanage.tests
{
    /// <summary>QA run 2026-12 agent-04 (classes &amp; scheduling) regression tests.</summary>
    public class Qa04ClassesTests : IDisposable
    {
        private readonly TestDatabase _db = new();
        private readonly BcryptPasswordHasher _hasher = new();
        private readonly FakeEmailSender _emailSender = new();
        private readonly AuditLogService _auditLog;
        private readonly EmailTemplateService _emailTemplates;
        private readonly NotificationService _notifications;
        private readonly ClassroomPresenceTracker _presence = new();

        public Qa04ClassesTests()
        {
            _auditLog = new AuditLogService(_db.UnitOfWork, _db.CurrentUser);
            _emailTemplates = new EmailTemplateService(_db.UnitOfWork, _auditLog, new MemoryCache(new MemoryCacheOptions()));
            _notifications = new NotificationService(_db.UnitOfWork, _emailSender, _emailTemplates, new FakePushSender(), NullLogger<NotificationService>.Instance);
        }

        public void Dispose() => _db.Dispose();

        private sealed class RecordingJitsiTokens : IJitsiTokenService
        {
            public DateTime LastExpiresAtUtc { get; private set; }

            public string? CreateToken(string domain, string? jitsiConfigJson, string room, string participantName,
                string? participantEmail, bool moderator, DateTime expiresAtUtc)
            {
                LastExpiresAtUtc = expiresAtUtc;
                return "t";
            }

            public bool ValidateFinalizeToken(string? bearerToken, string? jitsiConfigJson, string expectedRoom) => false;

            public string? CreateRecordingObserverToken(string domain, string? jitsiConfigJson, string room, DateTime expiresAtUtc) => null;
        }

        private PayoutService Payouts() => new(_db.UnitOfWork, _auditLog, _notifications, new ConfigurationBuilder().Build());

        private SessionService Sessions() =>
            new(_db.UnitOfWork, _auditLog, Payouts(), _notifications, _db.CurrentUser, new FakeJitsiTokenService(),
                new ClassSessionEventLogService(_db.UnitOfWork), new FakeTokenService(), _presence);

        private AcademicOpsService Ops() =>
            new(_db.UnitOfWork, _auditLog, _notifications, _db.CurrentUser, Sessions(),
                new ClassSessionEventLogService(_db.UnitOfWork), _emailTemplates, _emailSender);

        private UserService Users() => new(_db.UnitOfWork, _hasher, _notifications, _emailTemplates, _auditLog, _emailSender,
            new FakeWhatsAppSender(), new FakeSmsSender(), new FakeBulkFileReader(),
            new AesGcmPinVault(Microsoft.Extensions.Options.Options.Create(new PinVaultOptions { Key = "test-key-test-key-test-key-test-key" })),
            NullLogger<UserService>.Instance);

        private DemoBookingService Demos() =>
            new(_db.UnitOfWork, _auditLog, _emailSender, _emailTemplates, new FakeCrmNotifier(), new FakeJitsiTokenService(),
                _notifications, Users(), Sessions(), new ConfigurationBuilder().Build(), NullLogger<DemoBookingService>.Instance);

        private StoreService Store() => new(_db.UnitOfWork, _auditLog, Demos());

        private async Task<(Batch Batch, ClassSession Session, TeacherProfile Teacher, Child Child)> SeedAsync()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@example.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "QA-TEST Course", Type = CourseType.Group, DurationMinutes = 45,
                Price = 100, TotalSessions = 2, DepartmentId = WellKnownDepartments.Phonics,
            };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "QA-TEST Batch", Capacity = 5 };
            var session = new ClassSession
            {
                Batch = batch, TeacherProfile = teacher,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(45),
            };
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@example.com", "x", UserRole.Parent);
            var parent = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parent, FirstName = "QA-TEST", LastName = "Kid" };
            _db.Context.AddRange(teacher, category, course, batch, session, parent, child);
            _db.Context.Add(new BatchEnrollment { Batch = batch, Child = child, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = teacherUser.Id;
            return (batch, session, teacher, child);
        }

        [Fact]
        public async Task Attendance_DuplicateEntriesInOneRequest_MergeIntoOneRow()
        {
            var (_, session, _, child) = await SeedAsync();
            await Ops().CaptureAttendanceAsync(session.Id, new CaptureAttendanceRequest
            {
                Entries =
                [
                    new AttendanceEntryDto { ChildId = child.Id, Status = AttendanceStatus.Absent },
                    new AttendanceEntryDto { ChildId = child.Id, Status = AttendanceStatus.Present },
                ],
            });
            var row = Assert.Single(_db.Context.SessionAttendances.Where(a => a.ClassSessionId == session.Id));
            Assert.Equal(AttendanceStatus.Present, row.Status);
        }

        [Fact]
        public async Task Attendance_ChildNotInBatch_IsRejected()
        {
            var (_, session, _, _) = await SeedAsync();
            await Assert.ThrowsAsync<DomainValidationException>(() => Ops().CaptureAttendanceAsync(session.Id,
                new CaptureAttendanceRequest { Entries = [new AttendanceEntryDto { ChildId = Guid.NewGuid(), Status = AttendanceStatus.Present }] }));
            Assert.Empty(_db.Context.SessionAttendances.ToList());
        }

        [Fact]
        public async Task Attendance_OtherTeacherProfile_IsRejected()
        {
            var (_, session, _, _) = await SeedAsync();
            await Assert.ThrowsAsync<DomainValidationException>(() => Ops().CaptureAttendanceAsync(session.Id,
                new CaptureAttendanceRequest { Entries = [new AttendanceEntryDto { TeacherProfileId = Guid.NewGuid(), Status = AttendanceStatus.Present }] }));
        }

        [Fact]
        public async Task Attendance_LeaveBeforeJoin_IsRejected()
        {
            var (_, session, teacher, _) = await SeedAsync();
            var now = DateTime.UtcNow;
            await Assert.ThrowsAsync<DomainValidationException>(() => Ops().CaptureAttendanceAsync(session.Id,
                new CaptureAttendanceRequest
                {
                    Entries = [new AttendanceEntryDto { TeacherProfileId = teacher.Id, Status = AttendanceStatus.Present, JoinedAtUtc = now, LeftAtUtc = now.AddMinutes(-5) }],
                }));
        }

        [Fact]
        public async Task Attendance_ResubmittingAbsent_DoesNotReEmailParent()
        {
            var (_, session, _, child) = await SeedAsync();
            var request = new CaptureAttendanceRequest { Entries = [new AttendanceEntryDto { ChildId = child.Id, Status = AttendanceStatus.Absent }] };
            await Ops().CaptureAttendanceAsync(session.Id, request);
            var after1 = _emailSender.Sent.Count;
            await Ops().CaptureAttendanceAsync(session.Id, request);
            Assert.Equal(after1, _emailSender.Sent.Count);
        }

        [Fact]
        public async Task Attendance_CancelledSession_IsRejected()
        {
            var (_, session, teacher, _) = await SeedAsync();
            var tracked = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            tracked.Status = SessionStatus.Cancelled;
            await _db.Context.SaveChangesAsync();
            await Assert.ThrowsAsync<DomainValidationException>(() => Ops().CaptureAttendanceAsync(session.Id,
                new CaptureAttendanceRequest { Entries = [new AttendanceEntryDto { TeacherProfileId = teacher.Id, Status = AttendanceStatus.Present }] }));
        }

        private async Task<(Guid TeacherId, DateTime Start)> LeaveForOnlyTeacherAsync(bool classWise = false)
        {
            var (_, _, teacher, _) = await SeedAsync();
            var start = DateTime.UtcNow.AddDays(3);
            _db.Context.LeaveRequests.Add(new LeaveRequest
            {
                TeacherProfileId = teacher.Id, StartAtUtc = start.AddHours(-1), EndAtUtc = start.AddHours(5),
                Reason = "QA-TEST", Status = LeaveStatus.Approved, IsClassWise = classWise,
            });
            await _db.Context.SaveChangesAsync();
            return (teacher.Id, start);
        }

        [Fact]
        public async Task DemoAutoAssign_SkipsTeacherOnApprovedLeave()
        {
            var (_, start) = await LeaveForOnlyTeacherAsync();
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => Store().BookDemoAsync(new CreateStoreDemoBookingRequest
            {
                ParentName = "QA-TEST Parent", ParentEmail = $"qa-{Guid.NewGuid():N}@example.com", ParentPhone = "+910000000000",
                ChildName = "QA-TEST", ChildAge = 6, PreferredStartAtUtc = start,
            }));
            Assert.Contains("No teacher is available", ex.Message);
        }

        [Fact]
        public async Task PublicSlots_ExcludeSlotsInsideTeacherApprovedLeave()
        {
            var (_, start) = await LeaveForOnlyTeacherAsync();
            var zone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);
            var localDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(start, zone));
            var slots = await Store().ListAvailableDemoSlotsAsync(localDay, null);
            Assert.DoesNotContain(slots, s => s.StartAtUtc < start.AddHours(5) && s.EndAtUtc > start.AddHours(-1));
        }

        [Fact]
        public async Task PublicSlots_And_Booking_RejectHolidays()
        {
            await SeedAsync();
            var target = DateTime.UtcNow.AddDays(5);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);
            var localDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(target, zone));
            _db.Context.Holidays.Add(new Holiday { Date = localDay, Name = "QA-TEST Holiday" });
            await _db.Context.SaveChangesAsync();

            Assert.Empty(await Store().ListAvailableDemoSlotsAsync(localDay, null));
            await Assert.ThrowsAsync<DomainValidationException>(() => Store().BookDemoAsync(new CreateStoreDemoBookingRequest
            {
                ParentName = "QA-TEST Parent", ParentEmail = $"qa-{Guid.NewGuid():N}@example.com", ParentPhone = "+910000000000",
                ChildName = "QA-TEST", ChildAge = 6, PreferredStartAtUtc = target,
            }));
        }

        [Fact]
        public async Task JitsiJoin_InProgressClassOverranBy3h_GetsUnexpiredToken()
        {
            var (_, session, teacher, _) = await SeedAsync();
            var tracked = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            tracked.Status = SessionStatus.InProgress;
            tracked.MeetingRoomId = "trn-qa";
            tracked.ScheduledStartAtUtc = DateTime.UtcNow.AddHours(-4);
            tracked.ScheduledEndAtUtc = DateTime.UtcNow.AddHours(-3);
            await _db.Context.SaveChangesAsync();
            var tokens = new RecordingJitsiTokens();
            var teacherUserId = (await _db.Context.TeacherProfiles.FirstAsync(t => t.Id == teacher.Id)).UserId;
            var svc = new SessionService(_db.UnitOfWork, _auditLog, Payouts(), _notifications, _db.CurrentUser, tokens,
                new ClassSessionEventLogService(_db.UnitOfWork), new FakeTokenService(), _presence);
            await svc.GetJitsiJoinAsync(session.Id, teacherUserId);
            Assert.True(tokens.LastExpiresAtUtc > DateTime.UtcNow);
        }
    }
}
