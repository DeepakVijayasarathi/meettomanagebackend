using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Dto.Marketing;
using iucs.meettomanage.application.Dto.Academics;
using iucs.meettomanage.application.Dto.Admission;
using iucs.meettomanage.application.Dto.Auth;
using iucs.meettomanage.application.Dto.Batches;
using iucs.meettomanage.application.Dto.Billing;
using iucs.meettomanage.application.Dto.Communication;
using iucs.meettomanage.application.Dto.Courses;
using iucs.meettomanage.application.Dto.Enrollment;
using iucs.meettomanage.application.Dto.Integrations;
using iucs.meettomanage.application.Dto.Navigation;
using iucs.meettomanage.application.Dto.Payouts;
using iucs.meettomanage.application.Dto.Resources;
using iucs.meettomanage.application.Dto.Portal;
using iucs.meettomanage.application.Dto.Quizzes;
using iucs.meettomanage.application.Dto.Reports;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Dto.Settings;
using iucs.meettomanage.application.Dto.Users;
using iucs.meettomanage.application.Helper;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Admission;
using iucs.meettomanage.domain.Entities.Auditing;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Entities.Payouts;
using iucs.meettomanage.domain.Entities.Quizzes;
using iucs.meettomanage.domain.Entities.Resources;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Settings;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;
using iucs.meettomanage.application.Common.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class SmokeTests : IDisposable
    {
        private readonly TestDatabase _db = new();
        private readonly BcryptPasswordHasher _hasher = new();
        private readonly FakeEmailSender _emailSender = new();
        private readonly AuditLogService _auditLog;
        private readonly EmailTemplateService _emailTemplates;
        private readonly NotificationService _notifications;

        public SmokeTests()
        {
            _auditLog = new AuditLogService(_db.UnitOfWork, _db.CurrentUser);
            _emailTemplates = new EmailTemplateService(_db.UnitOfWork, _auditLog, new MemoryCache(new MemoryCacheOptions()));
            _notifications = new NotificationService(_db.UnitOfWork, _emailSender, _emailTemplates, new FakePushSender(), NullLogger<NotificationService>.Instance);
        }

        private static IConfiguration AdmissionConfiguration() => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SigningKey"] = "test-admission-signing-key-that-is-at-least-32-bytes",
            })
            .Build();

        private AuthService CreateAuthService() =>
            new(_db.UnitOfWork, _hasher, new FakeTokenService(), _auditLog, _notifications, new ConfigurationBuilder().Build(),
                new AesGcmPinVault(Microsoft.Extensions.Options.Options.Create(new PinVaultOptions { Key = "test-key-test-key-test-key-test-key" })));

        private readonly FakeWhatsAppSender _whatsAppSender = new();

        private readonly FakeSmsSender _smsSender = new();

        private readonly FakeBulkFileReader _bulkFileReader = new();

        private readonly FakeInvoicePdfGenerator _invoicePdfGenerator = new();

        private UserService CreateUserService() => new(_db.UnitOfWork, _hasher, _notifications, _emailTemplates, _auditLog, _emailSender, _whatsAppSender, _smsSender, _bulkFileReader, new AesGcmPinVault(Microsoft.Extensions.Options.Options.Create(new PinVaultOptions { Key = "test-key-test-key-test-key-test-key" })), NullLogger<UserService>.Instance);

        private CourseService CreateCourseService() => new(_db.UnitOfWork, _auditLog, _bulkFileReader);

        private DepartmentService CreateDepartmentService() => new(_db.UnitOfWork, _auditLog, _bulkFileReader);

        private BatchService CreateBatchService() => new(_db.UnitOfWork, _auditLog, _notifications);

        private PayoutService CreatePayoutService() => new(_db.UnitOfWork, _auditLog, _notifications, new ConfigurationBuilder().Build());

        private ProgressReportService CreateProgressReportService() => new(_db.UnitOfWork, _auditLog, _notifications);

        private StoreService CreateStoreService() => new(_db.UnitOfWork, _auditLog, CreateDemoBookingService());

        private ClassSessionEventLogService CreateEventLogService() => new(_db.UnitOfWork);

        // Who is "in the classroom" for the join gate: a parent only gets a join token once the teacher is in.
        private readonly ClassroomPresenceTracker _presence = new();

        private void TeacherIsInClassroom(params Guid[] sessionIds)
        {
            foreach (var id in sessionIds)
            {
                _presence.UserJoined(id.ToString(), $"test-{id}", Guid.NewGuid(), "Teacher", "teacher");
            }
        }

        private SessionService CreateSessionService() =>
            new(_db.UnitOfWork, _auditLog, CreatePayoutService(), _notifications, _db.CurrentUser, new FakeJitsiTokenService(), CreateEventLogService(), new FakeTokenService(), _presence);

        private SessionService CreateSessionService(FakeJitsiTokenService jitsiTokens) =>
            new(_db.UnitOfWork, _auditLog, CreatePayoutService(), _notifications, _db.CurrentUser, jitsiTokens, CreateEventLogService(), new FakeTokenService(), _presence);

        private BillingService CreateBillingService() =>
            new(_db.UnitOfWork, _auditLog, new FakePaymentGateway(), _notifications, _db.CurrentUser, _bulkFileReader, _invoicePdfGenerator);

        private BillingService CreateBillingService(FakePaymentGateway gateway) =>
            new(_db.UnitOfWork, _auditLog, gateway, _notifications, _db.CurrentUser, _bulkFileReader, _invoicePdfGenerator);

        private ChildSchedulePreferenceService CreateSchedulePreferenceService() => new(_db.UnitOfWork, _auditLog);

        private EnrollmentService CreateEnrollmentService() => new(_db.UnitOfWork, _auditLog, CreateBillingService(), CreateBatchService(), _bulkFileReader, _notifications);

        private MenuService CreateMenuService() => new(_db.UnitOfWork, _auditLog);

        private PermissionModuleService CreatePermissionModuleService() => new(_db.UnitOfWork, _auditLog);

        private AcademicOpsService CreateAcademicOpsService() =>
            new(_db.UnitOfWork, _auditLog, _notifications, _db.CurrentUser, CreateSessionService(), CreateEventLogService(), _emailTemplates, _emailSender);

        private GamificationService CreateGamificationService() => new(_db.UnitOfWork, CreateSessionService());

        private ResourceService CreateResourceService() => new(_db.UnitOfWork, _auditLog);

        private DemoBookingService CreateDemoBookingService() =>
            new(_db.UnitOfWork, _auditLog, _emailSender, _emailTemplates, new FakeCrmNotifier(), new FakeJitsiTokenService(), _notifications, CreateUserService(), CreateSessionService(), new ConfigurationBuilder().Build(), NullLogger<DemoBookingService>.Instance);

        private QuizQuestionService CreateQuizQuestionService() => new(_db.UnitOfWork, _auditLog, CreateSessionService(), _bulkFileReader);

        private AccessRequestService CreateAccessRequestService() => new(_db.UnitOfWork, _auditLog, _notifications);

        // ---- WBS business-rule coverage (Reader_Nest_LMS.pdf pp.28–32) ----

        [Fact]
        public async Task TeacherNoShow_AppliesDeduction_AndCarriesForward()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            var carried = await CreateSessionService().MarkNoShowAsync(
                session.Id, new MarkNoShowRequest { Party = NoShowParty.Teacher });

            var original = await _db.Context.ClassSessions.FindAsync(session.Id);
            Assert.Equal(SessionStatus.TeacherNoShow, original!.Status);
            Assert.Equal(SessionStatus.CarriedForward, (await _db.Context.ClassSessions.FindAsync(carried.Id))!.Status);
            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.Equal(PayoutItemType.TeacherNoShowDeduction, item.Type);
            Assert.Equal(-45000m, item.Amount); // default penalty: 100% of the session rate (1000/min * 45 min)
        }

        [Fact]
        public async Task GetJitsiJoin_RejectsAFarFutureOrAlreadyEndedSession_EvenForAValidParticipant()
        {
            // The UI's Join button only disables itself outside the window (parent/utils.ts
            // isJoinable: 10 min before start until the scheduled end) — confirmed live that
            // GET /api/sessions/{id}/jitsi-join itself had no equivalent check, so a real,
            // usable room + token was one direct request away regardless of what the button
            // showed, for a session weeks out or long over.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var service = CreateSessionService();

            var farFuture = new ClassSession
            {
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(21),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(21).AddMinutes(45),
                Status = SessionStatus.Scheduled,
                MeetingRoomId = "trn-far-future",
            };
            var alreadyEnded = new ClassSession
            {
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-1).AddMinutes(45),
                Status = SessionStatus.Scheduled,
                MeetingRoomId = "trn-already-ended",
            };
            var withinWindow = new ClassSession
            {
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(5),
                ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(50),
                Status = SessionStatus.Scheduled,
                MeetingRoomId = "trn-within-window",
            };
            _db.Context.AddRange(farFuture, alreadyEnded, withinWindow);
            await _db.Context.SaveChangesAsync();

            // Client: a teacher's own Join is open "all the time" before her class (reported live),
            // but a class long over (past the 3-hour late-join grace) stays closed.
            Assert.Equal("trn-far-future", (await service.GetJitsiJoinAsync(farFuture.Id, teacherUser.Id)).Room);
            await Assert.ThrowsAsync<DomainValidationException>(
                () => service.GetJitsiJoinAsync(alreadyEnded.Id, teacherUser.Id));

            var join = await service.GetJitsiJoinAsync(withinWindow.Id, teacherUser.Id);
            Assert.Equal("trn-within-window", join.Room);

            // A class nobody started stays open for the whole of its day: one from just after
            // today's midnight is still open now, however many hours ago it was.
            var earlierToday = new ClassSession
            {
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = ClassDay.EndOfDayUtc(DateTime.UtcNow).AddDays(-1).AddMinutes(1),
                ScheduledEndAtUtc = ClassDay.EndOfDayUtc(DateTime.UtcNow).AddDays(-1).AddMinutes(31),
                Status = SessionStatus.Scheduled,
                MeetingRoomId = "trn-earlier-today",
            };
            _db.Context.Add(earlierToday);
            await _db.Context.SaveChangesAsync();
            Assert.Equal("trn-earlier-today", (await service.GetJitsiJoinAsync(earlierToday.Id, teacherUser.Id)).Room);
        }

        [Fact]
        public void ClassDay_EndsAtIndiaMidnight()
        {
            // 05:00 and 23:59 IST on 31 Dec both expire at 00:00 IST on 1 Jan (18:30 UTC).
            var midnight = new DateTime(2026, 12, 31, 18, 30, 0, DateTimeKind.Utc);
            Assert.Equal(midnight, ClassDay.EndOfDayUtc(new DateTime(2026, 12, 30, 23, 30, 0, DateTimeKind.Utc)));
            Assert.Equal(midnight, ClassDay.EndOfDayUtc(midnight.AddMinutes(-1)));
            Assert.Equal(midnight.AddDays(1), ClassDay.EndOfDayUtc(midnight));
        }

        [Fact]
        public async Task GetJitsiJoin_AllowsAnyAdminTeamMemberWithCalendarView_ButNotASubAdminWithoutCalendarAccess()
        {
            // The admin team (RM, Coordinator, Management, ...) can drop into any ongoing/
            // upcoming class or demo with no extra approval — calendar View is enough (it used
            // to need the Coordinator-only Edit grant). A Sub Admin with no calendar access at
            // all must still be refused.
            var otherTeacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = otherTeacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var session = new ClassSession
            {
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(5),
                ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(50),
                Status = SessionStatus.Scheduled,
                MeetingRoomId = "trn-coordinator-check",
            };
            _db.Context.ClassSessions.Add(session);

            var coordinator = await _db.SeedUserAsync($"co-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            _db.Context.SubAdminPermissions.Add(new SubAdminPermission
            {
                UserId = coordinator.Id,
                Module = PermissionModule.SessionCalendarManagement.ToString(),
                CanView = true,
                CanEdit = true,
            });

            var billingOnlySubAdmin = await _db.SeedUserAsync($"sa-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            _db.Context.SubAdminPermissions.Add(new SubAdminPermission
            {
                UserId = billingOnlySubAdmin.Id,
                Module = PermissionModule.BillingFinance.ToString(),
                CanView = true,
            });
            await _db.Context.SaveChangesAsync();

            var viewOnlyRm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            _db.Context.SubAdminPermissions.Add(new SubAdminPermission
            {
                UserId = viewOnlyRm.Id,
                Module = PermissionModule.SessionCalendarManagement.ToString(),
                CanView = true,
            });
            await _db.Context.SaveChangesAsync();

            var service = CreateSessionService();
            var join = await service.GetJitsiJoinAsync(session.Id, coordinator.Id);
            Assert.Equal("trn-coordinator-check", join.Room);
            Assert.Equal("trn-coordinator-check", (await service.GetJitsiJoinAsync(session.Id, viewOnlyRm.Id)).Room);

            await Assert.ThrowsAsync<ForbiddenException>(
                () => service.GetJitsiJoinAsync(session.Id, billingOnlySubAdmin.Id));
        }

        /// <summary>Shared setup for the Guest Link tests below: a batch+session within the
        /// join window (SeedBatchWithSessionAsync's own default is a day out, too far for
        /// GetGuestJoinAsync's -10min/scheduled-end window) plus one actively enrolled child.</summary>
        private async Task<(ClassSession Session, Child Child)> SeedGuestLinkFixtureAsync()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            session.ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(5);
            session.ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(50);
            session.MeetingRoomId = "guest-link-room";

            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            parentUser.FirstName = "Priya";
            parentUser.LastName = "Sharma";
            parentUser.Phone = "9876500000";
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Aarav", LastName = "Sharma" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            return (session, child);
        }

        [Fact]
        public async Task ClassTimer_StartsAtTheFirstStudentJoin_AndNeverRestarts()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            session.ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(-10);
            session.ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(50);
            await _db.Context.SaveChangesAsync();
            var service = CreateSessionService();

            Assert.Null(await service.GetClassTimerSecondsAsync(session.Id));

            await service.MarkStudentInClassAsync(session.Id);
            var first = session.FirstStudentJoinedAtUtc;
            // Counted from the join, not from the scheduled start ten minutes ago.
            Assert.InRange((await service.GetClassTimerSecondsAsync(session.Id))!.Value, 0, 30);

            await service.MarkStudentInClassAsync(session.Id);
            Assert.Equal(first, session.FirstStudentJoinedAtUtc);
        }

        [Fact]
        public async Task ClassTimer_AnEarlyStudentStartsItAtTheScheduledTime_AndAVeryEarlyOneNotAtAll()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var service = CreateSessionService();

            // The seeded class is a day away: trying the link now must not count.
            await service.MarkStudentInClassAsync(session.Id);
            Assert.Null(session.FirstStudentJoinedAtUtc);

            session.ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(5);
            session.ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(50);
            await _db.Context.SaveChangesAsync();

            await service.MarkStudentInClassAsync(session.Id);
            Assert.InRange((await service.GetClassTimerSecondsAsync(session.Id))!.Value, -300, -270);
        }

        [Fact]
        public async Task GuestLink_Generic_RoundTripsToAGuestJoin_WithPrejoinShown()
        {
            var (session, _) = await SeedGuestLinkFixtureAsync();
            var service = CreateSessionService();

            var link = await service.CreateGuestLinkAsync(session.Id, childId: null);
            var join = await service.GetGuestJoinAsync(link.Token);

            Assert.Equal(session.ScheduledStartAtUtc, join.ScheduledStartAtUtc);
            Assert.Equal("guest-link-room", join.Room);
            Assert.Equal("Guest", join.DisplayName);
            Assert.False(join.SkipPrejoin);
            Assert.Null(join.ChildId);
            // The ClassroomHub token that lets the landing page join the real interactive
            // classroom (whiteboard/quiz/roster), not just a bare Jitsi call -- both link types
            // get one, not just the student-bound case below.
            Assert.False(string.IsNullOrEmpty(join.HubToken));
        }

        [Fact]
        public async Task GuestLink_StudentBound_RoundTripsWithNamePresetAndSkipsPrejoin_AndMarksAttendance()
        {
            // The "auto-fetch name, skip prejoin, auto-mark attendance" half of the client's
            // spec (2026-09-15 follow-up) — the generic link above deliberately does none of
            // this; a teacher marks that case's attendance by hand instead.
            var (session, child) = await SeedGuestLinkFixtureAsync();
            var service = CreateSessionService();

            var link = await service.CreateGuestLinkAsync(session.Id, child.Id);
            var join = await service.GetGuestJoinAsync(link.Token);

            Assert.Equal("Aarav Sharma", join.DisplayName);
            Assert.True(join.SkipPrejoin);
            Assert.Equal(child.Id, join.ChildId);
            Assert.False(string.IsNullOrEmpty(join.HubToken));

            // Mirrors SessionsController.GuestJoin's own split call (SessionService can't depend
            // on IAcademicOpsService directly -- see that controller method's doc comment).
            await CreateAcademicOpsService().CaptureGuestJoinAttendanceAsync(join.SessionId, join.ChildId!.Value);

            var attendance = Assert.Single(_db.Context.SessionAttendances.Where(a => a.ChildId == child.Id));
            Assert.Equal(AttendanceStatus.Present, attendance.Status);
        }

        [Fact]
        public async Task GuestLink_StudentPicker_ListsTheBatchsActiveEnrollments_WithParentContact()
        {
            var (session, child) = await SeedGuestLinkFixtureAsync();

            var students = await CreateSessionService().GetGuestLinkStudentsAsync(session.Id);

            var row = Assert.Single(students);
            Assert.Equal(child.Id, row.ChildId);
            Assert.Equal("Aarav Sharma", row.ChildName);
            Assert.Equal("Priya Sharma", row.ParentName);
            Assert.Equal("9876500000", row.ParentPhone);
        }

        [Fact]
        public async Task GuestLink_RejectsAnInvalidToken_AndACompletedSession_EvenWithinTheTokensOwnExpiry()
        {
            // The client's own requirement: the link must die the instant the class is marked
            // Completed (even early), not just at some fixed token expiry -- this is what makes
            // that actually true: GetGuestJoinAsync re-checks live status on every open rather
            // than trusting the token's own (deliberately generous) expiry bound.
            var (session, _) = await SeedGuestLinkFixtureAsync();
            var service = CreateSessionService();
            var link = await service.CreateGuestLinkAsync(session.Id, childId: null);

            await Assert.ThrowsAsync<DomainValidationException>(() => service.GetGuestJoinAsync("not-a-real-token"));

            session.Status = SessionStatus.Completed;
            await _db.Context.SaveChangesAsync();
            await Assert.ThrowsAsync<DomainValidationException>(() => service.GetGuestJoinAsync(link.Token));
        }

        [Fact]
        public async Task GuestLink_CreateSucceeds_ForASessionThatEndedMoreThanADayAgo()
        {
            // Bug caught live in production 2026-09-16: opening "Copy Guest Link" on an old,
            // already-over session (nothing in the admin UI stops that) used to throw an
            // unhandled exception -- CreateGuestLinkAsync minted the token's expiry as
            // ScheduledEndAtUtc.AddDays(1), which lands BEFORE "now" once the session is more
            // than a day in the past, and JwtSecurityToken's constructor requires expires to be
            // after notBefore ("now"). Surfaced to the RM/admin as a generic 500
            // ("An unexpected error occurred"), not the specific message an AppException would
            // have shown.
            var (session, _) = await SeedGuestLinkFixtureAsync();
            session.ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-3);
            session.ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-3).AddMinutes(45);
            await _db.Context.SaveChangesAsync();

            var link = await CreateSessionService().CreateGuestLinkAsync(session.Id, childId: null);

            Assert.False(string.IsNullOrEmpty(link.Token));
        }

        [Fact]
        public async Task GuestLink_CreateRejectsAChildNotActivelyEnrolledInThatSessionsBatch()
        {
            var (session, _) = await SeedGuestLinkFixtureAsync();
            var strangerChildUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var strangerParent = new ParentProfile { UserId = strangerChildUser.Id };
            var strangerChild = new Child { ParentProfile = strangerParent, FirstName = "Not", LastName = "Enrolled" };
            _db.Context.AddRange(strangerParent, strangerChild);
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(
                () => CreateSessionService().CreateGuestLinkAsync(session.Id, strangerChild.Id));
        }

        [Fact]
        public async Task TeacherNoShow_AppliesConfiguredPenaltyPercent()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                TeacherNoShowPenaltyPercent = 150, // WBS p.31 "Penalty configuration"
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            await CreateSessionService().MarkNoShowAsync(
                session.Id, new MarkNoShowRequest { Party = NoShowParty.Teacher });

            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.Equal(PayoutItemType.TeacherNoShowDeduction, item.Type);
            Assert.Equal(-67500m, item.Amount); // 1000/min * 45 min * 150%
            Assert.Contains("150% of session rate", item.Note);
        }

        /// <summary>
        /// Caught live, checking edge cases beyond the "attended some but not enough" case: a
        /// session can be marked Completed (by an admin, or the teacher via a direct API call)
        /// with ZERO SessionAttendance ever recorded -- Complete doesn't require having joined
        /// the live classroom hub at all. That is at least as worth a human's attention as
        /// attendance that merely fell short; before this test it silently paid the full rate
        /// with no flag at all, arguably a worse gap than the short-attendance case since here
        /// there is no evidence of attendance to weigh.
        /// </summary>
        [Fact]
        public async Task Complete_FlagsPayoutItemForReview_WhenNoAttendanceWasEverRecorded()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45-minute session
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            // Deliberately no SessionAttendance row at all for this session.

            await CreateSessionService().CompleteAsync(session.Id);

            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.Equal(PayoutItemType.SessionEarning, item.Type);
            Assert.Equal(45000m, item.Amount); // still the full scheduled-duration rate (1000/min * 45 min) -- no proration
            Assert.True(item.RequiresReview);
            Assert.Contains("No attendance was ever recorded", item.Note);
        }

        /// <summary>
        /// Caught live: a teacher who joins a live class and leaves after a few minutes was
        /// indistinguishable from one who taught the whole thing -- no-show detection only checks
        /// whether the teacher ever joined at all, and the payout amount is computed purely from
        /// the session's scheduled duration. Attendance well short of the scheduled class must
        /// still accrue full pay (no automatic proration -- see PayoutItem.RequiresReview's own
        /// doc comment for why) but flag the item so an admin sees it before finalizing.
        /// </summary>
        [Fact]
        public async Task Complete_FlagsPayoutItemForReview_WhenTeacherAttendedWellUnderScheduledDuration()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45-minute session
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            var joinedAt = DateTime.UtcNow.AddMinutes(-10);
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = joinedAt,
                LeftAtUtc = joinedAt.AddMinutes(10), // 10 of 45 scheduled minutes
            });
            await _db.Context.SaveChangesAsync();

            await CreateSessionService().CompleteAsync(session.Id);

            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.Equal(PayoutItemType.SessionEarning, item.Type);
            Assert.Equal(45000m, item.Amount); // full scheduled-duration rate (1000/min * 45 min) -- no proration
            Assert.True(item.RequiresReview);
            Assert.Contains("Class ran 10 of 45 scheduled minutes", item.Note);
        }

        /// <summary>
        /// Core rule: ANY class that ran shorter than scheduled goes to Payout Approvals — it
        /// used to take attendance under 50% before anything was flagged, so a 40-of-45-minute
        /// class quietly paid in full as a normal completed class.
        /// </summary>
        [Fact]
        public async Task Complete_FlagsForApproval_EvenForASmallShortfall()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45-minute session
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            var joinedAt = DateTime.UtcNow.AddMinutes(-40);
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = joinedAt,
                LeftAtUtc = joinedAt.AddMinutes(40), // 40 of 45 scheduled minutes
            });
            await _db.Context.SaveChangesAsync();

            await CreateSessionService().CompleteAsync(session.Id);

            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.True(item.RequiresReview);
            Assert.Equal(45, item.ScheduledMinutes);
            Assert.Equal(40, item.DeliveredMinutes);
        }

        /// <summary>
        /// The client's own example: a 3:00–3:30 class the teacher leaves at 3:28 ran 28 of 30
        /// minutes — even though she joined two minutes early — so it is flagged, Admin and
        /// Management are emailed, and it waits in Payout Approvals. Full / partial / reject each
        /// set the paid amount and the payout can only be finalized once it's decided.
        /// </summary>
        [Fact]
        public async Task ShortClass_IsFlagged_NotifiesApprovers_AndDecisionsSetThePayout()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var tracked = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            var start = DateTime.UtcNow.AddMinutes(-28);
            tracked.ScheduledStartAtUtc = start;
            tracked.ScheduledEndAtUtc = start.AddMinutes(30);
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = start.AddMinutes(-2), // joined at 2:58
                LeftAtUtc = start.AddMinutes(28),   // left at 3:28
            });
            var admin = await _db.SeedUserAsync($"adm-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var management = await _db.SeedUserAsync($"mgmt-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            _db.Context.SubAdminPermissions.Add(new SubAdminPermission
            {
                UserId = management.Id, Module = PermissionModule.Payouts.ToString(), CanView = true, CanApprove = true,
            });
            await _db.Context.SaveChangesAsync();
            var payouts = CreatePayoutService();
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 100,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            _emailSender.Sent.Clear();

            await CreateSessionService().CompleteAsync(session.Id);

            var approval = Assert.Single(await payouts.ListApprovalsAsync(pending: true));
            Assert.Equal(30, approval.ScheduledMinutes);
            Assert.Equal(28, approval.DeliveredMinutes);
            Assert.Equal(2, approval.ShortfallMinutes);
            Assert.Equal(3000m, approval.FullAmount);
            Assert.Equal(2800m, approval.ProRatedAmount);
            Assert.Contains(_emailSender.Sent, m => m.To == admin.Email && m.Subject.Contains("2 min short"));
            Assert.Contains(_emailSender.Sent, m => m.To == management.Email);
            Assert.DoesNotContain(_emailSender.Sent, m => m.To == rm.Email); // no Payouts:Approve

            var payoutId = approval.PayoutId;
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.FinalizeAsync(payoutId));

            // Partial with no amount = pro-rated to the 28 delivered minutes.
            var decided = await payouts.DecideApprovalAsync(approval.ItemId, management.Id,
                new DecidePayoutApprovalRequest { Decision = PayoutReviewDecision.ApprovedPartial });
            Assert.Equal(2800m, decided.Amount);
            Assert.False(decided.Pending);
            Assert.Empty(await payouts.ListApprovalsAsync(pending: true));
            Assert.Single(await payouts.ListApprovalsAsync(pending: false));

            // A decided class can't be decided again, and the payout now finalizes at the decided amount.
            await Assert.ThrowsAsync<ConflictException>(() => payouts.DecideApprovalAsync(approval.ItemId, admin.Id,
                new DecidePayoutApprovalRequest { Decision = PayoutReviewDecision.Rejected }));
            Assert.Equal(2800m, (await payouts.FinalizeAsync(payoutId)).TotalAmount);
        }

        [Fact]
        public async Task PayoutApproval_RejectPaysNothing_ApproveFullRestoresTheFullAmount()
        {
            var payouts = CreatePayoutService();
            async Task<PayoutApprovalDto> FlagAClassAsync()
            {
                var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45 min, no attendance → flagged
                await payouts.SetRateAsync(new SavePayoutRateRequest
                {
                    TeacherProfileId = session.TeacherProfileId, RatePerMinute = 10,
                    EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
                });
                await CreateSessionService().CompleteAsync(session.Id);
                return (await payouts.ListApprovalsAsync(pending: true)).Single(a => a.ClassSessionId == session.Id);
            }

            var reviewer = await _db.SeedUserAsync($"adm-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var first = await FlagAClassAsync();
            Assert.Null(first.DeliveredMinutes); // no attendance recorded at all
            var firstItem = await _db.Context.PayoutItems.FirstAsync(i => i.Id == first.ItemId);
            firstItem.Note = new string('x', PayoutItem.NoteMaxLength);
            await _db.Context.SaveChangesAsync();
            var rejected = await payouts.DecideApprovalAsync(first.ItemId, reviewer.Id,
                new DecidePayoutApprovalRequest { Decision = PayoutReviewDecision.Rejected, Note = "Class didn't happen" });
            Assert.Equal(0m, rejected.Amount);
            Assert.Equal(PayoutReviewDecision.Rejected, rejected.Decision);
            Assert.Equal(450m, rejected.FullAmount);
            Assert.True(rejected.Note!.Length <= PayoutItem.NoteMaxLength);
            Assert.Contains("Class didn't happen", rejected.Note);

            var second = await FlagAClassAsync();
            var full = await payouts.DecideApprovalAsync(second.ItemId, reviewer.Id,
                new DecidePayoutApprovalRequest { Decision = PayoutReviewDecision.ApprovedFull });
            Assert.Equal(450m, full.Amount);

            var third = await FlagAClassAsync();
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.DecideApprovalAsync(third.ItemId, reviewer.Id,
                new DecidePayoutApprovalRequest { Decision = PayoutReviewDecision.ApprovedPartial, Amount = 9999m })); // more than full
        }

        /// <summary>
        /// End-to-end version of CaptureJoinAttendance_TeacherRejoinAfterDrop_...: a brief network
        /// drop and automatic reconnect partway through an otherwise fully-taught class must not
        /// falsely flag the payout, which is exactly what the stale-LeftAtUtc bug did before the
        /// join-capture fix (a rejoin used to bump JoinedAtUtc forward while leaving the old
        /// disconnect's LeftAtUtc in place, producing a leave-before-join row and a negative
        /// "attended minutes" that tripped the review threshold).
        /// </summary>
        [Fact]
        public async Task Complete_DoesNotFlag_WhenTeacherHadABriefReconnectButTaughtTheWholeClass()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45-minute session
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            var teacherProfile = await _db.Context.TeacherProfiles.FindAsync(session.TeacherProfileId);
            var ops = CreateAcademicOpsService();

            // Seeded directly (back-dated), rather than via CaptureJoinAttendanceAsync, which
            // always stamps "now" -- the test needs the class to have genuinely run its full 45
            // scheduled minutes by the time Complete is called below, not collapse to the
            // milliseconds these statements actually take to execute.
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = DateTime.UtcNow.AddMinutes(-45),
            });
            await _db.Context.SaveChangesAsync();

            await ops.CaptureLeaveAttendanceAsync(session.Id, teacherProfile!.UserId); // brief network drop, partway through
            await ops.CaptureJoinAttendanceAsync(session.Id, teacherProfile.UserId); // automatic reconnect moments later

            await CreateSessionService().CompleteAsync(session.Id); // taught essentially the whole class

            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.False(item.RequiresReview);
            Assert.Equal(45000m, item.Amount); // 1000/min * 45 min
        }

        /// <summary>
        /// A flag nobody can act on is decoration. AdjustItemAsync is the only way to clear
        /// RequiresReview, and FinalizeAsync must refuse while any item is still flagged --
        /// otherwise a shortened class's full pay would go out anyway with nobody ever forced to
        /// look at it.
        /// </summary>
        [Fact]
        public async Task AdjustItemAsync_CorrectsAmountAndClearsReviewFlag_AndFinalizeRefusesUntilThen()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45-minute session
            var payouts = CreatePayoutService();
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            var joinedAt = DateTime.UtcNow.AddMinutes(-10);
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = joinedAt,
                LeftAtUtc = joinedAt.AddMinutes(10),
            });
            await _db.Context.SaveChangesAsync();
            await CreateSessionService().CompleteAsync(session.Id);

            var payout = await _db.Context.Payouts.AsNoTracking().FirstAsync();
            var flaggedItem = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.True(flaggedItem.RequiresReview);

            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.FinalizeAsync(payout.Id));

            var adjusted = await payouts.AdjustItemAsync(payout.Id, flaggedItem.Id, new AdjustPayoutItemRequest
            {
                NewAmount = 10000m, // exactly proportional to the 10 of 45 minutes actually taught (45000 * 10/45)
                Reason = "Teacher left after 10 minutes; prorated by hand.",
            });
            Assert.Equal(10000m, adjusted.TotalAmount);
            var adjustedItem = Assert.Single(adjusted.Items);
            Assert.False(adjustedItem.RequiresReview);
            Assert.Contains("Adjusted from 45000.00 to 10000.00", adjustedItem.Note);

            var finalized = await payouts.FinalizeAsync(payout.Id);
            Assert.Equal(10000m, finalized.TotalAmount);

            // Client: finalizing must not block a genuine correction -- the class turned out to
            // have run in full, and a bonus is added -- with the before/after kept as history.
            var corrected = await payouts.AdjustItemAsync(payout.Id, flaggedItem.Id, new AdjustPayoutItemRequest
            {
                NewAmount = 45000m,
                Reason = "Verified from the recording: class ran in full.",
            });
            Assert.Equal(PayoutStatus.Finalized, corrected.Status);
            Assert.Equal(45000m, corrected.TotalAmount);
            Assert.Null(Assert.Single(corrected.Items).OriginalAmount);

            var withBonus = await payouts.AddItemAsync(payout.Id, new AddPayoutItemRequest { Amount = 500m, Reason = "Festival bonus" });
            Assert.Equal(45500m, withBonus.TotalAmount);
            Assert.Equal(2, withBonus.Items.Count);

            var history = await payouts.GetHistoryAsync(payout.Id);
            Assert.Equal(3, history.Count);
            Assert.Contains(history, h => h.TotalBefore == 10000m && h.TotalAfter == 45000m && h.Reason.StartsWith("Verified"));
            Assert.Contains(history, h => h.AmountBefore == 0m && h.AmountAfter == 500m && h.TotalAfter == 45500m);
        }

        [Fact]
        public async Task PayoutEmails_ShowSectionedBreakdown_NotEscapedMarkup()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var payouts = CreatePayoutService();
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId, RatePerMinute = 10,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            await SeedFullTeacherAttendanceAsync(session);
            await CreateSessionService().CompleteAsync(session.Id);
            var payout = await _db.Context.Payouts.AsNoTracking().FirstAsync();
            await payouts.AddItemAsync(payout.Id, new AddPayoutItemRequest { Amount = -75m, Reason = "Late by 10 minutes <twice>" });
            await payouts.AddItemAsync(payout.Id, new AddPayoutItemRequest { Amount = 200m, Reason = "Festival bonus" });
            _emailSender.Sent.Clear();

            await payouts.FinalizeAsync(payout.Id);
            await payouts.MarkPaidAsync(payout.Id);

            Assert.Equal(2, _emailSender.Sent.Count);
            foreach (var (_, _, body) in _emailSender.Sent)
            {
                Assert.Contains("<table", body);
                Assert.DoesNotContain("&lt;table", body);
                Assert.Contains("Net payable", body);
                Assert.Contains("Session details", body);
                Assert.Contains("Festival bonus", body);
                Assert.Contains("Late by 10 minutes &lt;twice&gt;", body); // a person's note is still escaped
                Assert.Contains("₹575.00", body); // 450 + 200 - 75
            }

            // Set PAYOUT_EMAIL_SAMPLE_DIR to write both emails out as .html files to look at.
            if (Environment.GetEnvironmentVariable("PAYOUT_EMAIL_SAMPLE_DIR") is { Length: > 0 } dir)
            {
                File.WriteAllText(Path.Combine(dir, "payout-statement.html"), _emailSender.Sent[0].Body);
                File.WriteAllText(Path.Combine(dir, "salary-slip.html"), _emailSender.Sent[1].Body);
            }
        }

        [Fact]
        public async Task StaffPayout_AdjustAsync_ChangesAmount_AndKeepsHistory()
        {
            var staff = await _db.SeedUserAsync($"staff-adj-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var payout = new StaffPayout
            {
                UserId = staff.Id, PeriodYear = 2026, PeriodMonth = 8, Basis = CompensationBasis.FixedMonthly,
                Amount = 20000m, AppliedFixedAmount = 20000m, Status = StaffPayoutStatus.Paid,
            };
            _db.Context.StaffPayouts.Add(payout);
            await _db.Context.SaveChangesAsync();
            var service = new StaffPayoutService(_db.UnitOfWork, _auditLog);

            var adjusted = await service.AdjustAsync(payout.Id, new AdjustStaffPayoutRequest { NewAmount = 18500m, Reason = "3 days unpaid leave" });

            Assert.Equal(18500m, adjusted.Amount);
            Assert.Equal(StaffPayoutStatus.Paid, adjusted.Status);
            var change = Assert.Single(await service.GetHistoryAsync(payout.Id));
            Assert.Equal(20000m, change.AmountBefore);
            Assert.Equal(18500m, change.AmountAfter);
            Assert.Equal("3 days unpaid leave", change.Reason);
        }

        /// <summary>
        /// TeacherNoShowPenaltyPercent is deliberately allowed above 100% (see the test above),
        /// so a teacher whose only accrued item this period is one heavily-penalized no-show
        /// finalizes to a genuinely negative raw sum. FinalizeAsync must floor the payout's
        /// bottom-line TotalAmount at zero — that exact value is the "Total" token in the
        /// payout-statement email, so an unfloored negative total would read to the teacher as
        /// "you owe us money," never the intent of a deduction. The line item itself stays the
        /// true, unfloored -1500 — only the finalized total is floored, so the detail an admin
        /// or teacher can audit still shows the real math.
        /// </summary>
        [Fact]
        public async Task Payout_Finalize_FloorsAHeavyNoShowPenaltyAtZero_NotNegative()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var payouts = CreatePayoutService();
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1000,
                TeacherNoShowPenaltyPercent = 150,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            await CreateSessionService().MarkNoShowAsync(
                session.Id, new MarkNoShowRequest { Party = NoShowParty.Teacher });

            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.Equal(-67500m, item.Amount); // the raw, honest line-item deduction (1000/min * 45 min * 150%)

            var payout = await _db.Context.Payouts.AsNoTracking().FirstAsync();
            var finalized = await payouts.FinalizeAsync(payout.Id);

            Assert.Equal(0m, finalized.TotalAmount); // floored, never emailed as a debt
        }

        [Fact]
        public async Task DefaultRateCard_PaysTeachersWithoutOwnRates_AndTeacherRateOverridesIt()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 3);
            var payoutService = CreatePayoutService();

            // Only the centre-wide default card exists (TeacherProfileId = null)
            await payoutService.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = null,
                RatePerMinute = 800,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            await CreateSessionService().CompleteAsync(session.Id);
            var defaultPaid = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.Equal(PayoutItemType.SessionEarning, defaultPaid.Type);
            Assert.Equal(36000m, defaultPaid.Amount); // paid from the default card (800/min * 45 min)

            // The teacher's own rate takes precedence over the default from then on
            await payoutService.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1200,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            var secondStart = session.ScheduledStartAtUtc.AddDays(1);
            var second = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = session.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = secondStart,
                ScheduledEndAtUtc = secondStart.AddMinutes(45),
            };
            _db.Context.ClassSessions.Add(second);
            await _db.Context.SaveChangesAsync();

            await CreateSessionService().CompleteAsync(second.Id);
            var overridden = _db.Context.PayoutItems.Single(i => i.ClassSessionId == second.Id);
            Assert.Equal(54000m, overridden.Amount); // 1200/min * 45 min
        }

        [Fact]
        public async Task CompleteSession_RollsPayoutForward_WhenCurrentAndNextMonthAreBothAlreadyFinalized()
        {
            // Finance can finalize payroll before every session for the month is actually
            // done. This must never permanently block completing a late session — it used to
            // throw here when BOTH the session's own month and the next one were finalized.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var period = new DateTime(session.ScheduledStartAtUtc.Year, session.ScheduledStartAtUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var next = period.AddMonths(1);
            _db.Context.Payouts.AddRange(
                new Payout { TeacherProfileId = session.TeacherProfileId, PeriodYear = period.Year, PeriodMonth = period.Month, Status = PayoutStatus.Finalized },
                new Payout { TeacherProfileId = session.TeacherProfileId, PeriodYear = next.Year, PeriodMonth = next.Month, Status = PayoutStatus.Finalized });
            await _db.Context.SaveChangesAsync();

            var completed = await CreateSessionService().CompleteAsync(session.Id); // must not throw

            Assert.Equal(SessionStatus.Completed, completed.Status);
            var item = await _db.Context.PayoutItems.Include(i => i.Payout).FirstAsync(i => i.ClassSessionId == session.Id);
            var rolledTo = period.AddMonths(2);
            Assert.Equal(rolledTo.Year, item.Payout.PeriodYear);
            Assert.Equal(rolledTo.Month, item.Payout.PeriodMonth);
            Assert.Equal(PayoutStatus.Pending, item.Payout.Status); // the new period, still open
        }

        [Fact]
        public async Task SubmitLeave_ShortlyBeforeClass_IsAllowed_NoMinimumNotice()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            // A class starting in 2 hours — the old 6-hour minimum notice no longer applies.
            var soon = DateTime.UtcNow.AddHours(2);
            _db.Context.ClassSessions.Add(new ClassSession
            {
                BatchId = (await _db.Context.Batches.FirstAsync()).Id,
                TeacherProfileId = teacher.Id,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = soon,
                ScheduledEndAtUtc = soon.AddMinutes(45),
            });
            await _db.Context.SaveChangesAsync();

            var leave = await CreateAcademicOpsService().SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = soon.AddMinutes(-30),
                EndAtUtc = soon.AddHours(1),
                Reason = "Sick",
            });
            Assert.Equal(LeaveStatus.Pending, leave.Status);
        }

        [Fact]
        public async Task SubmitLeave_BeyondSixHours_Succeeds_AndAdminCanReject()
        {
            var (_, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var ops = CreateAcademicOpsService();

            // Leave well beyond the 6-hour cutoff and clear of any class.
            var leave = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = DateTime.UtcNow.AddDays(10),
                EndAtUtc = DateTime.UtcNow.AddDays(10).AddHours(2),
                Reason = "Family event",
            });
            Assert.Equal(LeaveStatus.Pending, leave.Status);

            // Simulate a fresh request/scope so the review re-loads cleanly (per-request context in prod).
            _db.Context.ChangeTracker.Clear();

            var reviewed = await ops.ReviewLeaveAsync(leave.Id, new ReviewLeaveRequest { Approve = false, ReviewNote = "Clash" });
            Assert.Equal(LeaveStatus.Rejected, reviewed.Status);
        }

        [Fact]
        public async Task SubmitLeave_OverlappingExistingPendingOrApproved_IsRejected()
        {
            var (_, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var ops = CreateAcademicOpsService();

            var start = DateTime.UtcNow.AddDays(10);
            var first = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = start,
                EndAtUtc = start.AddHours(2),
                Reason = "First",
            });
            Assert.Equal(LeaveStatus.Pending, first.Status);

            // Overlaps only partially (starts an hour into the first request's window) --
            // still a conflict, not just an exact-match duplicate.
            var ex = await Assert.ThrowsAsync<ConflictException>(() =>
                ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
                {
                    StartAtUtc = start.AddHours(1),
                    EndAtUtc = start.AddHours(3),
                    Reason = "Second, overlapping",
                }));
            Assert.Contains("already have a pending leave request", ex.Message);

            // Approve the first -- still blocks a new overlapping request the same way.
            _db.Context.ChangeTracker.Clear();
            await ops.ReviewLeaveAsync(first.Id, new ReviewLeaveRequest { Approve = true });
            _db.Context.ChangeTracker.Clear();
            await Assert.ThrowsAsync<ConflictException>(() =>
                ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
                {
                    StartAtUtc = start.AddHours(1),
                    EndAtUtc = start.AddHours(3),
                    Reason = "Third, overlapping the now-approved one",
                }));
        }

        [Fact]
        public async Task SubmitLeave_SameWindowAsRejectedOrCancelled_Succeeds()
        {
            var (_, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var ops = CreateAcademicOpsService();
            var start = DateTime.UtcNow.AddDays(10);

            var rejected = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = start,
                EndAtUtc = start.AddHours(2),
                Reason = "First",
            });
            _db.Context.ChangeTracker.Clear();
            await ops.ReviewLeaveAsync(rejected.Id, new ReviewLeaveRequest { Approve = false, ReviewNote = "No" });

            // Rejected no longer "holds" the window -- the same time can be re-requested.
            _db.Context.ChangeTracker.Clear();
            var resubmitted = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = start,
                EndAtUtc = start.AddHours(2),
                Reason = "Trying again",
            });
            Assert.Equal(LeaveStatus.Pending, resubmitted.Status);

            // Cancel that one too -- also no longer holds the window.
            _db.Context.ChangeTracker.Clear();
            await ops.CancelLeaveAsync(teacher.UserId, resubmitted.Id);
            _db.Context.ChangeTracker.Clear();
            var thirdTry = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = start,
                EndAtUtc = start.AddHours(2),
                Reason = "Third time's the charm",
            });
            Assert.Equal(LeaveStatus.Pending, thirdTry.Status);
        }

        [Fact]
        public async Task CancelLeave_OwnPendingRequest_Succeeds()
        {
            var (_, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var ops = CreateAcademicOpsService();
            var leave = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = DateTime.UtcNow.AddDays(10),
                EndAtUtc = DateTime.UtcNow.AddDays(10).AddHours(2),
                Reason = "Changed my mind later",
            });

            _db.Context.ChangeTracker.Clear();
            await ops.CancelLeaveAsync(teacher.UserId, leave.Id);

            var stored = await _db.Context.LeaveRequests.FindAsync(leave.Id);
            Assert.Equal(LeaveStatus.Cancelled, stored!.Status);
        }

        [Fact]
        public async Task CancelLeave_AlreadyReviewed_Throws()
        {
            var (_, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var ops = CreateAcademicOpsService();
            var leave = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = DateTime.UtcNow.AddDays(10),
                EndAtUtc = DateTime.UtcNow.AddDays(10).AddHours(2),
                Reason = "x",
            });
            _db.Context.ChangeTracker.Clear();
            await ops.ReviewLeaveAsync(leave.Id, new ReviewLeaveRequest { Approve = true });

            _db.Context.ChangeTracker.Clear();
            await Assert.ThrowsAsync<DomainValidationException>(() => ops.CancelLeaveAsync(teacher.UserId, leave.Id));
        }

        [Fact]
        public async Task CancelLeave_AnotherTeachersRequest_ThrowsNotFound()
        {
            var (_, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var owner = await _db.Context.TeacherProfiles.FirstAsync();
            var ops = CreateAcademicOpsService();
            var leave = await ops.SubmitLeaveAsync(owner.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = DateTime.UtcNow.AddDays(10),
                EndAtUtc = DateTime.UtcNow.AddDays(10).AddHours(2),
                Reason = "x",
            });

            _db.Context.ChangeTracker.Clear();
            var otherTeacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.TeacherProfiles.Add(new TeacherProfile { UserId = otherTeacherUser.Id });
            await _db.Context.SaveChangesAsync();

            _db.Context.ChangeTracker.Clear();
            await Assert.ThrowsAsync<NotFoundException>(() => ops.CancelLeaveAsync(otherTeacherUser.Id, leave.Id));
        }

        /// <summary>Seeds one teacher with `count` scheduled sessions, all safely beyond the
        /// 6-hour leave cutoff, for the class-wise leave tests below.</summary>
        private async Task<(TeacherProfile Teacher, List<ClassSession> Sessions)> SeedTeacherWithSessionsAsync(int count)
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: count, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync(t => t.Id == batch.TeacherProfileId);
            var baseStart = DateTime.UtcNow.AddDays(10).Date.AddHours(9); // well beyond the 6-hour cutoff
            var sessions = new List<ClassSession>();
            for (var i = 0; i < count; i++)
            {
                var start = baseStart.AddHours(i);
                var session = new ClassSession
                {
                    BatchId = batch.Id,
                    TeacherProfileId = teacher.Id,
                    Status = SessionStatus.Scheduled,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                };
                _db.Context.ClassSessions.Add(session);
                sessions.Add(session);
            }
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = teacher.UserId;
            return (teacher, sessions);
        }

        [Fact]
        public async Task ClassWiseLeave_AutoApproves_AndCancelsExactlyThePickedSessions_WhenWithinAllowance()
        {
            var (teacher, sessions) = await SeedTeacherWithSessionsAsync(count: 3);
            var ops = CreateAcademicOpsService();

            await ops.SetLeaveAllowanceAsync(new SaveLeaveAllowanceRequest { TeacherProfileId = teacher.Id, MonthlyAllowance = 2 });
            _db.Context.ChangeTracker.Clear();

            var leave = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                SessionIds = new List<Guid> { sessions[0].Id, sessions[1].Id },
                Reason = "Two of my three classes today",
            });

            Assert.True(leave.IsClassWise);
            Assert.Equal(LeaveStatus.Approved, leave.Status);
            Assert.Equal(2, leave.AffectedSessionCount);
            Assert.Equal(2, leave.Sessions.Count);

            _db.Context.ChangeTracker.Clear();
            var refreshed = await _db.Context.ClassSessions.ToListAsync();
            Assert.Equal(SessionStatus.Cancelled, refreshed.Single(s => s.Id == sessions[0].Id).Status);
            Assert.Equal(SessionStatus.Cancelled, refreshed.Single(s => s.Id == sessions[1].Id).Status);
            // The third class was never picked -- must stay untouched, proving cancellation
            // targets exactly the selected sessions rather than sweeping a whole time window.
            Assert.Equal(SessionStatus.Scheduled, refreshed.Single(s => s.Id == sessions[2].Id).Status);
        }

        [Fact]
        public async Task ClassWiseLeave_FallsBackToPendingReview_WhenExceedingTheMonthlyAllowance()
        {
            var (teacher, sessions) = await SeedTeacherWithSessionsAsync(count: 2);
            var ops = CreateAcademicOpsService();

            await ops.SetLeaveAllowanceAsync(new SaveLeaveAllowanceRequest { TeacherProfileId = teacher.Id, MonthlyAllowance = 1 });
            _db.Context.ChangeTracker.Clear();

            var leave = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                SessionIds = sessions.Select(s => s.Id).ToList(),
                Reason = "Both of my two classes today",
            });

            // 2 requested > 1 allowed -- not auto-approved, but not blocked either.
            Assert.True(leave.IsClassWise);
            Assert.Equal(LeaveStatus.Pending, leave.Status);
            Assert.Equal(2, leave.AffectedSessionCount);

            _db.Context.ChangeTracker.Clear();
            var beforeApproval = await _db.Context.ClassSessions.ToListAsync();
            Assert.All(beforeApproval, s => Assert.Equal(SessionStatus.Scheduled, s.Status));

            _db.Context.ChangeTracker.Clear();
            var reviewed = await ops.ReviewLeaveAsync(leave.Id, new ReviewLeaveRequest { Approve = true });
            Assert.Equal(LeaveStatus.Approved, reviewed.Status);
            Assert.Equal(2, reviewed.AffectedSessionCount);

            _db.Context.ChangeTracker.Clear();
            var afterApproval = await _db.Context.ClassSessions.ToListAsync();
            Assert.All(afterApproval, s => Assert.Equal(SessionStatus.Cancelled, s.Status));
        }

        [Fact]
        public async Task ClassWiseLeave_UsesDefaultAllowance_WhenTeacherHasNoOverrideOfHerOwn()
        {
            var (teacher, sessions) = await SeedTeacherWithSessionsAsync(count: 1);
            var ops = CreateAcademicOpsService();

            // No per-teacher row -- only the centre-wide default (null TeacherProfileId).
            await ops.SetLeaveAllowanceAsync(new SaveLeaveAllowanceRequest { TeacherProfileId = null, MonthlyAllowance = 5 });
            _db.Context.ChangeTracker.Clear();

            var status = await ops.GetMyLeaveAllowanceStatusAsync(teacher.UserId);
            Assert.Equal(5, status.MonthlyAllowance);
            Assert.Equal(0, status.UsedThisMonth);
            Assert.Equal(5, status.Remaining);

            var leave = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                SessionIds = new List<Guid> { sessions[0].Id },
                Reason = "One class",
            });
            Assert.Equal(LeaveStatus.Approved, leave.Status);
        }

        [Fact]
        public async Task ClassWiseLeave_RejectsASessionThatIsNotHerOwn()
        {
            var (_, otherSessions) = await SeedTeacherWithSessionsAsync(count: 1);
            var (teacher, _) = await SeedTeacherWithSessionsAsync(count: 1);
            var ops = CreateAcademicOpsService();

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
                {
                    SessionIds = new List<Guid> { otherSessions[0].Id },
                    Reason = "Not mine",
                }));
        }

        [Fact]
        public async Task ClassWiseLeave_ShortlyBeforeClass_IsAllowed_NoMinimumNotice()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync(t => t.Id == batch.TeacherProfileId);
            var soon = DateTime.UtcNow.AddHours(2);
            var session = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = teacher.Id,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = soon,
                ScheduledEndAtUtc = soon.AddMinutes(45),
            };
            _db.Context.ClassSessions.Add(session);
            await _db.Context.SaveChangesAsync();

            // No minimum notice any more (the old 6-hour rule was removed): a class starting in
            // two hours can still be picked for leave.
            var leave = await CreateAcademicOpsService().SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                SessionIds = new List<Guid> { session.Id },
                Reason = "Unwell",
            });
            Assert.NotEqual(Guid.Empty, leave.Id);
        }

        [Fact]
        public async Task ClassWiseLeave_RejectsASessionAlreadyCoveredByAnotherPendingRequest()
        {
            var (teacher, sessions) = await SeedTeacherWithSessionsAsync(count: 1);
            var ops = CreateAcademicOpsService();

            // No allowance configured -- default is 0, so this lands Pending, still "holding"
            // the session for the duplicate check below.
            var first = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                SessionIds = new List<Guid> { sessions[0].Id },
                Reason = "First",
            });
            Assert.Equal(LeaveStatus.Pending, first.Status);

            _db.Context.ChangeTracker.Clear();
            var ex = await Assert.ThrowsAsync<ConflictException>(() =>
                ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
                {
                    SessionIds = new List<Guid> { sessions[0].Id },
                    Reason = "Second, same class",
                }));
            Assert.Contains("already has a pending or approved leave request", ex.Message);
        }

        [Fact]
        public async Task SubmitLeaveAsync_RejectsBothAWindowAndSpecificSessions_AndRejectsNeither()
        {
            var (teacher, sessions) = await SeedTeacherWithSessionsAsync(count: 1);
            var ops = CreateAcademicOpsService();
            var start = DateTime.UtcNow.AddDays(10);

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
                {
                    StartAtUtc = start,
                    EndAtUtc = start.AddHours(1),
                    SessionIds = new List<Guid> { sessions[0].Id },
                    Reason = "Both given",
                }));

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest { Reason = "Neither given" }));
        }

        [Fact]
        public async Task SetLeaveAllowanceAsync_RejectsANegativeAllowance()
        {
            var ops = CreateAcademicOpsService();
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                ops.SetLeaveAllowanceAsync(new SaveLeaveAllowanceRequest { MonthlyAllowance = -1 }));
        }

        [Fact]
        public async Task SetLeaveAllowanceAsync_PerTeacherOverride_WinsOverTheDefault()
        {
            var (teacher, _) = await SeedTeacherWithSessionsAsync(count: 1);
            var ops = CreateAcademicOpsService();

            await ops.SetLeaveAllowanceAsync(new SaveLeaveAllowanceRequest { TeacherProfileId = null, MonthlyAllowance = 2 });
            await ops.SetLeaveAllowanceAsync(new SaveLeaveAllowanceRequest { TeacherProfileId = teacher.Id, MonthlyAllowance = 7 });
            _db.Context.ChangeTracker.Clear();

            var status = await ops.GetMyLeaveAllowanceStatusAsync(teacher.UserId);
            Assert.Equal(7, status.MonthlyAllowance);

            var allowances = await ops.ListLeaveAllowancesAsync();
            Assert.Equal(2, allowances.Count);
            Assert.Contains(allowances, a => a.TeacherProfileId == null && a.MonthlyAllowance == 2 && a.TeacherName == "All teachers (default)");
            Assert.Contains(allowances, a => a.TeacherProfileId == teacher.Id && a.MonthlyAllowance == 7);
        }

        [Fact]
        public async Task CaptureAttendance_Rejoin_UpdatesRow_NeverDuplicates()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var ops = CreateAcademicOpsService();

            await ops.CaptureAttendanceAsync(session.Id, new CaptureAttendanceRequest
            {
                Entries = [new AttendanceEntryDto { TeacherProfileId = teacher.Id, Status = AttendanceStatus.Present }],
            });
            // A network drop + rejoin sends the same participant again.
            await ops.CaptureAttendanceAsync(session.Id, new CaptureAttendanceRequest
            {
                Entries = [new AttendanceEntryDto { TeacherProfileId = teacher.Id, Status = AttendanceStatus.Late }],
            });

            var rows = _db.Context.SessionAttendances.Where(a => a.ClassSessionId == session.Id).ToList();
            Assert.Single(rows);
            Assert.Equal(AttendanceStatus.Late, rows[0].Status);
        }

        [Fact]
        public async Task CaptureAttendance_RejectsEntryWithBothChildAndTeacher()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateAcademicOpsService().CaptureAttendanceAsync(session.Id, new CaptureAttendanceRequest
                {
                    Entries = [new AttendanceEntryDto { ChildId = Guid.NewGuid(), TeacherProfileId = teacher.Id, Status = AttendanceStatus.Present }],
                }));
        }

        [Fact]
        public async Task CaptureJoinAttendance_Teacher_RecordsPresentAgainstOwnTeacherProfile()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherProfile = await _db.Context.TeacherProfiles.FindAsync(session.TeacherProfileId);

            await CreateAcademicOpsService().CaptureJoinAttendanceAsync(session.Id, teacherProfile!.UserId);

            var row = Assert.Single(_db.Context.SessionAttendances.Where(a => a.ClassSessionId == session.Id));
            Assert.Equal(teacherProfile.Id, row.TeacherProfileId);
            Assert.Equal(AttendanceStatus.Present, row.Status);
        }

        [Fact]
        public async Task StudentAttendance_RecordsLeaveTime_AndARejoinKeepsTheFirstJoin()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync("leave-parent@test.com", "x", UserRole.Parent);
            var child = new Child { ParentProfile = new ParentProfile { UserId = parentUser.Id }, FirstName = "Asha", LastName = "Student" };
            _db.Context.Add(new BatchEnrollment { Batch = batch, Child = child, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            var ops = CreateAcademicOpsService();
            SessionAttendance Row() => _db.Context.SessionAttendances.AsNoTracking().Single(a => a.ClassSessionId == session.Id && a.ChildId == child.Id);

            await ops.CaptureJoinAttendanceAsync(session.Id, parentUser.Id);
            var firstJoin = Row().JoinedAtUtc;
            await ops.CaptureLeaveAttendanceAsync(session.Id, parentUser.Id);
            Assert.NotNull(Row().LeftAtUtc);

            await ops.CaptureJoinAttendanceAsync(session.Id, parentUser.Id);
            Assert.Null(Row().LeftAtUtc);
            Assert.Equal(firstJoin, Row().JoinedAtUtc);
        }

        /// <summary>
        /// Caught by reasoning through "what if the teacher's network drops mid-class": SignalR's
        /// automatic reconnect calls JoinSession again after a brief drop, which used to
        /// overwrite JoinedAtUtc with the reconnect time while leaving the disconnect's LeftAtUtc
        /// stale -- producing a leave time BEFORE the join time and a negative "attended minutes"
        /// that falsely flagged a teacher who taught almost the whole class for review, purely
        /// because of a network blip. A rejoin must keep the original join time and clear the
        /// now-stale leave time instead.
        /// </summary>
        [Fact]
        public async Task CaptureJoinAttendance_TeacherRejoinAfterDrop_KeepsOriginalJoinTime_AndClearsStaleLeave()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherProfile = await _db.Context.TeacherProfiles.FindAsync(session.TeacherProfileId);
            var ops = CreateAcademicOpsService();

            await ops.CaptureJoinAttendanceAsync(session.Id, teacherProfile!.UserId);
            var originalJoin = _db.Context.SessionAttendances.Single(a => a.ClassSessionId == session.Id).JoinedAtUtc;

            // Network drop: ClassroomHub.OnDisconnectedAsync writes a real leave time.
            await ops.CaptureLeaveAttendanceAsync(session.Id, teacherProfile.UserId);
            Assert.NotNull(_db.Context.SessionAttendances.AsNoTracking().Single(a => a.ClassSessionId == session.Id).LeftAtUtc);

            // Automatic reconnect: SignalR calls JoinSession again for the same class.
            await ops.CaptureJoinAttendanceAsync(session.Id, teacherProfile.UserId);

            var row = _db.Context.SessionAttendances.AsNoTracking().Single(a => a.ClassSessionId == session.Id);
            Assert.Equal(originalJoin, row.JoinedAtUtc); // not bumped forward by the reconnect
            Assert.Null(row.LeftAtUtc); // no longer looks like they've left
        }

        [Fact]
        public async Task CaptureJoinAttendance_ParentWithEnrolledChild_RecordsPresentAgainstThatChild()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id });
            await _db.Context.SaveChangesAsync();

            await CreateAcademicOpsService().CaptureJoinAttendanceAsync(session.Id, parentUser.Id);

            var row = Assert.Single(_db.Context.SessionAttendances.Where(a => a.ClassSessionId == session.Id));
            Assert.Equal(child.Id, row.ChildId);
            Assert.Equal(AttendanceStatus.Present, row.Status);
        }

        [Fact]
        public async Task CaptureJoinAttendance_ParentWithoutEnrolledChildInThisBatch_RecordsNothing()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync($"p2-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "Two" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            // Deliberately no BatchEnrollment for this child in this session's batch.

            await CreateAcademicOpsService().CaptureJoinAttendanceAsync(session.Id, parentUser.Id);

            Assert.Empty(_db.Context.SessionAttendances.Where(a => a.ClassSessionId == session.Id));
        }

        [Fact]
        public async Task CaptureJoinAttendance_UnrelatedTeacher_RecordsNothing_AndNeverThrows()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var otherTeacherUser = await _db.SeedUserAsync($"t2-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.TeacherProfiles.Add(new TeacherProfile { UserId = otherTeacherUser.Id });
            await _db.Context.SaveChangesAsync();

            // A teacher who isn't assigned to this session resolves a TeacherProfile, but it
            // doesn't match session.TeacherProfileId, so the entry is never built — and even if
            // it somehow were, CaptureAttendanceCoreAsync has no ownership check to catch it, so
            // this also proves the ownership filtering lives in CaptureJoinAttendanceAsync itself.
            await CreateAcademicOpsService().CaptureJoinAttendanceAsync(session.Id, otherTeacherUser.Id);

            Assert.Empty(_db.Context.SessionAttendances.Where(a => a.ClassSessionId == session.Id));
        }

        /// <summary>Seeds a Demo (no batch) session + its DemoBooking, mirroring how the store
        /// flow and admission team create one — used by the demo-join tests below.</summary>
        /// <summary>
        /// Client requirement: a demo is visible only to the Admission Counselor or Relationship
        /// Manager who scheduled it — on the demo list AND on every class list (Sessions, Calendar,
        /// dashboards). The RM check used to compare RoleDefinition.Name against the preset's
        /// DisplayName ("Parent Relationship Manager"), so it never matched and RMs saw every demo.
        /// </summary>
        [Fact]
        public async Task Demos_AreVisibleOnlyToTheCounselorOrRmWhoScheduledThem()
        {
            var rmRole = await _db.Context.RoleDefinitions.FirstOrDefaultAsync(r => r.Name == DemoOwnershipScope.RelationshipManagerRoleName);
            if (rmRole is null)
            {
                rmRole = new domain.Entities.Users.RoleDefinition { Name = DemoOwnershipScope.RelationshipManagerRoleName, DisplayName = "Parent Relationship Manager", DefaultRoute = "/subadmin" };
                _db.Context.RoleDefinitions.Add(rmRole);
            }
            var counselorA = await _db.SeedUserAsync($"ac-a-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var counselorB = await _db.SeedUserAsync($"ac-b-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            rm.RoleDefinitionId = rmRole.Id;
            var admin = await _db.SeedUserAsync($"adm-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            await _db.Context.SaveChangesAsync();

            _db.CurrentUser.UserId = counselorA.Id;
            var (demoA, bookingA) = await SeedDemoSessionAsync($"lead-a-{Guid.NewGuid():N}@test.com");
            _db.CurrentUser.UserId = rm.Id;
            var (demoR, bookingR) = await SeedDemoSessionAsync($"lead-r-{Guid.NewGuid():N}@test.com");
            var (_, _, regular) = await SeedBatchWithSessionAsync(totalSessions: 1);

            var from = DateTime.UtcNow.AddDays(-1);
            var to = DateTime.UtcNow.AddDays(3);
            async Task<(List<Guid> Demos, List<Guid> Sessions)> SeenBy(Guid userId)
            {
                _db.CurrentUser.UserId = userId;
                var demoService = new DemoBookingService(_db.UnitOfWork, _auditLog, _emailSender, _emailTemplates, new FakeCrmNotifier(), new FakeJitsiTokenService(), _notifications, CreateUserService(), CreateSessionService(), new ConfigurationBuilder().Build(), NullLogger<DemoBookingService>.Instance, _db.CurrentUser);
                var demos = (await demoService.ListAsync(null)).Select(d => d.Id).ToList();
                var sessions = (await CreateSessionService().ListAsync(from, to, null, null)).Select(s => s.Id).ToList();
                return (demos, sessions);
            }

            var a = await SeenBy(counselorA.Id);
            Assert.Contains(bookingA.Id, a.Demos);
            Assert.DoesNotContain(bookingR.Id, a.Demos);
            Assert.Contains(demoA.Id, a.Sessions);
            Assert.DoesNotContain(demoR.Id, a.Sessions);
            Assert.Contains(regular.Id, a.Sessions); // regular classes stay visible to the team

            var r = await SeenBy(rm.Id);
            Assert.Contains(bookingR.Id, r.Demos);
            Assert.DoesNotContain(bookingA.Id, r.Demos);
            Assert.Contains(demoR.Id, r.Sessions);
            Assert.DoesNotContain(demoA.Id, r.Sessions);

            var b = await SeenBy(counselorB.Id);
            Assert.DoesNotContain(bookingA.Id, b.Demos);
            Assert.DoesNotContain(demoA.Id, b.Sessions);

            var all = await SeenBy(admin.Id);
            Assert.Contains(bookingA.Id, all.Demos);
            Assert.Contains(bookingR.Id, all.Demos);
            Assert.Contains(demoA.Id, all.Sessions);
            Assert.Contains(demoR.Id, all.Sessions);
        }

        private async Task<(ClassSession Session, DemoBooking Booking)> SeedDemoSessionAsync(
            string parentEmail, string? participantEmail = null, DateTime? startAtUtc = null)
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoStart = startAtUtc ?? DateTime.UtcNow.AddDays(1);
            var session = new ClassSession
            {
                BatchId = null,
                TeacherProfile = teacher,
                Type = SessionType.Demo,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = demoStart,
                ScheduledEndAtUtc = demoStart.AddMinutes(30),
            };
            _db.Context.ClassSessions.Add(session);

            var booking = new DemoBooking
            {
                ClassSession = session,
                ParentName = "Lead Parent",
                ParentEmail = parentEmail,
                ChildName = "Prospective Kid",
            };
            if (participantEmail is not null)
            {
                booking.Participants.Add(new DemoParticipant { Name = "Invited Guardian", Email = participantEmail });
            }
            _db.Context.DemoBookings.Add(booking);
            await _db.Context.SaveChangesAsync();

            _db.CurrentUser.UserId = teacherUser.Id;
            return (session, booking);
        }

        [Fact]
        public async Task CaptureJoinAttendance_ParentOnDemoSession_PrimaryContactEmailMatch_SetsParentJoinedAtUtc()
        {
            // Regression: a demo lead has no Child/BatchEnrollment row, so the regular
            // batch-based capture branch had nothing to do for a demo session — this parent's
            // join was silently dropped even though they are a registered, signed-in account.
            var parentEmail = $"lead-{Guid.NewGuid():N}@test.com";
            var (session, booking) = await SeedDemoSessionAsync(parentEmail);
            var parentUser = await _db.SeedUserAsync(parentEmail, "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });
            await _db.Context.SaveChangesAsync();

            await CreateAcademicOpsService().CaptureJoinAttendanceAsync(session.Id, parentUser.Id);

            var reloaded = await _db.Context.DemoBookings.FindAsync(booking.Id);
            Assert.NotNull(reloaded!.ParentJoinedAtUtc);
            // No SessionAttendance row is created (there is no Child to attach it to) —
            // the demo join is tracked entirely on the booking itself.
            Assert.Empty(_db.Context.SessionAttendances.Where(a => a.ClassSessionId == session.Id));
        }

        [Fact]
        public async Task CaptureJoinAttendance_ParentOnDemoSession_InvitedParticipantEmailMatch_SetsHasJoined()
        {
            var primaryEmail = $"lead-{Guid.NewGuid():N}@test.com";
            var participantEmail = $"guardian-{Guid.NewGuid():N}@test.com";
            var (session, booking) = await SeedDemoSessionAsync(primaryEmail, participantEmail);
            var participantUser = await _db.SeedUserAsync(participantEmail, "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = participantUser.Id });
            await _db.Context.SaveChangesAsync();

            await CreateAcademicOpsService().CaptureJoinAttendanceAsync(session.Id, participantUser.Id);

            var reloaded = await _db.Context.DemoBookings.Include(b => b.Participants).FirstAsync(b => b.Id == booking.Id);
            Assert.Null(reloaded.ParentJoinedAtUtc); // primary contact never joined
            Assert.True(Assert.Single(reloaded.Participants).HasJoined);
        }

        [Fact]
        public async Task CaptureJoinAttendance_ParentOnDemoSession_NoMatchingEmail_RecordsNothing_AndNeverThrows()
        {
            var (session, booking) = await SeedDemoSessionAsync($"lead-{Guid.NewGuid():N}@test.com");
            var unrelatedParent = await _db.SeedUserAsync($"other-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = unrelatedParent.Id });
            await _db.Context.SaveChangesAsync();

            await CreateAcademicOpsService().CaptureJoinAttendanceAsync(session.Id, unrelatedParent.Id);

            Assert.Null((await _db.Context.DemoBookings.FindAsync(booking.Id))!.ParentJoinedAtUtc);
        }

        [Fact]
        public async Task MarkNoShow_MissedDemo_IsNotBookedAgainTheFollowingWeek()
        {
            // Client report (2026-10-09): a Friday 7 PM demo nobody held or cancelled came back
            // every Friday at the same time. A missed demo now stays a no-show, linked to its
            // booking, for the counselor to reschedule or cancel.
            var (session, booking) = await SeedDemoSessionAsync(
                $"lead-{Guid.NewGuid():N}@test.com", startAtUtc: DateTime.UtcNow.AddHours(-2));

            var result = await CreateSessionService().MarkNoShowAsync(
                session.Id, new MarkNoShowRequest { Party = NoShowParty.Student });

            Assert.Equal(session.Id, result.Id);
            Assert.Equal(SessionStatus.StudentNoShow, result.Status);
            Assert.False(await _db.Context.ClassSessions.AnyAsync(s => s.CarriedForwardFromSessionId == session.Id));
            Assert.Equal(session.Id, (await _db.Context.DemoBookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).ClassSessionId);
        }

        [Fact]
        public async Task MissedDemo_CanBeRescheduled_AndTheNewTimeStartsWithFreshJoinFlags()
        {
            var parentEmail = $"lead-{Guid.NewGuid():N}@test.com";
            var participantEmail = $"guardian-{Guid.NewGuid():N}@test.com";
            var (session, booking) = await SeedDemoSessionAsync(parentEmail, participantEmail, DateTime.UtcNow.AddHours(-2));

            // The family waited; the teacher never came. Those flags describe the missed time and
            // must not make the new demo look already attended.
            booking.ParentJoinedAtUtc = DateTime.UtcNow.AddHours(-2);
            booking.Participants.Single().HasJoined = true;
            await _db.Context.SaveChangesAsync();
            await CreateSessionService().MarkNoShowAsync(session.Id, new MarkNoShowRequest { Party = NoShowParty.Teacher });

            var newStart = DateTime.UtcNow.AddDays(2);
            var moved = await CreateDemoBookingService().RescheduleAsync(booking.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = newStart,
                ScheduledEndAtUtc = newStart.AddMinutes(30),
            });

            Assert.NotEqual(session.Id, moved.ClassSessionId);
            Assert.Equal(SessionStatus.Scheduled, moved.SessionStatus);
            Assert.Equal(SessionStatus.TeacherNoShow, (await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).Status);
            var reloaded = await _db.Context.DemoBookings.AsNoTracking().Include(b => b.Participants).SingleAsync(b => b.Id == booking.Id);
            Assert.Null(reloaded.ParentJoinedAtUtc);
            Assert.False(Assert.Single(reloaded.Participants).HasJoined);
        }

        [Fact]
        public async Task CancellingAMissedDemoNobodyJoined_AlsoCancelsItsClass()
        {
            // Cancelling after the demo's time used to leave its class Scheduled, so the no-show
            // job then picked it up (and, before, booked it again for the next week).
            var (session, booking) = await SeedDemoSessionAsync(
                $"lead-{Guid.NewGuid():N}@test.com", startAtUtc: DateTime.UtcNow.AddHours(-1));

            await CreateDemoBookingService().UpdateConversionStatusAsync(
                booking.Id, new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.NotInterested });

            Assert.Equal(SessionStatus.Cancelled, (await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).Status);
        }

        [Fact]
        public async Task CancellingAPastDemoSomeoneJoined_LeavesItsClassAlone()
        {
            var (session, booking) = await SeedDemoSessionAsync(
                $"lead-{Guid.NewGuid():N}@test.com", startAtUtc: DateTime.UtcNow.AddHours(-1));
            booking.ParentJoinedAtUtc = DateTime.UtcNow.AddHours(-1);
            await _db.Context.SaveChangesAsync();

            await CreateDemoBookingService().UpdateConversionStatusAsync(
                booking.Id, new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.NotInterested });

            Assert.Equal(SessionStatus.Scheduled, (await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).Status);
        }

        [Fact]
        public async Task FlagOrphanedDemoSessionAsync_AlertsAdmins_WithoutTouchingStatusOrPayout()
        {
            // A Demo session with no DemoBooking linked to it at all (as opposed to one that
            // exists but nobody joined) never had a student to begin with — flagging it a
            // no-show would falsely dock the teacher and hide the real data problem behind a
            // routine-looking no-show. This path must alert instead of touching status/payout.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            var session = new ClassSession
            {
                BatchId = null,
                TeacherProfile = teacher,
                Type = SessionType.Demo,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-1).AddMinutes(30),
            };
            _db.Context.ClassSessions.Add(session);
            await _db.Context.SaveChangesAsync();
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);

            await CreateSessionService().FlagOrphanedDemoSessionAsync(session.Id);

            Assert.Contains(_emailSender.Sent, m => m.To == admin.Email && m.Subject.Contains("no student booked"));
            var reloaded = await _db.Context.ClassSessions.FindAsync(session.Id);
            Assert.Equal(SessionStatus.Scheduled, reloaded!.Status); // untouched — not a no-show
            Assert.NotNull(reloaded.OrphanedDemoAlertSentAtUtc);
            Assert.Empty(_db.Context.PayoutItems.ToList()); // no financial side effect
        }

        [Fact]
        public async Task IsSessionParticipant_ParentOnDemoSession_MatchedByEmail_CanReachTheJitsiJoinEndpoint()
        {
            // The same email match gates the classroom hub's JoinSession/GetJitsiJoin path —
            // without it, a registered parent joining their own demo got "You do not have
            // access to this session" from the hub even though the raw Jitsi call still
            // connected (JitsiLive.tsx's route-state fallback), so the interactive layer
            // (and this attendance capture) never engaged at all.
            var parentEmail = $"lead-{Guid.NewGuid():N}@test.com";
            var (session, _) = await SeedDemoSessionAsync(parentEmail, startAtUtc: DateTime.UtcNow.AddMinutes(5));
            session.MeetingRoomId = "demo-room";
            var parentUser = await _db.SeedUserAsync(parentEmail, "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });
            await _db.Context.SaveChangesAsync();

            TeacherIsInClassroom(session.Id);
            var join = await CreateSessionService().GetJitsiJoinAsync(session.Id, parentUser.Id);
            Assert.Equal("demo-room", join.Room);
        }

        [Fact]
        public async Task GetJitsiJoin_ParentBeforeTheTeacherIsInTheClassroom_IsToldToWait()
        {
            var parentEmail = $"lead-{Guid.NewGuid():N}@test.com";
            var (session, _) = await SeedDemoSessionAsync(parentEmail, startAtUtc: DateTime.UtcNow.AddMinutes(5));
            session.MeetingRoomId = "gate-room";
            var parentUser = await _db.SeedUserAsync(parentEmail, "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<ConflictException>(() => CreateSessionService().GetJitsiJoinAsync(session.Id, parentUser.Id));

            TeacherIsInClassroom(session.Id);
            Assert.Equal("gate-room", (await CreateSessionService().GetJitsiJoinAsync(session.Id, parentUser.Id)).Room);
        }

        [Fact]
        public async Task IsSessionParticipant_ParentWithWithdrawnEnrollment_Rejected()
        {
            // Consistency/security fix: the participant gate used to admit ANY enrollment
            // status for this batch, while attendance capture already required Active — a
            // withdrawn parent could still get into the live room even though their join was
            // never going to be recorded as attendance.
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "Withdrawn" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id, Status = EnrollmentStatus.Withdrawn });
            await _db.Context.SaveChangesAsync();

            var isParticipant = await CreateSessionService().IsSessionParticipantAsync(session.Id, parentUser.Id);
            Assert.False(isParticipant);
        }

        [Fact]
        public async Task MarkNoShowSystemAsync_UnattendedClass_IsCompleted_NoMakeUp_AndSkipsTheOwnershipCheck()
        {
            // The background no-show detector has no signed-in caller to check — this is the
            // method it calls instead of the human-facing MarkNoShowAsync. Client policy: a class
            // the family neither cancelled nor joined is Completed, no make-up, teacher earns 0.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            _db.CurrentUser.UserId = null; // no "current user" at all, as in a background job

            var result = await CreateSessionService().MarkNoShowSystemAsync(
                session.Id, NoShowParty.Student, "Auto-detected: no student/parent joined.");

            Assert.Equal(SessionStatus.Completed, result.Status);
            var original = await _db.Context.ClassSessions.FindAsync(session.Id);
            Assert.Equal(SessionStatus.Completed, original!.Status);
            Assert.DoesNotContain(_db.Context.ClassSessions.ToList(), s => s.CarriedForwardFromSessionId == session.Id);
            Assert.Empty(_db.Context.PayoutItems.ToList());
        }

        [Fact]
        public async Task CreateQuizQuestion_RequiresExactlyOneCorrectOption()
        {
            var service = CreateQuizQuestionService();

            await Assert.ThrowsAsync<DomainValidationException>(() => service.CreateAsync(new SaveQuizQuestionRequest
            {
                DepartmentId = WellKnownDepartments.Phonics,
                Prompt = "Which letter is silent in 'knee'?",
                Options = [new() { Text = "K", IsCorrect = true }, new() { Text = "N", IsCorrect = true }],
            }));

            await Assert.ThrowsAsync<DomainValidationException>(() => service.CreateAsync(new SaveQuizQuestionRequest
            {
                DepartmentId = WellKnownDepartments.Phonics,
                Prompt = "Which letter is silent in 'knee'?",
                Options = [new() { Text = "K", IsCorrect = false }, new() { Text = "N", IsCorrect = false }],
            }));

            Assert.Empty(_db.Context.QuizQuestions.ToList());
        }

        [Fact]
        public async Task CreateQuizQuestion_WithCourseId_DerivesDepartmentFromTheCourse_IgnoringAMismatchedClientValue()
        {
            var (_, course, _) = await SeedBatchWithSessionAsync(totalSessions: 1); // course's real department is Phonics

            var question = await CreateQuizQuestionService().CreateAsync(new SaveQuizQuestionRequest
            {
                CourseId = course.Id,
                DepartmentId = WellKnownDepartments.Maths, // must be ignored/overridden, not trusted
                Prompt = "Which word rhymes with 'cat'?",
                Options = [new() { Text = "Hat", IsCorrect = true }, new() { Text = "Dog", IsCorrect = false }],
            });

            Assert.Equal(WellKnownDepartments.Phonics, question.DepartmentId);
            Assert.Equal(course.Id, question.CourseId);
        }

        [Fact]
        public async Task GetForSession_RegularBatchSession_ReturnsThisCoursesQuestionsBeforeDepartmentWideOnes_AndExcludesOtherCourses()
        {
            var (_, course, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var quizService = CreateQuizQuestionService();

            var departmentWide = await quizService.CreateAsync(new SaveQuizQuestionRequest
            {
                DepartmentId = WellKnownDepartments.Phonics,
                Prompt = "Department-wide question",
                DisplayOrder = 1,
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            });
            var courseSpecific = await quizService.CreateAsync(new SaveQuizQuestionRequest
            {
                CourseId = course.Id,
                Prompt = "Course-specific question",
                DisplayOrder = 1,
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            });
            // A different department's question must never leak into this session's set.
            await quizService.CreateAsync(new SaveQuizQuestionRequest
            {
                DepartmentId = WellKnownDepartments.Maths,
                Prompt = "Unrelated maths question",
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            });

            var resolved = await quizService.GetForSessionAsync(session.Id, _db.CurrentUser.UserId!.Value);

            Assert.Equal(2, resolved.Count);
            Assert.Equal(courseSpecific.Id, resolved[0].Id); // this course's own question first
            Assert.Equal(departmentWide.Id, resolved[1].Id);
        }

        [Fact]
        public async Task GetForSession_DemoSession_ReturnsOnlyDepartmentWideQuestions()
        {
            var (session, booking) = await SeedDemoSessionAsync($"lead-{Guid.NewGuid():N}@test.com");
            booking.DepartmentId = WellKnownDepartments.Phonics;
            await _db.Context.SaveChangesAsync();
            var demoTeacherUserId = _db.CurrentUser.UserId!.Value; // SeedBatchWithSessionAsync below reassigns this

            var quizService = CreateQuizQuestionService();
            var departmentWide = await quizService.CreateAsync(new SaveQuizQuestionRequest
            {
                DepartmentId = WellKnownDepartments.Phonics,
                Prompt = "Department-wide question",
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            });
            // A real course's own question must not leak into a demo (which has no course).
            var (_, course, _) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await quizService.CreateAsync(new SaveQuizQuestionRequest
            {
                CourseId = course.Id,
                Prompt = "Course-specific question",
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            });

            var resolved = await quizService.GetForSessionAsync(session.Id, demoTeacherUserId);

            var only = Assert.Single(resolved);
            Assert.Equal(departmentWide.Id, only.Id);
        }

        [Fact]
        public async Task GetForSession_RejectsNonParticipant()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await BecomeUnrelatedTeacherAsync();

            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateQuizQuestionService().GetForSessionAsync(session.Id, _db.CurrentUser.UserId!.Value));
        }

        [Fact]
        public async Task UpdateQuizQuestion_ReplacesTheOptionSetWholesale()
        {
            var question = await CreateQuizQuestionService().CreateAsync(new SaveQuizQuestionRequest
            {
                DepartmentId = WellKnownDepartments.Phonics,
                Prompt = "Original prompt",
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            });

            var updated = await CreateQuizQuestionService().UpdateAsync(question.Id, new SaveQuizQuestionRequest
            {
                DepartmentId = WellKnownDepartments.Phonics,
                Prompt = "Edited prompt",
                Options = [new() { Text = "X", IsCorrect = false }, new() { Text = "Y", IsCorrect = true }, new() { Text = "Z", IsCorrect = false }],
            });

            Assert.Equal("Edited prompt", updated.Prompt);
            Assert.Equal(3, updated.Options.Count);
            Assert.Equal(["X", "Y", "Z"], updated.Options.Select(o => o.Text));
            Assert.True(updated.Options.Single(o => o.Text == "Y").IsCorrect);
            // The old two-option set is gone, not left dangling alongside the new three.
            Assert.Equal(3, _db.Context.QuizQuestionOptions.Where(o => o.QuizQuestionId == question.Id).Count());
        }

        [Fact]
        public async Task DeleteQuizQuestion_SoftDeletes_AndNoLongerResolvesForSession()
        {
            var (_, course, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var quizService = CreateQuizQuestionService();
            var question = await quizService.CreateAsync(new SaveQuizQuestionRequest
            {
                CourseId = course.Id,
                Prompt = "Will be deleted",
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            });

            await quizService.DeleteAsync(question.Id);

            Assert.Empty(await quizService.GetForSessionAsync(session.Id, _db.CurrentUser.UserId!.Value));
            await Assert.ThrowsAsync<NotFoundException>(() => quizService.UpdateAsync(question.Id, new SaveQuizQuestionRequest
            {
                CourseId = course.Id,
                Prompt = "x",
                Options = [new() { Text = "A", IsCorrect = true }, new() { Text = "B", IsCorrect = false }],
            }));
        }

        private sealed class FakeDirectUploads : IDirectUploadStorage
        {
            public Dictionary<string, List<UploadedPart>> Stored { get; } = [];
            public List<string> Completed { get; } = [];
            public List<string> Aborted { get; } = [];

            public Task<DirectUploadSession> StartMultipartAsync(string originalFileName, string? contentType, CancellationToken cancellationToken = default)
            {
                var key = $"{Guid.NewGuid():N}{Path.GetExtension(originalFileName)}";
                Stored[key] = [];
                return Task.FromResult(new DirectUploadSession { Key = key, UploadId = "up-" + key, PartSizeBytes = 64L * 1024 * 1024 });
            }

            public IReadOnlyList<PresignedPart> GetPartUrls(string key, string uploadId, IEnumerable<int> partNumbers) =>
                partNumbers.Select(n => new PresignedPart { PartNumber = n, Url = $"https://store/{key}/{n}" }).ToList();

            public Task<long> CompleteMultipartAsync(string key, string uploadId, IReadOnlyList<UploadedPart> parts, CancellationToken cancellationToken = default)
            {
                Completed.Add(key);
                return Task.FromResult(parts.Count * 8L * 1024 * 1024);
            }

            public Task AbortMultipartAsync(string key, string uploadId, CancellationToken cancellationToken = default)
            {
                Aborted.Add(key);
                return Task.CompletedTask;
            }

            public Task<IReadOnlyList<UploadedPart>> ListPartsAsync(string key, string uploadId, CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<UploadedPart>>(Stored.TryGetValue(key, out var parts) ? parts : []);

            public string GetReadUrl(string key, TimeSpan validFor, string? contentType) => $"https://signed/{key}";
        }

        private SessionService CreateSessionService(IDirectUploadStorage uploads) =>
            new(_db.UnitOfWork, _auditLog, CreatePayoutService(), _notifications, _db.CurrentUser, new FakeJitsiTokenService(), CreateEventLogService(), new FakeTokenService(), _presence, uploads);

        [Fact]
        public async Task BrowserRecording_UploadsTracksAndSavesOnce()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var uploads = new FakeDirectUploads();
            var service = CreateSessionService(uploads);

            var (key, uploadId, _) = await service.StartBrowserRecordingAsync(session.Id, "video/mp4;codecs=avc1");
            Assert.EndsWith(".mp4", key);
            var urls = await service.BrowserRecordingPartUrlsAsync(session.Id, key, uploadId, [1]);
            Assert.Single(urls);

            var recording = await service.CompleteBrowserRecordingAsync(session.Id, key, uploadId, [(1, "\"e1\"")], 1800);
            Assert.Equal(key, (await _db.Context.SessionRecordings.FindAsync(recording.Id))!.StorageUrl);
            // Listed with a signed address, not the bare storage key.
            Assert.Equal($"https://signed/{key}", recording.StorageUrl);

            // A retry (or the browser's crash recovery) gets the same recording, not a second one.
            var again = await service.CompleteBrowserRecordingAsync(session.Id, key, uploadId, [(1, "\"e1\"")], 1800);
            Assert.Equal(recording.Id, again.Id);
            Assert.Single(uploads.Completed);
            Assert.Equal(1, await _db.Context.SessionRecordings.CountAsync(r => r.ClassSessionId == session.Id));
        }

        [Fact]
        public async Task BrowserRecording_RefusesAnUploadFromAnotherClass()
        {
            // Seeding makes the signed-in user the teacher of the class seeded last.
            var (_, _, other) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var service = CreateSessionService(new FakeDirectUploads());
            var (key, uploadId, _) = await service.StartBrowserRecordingAsync(session.Id, "video/webm");

            // Another class: refused (not their class, or not that class's upload).
            await Assert.ThrowsAnyAsync<Exception>(() => service.CompleteBrowserRecordingAsync(other.Id, key, uploadId, [(1, "e")], 10));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.CompleteBrowserRecordingAsync(session.Id, key, "wrong-upload", [(1, "e")], 10));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.StartBrowserRecordingAsync(session.Id, "application/zip"));
        }

        [Fact]
        public async Task BrowserRecording_StalledUploadIsSavedFromStoredParts()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var uploads = new FakeDirectUploads();
            var service = CreateSessionService(uploads);
            var (key, uploadId, _) = await service.StartBrowserRecordingAsync(session.Id, "video/mp4");
            var (emptyKey, _, _) = await service.StartBrowserRecordingAsync(session.Id, "video/mp4");
            // The browser crashed after parts 1-3 (part 5 arrived out of order and is ignored).
            uploads.Stored[key] = [new() { PartNumber = 1, ETag = "a" }, new() { PartNumber = 2, ETag = "b" }, new() { PartNumber = 3, ETag = "c" }, new() { PartNumber = 5, ETag = "e" }];
            var tracked = await _db.Context.BrowserRecordingUploads.ToListAsync();
            foreach (var t in tracked) t.LastActivityAtUtc = DateTime.UtcNow.AddHours(-2);
            tracked.Single(t => t.StorageKey == emptyKey).LastActivityAtUtc = DateTime.UtcNow.AddDays(-2);
            await _db.Context.SaveChangesAsync();

            Assert.Equal(1, await service.RecoverStalledBrowserRecordingsAsync(TimeSpan.FromMinutes(20)));
            var saved = await _db.Context.SessionRecordings.SingleAsync(r => r.ClassSessionId == session.Id);
            Assert.Equal(key, saved.StorageUrl);
            Assert.Equal(3 * 8L * 1024 * 1024, saved.FileSizeBytes);
            // An upload where nothing ever arrived is closed out after a day.
            Assert.Contains(emptyKey, uploads.Aborted);
            // Nothing left to recover.
            Assert.Equal(0, await service.RecoverStalledBrowserRecordingsAsync(TimeSpan.FromMinutes(20)));
        }

        [Fact]
        public async Task AddRecording_SetsFifteenDayParentExpiry()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);

            var recording = await CreateSessionService().AddRecordingAsync(session.Id, new RegisterRecordingRequest
            {
                StorageUrl = "https://cdn.test/rec.mp4",
                DurationSeconds = 2700,
            });

            var stored = await _db.Context.SessionRecordings.FindAsync(recording.Id);
            Assert.NotNull(stored!.ExpiresAtUtc);
            var days = (stored.ExpiresAtUtc!.Value - DateTime.UtcNow).TotalDays;
            Assert.InRange(days, 14.9, 15.1);
        }

        [Fact]
        public async Task ListAsync_MarksHasRecording_WhenAnActiveRecordingExists()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var sessionService = CreateSessionService();
            await sessionService.AddRecordingAsync(session.Id, new RegisterRecordingRequest
            {
                StorageUrl = "https://cdn.test/rec.mp4",
                DurationSeconds = 2700,
            });

            var listed = await sessionService.ListAsync(
                session.ScheduledStartAtUtc.AddDays(-1), session.ScheduledStartAtUtc.AddDays(1), null, null);
            var dto = Assert.Single(listed, d => d.Id == session.Id);

            Assert.True(dto.HasRecording);
            Assert.NotNull(dto.RecordingExpiresAtUtc);

            var single = await sessionService.GetAsync(session.Id);
            Assert.True(single.HasRecording);
            Assert.NotNull(single.RecordingExpiresAtUtc);
        }

        [Fact]
        public async Task ListAsync_DoesNotMarkHasRecording_WhenOnlyExpiredRecordingsExist()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            _db.Context.SessionRecordings.Add(new SessionRecording
            {
                ClassSessionId = session.Id,
                StorageUrl = "https://cdn.test/old.mp4",
                ExpiresAtUtc = DateTime.UtcNow.AddDays(-1),
            });
            await _db.Context.SaveChangesAsync();

            var listed = await CreateSessionService().ListAsync(
                session.ScheduledStartAtUtc.AddDays(-1), session.ScheduledStartAtUtc.AddDays(1), null, null);
            var dto = Assert.Single(listed, d => d.Id == session.Id);

            Assert.False(dto.HasRecording);
            Assert.Null(dto.RecordingExpiresAtUtc);
        }

        [Fact]
        public async Task GenerateInvoicePdf_UsesNotConfiguredPlaceholder_WhenNoInvoiceSettingsConfigured()
        {
            var (billing, invoice) = await SeedInvoiceAsync(amount: 1000);

            await billing.GenerateInvoicePdfAsync(invoice.Id);

            var request = _invoicePdfGenerator.LastRequest;
            Assert.NotNull(request);
            Assert.Equal("Not configured", request!.AccountNumber);
            Assert.Equal("Not configured", request.GstNumber);
            Assert.Equal("Not configured", request.SignatoryName);
        }

        [Fact]
        public async Task GenerateInvoicePdf_PopulatesSessionsAndFee_FromTheDirectlyLinkedCourse()
        {
            // The PDF's SESSIONS/FEE columns used to always render blank -- InvoicePdfData had
            // no fields for them at all. A course-linked invoice with no subscription at all
            // (no plan to prefer) should price them off that course.
            var (_, course, _) = await SeedBatchWithSessionAsync(totalSessions: 36, includeSession: false);
            var parentUser = await _db.SeedUserAsync($"inv-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoiceDto = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, CourseId = course.Id,
                Amount = 6500, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            await billing.GenerateInvoicePdfAsync(invoiceDto.Id);

            var request = _invoicePdfGenerator.LastRequest;
            Assert.NotNull(request);
            Assert.Equal(36, request!.Sessions);
            Assert.Equal(course.Price, request.Fee); // the course's own listed fee, not the invoice's Amount
            Assert.Equal(6500m, request.Amount); // Amount is what's actually charged -- can legitimately differ from Fee
        }

        [Fact]
        public async Task GenerateInvoicePdf_PopulatesSessionsAndFee_FromTheSubscriptionsPackagePlan_WhenNoCourseIsDirectlyLinked()
        {
            // Simplest subscription case: no CourseId at all on the invoice, so there's nothing
            // to prefer over -- SESSIONS/FEE come from the subscription's package plan,
            // SessionsIncluded and Price, not the plan's underlying course's own TotalSessions/
            // Price (a plan can legitimately include fewer sessions than the full course, e.g. a
            // trial or partial package). The more realistic "both linked" shape is covered next.
            var parentUser = await _db.SeedUserAsync($"inv-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One" };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Course", Type = CourseType.Group,
                DurationMinutes = 45, Price = 7500, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            var plan = new PackagePlan
            {
                Name = "Trial Pack", Course = course, BillingType = BillingType.Subscription,
                BillingCycle = BillingCycle.Monthly, Price = 2000, SessionsIncluded = 8,
            };
            var subscription = new Subscription
            {
                ParentProfile = parentProfile, Child = child, PackagePlan = plan,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            };
            _db.Context.AddRange(parentProfile, child, category, course, plan, subscription,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoiceDto = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, SubscriptionId = subscription.Id,
                Amount = 2000, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            await billing.GenerateInvoicePdfAsync(invoiceDto.Id);

            var request = _invoicePdfGenerator.LastRequest;
            Assert.NotNull(request);
            Assert.Equal(8, request!.Sessions); // the plan's own SessionsIncluded, not the course's TotalSessions (36)
            Assert.Equal(2000m, request.Fee); // the plan's own Price, not the course's Price (7500)
        }

        [Fact]
        public async Task GenerateInvoicePdf_PrefersTheSubscriptionsPlanOverTheCourse_WhenBothAreLinkedOnTheSameInvoice()
        {
            // The realistic shape, not just the "no course at all" fallback above: per
            // Invoice.CourseId's own doc comment, a subscription-driven invoice typically has
            // CourseId ALSO set (copied from the plan's course at creation time) -- so this is
            // what actually happens on a real subscription invoice, and is the case a
            // Course-first precedence would get wrong: that student's own plan (a discounted
            // or trial package, priced differently from the course's generic list price) must
            // still win over the course's own Price/TotalSessions.
            var parentUser = await _db.SeedUserAsync($"inv-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One" };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Course", Type = CourseType.Group,
                DurationMinutes = 45, Price = 7500, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            var plan = new PackagePlan
            {
                Name = "Discounted Pack", Course = course, BillingType = BillingType.Subscription,
                BillingCycle = BillingCycle.Monthly, Price = 6500, SessionsIncluded = 30,
            };
            var subscription = new Subscription
            {
                ParentProfile = parentProfile, Child = child, PackagePlan = plan,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            };
            _db.Context.AddRange(parentProfile, child, category, course, plan, subscription,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoiceDto = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics,
                SubscriptionId = subscription.Id, CourseId = course.Id, // both linked, as a real subscription invoice would be
                Amount = 6500, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            await billing.GenerateInvoicePdfAsync(invoiceDto.Id);

            var request = _invoicePdfGenerator.LastRequest;
            Assert.NotNull(request);
            Assert.Equal(30, request!.Sessions); // this parent's own plan (30), not the course's full total (36)
            Assert.Equal(6500m, request.Fee); // this parent's own plan price (6500), not the course's list price (7500)
        }

        [Fact]
        public async Task GenerateInvoicePdf_LeavesSessionsAndFeeBlank_WhenNeitherCourseNorSubscriptionIsLinked()
        {
            // A manually-created admin invoice with no course/plan link at all -- Sessions/Fee
            // must stay null (rendered as blank cells) rather than defaulting to 0, which would
            // read as "this course has zero sessions" on the printed PDF.
            var (billing, invoice) = await SeedInvoiceAsync(amount: 1000);

            await billing.GenerateInvoicePdfAsync(invoice.Id);

            var request = _invoicePdfGenerator.LastRequest;
            Assert.NotNull(request);
            Assert.Null(request!.Sessions);
            Assert.Null(request.Fee);
        }

        [Fact]
        public async Task GenerateInvoicePdf_UsesConfiguredSettings_WhenPresent()
        {
            var (billing, invoice) = await SeedInvoiceAsync(amount: 1000);
            _db.Context.AppSettings.Add(new AppSetting
            {
                Category = SettingCategory.General,
                Key = "invoice.accountName",
                Value = "A DIFFERENT ACCOUNT NAME",
            });
            await _db.Context.SaveChangesAsync();

            await billing.GenerateInvoicePdfAsync(invoice.Id);

            var request = _invoicePdfGenerator.LastRequest;
            Assert.NotNull(request);
            Assert.Equal("A DIFFERENT ACCOUNT NAME", request!.AccountName);
            // Untouched keys still fall back to the placeholder, not blank/null.
            Assert.Equal("Not configured", request.AccountNumber);
        }

        [Fact]
        public async Task FinalizeJibriRecording_RegistersAgainstMatchingRoom_WhenTokenValid()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var jitsiTokens = new FakeJitsiTokenService { ValidateFinalizeTokenResult = true };

            var recording = await CreateSessionService(jitsiTokens).FinalizeJibriRecordingAsync(
                session.MeetingRoomId!, "irrelevant-under-the-fake", "https://jitsi.test/recordings/abc/rec.mp4", 900);

            Assert.NotNull(recording);
            Assert.Equal(session.Id, recording!.ClassSessionId);
            var stored = await _db.Context.SessionRecordings.FindAsync(recording.Id);
            Assert.NotNull(stored);
        }

        [Fact]
        public async Task FinalizeJibriRecording_Rejects_WhenTokenInvalid()
        {
            // Default FakeJitsiTokenService (ValidateFinalizeTokenResult unset) mirrors an
            // invalid/missing/wrong-room token — the finalize hook has no session, so this
            // must be a hard refusal, not a silent no-op that could be mistaken for "room not
            // a class session" (the actual no-op case, covered below).
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);

            await Assert.ThrowsAsync<UnauthorizedException>(() => CreateSessionService().FinalizeJibriRecordingAsync(
                session.MeetingRoomId!, "bad-token", "https://jitsi.test/recordings/abc/rec.mp4", 900));
        }

        [Fact]
        public async Task FinalizeJibriRecording_NoOps_WhenRoomMatchesNoClassSession()
        {
            // A personal/demo room Jibri also records — nothing in the data model to attach
            // it to, so this is a deliberate no-op (null), not a NotFoundException.
            var jitsiTokens = new FakeJitsiTokenService { ValidateFinalizeTokenResult = true };

            var recording = await CreateSessionService(jitsiTokens).FinalizeJibriRecordingAsync(
                "trn-personal-doesnotexist", "irrelevant-under-the-fake", "https://jitsi.test/recordings/abc/rec.mp4", 900);

            Assert.Null(recording);
        }

        [Fact]
        public async Task FinalizeJibriRecording_SavesForOwner_WhenRoomIsPersonalRoom()
        {
            var owner = await _db.SeedUserAsync($"pr-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            owner.PersonalMeetingRoomId = $"trn-personal-{Guid.NewGuid():N}";
            await _db.Context.SaveChangesAsync();
            var service = CreateSessionService(new FakeJitsiTokenService { ValidateFinalizeTokenResult = true });

            // Twice: the finalize hook retries, and a retry must not create a second row.
            await service.FinalizeJibriRecordingAsync(owner.PersonalMeetingRoomId, "t", "https://jitsi.test/recordings/p/rec.mp4", 600);
            await service.FinalizeJibriRecordingAsync(owner.PersonalMeetingRoomId, "t", "https://jitsi.test/recordings/p/rec.mp4", 600);

            var mine = await service.ListPersonalRoomRecordingsAsync(owner.Id);
            var only = Assert.Single(mine);
            Assert.Equal(600, only.DurationSeconds);

            // Admin sees every member's personal recordings, with whose room it was.
            var all = await service.ListAllPersonalRoomRecordingsAsync(1, 100);
            Assert.Contains(all.Items, r => r.Id == only.Id && r.OwnerId == owner.Id && !string.IsNullOrWhiteSpace(r.OwnerName));

            await service.DeletePersonalRoomRecordingAsync(owner.Id, only.Id);
            Assert.Empty(await service.ListPersonalRoomRecordingsAsync(owner.Id));
        }

        [Fact]
        public async Task FinalizeJibriRecording_InPersonalRoom_OnlyAttachesToAClassItOverlaps()
        {
            // A teacher's personal room is also where their demo classes run. A recording
            // finishing long after the last demo is a personal meeting, not that demo's.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherUser = await _db.Context.Users.FirstAsync(u => u.Id == _db.CurrentUser.UserId);
            teacherUser.PersonalMeetingRoomId = $"trn-personal-{Guid.NewGuid():N}";
            session.MeetingRoomId = teacherUser.PersonalMeetingRoomId;
            session.ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-2);
            session.ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-2).AddMinutes(45);
            session.Status = SessionStatus.Completed;
            await _db.Context.SaveChangesAsync();
            var service = CreateSessionService(new FakeJitsiTokenService { ValidateFinalizeTokenResult = true });

            var personal = await service.FinalizeJibriRecordingAsync(session.MeetingRoomId, "t", "https://jitsi.test/recordings/p/later.mp4", 600);

            Assert.Null(personal);
            Assert.Single(await service.ListPersonalRoomRecordingsAsync(teacherUser.Id));
            Assert.False(await _db.Context.SessionRecordings.AnyAsync(r => r.ClassSessionId == session.Id));

            // The same room while that class is running: the recording is the class's.
            session.Status = SessionStatus.InProgress;
            await _db.Context.SaveChangesAsync();

            var classRecording = await service.FinalizeJibriRecordingAsync(session.MeetingRoomId, "t", "https://jitsi.test/recordings/p/demo.mp4", 600);

            Assert.NotNull(classRecording);
            Assert.Equal(session.Id, classRecording!.ClassSessionId);
            Assert.Single(await service.ListPersonalRoomRecordingsAsync(teacherUser.Id));
        }

        [Fact]
        public async Task GetLiveObserverJoin_JoinsOwnersRoom_WhenPersonalRoomHasNoLiveClass()
        {
            var owner = await _db.SeedUserAsync($"po-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            owner.PersonalMeetingRoomId = $"trn-personal-{Guid.NewGuid():N}";
            await _db.Context.SaveChangesAsync();

            var join = await CreateSessionService().GetLiveObserverJoinAsync(owner.PersonalMeetingRoomId);

            Assert.NotNull(join);
            Assert.True(join!.IsPersonalRoom);
            Assert.Equal(owner.Id, join.SessionId);
            Assert.Null(await CreateSessionService().GetLiveObserverJoinAsync("trn-not-a-room"));
        }

        [Fact]
        public async Task CreateInvoice_RoutesToMatchingDepartmentAccount_ByDefault()
        {
            var parentUser = await _db.SeedUserAsync($"dept-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var phonics = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "razorpay", GatewayAccountRef = "ph" };
            var maths = new PaymentAccount { Name = "Maths", DepartmentId = WellKnownDepartments.Maths, GatewayProvider = "cashfree", GatewayAccountRef = "ma" };
            _db.Context.AddRange(parentProfile, phonics, maths);
            await _db.Context.SaveChangesAsync();

            var invoice = await CreateBillingService().CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Maths,
                Amount = 500,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var stored = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(maths.Id, stored.PaymentAccountId); // Maths course → Maths account
        }

        [Fact]
        public async Task ListInvoices_WithoutChildId_StillShowsTheStudentName()
        {
            var parentUser = await _db.SeedUserAsync($"stu-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var phonics = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "razorpay", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, phonics);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new Child { ParentProfileId = parentProfile.Id, FirstName = "Karthik", LastName = "R" });
            await _db.Context.SaveChangesAsync();

            await CreateBillingService().CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Phonics,
                Amount = 100,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var listed = await CreateBillingService().ListInvoicesAsync(null, parentProfile.Id, page: 1, pageSize: 10);
            Assert.Equal("Karthik R", Assert.Single(listed.Items).ChildName);

            var searched = await CreateBillingService().ListInvoicesAsync(
                null, parentProfile.Id, page: 1, pageSize: 10, search: "  kArThIk r ");
            Assert.Equal(1, searched.TotalCount);
            Assert.Equal(listed.Items[0].Id, Assert.Single(searched.Items).Id);
        }

        [Fact]
        public async Task PayoutApproval_MergesRecordingSegments_AndCreditsThemAgainstTheShortfall()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var tracked = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            var start = DateTime.UtcNow.AddMinutes(-28);
            tracked.ScheduledStartAtUtc = start;
            tracked.ScheduledEndAtUtc = start.AddMinutes(30);
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = start.AddMinutes(3),  // 3 min late
                LeftAtUtc = start.AddMinutes(28),
            });
            // Two segments from a disconnect/rejoin: 15 + 16 min = 31 min merged.
            _db.Context.SessionRecordings.AddRange(
                new SessionRecording { ClassSessionId = session.Id, StorageUrl = "https://r.test/1.mp4", DurationSeconds = 900 },
                new SessionRecording { ClassSessionId = session.Id, StorageUrl = "https://r.test/2.mp4", DurationSeconds = 960 });
            await _db.Context.SaveChangesAsync();
            var payouts = CreatePayoutService();
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 100,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            await CreateSessionService().CompleteAsync(session.Id);

            var approval = Assert.Single(await payouts.ListApprovalsAsync(pending: true));
            Assert.Equal(2, approval.RecordingCount);
            Assert.Equal(31, approval.RecordedMinutes);
            Assert.Equal(3, approval.LateJoinMinutes);
            Assert.Equal(30, approval.DeliveredMinutes); // merged recording covers the full class
            Assert.Equal(0, approval.ShortfallMinutes);
            Assert.Equal(3000m, approval.ProRatedAmount);
        }

        [Fact]
        public async Task ListInvoices_PagesNewestFirst_AndClampsAnOversizedPageSize()
        {
            var parentUser = await _db.SeedUserAsync($"page-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var phonics = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "razorpay", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, phonics);
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            for (var i = 0; i < 5; i++)
            {
                await billing.CreateInvoiceAsync(new CreateInvoiceRequest
                {
                    ParentProfileId = parentProfile.Id,
                    DepartmentId = WellKnownDepartments.Phonics,
                    Amount = 100 + i,
                    DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
                });
            }

            var first = await billing.ListInvoicesAsync(null, parentProfile.Id, page: 1, pageSize: 2);
            Assert.Equal(5, first.TotalCount);
            Assert.Equal(2, first.Items.Count);
            Assert.Equal(1, first.Page);

            var second = await billing.ListInvoicesAsync(null, parentProfile.Id, page: 2, pageSize: 2);
            Assert.Equal(2, second.Items.Count);
            // Pages must not overlap — IssuedAtUtc alone ties on rows created in the same tick,
            // so the ordering carries an Id tiebreaker to keep Skip/Take deterministic.
            Assert.Empty(first.Items.Select(i => i.Id).Intersect(second.Items.Select(i => i.Id)));

            var third = await billing.ListInvoicesAsync(null, parentProfile.Id, page: 3, pageSize: 2);
            Assert.Single(third.Items);

            var oldest = third.Items.Single();
            var searched = await billing.ListInvoicesAsync(
                null, parentProfile.Id, page: 1, pageSize: 2, search: oldest.InvoiceNumber.ToLowerInvariant());
            Assert.Equal(1, searched.TotalCount);
            Assert.Equal(oldest.Id, Assert.Single(searched.Items).Id);

            // A caller asking for the whole table gets a bounded page back, not a table scan.
            var greedy = await billing.ListInvoicesAsync(null, parentProfile.Id, page: 1, pageSize: 100_000);
            Assert.Equal(200, greedy.PageSize);
        }

        [Fact]
        public async Task AuditLog_ListAsync_PagesDeterministically_EvenWhenEntriesShareATimestamp()
        {
            // The audit interceptor stamps CreatedAtUtc once per SaveChanges call and applies
            // it to every entity in that batch, so adding all 5 rows in one AddRange +
            // SaveChangesAsync forces a genuine tie on the sort column — exactly the case
            // OrderByDescending(CreatedAtUtc) alone would resolve arbitrarily, letting
            // Skip/Take repeat or drop a row across pages.
            var actor = await _db.SeedUserAsync($"al-page-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var entries = Enumerable.Range(0, 5)
                .Select(i => new AuditLog { ActorUserId = actor.Id, Action = AuditAction.Update, EntityName = $"PagingTest-{i}" })
                .ToList();
            _db.Context.AuditLogs.AddRange(entries);
            await _db.Context.SaveChangesAsync();
            Assert.Single(entries.Select(e => e.CreatedAtUtc).Distinct()); // the tie really happened

            var first = await _auditLog.ListAsync(entityName: null, action: null, page: 1, pageSize: 2);
            var second = await _auditLog.ListAsync(entityName: null, action: null, page: 2, pageSize: 2);
            var third = await _auditLog.ListAsync(entityName: null, action: null, page: 3, pageSize: 2);

            Assert.Equal(2, first.Items.Count);
            Assert.Equal(2, second.Items.Count);
            var allIds = first.Items.Concat(second.Items).Concat(third.Items).Select(e => e.Id).ToList();
            Assert.Equal(allIds.Count, allIds.Distinct().Count()); // nothing repeated across pages
            Assert.True(allIds.Count >= 5); // and nothing from this batch is missing
        }

        [Fact]
        public async Task PartialThenFullPayment_TransitionsInvoiceStatus()
        {
            var parentUser = await _db.SeedUserAsync($"part-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var partial = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 400 });
            Assert.Equal(InvoiceStatus.PartiallyPaid, partial.Status);

            var full = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 600 });
            Assert.Equal(InvoiceStatus.Paid, full.Status);
        }

        /// <summary>
        /// The two-step case above only exercises a single AmountPaid increment. Real parents
        /// pay in dribs and drabs (a UPI part-payment, then cash, then a top-up), so this
        /// chains three, checking AmountPaid accumulates correctly — not just overwritten by
        /// the last call — and that status only flips to Paid once the sum truly clears Amount.
        /// </summary>
        [Fact]
        public async Task ThreeStepPartialPayment_AccumulatesAmountPaidCorrectly_AndOnlyFinalStepPays()
        {
            var parentUser = await _db.SeedUserAsync($"part3-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var step1 = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 250 });
            Assert.Equal(InvoiceStatus.PartiallyPaid, step1.Status);
            Assert.Equal(250, step1.AmountPaid);

            var step2 = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 350 });
            Assert.Equal(InvoiceStatus.PartiallyPaid, step2.Status);
            Assert.Equal(600, step2.AmountPaid);

            var step3 = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 400 });
            Assert.Equal(InvoiceStatus.Paid, step3.Status);
            Assert.Equal(1000, step3.AmountPaid);

            // Three separate transactions were recorded, not one overwritten total.
            var transactionCount = await _db.Context.PaymentTransactions.CountAsync(t => t.InvoiceId == invoice.Id);
            Assert.Equal(3, transactionCount);
        }

        [Fact]
        public async Task InlineCheckout_SettlesOnlyWithVerifiedSignature()
        {
            var parentUser = await _db.SeedUserAsync($"inline-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "razorpay", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var checkout = await billing.StartParentInlineCheckoutAsync(
                parentUser.Id, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "razorpay" });
            Assert.Equal("inline", checkout.Mode);
            Assert.NotNull(checkout.OrderId);
            Assert.Equal(100_000, checkout.Amount); // minor units: 1000.00 → paise

            // A forged/failed signature must not settle the invoice.
            await Assert.ThrowsAsync<DomainValidationException>(() => billing.VerifyParentInlineCheckoutAsync(
                parentUser.Id, invoice.Id,
                new VerifyInlineCheckoutRequest { OrderId = checkout.OrderId!, PaymentId = "pay_1", Signature = "forged" }));
            Assert.Equal(InvoiceStatus.Pending, (await _db.Context.Invoices.FindAsync(invoice.Id))!.Status);

            // An order belonging to a different invoice must not settle this one either.
            await Assert.ThrowsAsync<NotFoundException>(() => billing.VerifyParentInlineCheckoutAsync(
                parentUser.Id, invoice.Id,
                new VerifyInlineCheckoutRequest { OrderId = "order_someone_elses", PaymentId = "pay_1", Signature = "valid" }));

            var settled = await billing.VerifyParentInlineCheckoutAsync(
                parentUser.Id, invoice.Id,
                new VerifyInlineCheckoutRequest { OrderId = checkout.OrderId!, PaymentId = "pay_1", Signature = "valid" });
            Assert.Equal(InvoiceStatus.Paid, settled.Status);
        }

        [Fact]
        public async Task FullPayment_AutoLiftsActiveFeeSuspension()
        {
            var parentUser = await _db.SeedUserAsync($"susp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 800,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            });
            _db.Context.FeeSuspensions.Add(new FeeSuspension
            {
                ParentProfileId = parentProfile.Id, InvoiceId = invoice.Id,
                Status = SuspensionStatus.Active, SuspendedAtUtc = DateTime.UtcNow,
            });
            await _db.Context.SaveChangesAsync();

            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 800 });

            var suspension = await _db.Context.FeeSuspensions.FirstAsync(s => s.ParentProfileId == parentProfile.Id);
            Assert.Equal(SuspensionStatus.Lifted, suspension.Status);
            Assert.True(suspension.AutoRestored);
        }

        [Fact]
        public async Task FullPayment_DoesNotLiftSuspension_WhileAnotherInvoiceIsStillOverdue()
        {
            // A single suspension row can cover several overdue invoices at once
            // (BillingBackgroundService groups by parent) — paying off just one of them
            // must not restore access while another is still unpaid.
            var parentUser = await _db.SeedUserAsync($"multi-susp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();

            var invoiceA = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 500,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)),
            });
            var invoiceB = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 300,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)),
            });
            // Simulates BillingBackgroundService's overdue sweep + suspension, without
            // running the background service itself.
            var trackedB = await _db.Context.Invoices.FirstAsync(i => i.Id == invoiceB.Id);
            trackedB.Status = InvoiceStatus.Overdue;
            _db.Context.FeeSuspensions.Add(new FeeSuspension
            {
                ParentProfileId = parentProfile.Id, InvoiceId = invoiceB.Id,
                Status = SuspensionStatus.Active, SuspendedAtUtc = DateTime.UtcNow,
            });
            await _db.Context.SaveChangesAsync();

            await billing.RecordPaymentAsync(invoiceA.Id, new RecordPaymentRequest { Amount = 500 });

            var paidA = await _db.Context.Invoices.FirstAsync(i => i.Id == invoiceA.Id);
            Assert.Equal(InvoiceStatus.Paid, paidA.Status);
            var suspension = await _db.Context.FeeSuspensions.FirstAsync(s => s.ParentProfileId == parentProfile.Id);
            Assert.Equal(SuspensionStatus.Active, suspension.Status); // invoice B is still overdue
        }

        [Fact]
        public async Task Refund_RequestThenApprove_IsRecorded()
        {
            var parentUser = await _db.SeedUserAsync($"ref-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000 });
            var txn = await _db.Context.PaymentTransactions.FirstAsync();

            var refund = await billing.RequestRefundAsync(new RequestRefundRequest
            {
                PaymentTransactionId = txn.Id, Amount = 250, Reason = "Partial goodwill",
            });
            var reviewed = await billing.ReviewRefundAsync(refund.Id, new ReviewRefundRequest { Approve = true });

            Assert.Equal(RefundStatus.Processed, reviewed.Status);
            Assert.Equal(250, reviewed.Amount);
            // Persistence check (the AsNoTracking-mutation bug this caught): re-read from the DB.
            Assert.Equal(RefundStatus.Processed, (await _db.Context.Refunds.FirstAsync(r => r.Id == refund.Id)).Status);
        }

        /// <summary>
        /// Caught live: the entire refund lifecycle had zero communication -- billing staff had no
        /// way to notice a refund needed review short of checking the screen, and the parent never
        /// learned whether theirs was rejected or actually paid out.
        /// </summary>
        [Fact]
        public async Task Refund_NotifiesBillingStaffOnRequest_AndParentOnRejectOrProcess()
        {
            var adminUser = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var parentUser = await _db.SeedUserAsync($"ref-notify-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000 });
            var txn = await _db.Context.PaymentTransactions.FirstAsync();
            _emailSender.Sent.Clear();

            var toReject = await billing.RequestRefundAsync(new RequestRefundRequest
            {
                PaymentTransactionId = txn.Id, Amount = 100, Reason = "Wrong course",
            });
            Assert.Contains(_emailSender.Sent, m => m.To == adminUser.Email && m.Subject.StartsWith("Refund requested"));

            await billing.ReviewRefundAsync(toReject.Id, new ReviewRefundRequest { Approve = false });
            Assert.Contains(_emailSender.Sent, m => m.To == parentUser.Email && m.Subject.Contains("not approved"));

            var toApprove = await billing.RequestRefundAsync(new RequestRefundRequest
            {
                PaymentTransactionId = txn.Id, Amount = 150, Reason = "Overcharged",
            });
            await billing.ReviewRefundAsync(toApprove.Id, new ReviewRefundRequest { Approve = true });
            Assert.Contains(_emailSender.Sent, m => m.To == parentUser.Email && m.Subject.StartsWith("Your refund has been processed"));
        }

        /// <summary>A paid invoice with a Requested refund on its transaction, ready to review.</summary>
        private async Task<RefundDto> SeedRequestedRefundAsync(FakePaymentGateway gateway)
        {
            var parentUser = await _db.SeedUserAsync($"ref-race-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService(gateway);
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000 });
            var txn = await _db.Context.PaymentTransactions.FirstAsync(t => t.InvoiceId == invoice.Id);
            return await billing.RequestRefundAsync(new RequestRefundRequest
            {
                PaymentTransactionId = txn.Id, Amount = 250, Reason = "Race test",
            });
        }

        [Fact]
        public async Task Refund_ReviewedConcurrently_MustNotDoubleProcessTheSameRefund()
        {
            // SCOPE NOTE: SQLite cannot run two writers at once — both DbContexts here share one
            // SqliteConnection, which serializes command execution at the ADO.NET level — so this
            // test does not race anything. It instead *stages* the exact interleaving the race
            // depends on (request 2 reads "still Requested" before request 1 commits) and asserts
            // the fix rejects it. That is the whole substance of the bug: on Postgres the two
            // requests reach this state by timing, here they reach it by construction, and from
            // that state onwards the code path is identical. Against the pre-fix code this test
            // fails — request 2 would call the gateway a second time and refund the money twice.
            var gateway = new FakePaymentGateway();
            var refund = await SeedRequestedRefundAsync(gateway);

            // Request 2's own service graph on its own DbContext, exactly as ASP.NET Core would
            // hand a second concurrent caller (an admin double-click, or two admins working the
            // same queue). The shared FakePaymentGateway counts disbursements across both.
            var (context2, uow2) = _db.CreateConcurrentSession();
            var auditLog2 = new AuditLogService(uow2, _db.CurrentUser);
            var billing2 = new BillingService(uow2, auditLog2, gateway, _notifications, _db.CurrentUser, _bulkFileReader, _invoicePdfGenerator);

            // Request 2 reads the refund while it is genuinely still Requested. EF returns this
            // same tracked instance from any later lookup on context2 rather than refreshing it,
            // so when ReviewRefundAsync runs below it sees precisely the stale "still Requested"
            // view a Postgres READ COMMITTED snapshot would have given it mid-race — sailing past
            // the in-memory status check and leaving the conditional UPDATE as the only guard.
            var staleRead = await uow2.Repository<Refund>().GetByIdAsync(refund.Id);
            Assert.Equal(RefundStatus.Requested, staleRead!.Status);

            // Request 1 wins the race and disburses.
            var reviewed = await CreateBillingService(gateway)
                .ReviewRefundAsync(refund.Id, new ReviewRefundRequest { Approve = true });
            Assert.Equal(RefundStatus.Processed, reviewed.Status);
            Assert.Equal(1, gateway.RefundCallCount);

            // Request 2 now acts on its stale view. The UPDATE's WHERE clause no longer matches
            // (the row left Requested), so it affects 0 rows and the approval is refused before
            // the gateway is touched.
            var conflict = await Assert.ThrowsAsync<ConflictException>(
                () => billing2.ReviewRefundAsync(refund.Id, new ReviewRefundRequest { Approve = true }));
            Assert.Equal(409, conflict.StatusCode);
            Assert.Equal(RefundStatus.Requested, staleRead.Status); // it really was working off the stale read

            Assert.Equal(1, gateway.RefundCallCount); // the money moved exactly once

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var stored = await verifyContext.Refunds.FirstAsync(r => r.Id == refund.Id);
            Assert.Equal(RefundStatus.Processed, stored.Status);
            Assert.NotNull(stored.GatewayRefundId);

            context2.Dispose();
            verifyContext.Dispose();
        }

        [Fact]
        public async Task RecordPayment_ConcurrentPaymentsOnSameInvoice_MustNotLoseEitherPayment()
        {
            // SCOPE NOTE — same limitation as Store_BookDemo_ConcurrentRequestsForSameSlot above:
            // both DbContexts here share one SqliteConnection, which serializes command execution
            // at the ADO.NET level, so this cannot force the genuinely-overlapping-transactions
            // case SSI is designed for. What it proves: the code path is correct end-to-end and
            // both payments land — before RecordPaymentAsync wrapped the balance read+write in
            // ExecuteInSerializableTransactionAsync (re-reading the invoice fresh inside instead
            // of closing over a value read before the transaction started), this exact scenario —
            // a gateway checkout and a cash payment both settling the same invoice within
            // moments of each other — would let whichever commits second silently overwrite the
            // first's AmountPaid with its own, losing ₹500 of real, collected money from the
            // invoice's balance despite both PaymentTransaction rows correctly showing Success.
            // The concurrent guarantee itself rests on Postgres SSI aborting a genuinely
            // overlapping second attempt with SQLSTATE 40001 and retrying it against the
            // committed balance — documented semantics, not observed here (see
            // UnitOfWork_SerializableTransaction_* for the retry machinery itself).
            var parentUser = await _db.SeedUserAsync($"pay-race-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing1 = CreateBillingService();
            var invoice = await billing1.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            // Request 2's own service graph on its own DbContext, exactly as ASP.NET Core would
            // hand a second concurrent caller — here, a parent's gateway checkout settling around
            // the same time an admin confirms a cash payment on the same invoice.
            var (context2, uow2) = _db.CreateConcurrentSession();
            var auditLog2 = new AuditLogService(uow2, _db.CurrentUser);
            var emailTemplates2 = new EmailTemplateService(uow2, auditLog2, new MemoryCache(new MemoryCacheOptions()));
            var notifications2 = new NotificationService(uow2, _emailSender, emailTemplates2, new FakePushSender(), NullLogger<NotificationService>.Instance);
            var billing2 = new BillingService(uow2, auditLog2, new FakePaymentGateway(), notifications2, _db.CurrentUser, _bulkFileReader, _invoicePdfGenerator);

            var task1 = billing1.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 500, Method = PaymentMethod.Card });
            var task2 = billing2.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 500, Method = PaymentMethod.Cash });

            await Task.WhenAll(task1, task2);

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var stored = await verifyContext.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(1000m, stored.AmountPaid); // both ₹500 payments actually reflected, not just one
            Assert.Equal(InvoiceStatus.Paid, stored.Status);

            var successfulTotal = await verifyContext.PaymentTransactions
                .Where(t => t.InvoiceId == invoice.Id && t.Status == TransactionStatus.Success)
                .SumAsync(t => t.Amount);
            Assert.Equal(1000m, successfulTotal);

            context2.Dispose();
            verifyContext.Dispose();
        }

        [Fact]
        public async Task Refund_ApprovalFailingAtTheGateway_StaysClaimed_AndIsNotApprovableAgain()
        {
            // Fail-closed by design: the refund is claimed out of Requested BEFORE the gateway is
            // called, so a gateway error or timeout — where the disbursement may or may not have
            // actually happened — leaves the refund parked in Approved for an operator to
            // reconcile, never back in Requested where a retry could pay it a second time.
            var gateway = new FakePaymentGateway { RefundFailure = new TimeoutException("gateway timed out") };
            var refund = await SeedRequestedRefundAsync(gateway);

            await Assert.ThrowsAsync<TimeoutException>(
                () => CreateBillingService(gateway).ReviewRefundAsync(refund.Id, new ReviewRefundRequest { Approve = true }));

            var (verifyContext, verifyUow) = _db.CreateConcurrentSession();
            var claimed = await verifyContext.Refunds.FirstAsync(r => r.Id == refund.Id);
            Assert.Equal(RefundStatus.Approved, claimed.Status); // claimed, not rolled back to Requested
            Assert.Null(claimed.GatewayRefundId);
            Assert.Null(claimed.ProcessedAtUtc);
            Assert.NotNull(claimed.UpdatedAtUtc); // ExecuteUpdate bypasses the interceptor — stamped by hand

            // A second approver (fresh context, so it reads the claimed row) is turned away
            // without the gateway being asked to refund again.
            gateway.RefundFailure = null;
            var auditLog2 = new AuditLogService(verifyUow, _db.CurrentUser);
            var billing2 = new BillingService(verifyUow, auditLog2, gateway, _notifications, _db.CurrentUser, _bulkFileReader, _invoicePdfGenerator);
            var rejected = await Assert.ThrowsAsync<DomainValidationException>(
                () => billing2.ReviewRefundAsync(refund.Id, new ReviewRefundRequest { Approve = true }));
            Assert.Contains("already Approved", rejected.Message);
            Assert.Equal(1, gateway.RefundCallCount);

            verifyContext.Dispose();
        }

        [Fact]
        public async Task Repository_ExecuteUpdate_MatchesOnlyRowsStillInTheExpectedState_AndStampsAuditFieldsByHand()
        {
            // The primitive the refund fix is built on, tested directly: the guard lives in the
            // UPDATE's WHERE clause, so a row that has already left the expected state matches 0
            // rows instead of being overwritten. Also pins the audit stamping, which the
            // SaveChanges interceptor cannot do for a change-tracker-bypassing bulk update.
            var actor = Guid.NewGuid();
            _db.CurrentUser.UserId = actor;
            var refund = await SeedRequestedRefundAsync(new FakePaymentGateway());
            var refunds = _db.UnitOfWork.Repository<Refund>();
            var stampedAt = new DateTime(2026, 8, 10, 12, 0, 0, DateTimeKind.Utc);

            var won = await refunds.ExecuteUpdateAsync(
                r => r.Id == refund.Id && r.Status == RefundStatus.Requested,
                setters => setters
                    .SetProperty(r => r.Status, RefundStatus.Approved)
                    .SetProperty(r => r.UpdatedAtUtc, stampedAt)
                    .SetProperty(r => r.UpdatedBy, actor));
            Assert.Equal(1, won);

            // Same statement again: the row is no longer Requested, so nobody wins it twice.
            var lost = await refunds.ExecuteUpdateAsync(
                r => r.Id == refund.Id && r.Status == RefundStatus.Requested,
                setters => setters
                    .SetProperty(r => r.Status, RefundStatus.Rejected)
                    .SetProperty(r => r.UpdatedAtUtc, DateTime.UtcNow)
                    .SetProperty(r => r.UpdatedBy, actor));
            Assert.Equal(0, lost);

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var stored = await verifyContext.Refunds.FirstAsync(r => r.Id == refund.Id);
            Assert.Equal(RefundStatus.Approved, stored.Status); // the loser changed nothing
            Assert.Equal(stampedAt, stored.UpdatedAtUtc);
            Assert.Equal(actor, stored.UpdatedBy);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task ListInvoiceTransactions_ReportsAlreadyRefundedAndExcludesRejected()
        {
            var parentUser = await _db.SeedUserAsync($"txn-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000 });
            var txn = await _db.Context.PaymentTransactions.FirstAsync();

            // One rejected refund (must NOT count against the refundable balance) and one
            // still-pending request (must count) against the same transaction.
            var rejected = await billing.RequestRefundAsync(new RequestRefundRequest
            {
                PaymentTransactionId = txn.Id, Amount = 400, Reason = "Will be rejected",
            });
            await billing.ReviewRefundAsync(rejected.Id, new ReviewRefundRequest { Approve = false });
            await billing.RequestRefundAsync(new RequestRefundRequest
            {
                PaymentTransactionId = txn.Id, Amount = 300, Reason = "Still pending",
            });

            var rows = await billing.ListInvoiceTransactionsAsync(invoice.Id);

            var row = Assert.Single(rows);
            Assert.Equal(1000, row.Amount);
            Assert.Equal(300, row.AlreadyRefunded); // rejected 400 excluded, pending 300 included
        }

        [Fact]
        public async Task RenewSubscription_ReactivatesLapsedSubscription()
        {
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "Monthly", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 2000 };
            // Starting/renewing a subscription now issues its first invoice immediately,
            // which routes through the department's payment account.
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var sub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            await billing.CancelSubscriptionAsync(sub.Id);

            var renewed = await billing.RenewSubscriptionAsync(sub.Id);
            Assert.Equal(SubscriptionStatus.Active, renewed.Status);
        }

        [Fact]
        public async Task CreateSubscription_ComputesEndDate_FromPlanValidityDays()
        {
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "10-Session Pack", BillingType = BillingType.SessionBased, BillingCycle = BillingCycle.OneTime, Price = 5000, ValidityDays = 60 };
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var startDate = DateOnly.FromDateTime(DateTime.UtcNow);

            var sub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id, StartDate = startDate,
            });

            Assert.Equal(startDate.AddDays(60), sub.EndDate);
        }

        [Fact]
        public async Task CreateSubscription_LeavesEndDateNull_WhenPlanHasNoValidityDays()
        {
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "Monthly", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 2000 };
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();

            var sub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });

            Assert.Null(sub.EndDate);
        }

        [Fact]
        public async Task RenewSubscription_RecomputesEndDate_InsteadOfLeavingItStale()
        {
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "10-Session Pack", BillingType = BillingType.SessionBased, BillingCycle = BillingCycle.OneTime, Price = 5000, ValidityDays = 30 };
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var sub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            await billing.CancelSubscriptionAsync(sub.Id);
            // Simulate the subscription having lapsed well past its original EndDate before
            // being renewed -- exactly the case a stale, un-recomputed EndDate would break.
            var tracked = await _db.Context.Subscriptions.FirstAsync(s => s.Id == sub.Id);
            tracked.EndDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5);
            await _db.Context.SaveChangesAsync();

            var renewed = await billing.RenewSubscriptionAsync(sub.Id);

            Assert.Equal(SubscriptionStatus.Active, renewed.Status);
            Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), renewed.EndDate);
        }

        [Fact]
        public async Task RenewSubscription_ReactivatesAnExpiredSubscription_NotJustACancelledOne()
        {
            // RenewSubscriptionAsync's guard only checks "not already Active" -- Expired is a
            // new-to-this-feature FROM-state (set by BillingBackgroundService's validity-days
            // sweep, never by an explicit cancel action) that deserves its own direct check
            // rather than trusting it behaves the same as the already-tested Cancelled path.
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "10-Session Pack", BillingType = BillingType.SessionBased, BillingCycle = BillingCycle.OneTime, Price = 5000, ValidityDays = 30 };
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var sub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-40),
            });
            // Simulate exactly what BillingBackgroundService's expiry sweep does to a lapsed
            // row -- flip Status to Expired and clear NextBillingAtUtc -- without running the
            // background service itself, same simulate-the-sweep's-outcome pattern the existing
            // overdue-invoice/suspension tests already use.
            var tracked = await _db.Context.Subscriptions.FirstAsync(s => s.Id == sub.Id);
            tracked.Status = SubscriptionStatus.Expired;
            tracked.NextBillingAtUtc = null;
            await _db.Context.SaveChangesAsync();

            var renewed = await billing.RenewSubscriptionAsync(sub.Id);

            Assert.Equal(SubscriptionStatus.Active, renewed.Status);
            Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), renewed.EndDate);
        }

        [Fact]
        public async Task CreateSubscription_AllowsFreshSubscription_WhenThePreviousOneOnThatPlanHasExpired()
        {
            // The one-active-subscription-per-child+plan duplicate check only blocks on
            // Status == Active -- confirms Expired (like Cancelled) correctly does NOT count
            // as still occupying that slot, so a family can re-subscribe to the same plan
            // after their previous pack lapsed.
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "10-Session Pack", BillingType = BillingType.SessionBased, BillingCycle = BillingCycle.OneTime, Price = 5000, ValidityDays = 30 };
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var firstSub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-40),
            });
            var trackedFirst = await _db.Context.Subscriptions.FirstAsync(s => s.Id == firstSub.Id);
            trackedFirst.Status = SubscriptionStatus.Expired;
            trackedFirst.NextBillingAtUtc = null;
            await _db.Context.SaveChangesAsync();

            var secondSub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });

            Assert.NotEqual(firstSub.Id, secondSub.Id);
            Assert.Equal(SubscriptionStatus.Active, secondSub.Status);
        }

        [Fact]
        public async Task CancelSubscription_CancelsItsStillOpenInvoice_ButLeavesAPaidOneAlone()
        {
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "Monthly", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 2000 };
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var sub = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id, ChildId = child.Id, PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });

            // The subscription's first invoice is still Pending; pay it off, then add a second,
            // still-open one (mirrors a real second billing-cycle invoice) so both a settled and
            // an unsettled invoice exist on the same subscription before cancelling it.
            var firstInvoice = await _db.Context.Invoices.FirstAsync(i => i.SubscriptionId == sub.Id);
            await billing.RecordPaymentAsync(firstInvoice.Id, new RecordPaymentRequest { Amount = firstInvoice.Amount });
            var secondInvoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                ChildId = child.Id,
                SubscriptionId = sub.Id,
                DepartmentId = WellKnownDepartments.Phonics,
                Amount = 2000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            await billing.CancelSubscriptionAsync(sub.Id);

            Assert.Equal(InvoiceStatus.Paid, (await _db.Context.Invoices.FindAsync(firstInvoice.Id))!.Status);
            Assert.Equal(InvoiceStatus.Cancelled, (await _db.Context.Invoices.FindAsync(secondInvoice.Id))!.Status);
        }

        [Fact]
        public async Task ScheduleSession_ClassWiseLeave_BlocksOnlyThePickedClassesNotTheSpanBetween()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var day = DateTime.UtcNow.Date.AddDays(10).AddHours(10);
            var pickedA = new ClassSession { BatchId = batch.Id, TeacherProfileId = teacher.Id, ScheduledStartAtUtc = day, ScheduledEndAtUtc = day.AddMinutes(30), Status = SessionStatus.Cancelled, MeetingRoomId = "r-a" };
            var pickedB = new ClassSession { BatchId = batch.Id, TeacherProfileId = teacher.Id, ScheduledStartAtUtc = day.AddDays(10), ScheduledEndAtUtc = day.AddDays(10).AddMinutes(30), Status = SessionStatus.Cancelled, MeetingRoomId = "r-b" };
            var leave = new LeaveRequest
            {
                TeacherProfileId = teacher.Id, StartAtUtc = pickedA.ScheduledStartAtUtc, EndAtUtc = pickedB.ScheduledEndAtUtc,
                Reason = "x", IsClassWise = true, Status = LeaveStatus.Approved,
            };
            leave.Sessions.Add(new LeaveRequestSession { ClassSession = pickedA });
            leave.Sessions.Add(new LeaveRequestSession { ClassSession = pickedB });
            _db.Context.Add(leave);
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            // A slot between the two picked classes is NOT on leave.
            var between = day.AddDays(5);
            var ok = await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                BatchId = batch.Id, TeacherProfileId = teacher.Id, Type = SessionType.Regular,
                ScheduledStartAtUtc = between, ScheduledEndAtUtc = between.AddMinutes(30),
            });
            Assert.NotEqual(Guid.Empty, ok.Id);

            // The picked class's own slot still is.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
                {
                    BatchId = batch.Id, TeacherProfileId = teacher.Id, Type = SessionType.Regular,
                    ScheduledStartAtUtc = day, ScheduledEndAtUtc = day.AddMinutes(30),
                }));
        }

        [Fact]
        public async Task ScheduleSession_WholeDayLeave_StillBlocksItsWindow()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var day = DateTime.UtcNow.Date.AddDays(10);
            _db.Context.Add(new LeaveRequest
            {
                TeacherProfileId = teacher.Id, StartAtUtc = day, EndAtUtc = day.AddDays(3),
                Reason = "x", Status = LeaveStatus.Approved,
            });
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var inside = day.AddDays(1).AddHours(10);
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
                {
                    BatchId = batch.Id, TeacherProfileId = teacher.Id, Type = SessionType.Regular,
                    ScheduledStartAtUtc = inside, ScheduledEndAtUtc = inside.AddMinutes(30),
                }));
            var before = day.AddDays(-2).AddHours(10);
            var ok = await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                BatchId = batch.Id, TeacherProfileId = teacher.Id, Type = SessionType.Regular,
                ScheduledStartAtUtc = before, ScheduledEndAtUtc = before.AddMinutes(30),
            });
            Assert.NotEqual(Guid.Empty, ok.Id);
        }

        [Fact]
        public async Task ScheduleSession_OnHoliday_IsBlocked()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var holiday = new DateOnly(2026, 8, 15);
            _db.Context.Holidays.Add(new Holiday { Name = "Independence Day", Date = holiday });
            await _db.Context.SaveChangesAsync();

            var start = holiday.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc);
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
                {
                    BatchId = batch.Id,
                    TeacherProfileId = teacher.Id,
                    Type = SessionType.Regular,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                }));
        }

        /// <summary>
        /// Holiday.Date is a local (Asia/Kolkata) calendar date. A session at 02:00 IST is
        /// 20:30 UTC the PRIOR day — DateOnly.FromDateTime(startUtc) used to truncate the raw
        /// UTC instant instead of converting through the org's own timezone first, so a session
        /// genuinely scheduled during the holiday's early-morning IST hours computed the wrong
        /// (previous) calendar day and slipped past this check entirely.
        /// </summary>
        [Fact]
        public async Task ScheduleSession_OnHolidayInEarlyMorningIst_IsBlocked()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            // Comfortably in the future regardless of exact current time, so ValidateWindow's
            // own "cannot be in the past" check never fires ahead of the holiday check below.
            var holiday = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
            _db.Context.Holidays.Add(new Holiday { Name = "Independence Day", Date = holiday });
            await _db.Context.SaveChangesAsync();

            // 02:00 IST on the holiday itself == 20:30 UTC the day before.
            var start = holiday.AddDays(-1).ToDateTime(new TimeOnly(20, 30), DateTimeKind.Utc);
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
                {
                    BatchId = batch.Id,
                    TeacherProfileId = teacher.Id,
                    Type = SessionType.Regular,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                }));
            Assert.Contains("holiday", ex.Message);
        }

        [Fact]
        public async Task ScheduleSession_RejectsAStartTimeInThePast()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();

            var start = new DateTime(2020, 1, 1, 10, 0, 0, DateTimeKind.Utc);
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
                {
                    BatchId = batch.Id,
                    TeacherProfileId = teacher.Id,
                    Type = SessionType.Regular,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                }));
            Assert.Contains("cannot be in the past", ex.Message);

            var stored = await _db.Context.ClassSessions.CountAsync(s => s.BatchId == batch.Id);
            Assert.Equal(0, stored); // nothing was persisted
        }

        [Fact]
        public async Task RescheduleSession_RejectsAStartTimeInThePast()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var start = new DateTime(2020, 1, 1, 10, 0, 0, DateTimeKind.Utc);

            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateSessionService().RescheduleAsync(
                session.Id,
                new RescheduleSessionRequest
                {
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                }));
            Assert.Contains("cannot be in the past", ex.Message);

            var untouched = await _db.Context.ClassSessions.FindAsync(session.Id);
            Assert.Equal(SessionStatus.Scheduled, untouched!.Status); // never rescheduled
        }

        private async Task<(User ParentUser, Child Child)> SeedParentWithChildAsync()
        {
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = profile, FirstName = "Aarav", LastName = "Sharma" };
            _db.Context.AddRange(profile, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();
            return (parentUser, child);
        }

        private static SaveChildSchedulePreferenceRequest ValidPreference() => new()
        {
            DaysPerWeek = 2,
            PreferredDays = ["Thu", "Mon"],
            DayTimes = new() { ["Mon"] = "16:00", ["Thu"] = "18:00" },
            PreferredStartDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            SchoolName = "  Green Valley School ",
            Grade = "Grade 2",
            DateOfBirth = new DateOnly(2018, 5, 1),
        };

        [Fact]
        public async Task SchedulePreference_ParentSavesForExistingChild_NoDuplicateChild_AndStaffSeesIt()
        {
            var (parentUser, child) = await SeedParentWithChildAsync();
            var service = CreateSchedulePreferenceService();

            var before = await service.GetForParentAsync(parentUser.Id, child.Id);
            Assert.False(before.HasSubmitted);
            Assert.Equal("Aarav Sharma", before.ChildName); // pre-filled from the existing child

            var saved = await service.SaveForParentAsync(parentUser.Id, child.Id, ValidPreference());

            Assert.True(saved.HasSubmitted);
            Assert.Equal(["Mon", "Thu"], saved.PreferredDays); // stored in week order
            Assert.Equal("16:00", saved.DayTimes["Mon"]);
            Assert.Equal("Green Valley School", saved.SchoolName);
            _db.Context.ChangeTracker.Clear();
            Assert.Equal(1, await _db.Context.Children.CountAsync()); // saved onto the existing child, none created
            var updated = await _db.Context.Children.FirstAsync();
            Assert.Equal("Grade 2", updated.AcademicLevel);
            Assert.Equal(new DateOnly(2018, 5, 1), updated.DateOfBirth);

            // Saving again updates in place.
            var again = ValidPreference();
            again.DaysPerWeek = 1; again.PreferredDays = ["Fri"]; again.DayTimes = new() { ["Fri"] = "17:00" };
            await service.SaveForParentAsync(parentUser.Id, child.Id, again);
            Assert.Equal(1, await _db.Context.ChildSchedulePreferences.CountAsync());

            // Staff students directory carries it.
            var student = (await CreateEnrollmentService().ListAllStudentsAsync()).Single();
            Assert.Equal(["Fri"], student.SchedulePreference!.PreferredDays);
        }

        [Fact]
        public async Task SchedulePreference_KeepsTheZoneTheParentChoseIn_DefaultingToTheirAccountZone()
        {
            // Reported live: a Melbourne parent's "6:00 PM" was read as 6:00 PM India time.
            var (parentUser, child) = await SeedParentWithChildAsync();
            var service = CreateSchedulePreferenceService();

            var chosen = ValidPreference();
            chosen.TimeZoneId = "Australia/Melbourne";
            Assert.Equal("Australia/Melbourne", (await service.SaveForParentAsync(parentUser.Id, child.Id, chosen)).TimeZoneId);

            // No (or an unknown) zone sent: the parent account's own zone is used.
            var unknown = ValidPreference();
            unknown.TimeZoneId = "Not/AZone";
            var saved = await service.SaveForParentAsync(parentUser.Id, child.Id, unknown);
            var accountZone = await _db.Context.Users.Where(u => u.Id == parentUser.Id).Select(u => u.TimeZoneId).FirstAsync();
            Assert.Equal(accountZone, saved.TimeZoneId);

            var student = (await CreateEnrollmentService().ListAllStudentsAsync()).Single();
            Assert.Equal(accountZone, student.SchedulePreference!.TimeZoneId);
        }

        [Fact]
        public async Task SchedulePreference_GroupBatch_AcceptsTwoDistinctSlotsPerDay()
        {
            var (parentUser, child) = await SeedParentWithChildAsync();
            var service = CreateSchedulePreferenceService();

            var group = ValidPreference();
            group.DayTimes = new() { ["Mon"] = "16:00,18:00", ["Thu"] = "17:00,20:00" };
            var saved = await service.SaveForParentAsync(parentUser.Id, child.Id, group);
            Assert.Equal("16:00,18:00", saved.DayTimes["Mon"]);

            var sameSlotTwice = ValidPreference();
            sameSlotTwice.DayTimes = new() { ["Mon"] = "16:00,16:00", ["Thu"] = "17:00,20:00" };
            await Assert.ThrowsAsync<DomainValidationException>(() => service.SaveForParentAsync(parentUser.Id, child.Id, sameSlotTwice));

            var threeSlots = ValidPreference();
            threeSlots.DayTimes = new() { ["Mon"] = "16:00,17:00,18:00", ["Thu"] = "17:00,20:00" };
            await Assert.ThrowsAsync<DomainValidationException>(() => service.SaveForParentAsync(parentUser.Id, child.Id, threeSlots));
        }

        [Fact]
        public async Task SchedulePreference_RejectsAnotherFamiliesChild_AndBadSchedules()
        {
            var (parentUser, child) = await SeedParentWithChildAsync();
            var (otherParent, _) = await SeedParentWithChildAsync();
            var service = CreateSchedulePreferenceService();

            await Assert.ThrowsAsync<NotFoundException>(() => service.SaveForParentAsync(otherParent.Id, child.Id, ValidPreference()));

            var wrongCount = ValidPreference(); wrongCount.DaysPerWeek = 3;
            await Assert.ThrowsAsync<DomainValidationException>(() => service.SaveForParentAsync(parentUser.Id, child.Id, wrongCount));

            var missingTime = ValidPreference(); missingTime.DayTimes.Remove("Thu");
            await Assert.ThrowsAsync<DomainValidationException>(() => service.SaveForParentAsync(parentUser.Id, child.Id, missingTime));

            var pastStart = ValidPreference(); pastStart.PreferredStartDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-10));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.SaveForParentAsync(parentUser.Id, child.Id, pastStart));
        }

        /// <summary>A holiday is a calendar date in the academy's time zone (Asia/Kolkata), so a session's holiday date is its local date,
        /// not its UTC date. The two differ for part of every day, which made these tests fail depending on the hour they ran.</summary>
        private static DateOnly LocalHolidayDate(DateTime utc) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId)));

        [Fact]
        public async Task CreateHoliday_CancelsClashingSessions_WithoutShiftingThem()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var holidayDate = LocalHolidayDate(session.ScheduledStartAtUtc);
            var sessionCountBefore = await _db.Context.ClassSessions.CountAsync();
            _db.Context.ChangeTracker.Clear();

            await CreateAcademicOpsService().CreateHolidayAsync(new SaveHolidayRequest
            {
                Name = "Surprise Holiday",
                Date = holidayDate,
            });

            var original = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Cancelled, original.Status); // only the holiday's class is cancelled
            Assert.Equal(sessionCountBefore, await _db.Context.ClassSessions.CountAsync()); // nothing created / shifted
            Assert.False(await _db.Context.ClassSessions.AnyAsync(s => s.CarriedForwardFromSessionId == session.Id));
        }

        [Fact]
        public async Task ReconcileHolidays_CancelsSessionsOnAnExistingHoliday_AndUndoesOldCarryForwards()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var holidayDate = LocalHolidayDate(session.ScheduledStartAtUtc);
            _db.Context.Holidays.Add(new Holiday { Date = holidayDate, Name = "Imported-over holiday" });

            // An old-rule shifted copy: original cancelled "carried forward", replacement the next day.
            var shifted = new ClassSession
            {
                BatchId = session.BatchId,
                TeacherProfileId = session.TeacherProfileId,
                Type = SessionType.Regular,
                Status = SessionStatus.CarriedForward,
                ScheduledStartAtUtc = session.ScheduledStartAtUtc.AddDays(1),
                ScheduledEndAtUtc = session.ScheduledEndAtUtc.AddDays(1),
                CarriedForwardFromSessionId = session.Id,
            };
            var tracked = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            tracked.Status = SessionStatus.Cancelled;
            tracked.CancellationReason = "By Admin: holiday — Old; carried forward to 2026-10-03";
            _db.Context.ClassSessions.Add(shifted);
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var (cancelled, removed) = await CreateAcademicOpsService().ReconcileHolidaysAsync();

            Assert.Equal(1, removed);
            Assert.False(await _db.Context.ClassSessions.AnyAsync(s => s.Id == shifted.Id)); // shifted copy gone
            var original = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Cancelled, original.Status);
            Assert.DoesNotContain("carried forward", original.CancellationReason);
            Assert.Equal((0, 0), await CreateAcademicOpsService().ReconcileHolidaysAsync()); // idempotent
        }

        [Fact]
        public async Task ReconcileHolidays_CancelsAScheduledSessionStillOnAHoliday()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            _db.Context.Holidays.Add(new Holiday { Date = LocalHolidayDate(session.ScheduledStartAtUtc), Name = "Holiday" });
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var (cancelled, removed) = await CreateAcademicOpsService().ReconcileHolidaysAsync();

            Assert.Equal((1, 0), (cancelled, removed));
            Assert.Equal(SessionStatus.Cancelled, (await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id)).Status);
        }

        /// <summary>
        /// The clash window used to be [holidayDate 00:00 UTC, +1 day) — treating the holiday's
        /// own local calendar date as if it were already a UTC boundary. A session at 02:00 IST
        /// the day AFTER the holiday is 20:30 UTC ON the holiday's own date, which fell inside
        /// that UTC-naive window and was wrongly auto-cancelled and carried forward a week, even
        /// though in local (real) calendar terms it was never on the holiday at all.
        /// </summary>
        [Fact]
        public async Task CreateHoliday_DoesNotWronglyCancelTheFollowingDaysEarlyMorningSession()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();
            var holidayDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));

            // 02:00 IST the day AFTER the holiday == 20:30 UTC on the holiday's own date.
            var sessionStart = holidayDate.ToDateTime(new TimeOnly(20, 30), DateTimeKind.Utc);
            await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                BatchId = batch.Id,
                TeacherProfileId = teacher.Id,
                Type = SessionType.Regular,
                ScheduledStartAtUtc = sessionStart,
                ScheduledEndAtUtc = sessionStart.AddMinutes(45),
            });
            var session = await _db.Context.ClassSessions.FirstAsync();
            _db.Context.ChangeTracker.Clear();

            await CreateAcademicOpsService().CreateHolidayAsync(new SaveHolidayRequest
            {
                Name = "Independence Day",
                Date = holidayDate,
            });

            var untouched = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Scheduled, untouched.Status); // never touched — it was never actually on the holiday
        }

        [Fact]
        public async Task FinalizeAndMarkPaid_PersistStatus_AndEmailSalarySlip()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var payoutService = CreatePayoutService();
            await payoutService.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 900,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            await SeedFullTeacherAttendanceAsync(session);
            await CreateSessionService().CompleteAsync(session.Id); // accrues the earning
            var payout = await _db.Context.Payouts.FirstAsync();
            _db.Context.ChangeTracker.Clear(); // fresh request scope

            await payoutService.FinalizeAsync(payout.Id);
            _db.Context.ChangeTracker.Clear();

            // Persistence check (the AsNoTracking-mutation bug this caught): re-read from the DB.
            var finalized = await _db.Context.Payouts.FirstAsync(p => p.Id == payout.Id);
            Assert.Equal(PayoutStatus.Finalized, finalized.Status);
            Assert.Equal(40500, finalized.TotalAmount); // 900/min * 45 min
            _db.Context.ChangeTracker.Clear();

            await payoutService.MarkPaidAsync(payout.Id);
            _db.Context.ChangeTracker.Clear();
            var paid = await _db.Context.Payouts.FirstAsync(p => p.Id == payout.Id);
            Assert.Equal(PayoutStatus.Paid, paid.Status);

            // Salary slip auto-emailed on payment processing (client feedback #5)
            Assert.Contains(_emailSender.Sent, m => m.Subject.Contains("Salary slip"));
        }

        [Fact]
        public async Task ApproveLeave_Persists_AndNotifiesCoreTeamAndAffectedParents()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var teacher = await _db.Context.TeacherProfiles.FirstAsync();

            // A core-team RM + a parent with an actively enrolled child in the teacher's batch
            await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var parentUser = await _db.SeedUserAsync($"lp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "L", IsActive = true };
            // "Affected" parents = families whose class the leave actually cancels, so the
            // leave window covers one of this batch's classes.
            var covered = new ClassSession
            {
                BatchId = batch.Id, TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(12).AddHours(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(12).AddHours(2),
            };
            _db.Context.AddRange(parentProfile, child, covered,
                new BatchEnrollment { BatchId = batch.Id, Child = child, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            var ops = CreateAcademicOpsService();
            var leave = await ops.SubmitLeaveAsync(teacher.UserId, new SubmitLeaveRequest
            {
                StartAtUtc = DateTime.UtcNow.AddDays(12),
                EndAtUtc = DateTime.UtcNow.AddDays(12).AddHours(3),
                Reason = "Conference",
            });
            _db.Context.ChangeTracker.Clear();
            _emailSender.Sent.Clear();

            await ops.ReviewLeaveAsync(leave.Id, new ReviewLeaveRequest { Approve = true });
            _db.Context.ChangeTracker.Clear();

            // Persistence check (the AsNoTracking-mutation bug this caught)
            var stored = await _db.Context.LeaveRequests.FirstAsync(l => l.Id == leave.Id);
            Assert.Equal(LeaveStatus.Approved, stored.Status);

            // Client feedback #10: core team + affected parents are notified
            Assert.Contains(_emailSender.Sent, m => m.Subject.StartsWith("Teacher on leave"));
            // Client feedback (later): the parent email names the specific cancelled class(es) so
            // it isn't confused with the earlier 1-hour reminder, not just a vague leave window.
            var parentMail = Assert.Single(_emailSender.Sent, m => m.To == parentUser.Email);
            Assert.StartsWith("Class cancelled", parentMail.Subject);
            Assert.Contains(batch.Name, parentMail.Body);
        }

        /// <summary>
        /// Client-reported gap: a demo's parent/lead previously got no automated email at all when
        /// the assigned teacher's leave cancelled their demo — only internal admission staff were
        /// told, and had to remember to pass it on themselves. This is on top of the 1-hour
        /// SessionReminderBackgroundService reminder they'd already received, which is exactly what
        /// made the missing follow-up confusing.
        /// </summary>
        [Fact]
        public async Task ApproveLeave_CancelsDemo_EmailsLeadDirectly_AndStillAlertsAdmissionStaff()
        {
            var admissionUser = await _db.SeedUserAsync($"admission-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var demoStart = DateTime.UtcNow.AddDays(3);
            var (session, booking) = await SeedDemoSessionAsync($"lead-{Guid.NewGuid():N}@test.com", startAtUtc: demoStart);
            var teacherUserId = session.TeacherProfile.UserId;
            _db.CurrentUser.UserId = null; // SubmitLeaveAsync below runs as the teacher, not the demo helper's leftover actor

            var ops = CreateAcademicOpsService();
            var leave = await ops.SubmitLeaveAsync(teacherUserId, new SubmitLeaveRequest
            {
                StartAtUtc = demoStart.AddHours(-1),
                EndAtUtc = demoStart.AddHours(1),
                Reason = "Family emergency",
            });
            _db.Context.ChangeTracker.Clear();
            _emailSender.Sent.Clear();

            await ops.ReviewLeaveAsync(leave.Id, new ReviewLeaveRequest { Approve = true });

            // The lead is emailed directly — previously this never happened at all.
            var leadMail = Assert.Single(_emailSender.Sent, m => m.To == booking.ParentEmail);
            Assert.Contains("cancelled", leadMail.Subject, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(booking.ChildName, leadMail.Body);

            // Admission staff still get their own alert to actually reassign/reschedule it.
            Assert.Contains(_emailSender.Sent, m => m.To == admissionUser.Email && m.Subject.Contains("Demo(s) cancelled"));

            _db.Context.ChangeTracker.Clear();
            var cancelled = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Cancelled, cancelled.Status);
        }

        [Fact]
        public async Task Gamification_StarGrant_AutoAwardsMilestone_AtThreshold()
        {
            var gamification = CreateGamificationService();
            // A real session id — StudentAward.ClassSessionId is a FK.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var sessionId = session.Id;
            // GrantAsync now requires genuine session participation — the session's own
            // assigned teacher is a valid caller.
            var callerId = (await _db.Context.TeacherProfiles.FindAsync(session.TeacherProfileId))!.UserId;

            await gamification.GrantAsync(callerId, new GrantAwardRequest { SessionId = sessionId, ParticipantName = "Aarav", Points = 2 });
            var afterTwo = await gamification.GetLeaderboardAsync(sessionId, 10);
            Assert.Equal(2, afterTwo.Single().Stars);
            Assert.Empty(afterTwo.Single().Badges);

            // Crossing 3 stars auto-grants the "Rising Star" milestone.
            var granted = await gamification.GrantAsync(callerId, new GrantAwardRequest { SessionId = sessionId, ParticipantName = "Aarav", Points = 1 });
            Assert.Contains(granted, a => a.Kind == AwardKind.Milestone);

            var afterThree = await gamification.GetLeaderboardAsync(sessionId, 10);
            Assert.Equal(3, afterThree.Single().Stars);
            Assert.NotEmpty(afterThree.Single().Badges);
        }

        [Fact]
        public async Task AdminAndRmPortals_GetLeadsAndDemoScheduling_SoNewAdmissionWithoutDemoIsReachable()
        {
            foreach (var portal in new[] { "admin", "subadmin" })
            {
                _db.Context.MenuItems.Add(new domain.Entities.Navigation.MenuItem
                {
                    Portal = portal, Section = "People", Label = "Enrollment Review", Path = $"/{portal}/enrollments", Icon = "ClipboardList",
                    SectionOrder = 2, SortOrder = 3, IsActive = true, RequiredModule = PermissionModule.Admission.ToString(),
                });
            }
            await _db.Context.SaveChangesAsync();

            await iucs.meettomanage.api.Data.DatabaseInitializer.EnsureAdmissionPipelineMenusAsync(_db.Context);
            await _db.Context.SaveChangesAsync();
            await iucs.meettomanage.api.Data.DatabaseInitializer.EnsureAdmissionPipelineMenusAsync(_db.Context);
            await _db.Context.SaveChangesAsync();

            var paths = _db.Context.MenuItems.Select(m => m.Path).ToList();
            Assert.Equal(paths.Count, paths.Distinct().Count());
            foreach (var path in new[] { "/admin/leads", "/admin/demo-scheduling", "/subadmin/leads", "/subadmin/demo-scheduling" })
            {
                Assert.Contains(path, paths);
            }
            Assert.Equal(PermissionModule.Admission.ToString(), _db.Context.MenuItems.Single(m => m.Path == "/subadmin/leads").RequiredModule);
        }

        [Fact]
        public async Task PresetPortals_GetAMenuItemForEveryGrantableModule_WithoutTouchingTheirOwnScreens()
        {
            // Reported live: a Coordinator granted Parent Tickets saw no menu item for it.
            _db.Context.MenuItems.AddRange(
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "subadmin", Section = "Delegated Work", Label = "Parent Tickets", Path = "/subadmin/support-tickets", Icon = "LifeBuoy",
                    SectionOrder = 2, SortOrder = 4, IsActive = true, RequiredModule = PermissionModule.SupportTickets.ToString(),
                },
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "subadmin", Section = "Finance", Label = "Billing & Finance", Path = "/subadmin/billing", Icon = "Wallet",
                    SectionOrder = 5, SortOrder = 0, IsActive = true, RequiredModule = PermissionModule.BillingFinance.ToString(),
                },
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "admission", Section = "CRM", Label = "Payment Tracking", Path = "/admission/payments", Icon = "Wallet",
                    SectionOrder = 2, SortOrder = 1, IsActive = true, RequiredModule = PermissionModule.BillingFinance.ToString(),
                });
            await _db.Context.SaveChangesAsync();

            await iucs.meettomanage.api.Data.DatabaseInitializer.EnsurePresetPortalModuleMenusAsync(_db.Context);
            await _db.Context.SaveChangesAsync();
            await iucs.meettomanage.api.Data.DatabaseInitializer.EnsurePresetPortalModuleMenusAsync(_db.Context);
            await _db.Context.SaveChangesAsync();

            var paths = _db.Context.MenuItems.Select(m => m.Path).ToList();
            Assert.Equal(paths.Count, paths.Distinct().Count());
            Assert.Contains("/coordinator/support-tickets", paths);
            Assert.Contains("/admission/support-tickets", paths);
            Assert.Contains("/management/support-tickets", paths);
            Assert.Contains("/coordinator/billing", paths);
            // Admission already covers Billing with its own Payment Tracking screen -- unchanged.
            Assert.DoesNotContain("/admission/billing", paths);

            var coordinatorTickets = _db.Context.MenuItems.Single(m => m.Path == "/coordinator/support-tickets");
            Assert.Equal(PermissionModule.SupportTickets.ToString(), coordinatorTickets.RequiredModule);
        }

        [Fact]
        public async Task SubAdminModuleMenus_AreIdempotent_AndGatedByGrantedModule()
        {
            var rm = await _db.SeedUserAsync($"rm-menu-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            // A database seeded before the module menus existed: only the old baseline rows.
            _db.Context.MenuItems.AddRange(
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "subadmin", Label = "Dashboard", Path = "/subadmin", Icon = "LayoutDashboard",
                    SectionOrder = 0, SortOrder = 0, IsActive = true, RequiredModule = null,
                },
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "subadmin", Section = "Delegated Work", Label = "Batches", Path = "/subadmin/batches", Icon = "Layers",
                    SectionOrder = 2, SortOrder = 0, IsActive = true, RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
                });
            await _db.Context.SaveChangesAsync();

            await iucs.meettomanage.api.Data.DatabaseInitializer.EnsureSubAdminModuleMenusAsync(_db.Context);
            await _db.Context.SaveChangesAsync();
            await iucs.meettomanage.api.Data.DatabaseInitializer.EnsureSubAdminModuleMenusAsync(_db.Context);
            await _db.Context.SaveChangesAsync();

            var paths = _db.Context.MenuItems.Where(m => m.Portal == "subadmin").Select(m => m.Path).ToList();
            Assert.Equal(paths.Count, paths.Distinct().Count());
            Assert.Contains("/subadmin/resources", paths);

            // Content & Resources granted only → its item appears; Billing's stays hidden.
            var menu = await CreateMenuService().GetForUserAsync(rm.Id, UserRole.SubAdmin, [PermissionModule.ContentAccessManagement.ToString()]);
            Assert.Contains(menu, m => m.Path == "/subadmin/resources");
            Assert.DoesNotContain(menu, m => m.Path == "/subadmin/billing");
            Assert.DoesNotContain(menu, m => m.Path == "/subadmin/courses");
        }

        [Fact]
        public async Task Menu_ForUser_FiltersItemsByRolePermission()
        {
            var subAdmin = await _db.SeedUserAsync($"menu-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            _db.Context.MenuItems.AddRange(
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "subadmin", Label = "Dashboard", Path = "/subadmin", Icon = "LayoutDashboard",
                    SectionOrder = 0, SortOrder = 0, IsActive = true, RequiredModule = null,
                },
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "subadmin", Label = "Billing", Path = "/subadmin/billing", Icon = "Receipt",
                    SectionOrder = 1, SortOrder = 0, IsActive = true, RequiredModule = PermissionModule.BillingFinance.ToString(),
                });
            await _db.Context.SaveChangesAsync();

            var service = CreateMenuService();

            // Role grants no BillingFinance view → the gated item is hidden, the ungated one stays.
            var withoutBilling = await service.GetForUserAsync(subAdmin.Id, UserRole.SubAdmin, []);
            Assert.Contains(withoutBilling, m => m.Path == "/subadmin");
            Assert.DoesNotContain(withoutBilling, m => m.Path == "/subadmin/billing");

            // Grant BillingFinance view → the gated item appears.
            var withBilling = await service.GetForUserAsync(subAdmin.Id, UserRole.SubAdmin, [PermissionModule.BillingFinance.ToString()]);
            Assert.Contains(withBilling, m => m.Path == "/subadmin/billing");

            // Admin bypasses the gate entirely.
            var adminUser = await _db.SeedUserAsync($"menuadmin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.Context.MenuItems.Add(new domain.Entities.Navigation.MenuItem
            {
                Portal = "admin", Label = "Billing", Path = "/admin/billing", Icon = "Receipt",
                SectionOrder = 0, SortOrder = 0, IsActive = true, RequiredModule = PermissionModule.BillingFinance.ToString(),
            });
            await _db.Context.SaveChangesAsync();
            var adminMenu = await service.GetForUserAsync(adminUser.Id, UserRole.Admin, []);
            Assert.Contains(adminMenu, m => m.Path == "/admin/billing");
        }

        [Fact]
        public async Task Menu_ModuleAccess_EnforcesDisabledStateWithinUsersPortal()
        {
            var admin = await _db.SeedUserAsync($"feature-admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.Context.MenuItems.AddRange(
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "admin", Label = "Courses", Path = "/admin/courses", Icon = "BookOpen",
                    SectionOrder = 1, SortOrder = 0, IsActive = false,
                    RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
                },
                new domain.Entities.Navigation.MenuItem
                {
                    // The same module being active in another portal must not enable it for Admins.
                    Portal = "teacher", Label = "Classes", Path = "/teacher/classes", Icon = "BookOpen",
                    SectionOrder = 1, SortOrder = 0, IsActive = true,
                    RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
                });
            await _db.Context.SaveChangesAsync();

            var service = CreateMenuService();
            Assert.False(await service.IsModuleEnabledForUserAsync(
                admin.Id, UserRole.Admin, PermissionModule.CourseBatchManagement.ToString()));

            var adminCourse = await _db.Context.MenuItems.SingleAsync(m => m.Path == "/admin/courses");
            adminCourse.IsActive = true;
            await _db.Context.SaveChangesAsync();

            Assert.True(await service.IsModuleEnabledForUserAsync(
                admin.Id, UserRole.Admin, PermissionModule.CourseBatchManagement.ToString()));
            Assert.True(await service.IsModuleEnabledForUserAsync(
                admin.Id, UserRole.Admin, PermissionModule.SystemMonitoring.ToString()));
        }

        [Fact]
        public async Task Menu_DisabledFeature_RejectsPermissionProtectedApi()
        {
            var admin = await _db.SeedUserAsync($"feature-api-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.Context.MenuItems.Add(new domain.Entities.Navigation.MenuItem
            {
                Portal = "admin", Label = "Courses", Path = "/admin/courses", Icon = "BookOpen",
                IsActive = false, RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
            });
            await _db.Context.SaveChangesAsync();

            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [
                    new(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                    new(System.Security.Claims.ClaimTypes.Role, nameof(UserRole.Admin)),
                ], "test")),
            };
            Microsoft.AspNetCore.Http.EndpointHttpContextExtensions.SetEndpoint(context, new Microsoft.AspNetCore.Http.Endpoint(
                _ => Task.CompletedTask,
                new Microsoft.AspNetCore.Http.EndpointMetadataCollection(
                    new iucs.meettomanage.api.Auth.HasPermissionAttribute(PermissionModule.CourseBatchManagement, PermissionAction.View)),
                "courses-api"));
            context.RequestServices = MenuServices();
            var called = false;
            var middleware = new iucs.meettomanage.api.Auth.AcademyFeatureAccessMiddleware(_ =>
            {
                called = true;
                return Task.CompletedTask;
            });

            await Assert.ThrowsAsync<ForbiddenException>(() => middleware.InvokeAsync(context));
            Assert.False(called);
        }

        [Fact]
        public async Task Menu_DisabledFeature_RejectsRoleOnlyPathProtectedApi()
        {
            var teacher = await _db.SeedUserAsync($"feature-path-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.MenuItems.Add(new domain.Entities.Navigation.MenuItem
            {
                Portal = "teacher", Label = "Homework", Path = "/teacher/homework", Icon = "BookOpenCheck",
                IsActive = false, RequiredModule = PermissionModule.SessionCalendarManagement.ToString(),
            });
            await _db.Context.SaveChangesAsync();

            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [
                    new(System.Security.Claims.ClaimTypes.NameIdentifier, teacher.Id.ToString()),
                    new(System.Security.Claims.ClaimTypes.Role, nameof(UserRole.Teacher)),
                ], "test")),
            };
            Microsoft.AspNetCore.Http.EndpointHttpContextExtensions.SetEndpoint(context, new Microsoft.AspNetCore.Http.Endpoint(
                _ => Task.CompletedTask,
                new Microsoft.AspNetCore.Http.EndpointMetadataCollection(
                    new iucs.meettomanage.api.Auth.AcademyFeaturePathAttribute("homework")),
                "homework-api"));
            context.RequestServices = MenuServices();
            var middleware = new iucs.meettomanage.api.Auth.AcademyFeatureAccessMiddleware(_ => Task.CompletedTask);

            await Assert.ThrowsAsync<ForbiddenException>(() => middleware.InvokeAsync(context));
        }

        [Fact]
        public async Task Menu_ResourceApi_RemainsAvailableForTeacherClassesWhenResourcesMenuIsDisabled()
        {
            var teacher = await _db.SeedUserAsync($"feature-classes-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.MenuItems.AddRange(
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "teacher", Label = "Resources", Path = "/teacher/resources", Icon = "FolderOpen",
                    IsActive = false,
                },
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "teacher", Label = "My Classes", Path = "/teacher/classes", Icon = "CalendarClock",
                    IsActive = true,
                });
            await _db.Context.SaveChangesAsync();

            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [
                    new(System.Security.Claims.ClaimTypes.NameIdentifier, teacher.Id.ToString()),
                    new(System.Security.Claims.ClaimTypes.Role, nameof(UserRole.Teacher)),
                ], "test")),
            };
            Microsoft.AspNetCore.Http.EndpointHttpContextExtensions.SetEndpoint(context, new Microsoft.AspNetCore.Http.Endpoint(
                _ => Task.CompletedTask,
                new Microsoft.AspNetCore.Http.EndpointMetadataCollection(
                    new iucs.meettomanage.api.Auth.AcademyFeaturePathAttribute("resources", "classes")),
                "teacher-resource-api"));
            context.RequestServices = MenuServices();
            var called = false;
            var middleware = new iucs.meettomanage.api.Auth.AcademyFeatureAccessMiddleware(_ =>
            {
                called = true;
                return Task.CompletedTask;
            });

            await middleware.InvokeAsync(context);

            Assert.True(called);
        }

        [Fact]
        public async Task Menu_FeatureGate_NeverBuildsTheMenuServiceForATenantlessRequest()
        {
            // Stands in for health probes and the platform console, where building the menu
            // service throws because no academy database is bound.
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                RequestServices = new ServiceCollection()
                    .AddScoped<IMenuService>(_ => throw new InvalidOperationException("No tenant."))
                    .BuildServiceProvider(),
            };
            var called = false;
            var middleware = new iucs.meettomanage.api.Auth.AcademyFeatureAccessMiddleware(_ =>
            {
                called = true;
                return Task.CompletedTask;
            });

            await middleware.InvokeAsync(context);

            Assert.True(called);
        }

        private IServiceProvider MenuServices() =>
            new ServiceCollection().AddSingleton<IMenuService>(CreateMenuService()).BuildServiceProvider();

        [Fact]
        public async Task Menu_BulkAccess_UpdatesDependentModuleAtomically()
        {
            var first = new domain.Entities.Navigation.MenuItem
            {
                Portal = "admin", Label = "Courses", Path = "/admin/courses", Icon = "BookOpen",
                IsActive = true, RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
            };
            var second = new domain.Entities.Navigation.MenuItem
            {
                Portal = "admin", Label = "Batches", Path = "/admin/batches", Icon = "Layers",
                IsActive = true, RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
            };
            _db.Context.MenuItems.AddRange(first, second);
            await _db.Context.SaveChangesAsync();

            await CreateMenuService().UpdateAccessAsync(new BulkMenuAccessRequest
            {
                Items = [new BulkMenuAccessChange { Id = first.Id, IsActive = false }],
            });

            Assert.False((await _db.Context.MenuItems.FindAsync(first.Id))!.IsActive);
            Assert.False((await _db.Context.MenuItems.FindAsync(second.Id))!.IsActive);
        }

        [Fact]
        public async Task Menu_Schedule_HidesFeatureOutsideConfiguredWindow()
        {
            var admin = await _db.SeedUserAsync($"feature-schedule-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.Context.MenuItems.Add(new domain.Entities.Navigation.MenuItem
            {
                Portal = "admin", Label = "Future Courses", Path = "/admin/future-courses", Icon = "BookOpen",
                IsActive = true, ActiveFromUtc = DateTime.UtcNow.AddHours(1),
                RequiredModule = PermissionModule.CourseBatchManagement.ToString(),
            });
            await _db.Context.SaveChangesAsync();

            var menu = await CreateMenuService().GetForUserAsync(admin.Id, UserRole.Admin, []);
            Assert.DoesNotContain(menu, item => item.Path == "/admin/future-courses");
        }

        [Fact]
        public async Task Menu_RequiredRecoveryControls_CannotBeDisabledOrDeleted()
        {
            var settings = new domain.Entities.Navigation.MenuItem
            {
                Portal = "admin", Label = "Settings", Path = "/admin/settings", Icon = "Settings",
                IsActive = true, RequiredModule = PermissionModule.Settings.ToString(),
            };
            _db.Context.MenuItems.Add(settings);
            await _db.Context.SaveChangesAsync();
            var service = CreateMenuService();

            var request = new SaveMenuItemRequest
            {
                Portal = "admin", Label = settings.Label, Path = settings.Path, Icon = settings.Icon,
                IsActive = false, RequiredModule = settings.RequiredModule,
            };
            await Assert.ThrowsAsync<DomainValidationException>(() => service.UpdateAsync(settings.Id, request));
            request.IsActive = true;
            request.ActiveUntilUtc = DateTime.UtcNow.AddHours(1);
            await Assert.ThrowsAsync<DomainValidationException>(() => service.UpdateAsync(settings.Id, request));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.DeleteAsync(settings.Id));
        }

        [Fact]
        public async Task Menu_EnablementChange_AuditContainsActorPortalAndPreviousValue()
        {
            var actor = await _db.SeedUserAsync($"feature-auditor-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.CurrentUser.UserId = actor.Id;
            var service = CreateMenuService();
            var created = await service.CreateAsync(new SaveMenuItemRequest
            {
                Portal = "teacher", Label = "Optional Resources", Path = "/teacher/optional-resources",
                Icon = "FolderOpen", IsActive = true,
            });

            await service.UpdateAsync(created.Id, new SaveMenuItemRequest
            {
                Portal = created.Portal, Label = created.Label, Path = created.Path,
                Icon = created.Icon, IsActive = false,
                DisabledMessage = "Contact the academy administrator.",
            });

            var audit = await _auditLog.ListAsync(nameof(domain.Entities.Navigation.MenuItem), AuditAction.Update, 1, 20);
            var entry = Assert.Single(audit.Items, item => item.EntityId == created.Id.ToString());
            Assert.Equal(actor.Id, entry.ActorUserId);
            Assert.Contains("\"portal\":\"teacher\"", entry.ChangesJson);
            Assert.Contains("\"previousIsActive\":true", entry.ChangesJson);
            Assert.Contains("\"newIsActive\":false", entry.ChangesJson);
        }

        [Fact]
        public async Task Menu_ExecutiveRole_ResolvesOwnPortal_AndShowsAdminAndManagementItemsByPermission()
        {
            // The "admin-management" persona: a Sub Admin whose RoleDefinition.DefaultRoute is
            // "/executive". Its portal menu mixes Admin-style and Management-style items, and which
            // ones show is decided only by the modules the role grants — nothing hardcoded per role.
            var role = new domain.Entities.Users.RoleDefinition
            {
                Name = $"admin-management-{Guid.NewGuid():N}", DisplayName = "Admin & Management", DefaultRoute = "/executive",
            };
            _db.Context.RoleDefinitions.Add(role);
            var user = await _db.SeedUserAsync($"exec-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            user.RoleDefinitionId = role.Id;
            _db.Context.MenuItems.AddRange(
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "executive", Label = "Overall Dashboard", Path = "/executive", Icon = "LayoutDashboard",
                    SectionOrder = 0, SortOrder = 0, IsActive = true, RequiredModule = null,
                },
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "executive", Section = "Management", Label = "Revenue & Courses", Path = "/executive/revenue", Icon = "TrendingUp",
                    SectionOrder = 1, SortOrder = 0, IsActive = true, RequiredModule = PermissionModule.ReportsAnalytics.ToString(),
                },
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "executive", Section = "Finance", Label = "Billing & Finance", Path = "/executive/billing", Icon = "Receipt",
                    SectionOrder = 2, SortOrder = 0, IsActive = true, RequiredModule = PermissionModule.BillingFinance.ToString(),
                },
                // Same path in another portal must never leak in.
                new domain.Entities.Navigation.MenuItem
                {
                    Portal = "management", Label = "Revenue & Courses", Path = "/management/revenue", Icon = "TrendingUp",
                    SectionOrder = 0, SortOrder = 0, IsActive = true, RequiredModule = null,
                });
            await _db.Context.SaveChangesAsync();

            var service = CreateMenuService();

            var managementOnly = await service.GetForUserAsync(user.Id, UserRole.SubAdmin, [PermissionModule.ReportsAnalytics.ToString()]);
            Assert.Contains(managementOnly, m => m.Path == "/executive/revenue");
            Assert.DoesNotContain(managementOnly, m => m.Path == "/executive/billing");
            Assert.DoesNotContain(managementOnly, m => m.Portal != "executive");

            var both = await service.GetForUserAsync(
                user.Id, UserRole.SubAdmin,
                [PermissionModule.ReportsAnalytics.ToString(), PermissionModule.BillingFinance.ToString()]);
            Assert.Contains(both, m => m.Path == "/executive/revenue");
            Assert.Contains(both, m => m.Path == "/executive/billing");
        }

        [Fact]
        public async Task Login_Succeeds_WithValidCredentials()
        {
            await _db.SeedUserAsync("admin@test.com", _hasher.Hash("4821"), UserRole.Admin);

            var response = await CreateAuthService().LoginAsync(
                new LoginRequest { Email = "admin@test.com", Pin = "4821" });

            Assert.Equal("test-token", response.AccessToken);
            Assert.Equal(UserRole.Admin, response.User.Role);
        }

        [Fact]
        public async Task Login_ParentCanSignInWithMobileNumber_InAnyFormat()
        {
            var parent = await _db.SeedUserAsync(ParentLogin.PlaceholderEmail("9876543210"), _hasher.Hash("4821"), UserRole.Parent);
            parent.Phone = "+91 98765 43210";
            await _db.Context.SaveChangesAsync();

            var response = await CreateAuthService().LoginAsync(new LoginRequest { Email = "09876-543210", Pin = "4821" });
            Assert.Equal(parent.Id, response.User.Id);

            await Assert.ThrowsAsync<UnauthorizedException>(() =>
                CreateAuthService().LoginAsync(new LoginRequest { Email = "9876543210", Pin = "0000" }));
        }

        [Fact]
        public async Task Login_ByMobileNumber_IsParentOnly_AndRefusesAnAmbiguousNumber()
        {
            var staff = await _db.SeedUserAsync("staff@test.com", _hasher.Hash("4821"), UserRole.Teacher);
            staff.Phone = "9000000001";
            var a = await _db.SeedUserAsync("a@test.com", _hasher.Hash("4821"), UserRole.Parent);
            var b = await _db.SeedUserAsync("b@test.com", _hasher.Hash("4821"), UserRole.Parent);
            a.Phone = "9000000002";
            b.Phone = "+91 9000000002";
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<UnauthorizedException>(() =>
                CreateAuthService().LoginAsync(new LoginRequest { Email = "9000000001", Pin = "4821" }));
            await Assert.ThrowsAsync<UnauthorizedException>(() =>
                CreateAuthService().LoginAsync(new LoginRequest { Email = "9000000002", Pin = "4821" }));
            // Email login is unaffected.
            Assert.Equal(a.Id, (await CreateAuthService().LoginAsync(new LoginRequest { Email = "a@test.com", Pin = "4821" })).User.Id);
        }

        [Fact]
        public async Task ChangePin_LetsTheAdminChangeTheirOwnPin_OnlyWithTheCurrentPin()
        {
            // Client: the Admin account had no way to change its own PIN.
            var admin = await _db.SeedUserAsync($"cp-{Guid.NewGuid():N}@test.com", _hasher.Hash("1234"), UserRole.Admin);
            var auth = CreateAuthService();

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                auth.ChangePinAsync(admin.Id, new ChangePinRequest { CurrentPin = "9999", NewPin = "4321" }));

            await auth.ChangePinAsync(admin.Id, new ChangePinRequest { CurrentPin = "1234", NewPin = "4321" });

            Assert.Equal(admin.Id, (await auth.LoginAsync(new LoginRequest { Email = admin.Email, Pin = "4321" })).User.Id);
            await Assert.ThrowsAsync<UnauthorizedException>(() =>
                auth.LoginAsync(new LoginRequest { Email = admin.Email, Pin = "1234" }));
        }

        [Fact]
        public async Task Login_Fails_WithWrongPin()
        {
            await _db.SeedUserAsync("admin@test.com", _hasher.Hash("4821"), UserRole.Admin);

            await Assert.ThrowsAsync<UnauthorizedException>(() =>
                CreateAuthService().LoginAsync(new LoginRequest { Email = "admin@test.com", Pin = "0000" }));
        }

        /// <summary>
        /// The login endpoint's rate limit (Program.cs) partitions by IP only — with no
        /// per-account counter, an attacker who knows one target's email and spreads attempts
        /// across a few source IPs could otherwise brute-force a 4-digit PIN's full 10,000-value
        /// keyspace against that one account with no server-side signal it's under attack.
        /// </summary>
        [Fact]
        public async Task Login_LocksAccount_AfterRepeatedWrongPin_EvenWithTheCorrectPinAfterward()
        {
            var email = $"lockout-{Guid.NewGuid():N}@test.com";
            await _db.SeedUserAsync(email, _hasher.Hash("4821"), UserRole.Admin);

            for (var i = 0; i < 5; i++)
            {
                await Assert.ThrowsAsync<UnauthorizedException>(() =>
                    CreateAuthService().LoginAsync(new LoginRequest { Email = email, Pin = "0000" }));
            }

            // The 5th wrong attempt above crossed the threshold — even the genuinely correct
            // PIN is now rejected until the lockout window passes.
            var ex = await Assert.ThrowsAsync<UnauthorizedException>(() =>
                CreateAuthService().LoginAsync(new LoginRequest { Email = email, Pin = "4821" }));
            Assert.Contains("Too many failed attempts", ex.Message);
        }

        [Fact]
        public async Task Login_Succeeding_ResetsThePriorFailedAttemptCount()
        {
            var email = $"reset-{Guid.NewGuid():N}@test.com";
            await _db.SeedUserAsync(email, _hasher.Hash("4821"), UserRole.Admin);

            // A few wrong attempts, but never enough to cross the lockout threshold.
            for (var i = 0; i < 3; i++)
            {
                await Assert.ThrowsAsync<UnauthorizedException>(() =>
                    CreateAuthService().LoginAsync(new LoginRequest { Email = email, Pin = "0000" }));
            }

            await CreateAuthService().LoginAsync(new LoginRequest { Email = email, Pin = "4821" });

            var user = await _db.Context.Users.SingleAsync(u => u.Email == email);
            Assert.Equal(0, user.FailedLoginAttempts);
            Assert.Null(user.LockoutEndUtc);
        }

        [Fact]
        public async Task EnrollmentForm_SubmittedTwiceForTheSameChild_ApprovingBothKeepsOneChild()
        {
            // Reported live: a family showed "Elaahi" three times after repeat submissions were approved.
            var parentUser = await _db.SeedUserAsync($"dup-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(profile);
            await _db.Context.SaveChangesAsync();

            var enrollment = CreateEnrollmentService();
            const string answers = "{\"childName\":\"Elaahi Shah\",\"dob\":\"2019-05-01\",\"grade\":\"2\",\"courseInterest\":\"c\"}";
            var first = await enrollment.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = answers });
            await enrollment.ReviewAsync(first.Id, new ReviewEnrollmentFormRequest { Approve = true, ChildDateOfBirth = new DateOnly(2019, 5, 1) });
            var second = await enrollment.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = answers.Replace("Elaahi Shah", "elaahi shah ") });
            var approved = await enrollment.ReviewAsync(second.Id, new ReviewEnrollmentFormRequest { Approve = true, ChildDateOfBirth = new DateOnly(2019, 5, 1) });

            var children = await _db.Context.Children.Where(c => c.ParentProfileId == profile.Id).ToListAsync();
            var child = Assert.Single(children);
            Assert.Equal(child.Id, approved.ChildId);
        }

        [Fact]
        public async Task EnrollmentForm_ForAnExistingChild_EditsInPlace_AndApprovalNeverCreatesASecondChild()
        {
            // Client: counselor-created students' families shared their preferred schedule over
            // WhatsApp; they now fill it in on the portal against the child that already exists.
            var parentUser = await _db.SeedUserAsync($"pref-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parentUser.Id, EnrollmentFormCompleted = true };
            _db.Context.ParentProfiles.Add(profile);
            await _db.Context.SaveChangesAsync();
            var child = new Child { ParentProfileId = profile.Id, FirstName = "Dhiya", LastName = "B" };
            _db.Context.Children.Add(child);
            await _db.Context.SaveChangesAsync();

            var enrollment = CreateEnrollmentService();
            string Answers(string days) =>
                $"{{\"childName\":\"Dhiya B\",\"dob\":\"2020-01-01\",\"grade\":\"1\",\"courseInterest\":\"c\",\"preferredDays\":[{days}],\"startDate\":\"2026-11-01\"}}";
            var first = await enrollment.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = Answers("\"Mon\""), ChildId = child.Id });
            var second = await enrollment.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = Answers("\"Tue\""), ChildId = child.Id });
            Assert.Equal(first.Id, second.Id);
            Assert.Equal(child.Id, second.ChildId);
            Assert.Contains("Tue", second.FormDataJson);

            // Another family's child can't be targeted.
            var otherParent = await _db.SeedUserAsync($"pref-other-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = otherParent.Id });
            await _db.Context.SaveChangesAsync();
            await Assert.ThrowsAsync<NotFoundException>(() =>
                enrollment.SubmitAsync(otherParent.Id, new SubmitEnrollmentFormRequest { FormDataJson = Answers("\"Mon\""), ChildId = child.Id }));

            // Approved without a date of birth: no new child, the existing one is used.
            var approved = await enrollment.ReviewAsync(second.Id, new ReviewEnrollmentFormRequest { Approve = true });
            Assert.Equal("Approved", approved.Status.ToString());
            Assert.Equal(1, await _db.Context.Children.CountAsync(c => c.ParentProfileId == profile.Id));
        }

        [Fact]
        public async Task ApproveAccessRequest_ActuallyGrantsTheRequestedModules_NotJustAStatusFlip()
        {
            // Regression: ReviewAsync used to only flip the request's Status to Approved and
            // email the requester — nothing ever touched SubAdminPermission, so an approved
            // request left the Sub Admin exactly as access-less as before, "No access" on
            // every module they'd asked for.
            var subAdmin = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var access = CreateAccessRequestService();

            var submitted = await access.SubmitAsync(subAdmin.Id, new SubmitAccessRequestRequest
            {
                RequestedModules = [PermissionModule.CourseBatchManagement.ToString(), PermissionModule.SessionCalendarManagement.ToString()],
            });

            await access.ReviewAsync(submitted.Id, admin.Id, new ReviewAccessRequestRequest { Approve = true });

            var grants = await _db.Context.SubAdminPermissions.AsNoTracking()
                .Where(p => p.UserId == subAdmin.Id)
                .ToDictionaryAsync(p => p.Module);
            Assert.True(grants[PermissionModule.CourseBatchManagement.ToString()].CanView);
            Assert.True(grants[PermissionModule.SessionCalendarManagement.ToString()].CanView);
        }

        [Fact]
        public async Task ApproveAccessRequest_NeverDowngradesAModuleAlreadyHeldAtAHigherLevel()
        {
            var subAdmin = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.Context.SubAdminPermissions.Add(new SubAdminPermission
            {
                UserId = subAdmin.Id, Module = PermissionModule.CourseBatchManagement.ToString(),
                CanView = true, CanCreate = true, CanEdit = true,
            });
            await _db.Context.SaveChangesAsync();

            var access = CreateAccessRequestService();
            var submitted = await access.SubmitAsync(subAdmin.Id, new SubmitAccessRequestRequest
            {
                RequestedModules = [PermissionModule.CourseBatchManagement.ToString()],
            });
            await access.ReviewAsync(submitted.Id, admin.Id, new ReviewAccessRequestRequest { Approve = true });

            var grant = await _db.Context.SubAdminPermissions.AsNoTracking()
                .SingleAsync(p => p.UserId == subAdmin.Id && p.Module == PermissionModule.CourseBatchManagement.ToString());
            Assert.True(grant.CanCreate); // untouched, not reset to View-only
            Assert.True(grant.CanEdit);
        }

        [Fact]
        public async Task RejectAccessRequest_GrantsNoPermissions()
        {
            var subAdmin = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var access = CreateAccessRequestService();

            var submitted = await access.SubmitAsync(subAdmin.Id, new SubmitAccessRequestRequest
            {
                RequestedModules = [PermissionModule.CourseBatchManagement.ToString()],
            });
            await access.ReviewAsync(submitted.Id, admin.Id, new ReviewAccessRequestRequest { Approve = false });

            Assert.Empty(await _db.Context.SubAdminPermissions.Where(p => p.UserId == subAdmin.Id).ToListAsync());
        }

        [Fact]
        public async Task GetCurrentAccess_ReflectsAPermissionRevokedAfterLogin_WithoutANewLogin()
        {
            // Backs Program.cs's OnTokenValidated: a permission grant baked into a JWT at login
            // used to stay valid for that token's whole lifetime even after being revoked. This
            // proves the underlying read this fix relies on is genuinely live — same UnitOfWork
            // session throughout, no re-login, no new token — the way a real request's DB round
            // trip would see it after the app itself changed the same rows out from under it.
            var subAdminUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var otherAdmin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.Context.SubAdminPermissions.Add(new SubAdminPermission
            {
                UserId = subAdminUser.Id,
                Module = PermissionModule.BillingFinance.ToString(),
                CanView = true,
            });
            await _db.Context.SaveChangesAsync();
            // UserService.SetPermissionsAsync below re-queries and removes this same row;
            // production hands each request its own DbContext, so the seed instance must not
            // stay tracked here (mirrors the same pattern used for RoleService tests).
            _db.Context.ChangeTracker.Clear();

            var auth = CreateAuthService();
            var beforeRevoke = await auth.GetCurrentAccessAsync(subAdminUser.Id);
            Assert.Contains($"{PermissionModule.BillingFinance.ToString()}:{PermissionAction.View}", beforeRevoke!.Permissions);

            // Revoke it — the same "replace-all" path the real Permissions screen uses.
            await CreateUserService().SetPermissionsAsync(subAdminUser.Id, otherAdmin.Id, []);

            var afterRevoke = await auth.GetCurrentAccessAsync(subAdminUser.Id);
            Assert.DoesNotContain($"{PermissionModule.BillingFinance.ToString()}:{PermissionAction.View}", afterRevoke!.Permissions);
        }

        [Fact]
        public async Task Login_Blocks_InactiveUser()
        {
            await _db.SeedUserAsync("gone@test.com", _hasher.Hash("4821"), status: UserStatus.Inactive);

            await Assert.ThrowsAsync<UnauthorizedException>(() =>
                CreateAuthService().LoginAsync(new LoginRequest { Email = "gone@test.com", Pin = "4821" }));
        }

        [Fact]
        public async Task RequestPinReset_ThenResetPin_ChangesPinAndBurnsToken()
        {
            var user = await _db.SeedUserAsync("reset@test.com", _hasher.Hash("1234"));
            var auth = CreateAuthService();

            await auth.RequestPinResetAsync(new ForgotPinRequest { Email = "reset@test.com" });

            var token = await _db.Context.PinResetTokens.FirstAsync(t => t.UserId == user.Id);
            Assert.Null(token.UsedAtUtc);
            Assert.Single(_emailSender.Sent); // the reset link actually went out

            await auth.ResetPinAsync(new ResetPinRequest { Token = token.Token, NewPin = "9999" });

            var reloaded = await _db.Context.Users.FirstAsync(u => u.Id == user.Id);
            Assert.True(_hasher.Verify("9999", reloaded.PinHash));
            Assert.False(_hasher.Verify("1234", reloaded.PinHash)); // old PIN no longer works
            var burnedToken = await _db.Context.PinResetTokens.FirstAsync(t => t.Id == token.Id);
            Assert.NotNull(burnedToken.UsedAtUtc);

            // Single-use: redeeming the same token again must fail, not silently reset again.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                auth.ResetPinAsync(new ResetPinRequest { Token = token.Token, NewPin = "0000" }));
        }

        [Fact]
        public async Task RequestPinReset_UnknownEmail_ThrowsNotFoundAndSendsNothing()
        {
            var auth = CreateAuthService();

            // Product decision: reveal "no account found" to the caller instead of staying silent.
            await Assert.ThrowsAsync<NotFoundException>(() =>
                auth.RequestPinResetAsync(new ForgotPinRequest { Email = "nobody@test.com" }));

            Assert.Empty(await _db.Context.PinResetTokens.ToListAsync());
            Assert.Empty(_emailSender.Sent);
        }

        [Fact]
        public async Task ResetPin_ExpiredToken_ThrowsAndLeavesPinUnchanged()
        {
            var user = await _db.SeedUserAsync("expired@test.com", _hasher.Hash("1234"));
            _db.Context.PinResetTokens.Add(new PinResetToken
            {
                UserId = user.Id,
                Token = "expired-token-value",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5), // already expired
            });
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateAuthService().ResetPinAsync(new ResetPinRequest { Token = "expired-token-value", NewPin = "5555" }));

            var reloaded = await _db.Context.Users.FirstAsync(u => u.Id == user.Id);
            Assert.True(_hasher.Verify("1234", reloaded.PinHash)); // unchanged
        }

        [Fact]
        public async Task CreateUser_Parent_CreatesProfile_AndEmailsCredentials()
        {
            var dto = await CreateUserService().CreateAsync(new CreateUserRequest
            {
                Email = "Parent@Example.com",
                FirstName = "Rhea",
                LastName = "Kapoor",
                Role = UserRole.Parent,
            });

            Assert.Equal("parent@example.com", dto.Email);
            Assert.Single(_db.Context.ParentProfiles);
            var email = Assert.Single(_emailSender.Sent);
            Assert.Contains("PIN", email.Body);
        }

        [Fact]
        public async Task ListUsers_SkipsARowWithACorruptStoredEnumValue_InsteadOfFailingTheWholePage()
        {
            // Every enum column round-trips as a string; this simulates the real production
            // failure — a users.role value that doesn't match any current UserRole member
            // (stale data, a manual edit, whatever) — by writing one directly, bypassing EF's
            // type-safe API entirely, the same way corrupt data actually gets into a real
            // database.
            var good1 = await _db.SeedUserAsync("good1@test.com", "x", UserRole.Teacher);
            var corrupt = await _db.SeedUserAsync("corrupt@test.com", "x", UserRole.Teacher);
            var good2 = await _db.SeedUserAsync("good2@test.com", "x", UserRole.Teacher);

            await _db.Context.Database.ExecuteSqlRawAsync(
                "UPDATE users SET role = 'NotARealRole' WHERE id = {0}", corrupt.Id);

            var service = CreateUserService();
            var page = await service.ListAsync(role: null, search: null, page: 1, pageSize: 100);

            // The corrupt row is skipped, not defaulted to some guessed role — but it doesn't
            // take the other two rows down with it the way a single ToListAsync() over the
            // whole batch used to.
            Assert.Contains(page.Items, u => u.Id == good1.Id);
            Assert.Contains(page.Items, u => u.Id == good2.Id);
            Assert.DoesNotContain(page.Items, u => u.Id == corrupt.Id);
        }

        [Fact]
        public async Task CreateUser_DuplicateEmail_Throws()
        {
            var service = CreateUserService();
            var request = new CreateUserRequest
            {
                Email = "dup@test.com",
                FirstName = "A",
                LastName = "B",
                Role = UserRole.Teacher,
            };
            await service.CreateAsync(request);

            await Assert.ThrowsAsync<ConflictException>(() => service.CreateAsync(request));
        }

        /// <summary>
        /// Regression test: CreateAsync used to accept any existing RoleDefinitionId for a
        /// new Sub Admin account without checking it against NonSubAdminPresetNames — the
        /// same reserved-name guard UsersController.ApplyPermissionPreset already enforced
        /// for re-assigning an *existing* account's preset. A real production account ended
        /// up with the zero-permission "student" system role (seeded only to back the
        /// Parent's own "Student View" preview) stamped on at creation time as a result.
        /// </summary>
        [Fact]
        public async Task CreateUser_SubAdminWithReservedSystemRolePreset_Throws()
        {
            var studentRole = new RoleDefinition
            {
                Name = "student",
                DisplayName = "Student",
                DefaultRoute = "/student",
                IsSystem = true,
            };
            _db.Context.Add(studentRole);
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var service = CreateUserService();
            await Assert.ThrowsAsync<DomainValidationException>(() => service.CreateAsync(new CreateUserRequest
            {
                Email = $"reserved-preset-{Guid.NewGuid():N}@test.com",
                FirstName = "Someone",
                LastName = "Staff",
                Role = UserRole.SubAdmin,
                RoleDefinitionId = studentRole.Id,
            }));
        }

        /// <summary>
        /// Same reserved-name guard, exercised directly against SetPermissionsAsync rather
        /// than through UsersController.ApplyPermissionPreset — proves the invariant holds at
        /// the service layer itself, not only for the one controller action that currently
        /// remembers to check first.
        /// </summary>
        [Fact]
        public async Task SetPermissions_ReservedSystemRolePreset_Throws()
        {
            var adminUser = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var subAdmin = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var studentRole = new RoleDefinition
            {
                Name = "student",
                DisplayName = "Student",
                DefaultRoute = "/student",
                IsSystem = true,
            };
            _db.Context.Add(studentRole);
            await _db.Context.SaveChangesAsync();

            var service = CreateUserService();
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                service.SetPermissionsAsync(subAdmin.Id, adminUser.Id, [], studentRole.Id));

            var reloaded = await _db.Context.Users.FirstAsync(u => u.Id == subAdmin.Id);
            Assert.Null(reloaded.RoleDefinitionId);
        }

        [Fact]
        public async Task DeleteUser_SoftDeletes_AndFreesUpEmailForReuse()
        {
            var service = CreateUserService();
            var teacherUser = await _db.SeedUserAsync($"del-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var email = teacherUser.Email;
            var adminUser = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);

            await service.DeleteAsync(teacherUser.Id, adminUser.Id);

            await Assert.ThrowsAsync<NotFoundException>(() => service.GetAsync(teacherUser.Id));

            // The email should be free again since the query filter excludes soft-deleted rows.
            var dto = await service.CreateAsync(new CreateUserRequest
            {
                Email = email,
                FirstName = "New",
                LastName = "Teacher",
                Role = UserRole.Teacher,
            });
            Assert.Equal(email.ToLowerInvariant(), dto.Email);
        }

        [Fact]
        public async Task DeleteUser_RefusesSelfDelete_AndLastAdmin()
        {
            var service = CreateUserService();
            var admin = await _db.SeedUserAsync($"solo-admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var otherAdmin = await _db.SeedUserAsync($"other-admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);

            await Assert.ThrowsAsync<DomainValidationException>(() => service.DeleteAsync(admin.Id, admin.Id));

            // Two admins exist — deleting one, called by another Admin, is fine.
            await service.DeleteAsync(otherAdmin.Id, admin.Id);

            // Only "admin" remains now. Its own DeleteAsync(admin.Id, admin.Id) is blocked by
            // the self-delete guard above before it ever reaches the "last admin" ceiling — with
            // the caller-must-be-Admin rule this file also adds (see the test below), that
            // ceiling can no longer be reached via any other legitimate caller either, since a
            // distinct Admin caller always implies at least one admin besides the target still
            // exists. It stays in the code as a defense-in-depth backstop, not dead weight to
            // delete, but there is no longer a legitimate call shape left to pin it against.
        }

        /// <summary>
        /// BUG (authorization audit, 2026-08-22): DeleteAsync's "last admin" guard checked
        /// only how many Admin rows existed, never who was calling — a Sub Admin holding
        /// nothing more than UserManagement:Delete could remove any *non-last* Admin account
        /// outright. Only a genuine Admin caller may delete another Admin account at all.
        /// </summary>
        [Fact]
        public async Task DeleteUser_RefusesANonAdminCaller_DeletingAnAdminAccount()
        {
            var service = CreateUserService();
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var otherAdmin = await _db.SeedUserAsync($"other-admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var subAdmin = await _db.SeedUserAsync($"sa-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);

            await Assert.ThrowsAsync<ForbiddenException>(() => service.DeleteAsync(otherAdmin.Id, subAdmin.Id));

            // The rejected attempt must not have deleted anything.
            Assert.NotNull(await _db.Context.Users.FirstOrDefaultAsync(u => u.Id == otherAdmin.Id));
        }

        [Fact]
        public async Task ChangeUserRole_SwapsProfile_WhenNoOperationalHistory()
        {
            var service = CreateUserService();
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });
            await _db.Context.SaveChangesAsync();

            var dto = await service.ChangeRoleAsync(parentUser.Id, UserRole.Teacher);

            Assert.Equal(UserRole.Teacher, dto.Role);
            Assert.False(await _db.Context.ParentProfiles.AnyAsync(p => p.UserId == parentUser.Id));
            Assert.True(await _db.Context.TeacherProfiles.AnyAsync(t => t.UserId == parentUser.Id));
        }

        [Fact]
        public async Task ChangeUserRole_RefusesParentWithChildren_AndTeacherWithSessions()
        {
            var service = CreateUserService();

            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherUserId = session.TeacherProfileId;
            var teacherUser = await _db.Context.TeacherProfiles.Where(t => t.Id == teacherUserId).Select(t => t.UserId).FirstAsync();
            await Assert.ThrowsAsync<ConflictException>(() => service.ChangeRoleAsync(teacherUser, UserRole.AdmissionTeam));

            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            await _db.Context.SaveChangesAsync();
            _db.Context.Children.Add(new Child { ParentProfileId = parentProfile.Id, FirstName = "Kid", LastName = "Test" });
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<ConflictException>(() => service.ChangeRoleAsync(parentUser.Id, UserRole.Teacher));
        }

        [Fact]
        public async Task ChangeUserRole_RefusesAdminAsSourceOrTarget()
        {
            var service = CreateUserService();
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() => service.ChangeRoleAsync(admin.Id, UserRole.Teacher));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.ChangeRoleAsync(parentUser.Id, UserRole.Admin));
        }

        [Fact]
        public async Task ParentSchedule_IncludesDemoSession_ForLeadWithNoEnrolledChildYet()
        {
            var parentEmail = $"lead-{Guid.NewGuid():N}@test.com";
            var parentUser = await _db.SeedUserAsync(parentEmail, "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });

            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoStart = DateTime.UtcNow.AddDays(1);
            var demoSession = new ClassSession
            {
                BatchId = null,
                TeacherProfile = teacher,
                Type = SessionType.Demo,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = demoStart,
                ScheduledEndAtUtc = demoStart.AddMinutes(30),
            };
            _db.Context.ClassSessions.Add(demoSession);
            _db.Context.DemoBookings.Add(new DemoBooking
            {
                ClassSession = demoSession,
                ParentName = "Lead Parent",
                ParentEmail = parentEmail,
                ChildName = "Prospective Kid",
            });
            await _db.Context.SaveChangesAsync();

            var service = new ParentPortalService(_db.UnitOfWork);
            var schedule = await service.GetScheduleAsync(
                parentUser.Id, demoStart.AddDays(-1), demoStart.AddDays(2));

            var found = Assert.Single(schedule);
            Assert.Equal(demoSession.Id, found.Id);
            Assert.Equal(SessionType.Demo, found.Type);
            // DemoBooking has no Child FK to populate ChildIds from (still empty here, by
            // design), but its own free-text ChildName should carry through so the portal
            // can at least label whose demo this is.
            Assert.Empty(found.ChildIds);
            Assert.Equal("Prospective Kid", found.DemoChildName);
        }

        [Fact]
        public async Task CreateDemoBooking_ConfirmationEmail_IncludesJitsiJoinLink()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var dto = await CreateDemoBookingService().CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = "lead@test.com",
                ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });

            // The email carries the stable, self-resolving join redirect now (see
            // DemoBookingService.BuildStableJoinUrl) rather than a raw Jitsi URL with the
            // domain/token baked in at send time -- that's what let a parent's copy of the link
            // go stale (and 404) independently of the teacher's own always-fresh join.
            var email = Assert.Single(_emailSender.Sent, e => e.To == "lead@test.com");
            Assert.Contains($"https://api.meettomanage.cloud/api/demo-bookings/{dto.Id}/join", email.Body);
        }

        [Fact]
        public async Task CreateDemoBooking_WithoutEmail_NeedsAMobileNumber_AndKeysTheLeadByIt()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();
            var start = DateTime.UtcNow.AddDays(1);

            await Assert.ThrowsAsync<DomainValidationException>(() => CreateDemoBookingService().CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "No Contact", ChildName = "Kid", TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            }));

            var dto = await CreateDemoBookingService().CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "WhatsApp Parent", ParentEmail = "", ParentPhone = "+91 98765 43210", ChildName = "Kid",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });
            Assert.Equal(ParentLogin.PlaceholderEmail("9876543210"), dto.ParentEmail);
            Assert.False(ParentLogin.IsDeliverable(dto.ParentEmail));
        }

        [Fact]
        public async Task ManualAdmission_ForNoEmailParent_CreatesPhoneLogin_InvoiceAndLink_ThenEnrollsOnFullPayment()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var plan = new PackagePlan { Name = "Monthly", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 2000 };
            var account = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" };
            _db.Context.AddRange(teacher, plan, account);
            await _db.Context.SaveChangesAsync();
            var start = DateTime.UtcNow.AddDays(1);
            var demoService = CreateDemoBookingService();
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Asha Rao", ParentPhone = "9876543210", ChildName = "Riya",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });

            var billing = CreateBillingService();
            var admission = new ManualAdmissionService(
                _db.UnitOfWork, demoService, CreateUserService(), CreateEnrollmentService(), billing, CreateBatchService(),
                _auditLog, AdmissionConfiguration(), NullLogger<ManualAdmissionService>.Instance);
            var result = await admission.AdmitAsync(demo.Id, new ManualAdmissionRequest
            {
                ParentName = "Asha Rao", ParentPhone = "9876543210",
                ChildFirstName = "Riya", ChildLastName = "Rao", ChildDateOfBirth = new DateOnly(2018, 5, 1),
                PackagePlanId = plan.Id,
            });

            Assert.Equal("9876543210", result.LoginId);
            Assert.Matches(@"^\d{4}$", result.TemporaryPin!);
            Assert.Equal(2000, result.AmountDue);
            Assert.NotNull(result.PaymentLinkUrl);
            Assert.Contains(result.PaymentLinkUrl!, result.WhatsAppMessage);
            Assert.Contains(result.TemporaryPin!, result.WhatsAppMessage);
            Assert.Equal(ConversionStatus.PaymentPending, result.Booking.ConversionStatus);

            // The parent signs in with their mobile number and the PIN from the WhatsApp message.
            var login = await CreateAuthService().LoginAsync(new LoginRequest { Email = "98765 43210", Pin = result.TemporaryPin! });
            Assert.Equal(result.ParentUserId, login.User.Id);
            var child = await _db.Context.Children.SingleAsync(c => c.Id == result.ChildId);
            Assert.True(child.IsActive);

            // Can't admit the same demo twice.
            await Assert.ThrowsAsync<DomainValidationException>(() => admission.AdmitAsync(demo.Id, new ManualAdmissionRequest
            {
                ParentName = "Asha Rao", ParentPhone = "9876543210", ChildFirstName = "Riya",
                ChildDateOfBirth = new DateOnly(2018, 5, 1), PackagePlanId = plan.Id,
            }));

            // Part payment keeps it pending; the full fee makes it a real enrollment.
            await billing.RecordPaymentAsync(result.InvoiceId!.Value, new RecordPaymentRequest { Amount = 500 });
            Assert.Equal(ConversionStatus.PaymentPending, (await demoService.GetAsync(demo.Id)).ConversionStatus);
            await billing.RecordPaymentAsync(result.InvoiceId!.Value, new RecordPaymentRequest { Amount = 1500 });
            Assert.Equal(ConversionStatus.Enrolled, (await demoService.GetAsync(demo.Id)).ConversionStatus);
        }

        [Fact]
        public async Task ManualAdmission_WithoutPlans_InvoicesTheCourseFee_AndAllowsAnEditedAmount()
        {
            // The org bills per course (no package plans at all), so admission must work from
            // the course: its price by default, or the fee the counselor agreed with the parent.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Super Reader", Type = CourseType.Group,
                DurationMinutes = 45, Price = 9500, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            _db.Context.AddRange(teacher, category, course,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var admission = new ManualAdmissionService(
                _db.UnitOfWork, demoService, CreateUserService(), CreateEnrollmentService(), CreateBillingService(), CreateBatchService(),
                _auditLog, AdmissionConfiguration(), NullLogger<ManualAdmissionService>.Instance);

            var options = await admission.GetOptionsAsync();
            Assert.Contains(options.Courses, c => c.Id == course.Id && c.Price == 9500);

            async Task<ManualAdmissionResultDto> Admit(string phone, decimal? amount, int dayOffset)
            {
                var start = DateTime.UtcNow.AddDays(dayOffset);
                var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
                {
                    ParentName = "Parent", ParentPhone = phone, ChildName = "Kid",
                    TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
                });
                return await admission.AdmitAsync(demo.Id, new ManualAdmissionRequest
                {
                    ParentName = "Parent", ParentPhone = phone, ChildFirstName = "Kid",
                    ChildDateOfBirth = new DateOnly(2018, 1, 1), CourseId = course.Id, Amount = amount,
                });
            }

            var byPrice = await Admit("9111111111", null, 1);
            Assert.Equal(9500, byPrice.AmountDue);
            Assert.NotNull(byPrice.PaymentLinkUrl);
            Assert.Contains("Super Reader", byPrice.WhatsAppMessage);
            var invoice = await _db.Context.Invoices.SingleAsync(i => i.Id == byPrice.InvoiceId);
            Assert.Equal(course.Id, invoice.CourseId);
            Assert.Equal(byPrice.ChildId, invoice.ChildId);

            var discounted = await Admit("9222222222", 8000, 2);
            Assert.Equal(8000, discounted.AmountDue);
            Assert.Equal(ConversionStatus.PaymentPending, discounted.Booking.ConversionStatus);
        }

        [Fact]
        public async Task ManualAdmission_PlanWithCustomAmount_BillsThatAmountNowAndOnRenewal()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var plan = new PackagePlan { Name = "Monthly", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 2000 };
            _db.Context.AddRange(teacher, plan,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Asha Rao", ParentPhone = "9876500000", ChildName = "Riya",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });
            var admission = new ManualAdmissionService(
                _db.UnitOfWork, demoService, CreateUserService(), CreateEnrollmentService(), CreateBillingService(), CreateBatchService(),
                _auditLog, AdmissionConfiguration(), NullLogger<ManualAdmissionService>.Instance);

            var result = await admission.AdmitAsync(demo.Id, new ManualAdmissionRequest
            {
                ParentName = "Asha Rao", ParentPhone = "9876500000",
                ChildFirstName = "Riya", ChildDateOfBirth = new DateOnly(2018, 5, 1),
                PackagePlanId = plan.Id, Amount = 1500,
            });

            Assert.Equal(1500, result.AmountDue);
            var subscription = await _db.Context.Subscriptions.SingleAsync(s => s.ChildId == result.ChildId);
            Assert.Equal(1500, subscription.PriceOverride);

            // Renewal bills the agreed amount, not the plan's listed price.
            var billing = CreateBillingService();
            await billing.CancelSubscriptionAsync(subscription.Id);
            await billing.RenewSubscriptionAsync(subscription.Id);
            var amounts = await _db.Context.Invoices.AsNoTracking()
                .Where(i => i.SubscriptionId == subscription.Id).Select(i => i.Amount).ToListAsync();
            Assert.Equal(2, amounts.Count);
            Assert.All(amounts, a => Assert.Equal(1500, a));
        }

        [Fact]
        public async Task ManualAdmission_PlanAtZero_LeavesAPaidInvoice_NotAPendingOne()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var plan = new PackagePlan { Name = "Monthly", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 2000 };
            _db.Context.AddRange(teacher, plan,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Zed", ParentPhone = "9876511111", ChildName = "Kid",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });
            var admission = new ManualAdmissionService(
                _db.UnitOfWork, demoService, CreateUserService(), CreateEnrollmentService(), CreateBillingService(), CreateBatchService(),
                _auditLog, AdmissionConfiguration(), NullLogger<ManualAdmissionService>.Instance);

            var result = await admission.AdmitAsync(demo.Id, new ManualAdmissionRequest
            {
                ParentName = "Zed", ParentPhone = "9876511111", ChildFirstName = "Kid",
                ChildDateOfBirth = new DateOnly(2018, 5, 1), PackagePlanId = plan.Id, Amount = 0,
            });

            Assert.Equal(0, result.AmountDue);
            var status = await _db.Context.Invoices.AsNoTracking().Where(i => i.Id == result.InvoiceId).Select(i => i.Status).SingleAsync();
            Assert.Equal(InvoiceStatus.Paid, status);
        }

        [Fact]
        public async Task ReadyForEnrollment_ForEmailParent_SendsTheNewWelcomeEmail_NotTheGenericOne()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Nisha Rao", ParentEmail = "nisha.rao@example.com", ParentPhone = "9555555555", ChildName = "Ira",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });

            _emailSender.Sent.Clear();
            await demoService.UpdateConversionStatusAsync(demo.Id,
                new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.ReadyForEnrollment });

            Assert.DoesNotContain(_emailSender.Sent, m => m.To == "nisha.rao@example.com" && m.Subject.Contains("account is ready"));
            var welcome = Assert.Single(_emailSender.Sent, m => m.To == "nisha.rao@example.com" && m.Subject.Contains("login details"));
            Assert.Contains("Forgot your PIN", welcome.Body);
            var user = await _db.Context.Users.SingleAsync(u => u.Email == "nisha.rao@example.com");
            Assert.Contains(await CreateUserService().RevealPinAsync(user.Id), welcome.Body);
        }

        [Fact]
        public async Task AdmissionInvoices_StopBeingExemptOnceTheLeadIsEnrolled()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Super Reader", Type = CourseType.Group,
                DurationMinutes = 45, Price = 5000, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            _db.Context.AddRange(teacher, category, course,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Dev Shah", ParentEmail = "dev.shah@example.com", ParentPhone = "9666666666", ChildName = "Om",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });
            var admission = new AdmissionPaymentService(
                _db.UnitOfWork, demoService, CreateUserService(), CreateBillingService(), _notifications, _auditLog, AdmissionConfiguration());
            var link = await admission.SendPaymentLinkAsync(demo.Id, new SendAdmissionPaymentLinkRequest { CourseId = course.Id });
            var invoiceId = link.Booking.InvoiceId!.Value;

            Assert.Contains(invoiceId, await AdmissionInvoices.ExemptFromOverdueHandlingAsync(_db.UnitOfWork));

            var booking = await _db.Context.DemoBookings.SingleAsync(b => b.Id == demo.Id);
            booking.ConversionStatus = ConversionStatus.Enrolled;
            await _db.Context.SaveChangesAsync();

            Assert.DoesNotContain(invoiceId, await AdmissionInvoices.ExemptFromOverdueHandlingAsync(_db.UnitOfWork));
        }

        /// <summary>Client request 2026-10-02: two kids in one demo each need their own payment link.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DirectAdmission_FromSharedDemo_UsesTheConfirmedGuardian(bool differentFamily)
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Super Reader", Type = CourseType.Group,
                DurationMinutes = 45, Price = 5000, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            _db.Context.AddRange(teacher, category, course,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Ravi Iyer", ParentEmail = "ravi.iyer@example.com", ParentPhone = "9777777777", ChildName = "Anu",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
                Participants =
                [
                    new DemoParticipantDto { Name = "Kavi", IsChild = true },
                    new DemoParticipantDto { Name = "Other Parent", Email = "other@example.com", Phone = "9888888888" },
                ],
            });

            var sibling = await demoService.CreateDirectAdmissionLeadAsync(new CreateDirectAdmissionLeadRequest
            {
                SiblingOfBookingId = demo.Id, ChildName = "Kavi",
                UseDifferentParent = differentFamily,
                ParentName = "Other Parent", ParentEmail = "other@example.com", ParentPhone = "9888888888",
            });

            Assert.Equal(differentFamily ? "other@example.com" : "ravi.iyer@example.com", sibling.ParentEmail);
            Assert.Equal(differentFamily ? "Other Parent" : "Ravi Iyer", sibling.ParentName);
            Assert.Null(sibling.ClassSessionId);
            Assert.Equal(0m, sibling.PayableAmount);

            var admission = new AdmissionPaymentService(
                _db.UnitOfWork, demoService, CreateUserService(), CreateBillingService(), _notifications, _auditLog, AdmissionConfiguration());
            var first = await admission.SendPaymentLinkAsync(demo.Id, new SendAdmissionPaymentLinkRequest { CourseId = course.Id });
            var second = await admission.SendPaymentLinkAsync(sibling.Id, new SendAdmissionPaymentLinkRequest { CourseId = course.Id, Amount = 4000 });

            Assert.NotEqual(first.PaymentUrl, second.PaymentUrl);
            Assert.NotEqual(first.Booking.InvoiceId, second.Booking.InvoiceId);
            Assert.Contains("Kavi", second.ShareMessage);
            var invoices = await _db.Context.Invoices.Where(i => i.Id == first.Booking.InvoiceId || i.Id == second.Booking.InvoiceId).ToListAsync();
            Assert.Equal(differentFamily ? 2 : 1, invoices.Select(i => i.ParentProfileId).Distinct().Count());
            Assert.All(invoices, i => Assert.NotEqual(InvoiceStatus.Cancelled, i.Status));
            if (!differentFamily) return;

            await CreateBillingService().RecordPaymentAsync(second.Booking.InvoiceId!.Value, new RecordPaymentRequest { Amount = 4000 });
            _emailSender.Sent.Clear();
            var lead = await _db.Context.DemoBookings.SingleAsync(b => b.Id == sibling.Id);
            lead.ParentEmail = "ravi.iyer@example.com";
            await _db.Context.SaveChangesAsync();
            await Assert.ThrowsAsync<DomainValidationException>(() => admission.VerifyAndEnrollAsync(sibling.Id));
            Assert.Empty(_emailSender.Sent);

            lead.ParentEmail = "other@example.com";
            await _db.Context.SaveChangesAsync();
            await admission.VerifyAndEnrollAsync(sibling.Id);
            var welcome = Assert.Single(_emailSender.Sent);
            Assert.Equal("other@example.com", welcome.To);
            Assert.Contains("PIN", welcome.Body);
        }

        /// <summary>Client request 2026-10-02: a family that wants to enroll without a demo.</summary>
        [Fact]
        public async Task DirectAdmission_WithoutADemo_CanBeSentAPaymentLink()
        {
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Super Reader", Type = CourseType.Group,
                DurationMinutes = 45, Price = 5000, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            _db.Context.AddRange(category, course,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();

            var lead = await demoService.CreateDirectAdmissionLeadAsync(new CreateDirectAdmissionLeadRequest
            {
                ParentName = "Pooja", ParentPhone = "9888888888", ChildName = "Tara", ChildAge = 6,
            });

            Assert.Null(lead.ClassSessionId);
            Assert.Null(lead.TeacherProfileId);
            Assert.Equal(ConversionStatus.FollowUpInProgress, lead.ConversionStatus);

            var admission = new AdmissionPaymentService(
                _db.UnitOfWork, demoService, CreateUserService(), CreateBillingService(), _notifications, _auditLog, AdmissionConfiguration());
            var link = await admission.SendPaymentLinkAsync(lead.Id, new SendAdmissionPaymentLinkRequest { CourseId = course.Id });

            Assert.Equal(ConversionStatus.PaymentPending, link.Booking.ConversionStatus);
            Assert.DoesNotContain("demo", link.ShareMessage, StringComparison.OrdinalIgnoreCase);

            await Assert.ThrowsAsync<DomainValidationException>(() => demoService.CreateDirectAdmissionLeadAsync(
                new CreateDirectAdmissionLeadRequest { ParentName = "No Phone", ChildName = "X" }));
        }

        [Fact]
        public async Task ReadyForEnrollment_ForNoEmailParent_HandsStaffTheNewMobileLoginPin()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Meena", ParentPhone = "9333333333", ChildName = "Kid",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });

            var moved = await demoService.UpdateConversionStatusAsync(demo.Id,
                new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.ReadyForEnrollment });

            Assert.NotNull(moved.IssuedLogin);
            Assert.Equal("9333333333", moved.IssuedLogin!.LoginId);
            var login = await CreateAuthService().LoginAsync(new LoginRequest { Email = "9333333333", Pin = moved.IssuedLogin.TemporaryPin });
            Assert.Equal(UserRole.Parent, login.User.Role);
            Assert.Contains(moved.IssuedLogin.TemporaryPin, moved.IssuedLogin.WhatsAppMessage);

            // Only on the move that created it — a later save never re-shows a PIN.
            var again = await demoService.UpdateConversionStatusAsync(demo.Id,
                new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.ReadyForEnrollment, Note = "follow up" });
            Assert.Null(again.IssuedLogin);
        }

        [Fact]
        public async Task ForgotPin_ByMobileForNoEmailParent_AlertsStaffWhoCanResetPins()
        {
            var admin = await _db.SeedUserAsync($"adm-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var parent = await _db.SeedUserAsync(ParentLogin.PlaceholderEmail("9444444444"), "x", UserRole.Parent);
            parent.Phone = "9444444444";
            await _db.Context.SaveChangesAsync();
            _emailSender.Sent.Clear();

            await CreateAuthService().RequestPinResetAsync(new ForgotPinRequest { Email = "+91 94444 44444" });

            Assert.Contains(_emailSender.Sent, m => m.To == admin.Email && m.Subject.Contains("PIN reset requested"));
            Assert.DoesNotContain(_emailSender.Sent, m => m.To == parent.Email);
            Assert.False(await _db.Context.Set<PinResetToken>().AnyAsync(t => t.UserId == parent.Id));
        }

        [Fact]
        public async Task ClassWiseLeave_CanCancelAMakeUpClass_AndOnlyTellsThatBatchsParents()
        {
            // Two bugs caught live: a make-up (CarriedForward) class showed as pickable but the
            // server refused it, and a single cancelled class emailed every parent in every one
            // of the teacher's batches.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "C", Type = CourseType.Group,
                DurationMinutes = 45, Price = 100, TotalSessions = 4, DepartmentId = WellKnownDepartments.Phonics,
            };
            var batchA = new Batch { Course = course, TeacherProfile = teacher, Name = "A", Capacity = 5 };
            var batchB = new Batch { Course = course, TeacherProfile = teacher, Name = "B", Capacity = 5 };
            var parentA = await _db.SeedUserAsync($"pa-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentB = await _db.SeedUserAsync($"pb-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var childA = new Child { ParentProfile = new ParentProfile { UserId = parentA.Id }, FirstName = "A", LastName = "Kid", IsActive = true };
            var childB = new Child { ParentProfile = new ParentProfile { UserId = parentB.Id }, FirstName = "B", LastName = "Kid", IsActive = true };
            var makeUp = new ClassSession
            {
                Batch = batchA, TeacherProfile = teacher, Status = SessionStatus.CarriedForward,
                ScheduledStartAtUtc = DateTime.UtcNow.AddHours(2), ScheduledEndAtUtc = DateTime.UtcNow.AddHours(2).AddMinutes(45),
            };
            _db.Context.AddRange(teacher, category, course, batchA, batchB, childA, childB, makeUp);
            await _db.Context.SaveChangesAsync();
            _db.Context.AddRange(
                new BatchEnrollment { BatchId = batchA.Id, ChildId = childA.Id, Status = EnrollmentStatus.Active },
                new BatchEnrollment { BatchId = batchB.Id, ChildId = childB.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            var ops = CreateAcademicOpsService();
            await ops.SetLeaveAllowanceAsync(new SaveLeaveAllowanceRequest { MonthlyAllowance = 5 });
            _emailSender.Sent.Clear();

            var leave = await ops.SubmitLeaveAsync(teacherUser.Id, new SubmitLeaveRequest
            {
                SessionIds = [makeUp.Id], Reason = "Urgent family situation",
            });

            Assert.Equal(LeaveStatus.Approved, leave.Status);
            Assert.Equal(SessionStatus.Cancelled, (await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.Id == makeUp.Id)).Status);
            Assert.Contains(_emailSender.Sent, m => m.To == parentA.Email);
            Assert.DoesNotContain(_emailSender.Sent, m => m.To == parentB.Email);
        }

        [Fact]
        public async Task FeeSuspension_WaitsUntilThePaidClassesAreUsedUp()
        {
            // Client rule: an overdue invoice must not suspend a child while even one class
            // they've paid for is still to come. 4-class course, half paid = 2 paid classes.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Four Class Course", Type = CourseType.Group,
                DurationMinutes = 45, Price = 4000, TotalSessions = 4, DepartmentId = WellKnownDepartments.Phonics,
            };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "B", Capacity = 5 };
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One", IsActive = true };
            var unpaidChild = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "Two", IsActive = true };
            _db.Context.AddRange(teacher, category, course, batch, parentProfile, child, unpaidChild,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            _db.Context.AddRange(
                new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id, Status = EnrollmentStatus.Active },
                new BatchEnrollment { BatchId = batch.Id, ChildId = unpaidChild.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            async Task<Guid> Invoice(Guid childId, Guid? courseId, decimal paid)
            {
                var dto = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
                {
                    ParentProfileId = parentProfile.Id, ChildId = childId, CourseId = courseId,
                    DepartmentId = WellKnownDepartments.Phonics, Amount = 4000,
                    DueDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10),
                });
                var entity = await _db.Context.Invoices.SingleAsync(i => i.Id == dto.Id);
                entity.AmountPaid = paid;
                await _db.Context.SaveChangesAsync();
                return dto.Id;
            }
            var halfPaid = await Invoice(child.Id, course.Id, 2000);
            var nothingPaid = await Invoice(unpaidChild.Id, course.Id, 0);
            var noCourse = await Invoice(child.Id, null, 2000);

            async Task CompleteClass(int day)
            {
                _db.Context.Add(new ClassSession
                {
                    BatchId = batch.Id, TeacherProfileId = teacher.Id, Status = SessionStatus.Completed,
                    ScheduledStartAtUtc = DateTime.UtcNow.AddDays(day), ScheduledEndAtUtc = DateTime.UtcNow.AddDays(day).AddMinutes(45),
                });
                await _db.Context.SaveChangesAsync();
            }

            var ids = new[] { halfPaid, nothingPaid, noCourse };
            await CompleteClass(1);
            var exempt = await PaidClasses.WithClassesLeftAsync(_db.UnitOfWork, ids);
            Assert.Contains(halfPaid, exempt);           // 1 of 2 paid classes done → not suspended
            Assert.DoesNotContain(nothingPaid, exempt);  // nothing paid → no paid classes
            Assert.DoesNotContain(noCourse, exempt);     // can't be measured in classes

            await CompleteClass(2);
            exempt = await PaidClasses.WithClassesLeftAsync(_db.UnitOfWork, ids);
            Assert.DoesNotContain(halfPaid, exempt);     // both paid classes done → suspend now
        }

        [Fact]
        public async Task StaffPaymentLink_ForAFirstTimeParent_GoesThroughTheTermsPage()
        {
            // Reported live: staff shared a raw Razorpay link and a new parent paid without ever
            // seeing the Terms & Conditions. A first-time parent's link is now the portal /pay page.
            var parentUser = await _db.SeedUserAsync($"tf-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(profile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = profile.Id, DepartmentId = WellKnownDepartments.Phonics,
                Amount = 3000, DueDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7),
            });
            var admission = new AdmissionPaymentService(
                _db.UnitOfWork, CreateDemoBookingService(), CreateUserService(), billing, _notifications, _auditLog, AdmissionConfiguration());

            var link = await admission.TermsFirstPayLinkAsync(invoice.Id);
            Assert.NotNull(link);
            Assert.Contains("/pay/i", link!.Url);
            var token = link.Url[(link.Url.IndexOf("/pay/", StringComparison.Ordinal) + 5)..];

            var page = await admission.GetPublicPaymentAsync(token);
            Assert.True(page.TermsRequired);
            Assert.Equal(3000, page.Amount);
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                admission.StartPublicPaymentAsync(token, new StartPublicAdmissionPaymentRequest { TermsAccepted = false }));
            var started = await admission.StartPublicPaymentAsync(token, new StartPublicAdmissionPaymentRequest { TermsAccepted = true });
            Assert.StartsWith("https://pay.test/", started.Url);

            // Accepted once → from now on the raw gateway link is fine (no Terms page needed).
            Assert.NotNull((await _db.Context.ParentProfiles.AsNoTracking().SingleAsync(p => p.Id == profile.Id)).TermsAcceptedAtUtc);
            Assert.Null(await admission.TermsFirstPayLinkAsync(invoice.Id));

            // A tampered code is rejected.
            var tampered = token[..^1] + (token[^1] == 'a' ? 'b' : 'a');
            await Assert.ThrowsAsync<NotFoundException>(() => admission.GetPublicPaymentAsync(tampered));
        }

        [Fact]
        public async Task StaffPaymentLink_WhenPaid_IsCreditedByTheGatewayWebhook()
        {
            // Regression: a link made by staff (Payments "Payment link", manual admission) had no
            // pending transaction, so the gateway's "paid" webhook found nothing and the parent's
            // money was never credited to the invoice.
            var parentUser = await _db.SeedUserAsync($"lnk-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "Phonics Cash", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "Cash", GatewayAccountRef = "c" },
                new Integration { Key = "razorpay", Name = "Razorpay", Category = IntegrationCategory.PaymentGateway, IsEnabled = true, ConfigJson = "{}" });
            await _db.Context.SaveChangesAsync();
            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics,
                Amount = 3000, DueDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7),
            });

            var link = await billing.CreatePaymentLinkAsync(invoice.Id);
            await billing.SettleGatewayTransactionAsync(link.GatewayReference, true, "pay_link_1", null);

            var paid = await _db.Context.Invoices.AsNoTracking().SingleAsync(i => i.Id == invoice.Id);
            Assert.Equal(InvoiceStatus.Paid, paid.Status);
            Assert.Equal(3000, paid.AmountPaid);
        }

        [Fact]
        public async Task ResolveLiveJoinUrl_ForThePrimaryParent_ResolvesTheCurrentRoom()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoService = CreateDemoBookingService();
            var dto = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = "join-parent@test.com",
                ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddHours(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddHours(1).AddMinutes(30),
            });

            var url = await demoService.ResolveLiveJoinUrlAsync(dto.Id, participantId: null);

            // 2026-09-15 fix: this now points at the app's own "/guest-join" bridge (so the
            // parent gets the real interactive classroom, not a bare Jitsi call) rather than a
            // raw Jitsi URL with the room id literally in it -- resolve the token it carries the
            // same way the anonymous landing page would, to confirm it's still the right room.
            Assert.NotNull(url);
            Assert.Contains("/guest-join?token=", url);
            var join = await CreateSessionService().GetGuestJoinAsync(ExtractGuestJoinToken(url!));
            Assert.Equal(dto.MeetingRoomId, join.Room);
            Assert.Equal("Lead Parent", join.DisplayName);
            Assert.True(join.SkipPrejoin);
        }

        /// <summary>Pulls the ?token= value back out of a "/guest-join?token=..." URL, same as
        /// the frontend's own useSearchParams().get("token") would.</summary>
        private static string ExtractGuestJoinToken(string guestJoinUrl) =>
            Uri.UnescapeDataString(guestJoinUrl.Split("token=")[1]);

        [Fact]
        public async Task ResolveLiveJoinUrl_UnknownBooking_ReturnsNull()
        {
            var url = await CreateDemoBookingService().ResolveLiveJoinUrlAsync(Guid.NewGuid(), participantId: null);

            Assert.Null(url);
        }

        [Fact]
        public async Task ResolveLiveJoinUrl_LongAfterTheOriginalSchedule_StillResolves()
        {
            // "No expire" per explicit product decision: a demo whose scheduled time is long
            // past (missed, or just revisited later) must still resolve -- only a deleted
            // booking (DeleteAsync) or an unrelated participant id return null now.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoService = CreateDemoBookingService();
            var dto = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = "long-past-parent@test.com",
                ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-90),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-90).AddMinutes(30),
            });

            var url = await demoService.ResolveLiveJoinUrlAsync(dto.Id, participantId: null);

            // Same "no time-based cutoff" contract as before, now proven all the way through the
            // new bridge token too: GetGuestJoinAsync deliberately skips its own expiry/live-
            // status gate for a "named guest" (demo) link, unlike an RM-generated Guest Link.
            Assert.NotNull(url);
            var join = await CreateSessionService().GetGuestJoinAsync(ExtractGuestJoinToken(url!));
            Assert.Equal(dto.MeetingRoomId, join.Room);
        }

        [Fact]
        public async Task DeleteAsync_RemovesTheBooking_AndTheLinkStopsResolving()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoService = CreateDemoBookingService();
            var dto = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = "to-delete@test.com",
                ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddHours(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddHours(1).AddMinutes(30),
            });

            await demoService.DeleteAsync(dto.Id);

            await Assert.ThrowsAsync<NotFoundException>(() => demoService.GetAsync(dto.Id));
            Assert.Null(await demoService.ResolveLiveJoinUrlAsync(dto.Id, participantId: null));

            var session = await _db.Context.ClassSessions.SingleAsync(s => s.Id == dto.ClassSessionId);
            Assert.Equal(SessionStatus.Cancelled, session.Status);
        }

        [Fact]
        public async Task DeleteAsync_RejectsAnAlreadyEnrolledBooking()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoService = CreateDemoBookingService();
            var dto = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = "already-enrolled@test.com",
                ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddHours(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddHours(1).AddMinutes(30),
            });

            var booking = await _db.Context.DemoBookings.SingleAsync(b => b.Id == dto.Id);
            booking.ConversionStatus = ConversionStatus.Enrolled;
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() => demoService.DeleteAsync(dto.Id));
        }

        [Fact]
        public async Task ResolveLiveJoinUrl_ForAnInvitedParticipant_ResolvesTheirOwnLink_AndRejectsAnUnrelatedParticipantId()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoService = CreateDemoBookingService();
            var dto = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = "primary-parent@test.com",
                ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddHours(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddHours(1).AddMinutes(30),
                Participants = [new DemoParticipantDto { Name = "Grandma", Email = "grandma@test.com" }],
            });

            var participantId = _db.Context.DemoParticipants.Single(p => p.Email == "grandma@test.com").Id;
            var participantUrl = await demoService.ResolveLiveJoinUrlAsync(dto.Id, participantId);
            Assert.NotNull(participantUrl);

            var unrelatedUrl = await demoService.ResolveLiveJoinUrlAsync(dto.Id, Guid.NewGuid());
            Assert.Null(unrelatedUrl);
        }

        [Fact]
        public async Task CreateDemoBooking_SucceedsAndReturnsTheBooking_EvenWhenConfirmationEmailFails()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var service = new DemoBookingService(
                _db.UnitOfWork, _auditLog, new ThrowingEmailSender(), _emailTemplates,
                new FakeCrmNotifier(), new FakeJitsiTokenService(), _notifications, CreateUserService(), CreateSessionService(),
                new ConfigurationBuilder().Build(), NullLogger<DemoBookingService>.Instance);

            // An SMTP failure (confirmed in production logs as an uncaught exception here) must
            // not turn an already-committed booking into a 500 — the booking is real by the time
            // this code runs, and a delivery failure shouldn't undo confirming that to the caller.
            var dto = await service.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = "lead2@test.com",
                ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });

            Assert.NotEqual(Guid.Empty, dto.Id);
            Assert.NotNull(await _db.Context.DemoBookings.FirstOrDefaultAsync(b => b.Id == dto.Id));
        }

        [Fact]
        public async Task ReassignTeacher_NotifiesBothTeachers_AndRecordsAuditHistory()
        {
            var oldTeacherUser = await _db.SeedUserAsync($"old-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var newTeacherUser = await _db.SeedUserAsync($"new-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var oldTeacher = new TeacherProfile { UserId = oldTeacherUser.Id };
            var newTeacher = new TeacherProfile { UserId = newTeacherUser.Id };
            _db.Context.TeacherProfiles.AddRange(oldTeacher, newTeacher);
            await _db.Context.SaveChangesAsync();

            var demoBooking = CreateDemoBookingService();
            var booking = await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Parent", ParentEmail = "reassign-parent@test.com", ChildName = "Kid",
                TeacherProfileId = oldTeacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });
            _emailSender.Sent.Clear();

            var reassigned = await demoBooking.ReassignTeacherAsync(booking.Id,
                new ReassignTeacherRequest { TeacherProfileId = newTeacher.Id, Reason = "Original teacher called in sick" });

            Assert.Equal(newTeacher.Id, reassigned.TeacherProfileId);

            // Regression: overriding a demo's assigned teacher had no notification path at all --
            // the newly-assigned teacher had to check their dashboard to find out, and the
            // displaced teacher kept preparing for a demo that was no longer theirs.
            Assert.Contains(_emailSender.Sent, m => m.To == newTeacherUser.Email && m.Subject.Contains("assigned a demo"));
            Assert.Contains(_emailSender.Sent, m => m.To == oldTeacherUser.Email && m.Subject.Contains("unassigned"));

            var history = await demoBooking.GetReassignmentHistoryAsync(booking.Id);
            var entry = Assert.Single(history);
            Assert.Equal("Original teacher called in sick", entry.Reason);
            Assert.Equal($"{newTeacherUser.FirstName} {newTeacherUser.LastName}", entry.NewTeacherName);
            Assert.Equal($"{oldTeacherUser.FirstName} {oldTeacherUser.LastName}", entry.OldTeacherName);
        }

        [Fact]
        public async Task ReassignTeacher_RejectsWhenNewTeacherAlreadyBusyAtThatSlot()
        {
            var teacherAUser = await _db.SeedUserAsync($"a-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacherBUser = await _db.SeedUserAsync($"b-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacherA = new TeacherProfile { UserId = teacherAUser.Id };
            var teacherB = new TeacherProfile { UserId = teacherBUser.Id };
            _db.Context.TeacherProfiles.AddRange(teacherA, teacherB);
            await _db.Context.SaveChangesAsync();

            var demoBooking = CreateDemoBookingService();
            var slotStart = DateTime.UtcNow.AddDays(2);

            // Teacher B is already busy with this other booking at the exact slot in question.
            await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Other Parent", ParentEmail = "other-parent@test.com", ChildName = "Other Kid",
                TeacherProfileId = teacherB.Id,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(30),
            });

            var booking = await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Parent", ParentEmail = "busy-conflict-parent@test.com", ChildName = "Kid",
                TeacherProfileId = teacherA.Id,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(30),
            });

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                demoBooking.ReassignTeacherAsync(booking.Id, new ReassignTeacherRequest { TeacherProfileId = teacherB.Id }));
        }

        [Fact]
        public async Task ReassignTeacher_RejectsOnceTheDemoIsNoLongerScheduled()
        {
            var oldTeacherUser = await _db.SeedUserAsync($"old2-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var newTeacherUser = await _db.SeedUserAsync($"new2-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var oldTeacher = new TeacherProfile { UserId = oldTeacherUser.Id };
            var newTeacher = new TeacherProfile { UserId = newTeacherUser.Id };
            _db.Context.TeacherProfiles.AddRange(oldTeacher, newTeacher);
            await _db.Context.SaveChangesAsync();

            var demoBooking = CreateDemoBookingService();
            var booking = await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Parent", ParentEmail = "already-done-parent@test.com", ChildName = "Kid",
                TeacherProfileId = oldTeacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });

            // Regression: the frontend only offers "Reassign" for a still-scheduled demo, but
            // that's a UI convenience, not the actual boundary -- a booking reached directly by
            // id (already completed, cancelled, or converted) must not be silently reassignable,
            // which would email a teacher about a demo that has nothing to do with them anymore.
            await demoBooking.UpdateConversionStatusAsync(booking.Id, new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.NotInterested });

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                demoBooking.ReassignTeacherAsync(booking.Id, new ReassignTeacherRequest { TeacherProfileId = newTeacher.Id }));
        }

        [Fact]
        public async Task Counselor_CanCancelTheirOwnDemo_AndTheTeachersSlotIsFreed()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            var counselor = await _db.SeedUserAsync($"ac-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            await _db.Context.SaveChangesAsync();

            _db.CurrentUser.UserId = counselor.Id;
            var demoService = new DemoBookingService(_db.UnitOfWork, _auditLog, _emailSender, _emailTemplates, new FakeCrmNotifier(), new FakeJitsiTokenService(), _notifications, CreateUserService(), CreateSessionService(), new ConfigurationBuilder().Build(), NullLogger<DemoBookingService>.Instance, _db.CurrentUser);
            var booking = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Parent", ParentEmail = $"cancel-{Guid.NewGuid():N}@test.com", ParentPhone = "9000000001", ChildName = "Kid",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });

            var cancelled = await demoService.UpdateConversionStatusAsync(
                booking.Id, new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.NotInterested });

            Assert.Equal(ConversionStatus.NotInterested, cancelled.ConversionStatus);
            var session = await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.Id == booking.ClassSessionId);
            Assert.Equal(SessionStatus.Cancelled, session.Status);
        }

        [Fact]
        public async Task ReadyForEnrollment_CreatesTheParentsLoginAndEmailsCredentials()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var demoBooking = CreateDemoBookingService();
            var booking = await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Rhea Kapoor", ParentEmail = $"rfe-{Guid.NewGuid():N}@test.com", ParentPhone = "9000000000",
                ChildName = "Kid", TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });
            _emailSender.Sent.Clear(); // discard the booking-confirmation email; only the credentials email matters here

            await demoBooking.UpdateConversionStatusAsync(
                booking.Id, new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.ReadyForEnrollment });

            var user = await _db.Context.Users.AsNoTracking().SingleAsync(u => u.Email == booking.ParentEmail.ToLowerInvariant());
            Assert.Equal(UserRole.Parent, user.Role);
            Assert.Equal("Rhea", user.FirstName);
            Assert.Equal("Kapoor", user.LastName);
            Assert.Single(_db.Context.ParentProfiles.Where(p => p.UserId == user.Id));

            var email = Assert.Single(_emailSender.Sent);
            Assert.Contains("PIN", email.Body);
        }

        [Fact]
        public async Task ReadyForEnrollment_ReusesAnExistingAccount_InsteadOfCreatingADuplicateOrResendingCredentials()
        {
            // The sibling/repeat-lead case: this parent already has a login from an earlier
            // demo (or was added directly through Users) -- moving a second demo to
            // ReadyForEnrollment must not create a second account for the same email, and
            // must not re-email credentials to someone who can already sign in.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var parentEmail = $"existing-{Guid.NewGuid():N}@test.com";
            await CreateUserService().CreateAsync(new CreateUserRequest
            {
                Email = parentEmail, FirstName = "Existing", LastName = "Parent", Role = UserRole.Parent,
            });
            _emailSender.Sent.Clear();

            var demoBooking = CreateDemoBookingService();
            var booking = await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Existing Parent", ParentEmail = parentEmail, TeacherProfileId = teacher.Id,
                ChildName = "Second Kid",
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });
            _emailSender.Sent.Clear(); // discard the booking-confirmation email too

            await demoBooking.UpdateConversionStatusAsync(
                booking.Id, new UpdateConversionStatusRequest { ConversionStatus = ConversionStatus.ReadyForEnrollment });

            Assert.Equal(1, await _db.Context.Users.CountAsync(u => u.Email == parentEmail));
            Assert.Empty(_emailSender.Sent); // no re-sent credentials
        }

        [Fact]
        public async Task TeacherWorkload_FlagsBusyTeacherAndOrdersFreeTeachersFirst()
        {
            var freeTeacherUser = await _db.SeedUserAsync($"free-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var busyTeacherUser = await _db.SeedUserAsync($"busy-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var freeTeacher = new TeacherProfile { UserId = freeTeacherUser.Id };
            var busyTeacher = new TeacherProfile { UserId = busyTeacherUser.Id };
            _db.Context.TeacherProfiles.AddRange(freeTeacher, busyTeacher);
            await _db.Context.SaveChangesAsync();

            var demoBooking = CreateDemoBookingService();
            var slotStart = DateTime.UtcNow.AddDays(3);

            await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Other Parent", ParentEmail = "workload-other@test.com", ChildName = "Other Kid",
                TeacherProfileId = busyTeacher.Id,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(30),
            });

            var booking = await demoBooking.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Parent", ParentEmail = "workload-parent@test.com", ChildName = "Kid",
                TeacherProfileId = freeTeacher.Id,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(30),
            });

            var workload = await demoBooking.GetTeacherWorkloadAsync(booking.Id);

            var busyEntry = workload.Single(w => w.TeacherProfileId == busyTeacher.Id);
            Assert.True(busyEntry.IsBusyAtSlot);
            var freeIndex = workload.ToList().FindIndex(w => w.TeacherProfileId == freeTeacher.Id);
            var busyIndex = workload.ToList().FindIndex(w => w.TeacherProfileId == busyTeacher.Id);
            Assert.True(freeIndex < busyIndex);
        }

        [Fact]
        public async Task CreateDemoBooking_RejectsExplicitTeacher_AlreadyBookedAtThatTime()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var start = DateTime.UtcNow.AddDays(1);
            var end = start.AddMinutes(30);
            var service = CreateDemoBookingService();

            await service.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "First Parent",
                ParentEmail = "first@test.com",
                ChildName = "Kid One",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = start,
                ScheduledEndAtUtc = end,
            });

            // Same teacher, overlapping slot, explicitly requested this time instead of
            // auto-assigned — must be rejected the same way auto-assign already avoids it.
            await Assert.ThrowsAsync<DomainValidationException>(() => service.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Second Parent",
                ParentEmail = "second@test.com",
                ChildName = "Kid Two",
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = start.AddMinutes(10),
                ScheduledEndAtUtc = end.AddMinutes(10),
            }));

            Assert.Equal(1, await _db.Context.DemoBookings.CountAsync(b => b.ChildName == "Kid One" || b.ChildName == "Kid Two"));
        }

        [Fact]
        public void JitsiLinkBuilder_UsesConfiguredDomain_WhenIntegrationConfigured()
        {
            var url = JitsiLinkBuilder.BuildJoinUrl("trn-abc123", """{"domain":"meet.example.org"}""");
            Assert.Equal("https://meet.example.org/trn-abc123", url);
        }

        [Fact]
        public void JitsiLinkBuilder_FallsBackToDefaultDomain_WhenConfigMissingOrMalformed()
        {
            Assert.Equal("https://meet.techmisai.com/trn-abc123", JitsiLinkBuilder.BuildJoinUrl("trn-abc123", null));
            Assert.Equal("https://meet.techmisai.com/trn-abc123", JitsiLinkBuilder.BuildJoinUrl("trn-abc123", "not-json"));
        }

        /// <summary>
        /// Jitsi's web client reads the token only from the query string — carried in the
        /// "#" fragment it was silently ignored, which dropped a moderator into the lobby
        /// (verified live on UAT). The display name stays a fragment config override.
        /// </summary>
        [Fact]
        public void JitsiLinkBuilder_PutsTheTokenInTheQueryString_NotTheFragment()
        {
            var url = JitsiLinkBuilder.BuildJoinUrl("trn-abc123", """{"domain":"meet.example.org"}""", token: "a.b.c", displayName: "Rama S");
            Assert.StartsWith("https://meet.example.org/trn-abc123?jwt=a.b.c#", url);
            Assert.DoesNotContain("#jwt=", url);
            Assert.Contains("userInfo.displayName=", url);
        }

        [Fact]
        public void JitsiLinkBuilder_ReturnsNull_WhenNoMeetingRoom()
        {
            Assert.Null(JitsiLinkBuilder.BuildJoinUrl(null, """{"domain":"meet.example.org"}"""));
        }

        [Fact]
        public async Task CreateCourse_RejectsNonPositiveDuration_ButAllowsAnyCustomLength()
        {
            var courseService = CreateCourseService();
            var category = await courseService.CreateCategoryAsync(
                new CreateCourseCategoryRequest { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics });

            await Assert.ThrowsAsync<DomainValidationException>(() => courseService.CreateAsync(new SaveCourseRequest
            {
                CourseCategoryId = category.Id,
                Name = "Bad",
                Type = CourseType.Group,
                DurationMinutes = 0,
                Price = 1,
                TotalSessions = 1,
                DepartmentId = WellKnownDepartments.Phonics,
            }));

            // Regression: duration used to be locked to exactly 30/45/60 -- a centre running
            // shorter (10-minute) or longer (90-minute) classes had no way to configure that.
            var course = await courseService.CreateAsync(new SaveCourseRequest
            {
                CourseCategoryId = category.Id,
                Name = "Custom Length",
                Type = CourseType.Group,
                DurationMinutes = 50,
                Price = 1,
                TotalSessions = 1,
                DepartmentId = WellKnownDepartments.Phonics,
            });
            Assert.Equal(50, course.DurationMinutes);
        }

        /// <summary>
        /// Regression: neither CreateAsync nor UpdateAsync checked for an existing course with
        /// the same name before inserting/renaming — this is how the live catalogue ended up
        /// with parallel entries like "Abacus A1" and "Abacus Level A1 (4-8 Years)" for the same
        /// subject (a client bulk-imported courses twice under two different naming schemes,
        /// and nothing stopped it). Scoped per-department, case-insensitive, trimmed; a course
        /// keeping its own unchanged name on Update must not trip over itself.
        /// </summary>
        [Fact]
        public async Task CreateAndUpdateCourse_RejectDuplicateNameWithinADepartment_ButAllowReuseAcrossDepartments()
        {
            var courseService = CreateCourseService();
            var phonicsCategory = await courseService.CreateCategoryAsync(
                new CreateCourseCategoryRequest { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics });
            var mathsCategory = await courseService.CreateCategoryAsync(
                new CreateCourseCategoryRequest { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Maths });

            SaveCourseRequest Request(string name, Guid categoryId, Guid departmentId) => new()
            {
                CourseCategoryId = categoryId,
                Name = name,
                Type = CourseType.Group,
                DurationMinutes = 30,
                Price = 100,
                TotalSessions = 12,
                DepartmentId = departmentId,
            };

            var original = await courseService.CreateAsync(
                Request("Advance Phonics", phonicsCategory.Id, WellKnownDepartments.Phonics));

            // Exact repeat, and a case/whitespace variant of it, both rejected in the same department.
            await Assert.ThrowsAsync<ConflictException>(() => courseService.CreateAsync(
                Request("Advance Phonics", phonicsCategory.Id, WellKnownDepartments.Phonics)));
            await Assert.ThrowsAsync<ConflictException>(() => courseService.CreateAsync(
                Request("  advance phonics  ", phonicsCategory.Id, WellKnownDepartments.Phonics)));

            // The same name is fine in a different department — matches CreateCategoryAsync's
            // own department-scoped precedent just above.
            var mathsCourse = await courseService.CreateAsync(
                Request("Advance Phonics", mathsCategory.Id, WellKnownDepartments.Maths));
            Assert.Equal("Advance Phonics", mathsCourse.Name);

            // Saving a course with its own unchanged name must not trip over itself.
            var resaved = await courseService.UpdateAsync(original.Id,
                Request("Advance Phonics", phonicsCategory.Id, WellKnownDepartments.Phonics));
            Assert.Equal("Advance Phonics", resaved.Name);

            // Renaming one course to collide with a different, existing course in the same
            // department is rejected the same way a create would be.
            var other = await courseService.CreateAsync(
                Request("Advanced Phonics", phonicsCategory.Id, WellKnownDepartments.Phonics));
            await Assert.ThrowsAsync<ConflictException>(() => courseService.UpdateAsync(
                other.Id, Request("Advance Phonics", phonicsCategory.Id, WellKnownDepartments.Phonics)));
        }

        /// <summary>
        /// Regression test: CreateCategoryAsync only checked the department existed
        /// (ExistsAsync) instead of fetching it, so the new CourseCategory's Department
        /// navigation was never set — ToDto() reads Department.Name, so the create response
        /// silently came back with departmentName "" even though ListCategoriesAsync (which
        /// does Include(c => c.Department)) shows the real name for the same row a moment
        /// later. Caught live against production while proving out the course-creation flow.
        /// </summary>
        [Fact]
        public async Task CreateCategory_ResponseIncludesRealDepartmentName_NotEmpty()
        {
            var courseService = CreateCourseService();
            var category = await courseService.CreateCategoryAsync(
                new CreateCourseCategoryRequest { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics });

            Assert.Equal("Phonics", category.DepartmentName);
        }

        [Fact]
        public async Task Departments_ListAsync_IncludesTheTwoSeededOnesByDefault()
        {
            var departments = CreateDepartmentService();
            var all = await departments.ListAsync();
            Assert.Contains(all, d => d.Id == WellKnownDepartments.Phonics && d.Name == "Phonics");
            Assert.Contains(all, d => d.Id == WellKnownDepartments.Maths && d.Name == "Maths");
        }

        [Fact]
        public async Task Departments_ListAsync_DefaultsToActiveOnly_MatchingCourseServicesConvention()
        {
            // Pins the exact bug found and fixed during review: DepartmentsController's
            // [FromQuery] bool with no explicit default binds to false when the query string
            // omits it, so the service's own default has to be false too or the two layers
            // silently disagree about what "no includeInactive given" means. ICourseService.
            // ListAsync's sibling default is false -- match it.
            var departments = CreateDepartmentService();
            var inactive = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Retired Department", IsActive = false });

            var defaultList = await departments.ListAsync();
            Assert.DoesNotContain(defaultList, d => d.Id == inactive.Id);

            var explicitAll = await departments.ListAsync(includeInactive: true);
            Assert.Contains(explicitAll, d => d.Id == inactive.Id);
        }

        [Fact]
        public async Task Departments_CreateAsync_AddsANewOne_ImmediatelyUsableByListAsync()
        {
            var departments = CreateDepartmentService();
            var created = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Hindi", Description = "Read and write Hindi.", IsActive = true });

            Assert.NotEqual(Guid.Empty, created.Id);
            Assert.Equal("Hindi", created.Name);
            Assert.True(created.IsActive);

            var all = await departments.ListAsync();
            Assert.Contains(all, d => d.Id == created.Id && d.Name == "Hindi");
        }

        [Fact]
        public async Task Departments_CreateAsync_AlsoCreatesItsPaymentAccount()
        {
            var departments = CreateDepartmentService();
            var created = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Hindi", IsActive = true });

            var account = await _db.Context.PaymentAccounts.FirstOrDefaultAsync(a => a.DepartmentId == created.Id);
            Assert.NotNull(account);
            Assert.Equal("Hindi Department Account", account!.Name);
            // With nothing else configured yet, there's nothing to inherit from — this is the
            // "not wired to real money yet" placeholder an admin fills in via Payment Gateway
            // Mapping's edit dialog, same as the two the app originally shipped with.
            Assert.False(account.IsActive);
            Assert.Equal("pending-client-decision", account.GatewayAccountRef);
        }

        [Fact]
        public async Task Departments_CreateAsync_InheritsAnAlreadyConfiguredAccount_MostOrgsRunJustOne()
        {
            // A department that already has real, working gateway credentials -- most orgs
            // here genuinely run one account for the whole business, not one per department.
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Phonics Department Account",
                DepartmentId = WellKnownDepartments.Phonics,
                GatewayProvider = "cashfree",
                GatewayAccountRef = "acc_real_configured_123",
                IsActive = true,
            });
            await _db.Context.SaveChangesAsync();

            var departments = CreateDepartmentService();
            var created = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Abacus", IsActive = true });

            var account = await _db.Context.PaymentAccounts.FirstOrDefaultAsync(a => a.DepartmentId == created.Id);
            Assert.NotNull(account);
            // Immediately usable -- no separate setup step, matching how the org actually
            // operates (one real gateway account shared by every department by default).
            Assert.True(account!.IsActive);
            Assert.Equal("cashfree", account.GatewayProvider);
            Assert.Equal("acc_real_configured_123", account.GatewayAccountRef);
        }

        [Fact]
        public async Task UpdatePaymentAccount_AppliesToEveryDepartment_ByDefault()
        {
            var maths = new PaymentAccount { Name = "Maths Department Account", DepartmentId = WellKnownDepartments.Maths, GatewayProvider = "cashfree", GatewayAccountRef = "acc_maths_old", IsActive = true };
            var phonics = new PaymentAccount { Name = "Phonics Department Account", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "razorpay", GatewayAccountRef = "acc_phonics_old", IsActive = true };
            _db.Context.PaymentAccounts.AddRange(maths, phonics);
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            await billing.UpdatePaymentAccountAsync(maths.Id, new UpdatePaymentAccountRequest
            {
                Name = "Maths Department Account",
                GatewayProvider = "razorpay",
                GatewayAccountRef = "acc_org_wide_123",
                IsActive = true,
            });

            var updatedPhonics = await _db.Context.PaymentAccounts.AsNoTracking().FirstAsync(a => a.Id == phonics.Id);
            Assert.Equal("razorpay", updatedPhonics.GatewayProvider);
            Assert.Equal("acc_org_wide_123", updatedPhonics.GatewayAccountRef);
            // Only the routing fields converge — the card label stays department-specific.
            Assert.Equal("Phonics Department Account", updatedPhonics.Name);
        }

        [Fact]
        public async Task UpdatePaymentAccount_LeavesOthersAlone_WhenApplyToAllDepartmentsIsFalse()
        {
            var maths = new PaymentAccount { Name = "Maths Department Account", DepartmentId = WellKnownDepartments.Maths, GatewayProvider = "cashfree", GatewayAccountRef = "acc_maths_old", IsActive = true };
            var phonics = new PaymentAccount { Name = "Phonics Department Account", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "razorpay", GatewayAccountRef = "acc_phonics_old", IsActive = true };
            _db.Context.PaymentAccounts.AddRange(maths, phonics);
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            await billing.UpdatePaymentAccountAsync(maths.Id, new UpdatePaymentAccountRequest
            {
                Name = "Maths Department Account",
                GatewayProvider = "cashfree",
                GatewayAccountRef = "acc_maths_only_999",
                IsActive = true,
                ApplyToAllDepartments = false,
            });

            var stillPhonics = await _db.Context.PaymentAccounts.AsNoTracking().FirstAsync(a => a.Id == phonics.Id);
            Assert.Equal("razorpay", stillPhonics.GatewayProvider);
            Assert.Equal("acc_phonics_old", stillPhonics.GatewayAccountRef);
        }

        [Fact]
        public async Task Departments_CreateAsync_RejectsADuplicateName()
        {
            var departments = CreateDepartmentService();
            await departments.CreateAsync(new SaveDepartmentRequest { Name = "Abacus" });

            await Assert.ThrowsAsync<ConflictException>(() =>
                departments.CreateAsync(new SaveDepartmentRequest { Name = "Abacus" }));
        }

        [Fact]
        public async Task Departments_CreateAsync_TrimsTheNameBeforeCheckingForADuplicate()
        {
            // Guards against the classic bug: " Abacus" and "Abacus" treated as different
            // names because the duplicate check ran before trimming instead of after.
            var departments = CreateDepartmentService();
            await departments.CreateAsync(new SaveDepartmentRequest { Name = "Abacus" });

            await Assert.ThrowsAsync<ConflictException>(() =>
                departments.CreateAsync(new SaveDepartmentRequest { Name = "  Abacus  " }));
        }

        [Fact]
        public async Task Departments_UpdateAsync_RenamesAndCanDeactivate()
        {
            var departments = CreateDepartmentService();
            var created = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Spoken English" });

            var updated = await departments.UpdateAsync(created.Id, new SaveDepartmentRequest
            {
                Name = "Public Speaking",
                Description = "Renamed from Spoken English.",
                IsActive = false,
            });

            Assert.Equal("Public Speaking", updated.Name);
            Assert.False(updated.IsActive);

            var all = await departments.ListAsync(includeInactive: true);
            Assert.Contains(all, d => d.Id == created.Id && d.Name == "Public Speaking" && !d.IsActive);

            var activeOnly = await departments.ListAsync(includeInactive: false);
            Assert.DoesNotContain(activeOnly, d => d.Id == created.Id);
        }

        [Fact]
        public async Task Departments_UpdateAsync_AllowsSavingWithItsOwnUnchangedName()
        {
            // Guards against the classic "duplicate name" false-positive: the update's own
            // conflict check must exclude the department being updated, not just any row.
            var departments = CreateDepartmentService();
            var created = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Grammar" });

            var updated = await departments.UpdateAsync(created.Id, new SaveDepartmentRequest
            {
                Name = "Grammar",
                Description = "Same name, just adding a description.",
                IsActive = true,
            });

            Assert.Equal("Grammar", updated.Name);
        }

        [Fact]
        public async Task Departments_UpdateAsync_RejectsRenamingToAnotherDepartmentsName()
        {
            var departments = CreateDepartmentService();
            await departments.CreateAsync(new SaveDepartmentRequest { Name = "MathsLab" });
            var other = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Bright Speakers Club" });

            await Assert.ThrowsAsync<ConflictException>(() =>
                departments.UpdateAsync(other.Id, new SaveDepartmentRequest { Name = "MathsLab" }));
        }

        [Fact]
        public async Task Departments_UpdateAsync_ThrowsNotFound_ForAnUnknownId()
        {
            var departments = CreateDepartmentService();
            await Assert.ThrowsAsync<NotFoundException>(() =>
                departments.UpdateAsync(Guid.NewGuid(), new SaveDepartmentRequest { Name = "Anything" }));
        }

        [Fact]
        public async Task Departments_NewlyCreatedOne_IsImmediatelyUsableForACourseCategory()
        {
            // End-to-end across the two services that actually matter for "add a department
            // and use it": DepartmentService.CreateAsync's row must be visible to
            // CourseService.CreateCategoryAsync's own lookup in the same unit of work.
            var departments = CreateDepartmentService();
            var courses = CreateCourseService();
            var hindi = await departments.CreateAsync(new SaveDepartmentRequest { Name = "Hindi Ki Pathshala" });

            var category = await courses.CreateCategoryAsync(
                new CreateCourseCategoryRequest { Name = "Hindi Level 1", DepartmentId = hindi.Id });

            Assert.Equal(hindi.Id, category.DepartmentId);
            Assert.Equal("Hindi Ki Pathshala", category.DepartmentName);
        }

        [Fact]
        public async Task Reschedule_LinksReplacementToOriginal_AndMarksOriginal()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var sessionService = CreateSessionService();

            var replacement = await sessionService.RescheduleAsync(session.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = session.ScheduledStartAtUtc.AddDays(1),
                ScheduledEndAtUtc = session.ScheduledEndAtUtc.AddDays(1),
            });

            Assert.Equal(session.Id, replacement.RescheduledFromSessionId);
            var original = await _db.Context.ClassSessions.FindAsync(session.Id);
            Assert.Equal(SessionStatus.Rescheduled, original!.Status);
        }

        [Fact]
        public async Task Reschedule_HidesTheOriginalFromTheScheduleList_SoOnlyTheNewTimeShows()
        {
            // Client: a 5:30 class moved to 6:00 showed twice (the old one as "Rescheduled").
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var sessionService = CreateSessionService();

            var replacement = await sessionService.RescheduleAsync(session.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = session.ScheduledStartAtUtc.AddMinutes(30),
                ScheduledEndAtUtc = session.ScheduledEndAtUtc.AddMinutes(30),
            });

            var listed = await sessionService.ListAsync(DateTime.MinValue, DateTime.MaxValue, null, batch.Id);
            Assert.DoesNotContain(listed, s => s.Id == session.Id);
            Assert.Contains(listed, s => s.Id == replacement.Id);
            // Still in the database as history, and still reachable by id.
            var original = await _db.Context.ClassSessions.AsNoTracking().FirstAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Rescheduled, original.Status);
        }

        [Fact]
        public async Task ScheduleList_KeepsGenuineCancellations_ButHidesScheduleChangeLeftovers()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 4, includeSession: false);
            ClassSession Make(int dayOffset, SessionStatus status, string? reason)
            {
                var start = DateTime.UtcNow.AddDays(dayOffset);
                return new ClassSession
                {
                    BatchId = batch.Id,
                    TeacherProfileId = batch.TeacherProfileId,
                    Status = status,
                    CancellationReason = reason,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                };
            }

            var byParent = Make(1, SessionStatus.Cancelled, "Cancelled by Asha (Parent): travelling");
            var noReason = Make(2, SessionStatus.Cancelled, null); // older row, reason never recorded
            var adjusted = Make(3, SessionStatus.Cancelled, SessionVisibility.ScheduleAdjustedReason);
            var rebuilt = Make(4, SessionStatus.Cancelled, $"Cancelled by Admin (Admin): all upcoming classes of the batch {SessionVisibility.ScheduleRebuiltMarker}");
            _db.Context.ClassSessions.AddRange(byParent, noReason, adjusted, rebuilt);
            await _db.Context.SaveChangesAsync();

            var listed = await CreateSessionService().ListAsync(DateTime.MinValue, DateTime.MaxValue, null, batch.Id);

            Assert.Contains(listed, s => s.Id == byParent.Id);
            Assert.Contains(listed, s => s.Id == noReason.Id);
            Assert.DoesNotContain(listed, s => s.Id == adjusted.Id);
            Assert.DoesNotContain(listed, s => s.Id == rebuilt.Id);
        }

        [Fact]
        public void CancelledBy_ForParent_ShowsOwnReason_ButNeverATeachersPrivateLeaveReason()
        {
            var own = CancelledBy.Reason("Asha (Parent)", "travelling");
            Assert.Equal(own, CancelledBy.ForParent(own));

            var teacherLeave = CancelledBy.Reason("Priya Shah (Teacher)", "teacher's leave 01 Oct 2026 – 02 Oct 2026, approved by Shefali (Admin) — medical procedure");
            var shown = CancelledBy.ForParent(teacherLeave)!;
            Assert.StartsWith("Cancelled by Teacher", shown);
            Assert.Contains("unavailable", shown);
            Assert.DoesNotContain("medical", shown);
            Assert.DoesNotContain("Shefali", shown);

            var staff = CancelledBy.ForParent(CancelledBy.Reason("Ravi K (Coordinator)", "holiday — Diwali"))!;
            Assert.Equal("Cancelled by the academy: holiday — Diwali", staff);

            Assert.Null(CancelledBy.ForParent(null));
            Assert.Equal("Schedule adjusted", CancelledBy.ForParent("Schedule adjusted"));
        }

        [Fact]
        public void DeliveredMinutes_OnlyAFullMissingMinuteCountsAsShort()
        {
            var start = new DateTime(2026, 10, 1, 14, 30, 0, DateTimeKind.Utc);
            var session = new ClassSession { ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30) };

            // Joined on time but the classroom connection was stamped 40s in: not a missing minute.
            Assert.Equal(30, PayoutService.DeliveredMinutes(session, start.AddSeconds(40), start.AddMinutes(30)));
            // 45-minute class joined ~36s late, stayed well past the end: capped at the scheduled end.
            var long45 = new ClassSession { ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(45) };
            Assert.Equal(45, PayoutService.DeliveredMinutes(long45, start.AddSeconds(36), start.AddMinutes(51)));
            // A genuinely missing minute (and more) is still counted, as before.
            Assert.Equal(28, PayoutService.DeliveredMinutes(session, start.AddMinutes(-2), start.AddMinutes(28)));
            Assert.Equal(29, PayoutService.DeliveredMinutes(session, start.AddMinutes(1), start.AddMinutes(30)));
            Assert.Equal(0, PayoutService.DeliveredMinutes(session, start.AddMinutes(40), start.AddMinutes(41)));
            // Joined 1 min late and taught on to 32 min (class ran over): a full 30, not 29.
            Assert.Equal(30, PayoutService.DeliveredMinutes(session, start.AddMinutes(1), start.AddMinutes(32)));
            // Joined 5 min late and left at 33: only 28 min of teaching, still short.
            Assert.Equal(28, PayoutService.DeliveredMinutes(session, start.AddMinutes(5), start.AddMinutes(33)));
        }

        [Fact]
        public async Task PayoutApproval_ClassPricedAtZero_LetsTheReviewerEnterTheAmount()
        {
            // "0 out of 0 pay" and no way to edit: a class finished before any rate was set is priced 0,
            // and the partial amount used to be capped at that 0.
            var payouts = CreatePayoutService();
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // no rate, no attendance → flagged at 0
            await CreateSessionService().CompleteAsync(session.Id);
            var approval = (await payouts.ListApprovalsAsync(pending: true)).Single(a => a.ClassSessionId == session.Id);
            Assert.Equal(0m, approval.FullAmount);

            var reviewer = await _db.SeedUserAsync($"adm-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var decided = await payouts.DecideApprovalAsync(approval.ItemId, reviewer.Id,
                new DecidePayoutApprovalRequest { Decision = PayoutReviewDecision.ApprovedPartial, Amount = 350m });

            Assert.Equal(350m, decided.Amount);
            Assert.False(decided.Pending);
        }

        [Fact]
        public async Task Reschedule_RejectsHolidayDate()
        {
            // ScheduleAsync already blocked holidays; RescheduleAsync didn't — a reschedule
            // is a new calendar entry too, and was the one path that could land a class on one.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var holidayDate = DateOnly.FromDateTime(session.ScheduledStartAtUtc.AddDays(3));
            _db.Context.Holidays.Add(new Holiday { Name = "Founders' Day", Date = holidayDate });
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() => CreateSessionService().RescheduleAsync(
                session.Id,
                new RescheduleSessionRequest
                {
                    ScheduledStartAtUtc = holidayDate.ToDateTime(TimeOnly.FromDateTime(session.ScheduledStartAtUtc)),
                    ScheduledEndAtUtc = holidayDate.ToDateTime(TimeOnly.FromDateTime(session.ScheduledEndAtUtc)),
                }));

            var untouched = await _db.Context.ClassSessions.FindAsync(session.Id);
            Assert.Equal(SessionStatus.Scheduled, untouched!.Status); // never rescheduled
        }

        [Fact]
        public async Task MarkNoShow_CarriedForwardSession_SkipsAHolidayOneWeekOut()
        {
            // The naive "+7 days" placement used to ignore the holiday calendar entirely.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var oneWeekOut = DateOnly.FromDateTime(session.ScheduledStartAtUtc.AddDays(7));
            _db.Context.Holidays.Add(new Holiday { Name = "Regional Holiday", Date = oneWeekOut });
            await _db.Context.SaveChangesAsync();

            var carried = await CreateSessionService().MarkNoShowAsync(
                session.Id, new MarkNoShowRequest { Party = NoShowParty.Teacher });

            Assert.Equal(SessionStatus.CarriedForward, carried.Status);
            Assert.NotEqual(oneWeekOut, DateOnly.FromDateTime(carried.ScheduledStartAtUtc));
        }

        [Fact]
        public async Task CompleteSession_MovesBatchToDormant_WhenCourseFinishes()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);

            await CreateSessionService().CompleteAsync(session.Id);

            var reloaded = await _db.Context.Batches.FindAsync(batch.Id);
            Assert.Equal(BatchStatus.Dormant, reloaded!.Status);
            Assert.NotNull(reloaded.CompletedAtUtc);
        }

        [Fact]
        public async Task CompleteSession_WithNoTeacherNotes_AutoGeneratesASummary_FromEngagementData()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await CreateSessionService().RecordEngagementAsync(session.Id, new RecordEngagementRequest
            {
                Events =
                [
                    new EngagementEntryDto { ParticipantName = "Kid One", Type = EngagementEventType.QuizAttempt, Value = 2 },
                    new EngagementEntryDto { ParticipantName = "Kid One", Type = EngagementEventType.QuizCorrect, Value = 1 },
                ],
            });

            var completed = await CreateSessionService().CompleteAsync(session.Id); // no Summary in the request

            Assert.False(string.IsNullOrWhiteSpace(completed.Summary));
            // QuizAttempts (per GetEngagementSummaryAsync) sums BOTH QuizAttempt and QuizCorrect
            // event values, so posting Attempt=2 + Correct=1 totals 3 attempts, 1 correct.
            Assert.Contains("1/3 quiz answers correct", completed.Summary);
        }

        [Fact]
        public async Task CompleteSession_WithNoEngagementAtAll_StillGetsAFallbackSummary()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);

            var completed = await CreateSessionService().CompleteAsync(session.Id);

            Assert.False(string.IsNullOrWhiteSpace(completed.Summary));
        }

        [Fact]
        public async Task CompleteSession_WithTeacherNotes_KeepsThemInsteadOfAutoGenerating()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);

            var completed = await CreateSessionService().CompleteAsync(
                session.Id, new CompleteSessionRequest { Summary = "Covered short vowels, both kids engaged well." });

            Assert.Equal("Covered short vowels, both kids engaged well.", completed.Summary);
        }

        [Fact]
        public async Task RecordPayment_MarksInvoicePaid_AndGeneratesReceipt()
        {
            var parentUser = await _db.SeedUserAsync("p@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Phonics",
                DepartmentId = WellKnownDepartments.Phonics,
                GatewayProvider = "test",
                GatewayAccountRef = "acc-1",
            });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Phonics,
                Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var paid = await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000 });

            Assert.Equal(InvoiceStatus.Paid, paid.Status);
            var transaction = Assert.Single(_db.Context.PaymentTransactions.ToList());
            Assert.StartsWith("RCP-", transaction.ReceiptNumber);
        }

        /// <summary>
        /// Same gap SettleGatewayTransactionAsync had (782d0d0): RecordPaymentAsync -- an admin
        /// manually recording a payment collected through any method, independent of both the
        /// gateway webhook and the parent's own cash-intent flow -- only ever notified Admins.
        /// Method-specific: a Cash recording should read as "cash payment" (matching
        /// ConfirmCashIntentAsync's own wording and carrying a receipt number), everything else
        /// as the generic gateway-style confirmation.
        /// </summary>
        [Fact]
        public async Task RecordPayment_NotifiesTheParent_WithMethodSpecificTemplate()
        {
            var cashParentUser = await _db.SeedUserAsync($"cash-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var cashParentProfile = new ParentProfile { UserId = cashParentUser.Id };
            var cardParentUser = await _db.SeedUserAsync($"card-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var cardParentProfile = new ParentProfile { UserId = cardParentUser.Id };
            _db.Context.AddRange(cashParentProfile, cardParentProfile);
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "test", GatewayAccountRef = "acc-1",
            });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var cashInvoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = cashParentProfile.Id, DepartmentId = WellKnownDepartments.Phonics,
                Amount = 500, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            var cardInvoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = cardParentProfile.Id, DepartmentId = WellKnownDepartments.Phonics,
                Amount = 700, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            _emailSender.Sent.Clear();

            await billing.RecordPaymentAsync(cashInvoice.Id, new RecordPaymentRequest { Amount = 500, Method = PaymentMethod.Cash });
            await billing.RecordPaymentAsync(cardInvoice.Id, new RecordPaymentRequest { Amount = 700, Method = PaymentMethod.Card });

            Assert.Contains(_emailSender.Sent, m => m.To == cashParentUser.Email && m.Subject.StartsWith("Cash payment received"));
            Assert.Contains(_emailSender.Sent, m => m.To == cardParentUser.Email && m.Subject.StartsWith("Payment received"));
        }

        [Fact]
        public async Task CreateInvoice_RoutesThroughParentAccountOverride_WhenSet()
        {
            var parentUser = await _db.SeedUserAsync($"map-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var phonics = new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "ph" };
            var maths = new PaymentAccount { Name = "Maths", DepartmentId = WellKnownDepartments.Maths, GatewayProvider = "t", GatewayAccountRef = "ma" };
            // Parent is pinned to the Maths account even though the invoice is a Phonics one.
            var parentProfile = new ParentProfile { UserId = parentUser.Id, PaymentAccount = maths };
            _db.Context.AddRange(phonics, maths, parentProfile);
            await _db.Context.SaveChangesAsync();

            var invoice = await CreateBillingService().CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Phonics,
                Amount = 500,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var stored = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(maths.Id, stored.PaymentAccountId); // override wins over the department account
            Assert.Equal(WellKnownDepartments.Phonics, stored.DepartmentId); // department still reflects the course
        }

        [Fact]
        public async Task CreatePaymentLink_ReturnsShareableUrl_ForOpenInvoice()
        {
            var parentUser = await _db.SeedUserAsync("link@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Maths",
                DepartmentId = WellKnownDepartments.Maths,
                GatewayProvider = "test",
                GatewayAccountRef = "acc-2",
            });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Maths,
                Amount = 2500,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var link = await billing.CreatePaymentLinkAsync(invoice.Id);

            Assert.Contains(invoice.Id.ToString(), link.Url);
            Assert.Equal(2500, link.AmountDue);
            Assert.StartsWith("TEST-", link.GatewayReference);
        }

        [Fact]
        public async Task ParentPayNow_GatewayCheckout_SettlesViaWebhook_Idempotently()
        {
            var parentUser = await _db.SeedUserAsync($"paynow-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Phonics",
                DepartmentId = WellKnownDepartments.Phonics,
                GatewayProvider = "razorpay",
                GatewayAccountRef = "acc-1",
            });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Phonics,
                Amount = 800,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            // Parent initiates checkout: a pending transaction carries the link reference
            var result = await billing.InitiateParentPaymentAsync(
                parentUser.Id, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "razorpay" });

            Assert.Equal("redirect", result.Mode);
            Assert.NotNull(result.Url);
            var pending = await _db.Context.PaymentTransactions
                .SingleAsync(t => t.GatewayTransactionId == result.GatewayReference);
            Assert.Equal(TransactionStatus.Pending, pending.Status);

            // Webhook settles the reference; a retry of the same event is a no-op
            await billing.SettleGatewayTransactionAsync(result.GatewayReference!, true, "pay_123", null);
            await billing.SettleGatewayTransactionAsync(result.GatewayReference!, true, "pay_123", null);

            var storedInvoice = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(InvoiceStatus.Paid, storedInvoice.Status);
            Assert.Equal(800, storedInvoice.AmountPaid);

            // Caught live: this used to only notify Admins -- a parent paying online got nothing
            // from the platform confirming it. Also proves the retry above didn't double-send.
            Assert.Single(_emailSender.Sent, m => m.To == parentUser.Email && m.Subject.StartsWith("Payment received"));
            var settled = await _db.Context.PaymentTransactions.SingleAsync(t => t.InvoiceId == invoice.Id);
            Assert.Equal(TransactionStatus.Success, settled.Status);
            Assert.StartsWith("RCP-", settled.ReceiptNumber);
            Assert.Contains("pay_123", settled.GatewayTransactionId);
        }

        [Fact]
        public async Task GatewaySettlement_CapsAtRemainingBalance_WhenAnotherPaymentAlreadyLanded()
        {
            // A parallel checkout attempt and a manual cash payment can both be in flight on
            // the same invoice; the gateway's late webhook must never push AmountPaid past
            // Amount just because the transaction it's settling was created for the full price.
            var parentUser = await _db.SeedUserAsync($"overpay-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "razorpay", GatewayAccountRef = "acc-1",
            });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            // Gateway checkout starts for the full amount...
            var checkout = await billing.InitiateParentPaymentAsync(
                parentUser.Id, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "razorpay" });

            // ...but a cash payment covers part of the balance before the webhook arrives.
            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 400 });
            Assert.Equal(InvoiceStatus.PartiallyPaid, (await _db.Context.Invoices.FindAsync(invoice.Id))!.Status);

            // The gateway now confirms the ORIGINAL full-amount transaction.
            await billing.SettleGatewayTransactionAsync(checkout.GatewayReference!, true, "pay_late", null);

            var settledInvoice = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(InvoiceStatus.Paid, settledInvoice.Status);
            Assert.Equal(1000, settledInvoice.AmountPaid); // capped, not 400 + 1000 = 1400
        }

        [Fact]
        public async Task ReconcileInvoicePayment_SettlesFromGatewayStatus_WithoutWebhook()
        {
            var parentUser = await _db.SeedUserAsync($"reconcile-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Phonics",
                DepartmentId = WellKnownDepartments.Phonics,
                GatewayProvider = "razorpay",
                GatewayAccountRef = "acc-1",
            });
            await _db.Context.SaveChangesAsync();

            var gateway = new FakePaymentGateway();
            var billing = CreateBillingService(gateway);
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Phonics,
                Amount = 950,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var result = await billing.InitiateParentPaymentAsync(
                parentUser.Id, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "razorpay" });

            // Before reconcile: the invoice is still unpaid (no webhook arrived).
            var before = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.NotEqual(InvoiceStatus.Paid, before.Status);

            // The gateway now reports the link paid; a pull-based reconcile settles it.
            gateway.PaidReferences.Add(result.GatewayReference!);
            _db.Context.ChangeTracker.Clear();

            var refreshed = await billing.ReconcileInvoicePaymentAsync(parentUser.Id, invoice.Id);

            Assert.Equal(InvoiceStatus.Paid, refreshed.Status);
            var storedInvoice = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(InvoiceStatus.Paid, storedInvoice.Status);
            Assert.Equal(950, storedInvoice.AmountPaid);
            var settled = await _db.Context.PaymentTransactions.SingleAsync(t => t.InvoiceId == invoice.Id);
            Assert.Equal(TransactionStatus.Success, settled.Status);
            Assert.StartsWith("RCP-", settled.ReceiptNumber);
        }

        [Fact]
        public async Task ParentPayNow_Cash_RecordsPendingIntent_WithoutTouchingInvoice()
        {
            var parentUser = await _db.SeedUserAsync($"cash-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            _db.Context.PaymentAccounts.Add(new PaymentAccount
            {
                Name = "Maths",
                DepartmentId = WellKnownDepartments.Maths,
                GatewayProvider = "cashfree",
                GatewayAccountRef = "acc-2",
            });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id,
                DepartmentId = WellKnownDepartments.Maths,
                Amount = 1200,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            var result = await billing.InitiateParentPaymentAsync(
                parentUser.Id, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "cash" });

            Assert.Equal("cash", result.Mode);
            var intent = await _db.Context.PaymentTransactions.SingleAsync(t => t.InvoiceId == invoice.Id);
            Assert.Equal(TransactionStatus.Pending, intent.Status);
            Assert.Equal(PaymentMethod.Cash, intent.Method);
            Assert.Equal(1200, intent.Amount);

            // The invoice only changes once an admin records the collected cash
            var storedInvoice = await _db.Context.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.NotEqual(InvoiceStatus.Paid, storedInvoice.Status);
            Assert.Equal(0, storedInvoice.AmountPaid);
        }

        [Fact]
        public async Task CancelUpcomingSessions_ClearsTheBatchsFutureClasses_SoANewScheduleCanBeGenerated()
        {
            // Client: instead of deleting a batch (and its history) to change its timing, cancel all
            // upcoming classes at once and generate a fresh schedule on the same batch.
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 3, includeSession: false);
            var admin = await _db.SeedUserAsync($"adm-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var sessionService = CreateSessionService();
            var start = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3));
            await sessionService.GenerateScheduleAsync(batch.Id, new GenerateScheduleRequest
            {
                StartDate = start,
                Slots = [new GenerateScheduleSlot { DayOfWeek = start.DayOfWeek, StartTimeUtc = new TimeOnly(10, 0) }],
            });

            var cancelled = await CreateBatchService().CancelUpcomingSessionsAsync(batch.Id, admin.Id);

            Assert.Equal(3, cancelled);
            var old = await _db.Context.ClassSessions.AsNoTracking().Where(s => s.BatchId == batch.Id).ToListAsync();
            Assert.All(old, s => Assert.Equal(SessionStatus.Cancelled, s.Status));
            Assert.All(old, s => Assert.StartsWith("Cancelled by Test User (Admin)", s.CancellationReason));

            // The batch is kept and can get a new schedule (new day/time).
            var fresh = await sessionService.GenerateScheduleAsync(batch.Id, new GenerateScheduleRequest
            {
                StartDate = start.AddDays(1),
                Slots = [new GenerateScheduleSlot { DayOfWeek = start.AddDays(1).DayOfWeek, StartTimeUtc = new TimeOnly(12, 30) }],
            });
            // The 3 cleared classes are kept in the database as history but no longer listed, so the
            // schedule shows only the new 3 (client: the old cancelled ones cluttered every portal).
            Assert.Equal(3, fresh.Count(s => s.Status == SessionStatus.Scheduled));
            Assert.DoesNotContain(fresh, s => s.Status == SessionStatus.Cancelled);
            Assert.Equal(3, await _db.Context.ClassSessions.CountAsync(s => s.BatchId == batch.Id && s.Status == SessionStatus.Cancelled));
        }

        [Fact]
        public async Task GenerateSchedule_CreatesAllCourseSessions_SkippingHolidays()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 4, includeSession: false);
            _db.Context.Holidays.Add(new Holiday { Name = "Holiday", Date = new DateOnly(2026, 8, 3) });
            await _db.Context.SaveChangesAsync();

            var sessions = await CreateSessionService().GenerateScheduleAsync(batch.Id, new GenerateScheduleRequest
            {
                StartDate = new DateOnly(2026, 8, 3), // a Monday that is a holiday
                Slots = [new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Monday, StartTimeUtc = new TimeOnly(4, 30) }],
            });

            Assert.Equal(4, sessions.Count);
            Assert.DoesNotContain(sessions, s => DateOnly.FromDateTime(s.ScheduledStartAtUtc) == new DateOnly(2026, 8, 3));
        }

        [Fact]
        public async Task GenerateSchedule_SessionCountOverride_PlacesOnlyThatManySessions_NotTheCoursesFull()
        {
            // A course's own TotalSessions (48) is the default, but a batch continuing
            // mid-course under this portal (migrated from elsewhere, some sessions already
            // delivered there) should be able to generate only what it actually still owes.
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 48, includeSession: false);

            var sessions = await CreateSessionService().GenerateScheduleAsync(batch.Id, new GenerateScheduleRequest
            {
                StartDate = new DateOnly(2026, 8, 3),
                Slots = [new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Monday, StartTimeUtc = new TimeOnly(4, 30) }],
                SessionCount = 14,
            });

            Assert.Equal(14, sessions.Count);
        }

        [Fact]
        public async Task GenerateSchedule_UsesBatchsOwnDurationOverride_NotTheCoursesDuration()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            batch.DurationMinutesOverride = 35;
            await _db.Context.SaveChangesAsync();

            var sessions = await CreateSessionService().GenerateScheduleAsync(batch.Id, new GenerateScheduleRequest
            {
                StartDate = new DateOnly(2026, 8, 3),
                Slots = [new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Monday, StartTimeUtc = new TimeOnly(4, 30) }],
            });

            var session = Assert.Single(sessions);
            Assert.Equal(35, (session.ScheduledEndAtUtc - session.ScheduledStartAtUtc).TotalMinutes);
        }

        [Fact]
        public async Task GenerateSchedule_EachWeekdayRunsAtItsOwnTime()
        {
            // e.g. Monday/Wednesday at 5 PM, Friday at noon -- a batch doesn't have to meet at
            // the same time on every day it runs.
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 3, includeSession: false);

            var sessions = await CreateSessionService().GenerateScheduleAsync(batch.Id, new GenerateScheduleRequest
            {
                StartDate = new DateOnly(2026, 8, 3), // a Monday
                Slots =
                [
                    new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Monday, StartTimeUtc = new TimeOnly(11, 30) }, // 5 PM IST
                    new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Wednesday, StartTimeUtc = new TimeOnly(11, 30) },
                    new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Friday, StartTimeUtc = new TimeOnly(6, 30) }, // 12 PM IST
                ],
            });

            Assert.Equal(3, sessions.Count);
            var byDay = sessions.ToDictionary(s => s.ScheduledStartAtUtc.DayOfWeek);
            Assert.Equal(new TimeOnly(11, 30), TimeOnly.FromDateTime(byDay[DayOfWeek.Monday].ScheduledStartAtUtc));
            Assert.Equal(new TimeOnly(11, 30), TimeOnly.FromDateTime(byDay[DayOfWeek.Wednesday].ScheduledStartAtUtc));
            Assert.Equal(new TimeOnly(6, 30), TimeOnly.FromDateTime(byDay[DayOfWeek.Friday].ScheduledStartAtUtc));
        }

        [Fact]
        public async Task GenerateSchedule_RejectsADuplicateWeekday()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 4, includeSession: false);

            await Assert.ThrowsAsync<DomainValidationException>(() => CreateSessionService().GenerateScheduleAsync(batch.Id, new GenerateScheduleRequest
            {
                StartDate = new DateOnly(2026, 8, 3),
                Slots =
                [
                    new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Monday, StartTimeUtc = new TimeOnly(11, 30) },
                    new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Monday, StartTimeUtc = new TimeOnly(6, 30) },
                ],
            }));
        }

        // ---- UpdateFutureSchedule: partial schedule edits for a batch with existing sessions ----

        [Fact]
        public async Task UpdateFutureSchedule_TimeOnlyChange_MovesOnlyUpcomingSessions_LeavesCompletedAlone()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 3, includeSession: false);

            var day7 = DateTime.UtcNow.AddDays(7);
            var start1 = new DateTime(day7.Year, day7.Month, day7.Day, 10, 0, 0, DateTimeKind.Utc);
            var day14 = DateTime.UtcNow.AddDays(14);
            var start2 = new DateTime(day14.Year, day14.Month, day14.Day, 10, 0, 0, DateTimeKind.Utc);

            var future1 = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = start1,
                ScheduledEndAtUtc = start1.AddMinutes(45),
            };
            var future2 = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = start2,
                ScheduledEndAtUtc = start2.AddMinutes(45),
            };
            var past = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Completed,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-3),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-3).AddMinutes(45),
            };
            _db.Context.AddRange(future1, future2, past);
            await _db.Context.SaveChangesAsync();

            await CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                Slots = [new GenerateScheduleSlot { DayOfWeek = start1.DayOfWeek, StartTimeUtc = new TimeOnly(2, 0) }],
            });

            _db.Context.ChangeTracker.Clear();
            var reloaded1 = await _db.Context.ClassSessions.FirstAsync(s => s.Id == future1.Id);
            var reloaded2 = await _db.Context.ClassSessions.FirstAsync(s => s.Id == future2.Id);
            var reloadedPast = await _db.Context.ClassSessions.FirstAsync(s => s.Id == past.Id);

            Assert.Equal(new TimeOnly(2, 0), TimeOnly.FromDateTime(reloaded1.ScheduledStartAtUtc));
            Assert.Equal(DateOnly.FromDateTime(start1), DateOnly.FromDateTime(reloaded1.ScheduledStartAtUtc));
            Assert.Equal(new TimeOnly(2, 0), TimeOnly.FromDateTime(reloaded2.ScheduledStartAtUtc));
            Assert.Equal(DateOnly.FromDateTime(start2), DateOnly.FromDateTime(reloaded2.ScheduledStartAtUtc));
            Assert.Equal(TimeOnly.FromDateTime(past.ScheduledStartAtUtc), TimeOnly.FromDateTime(reloadedPast.ScheduledStartAtUtc));
            Assert.Equal(SessionStatus.Completed, reloadedPast.Status);
        }

        [Fact]
        public async Task UpdateFutureSchedule_WeekdayPatternChange_RegeneratesRemainingSessions_CancellingOldOnes()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 3, includeSession: false);

            var day7 = DateTime.UtcNow.AddDays(7);
            var oldDay = day7.DayOfWeek;
            var oldSessions = new List<ClassSession>();
            for (var i = 0; i < 3; i++)
            {
                var d = day7.AddDays(7 * i);
                var start = new DateTime(d.Year, d.Month, d.Day, 10, 0, 0, DateTimeKind.Utc);
                var s = new ClassSession
                {
                    BatchId = batch.Id,
                    TeacherProfileId = batch.TeacherProfileId,
                    Status = SessionStatus.Scheduled,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                };
                oldSessions.Add(s);
                _db.Context.Add(s);
            }
            await _db.Context.SaveChangesAsync();

            var newDay = oldDay == DayOfWeek.Saturday ? DayOfWeek.Sunday : oldDay + 1;

            await CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                Slots = [new GenerateScheduleSlot { DayOfWeek = newDay, StartTimeUtc = new TimeOnly(3, 0) }],
            });

            _db.Context.ChangeTracker.Clear();
            foreach (var old in oldSessions)
            {
                var reloaded = await _db.Context.ClassSessions.FirstAsync(s => s.Id == old.Id);
                Assert.Equal(SessionStatus.Cancelled, reloaded.Status);
                Assert.Equal("Schedule adjusted", reloaded.CancellationReason);
            }

            var newSessions = await _db.Context.ClassSessions
                .Where(s => s.BatchId == batch.Id && s.Status == SessionStatus.Scheduled)
                .ToListAsync();
            Assert.Equal(3, newSessions.Count);
            Assert.All(newSessions, s => Assert.Equal(newDay, s.ScheduledStartAtUtc.DayOfWeek));
            Assert.All(newSessions, s => Assert.Equal(new TimeOnly(3, 0), TimeOnly.FromDateTime(s.ScheduledStartAtUtc)));
        }

        [Fact]
        public async Task UpdateFutureSchedule_TimeOnlyChange_BlocksWhenNewTimeDoubleBooksTheTeacher()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var day7 = DateTime.UtcNow.AddDays(7);
            var originalStart = new DateTime(day7.Year, day7.Month, day7.Day, 10, 0, 0, DateTimeKind.Utc);
            var moving = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = originalStart,
                ScheduledEndAtUtc = originalStart.AddMinutes(45),
            };
            _db.Context.Add(moving);

            // A second batch with the SAME teacher, already booked at the time this update would
            // move `moving` to — the cross-batch double-booking check this shares with
            // BatchService.UpdateAsync's own duration/teacher cascades.
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var otherCourse = new Course
            {
                CourseCategory = category,
                Name = "Other course",
                Type = CourseType.Group,
                DurationMinutes = 45,
                Price = 100,
                TotalSessions = 1,
                DepartmentId = WellKnownDepartments.Phonics,
            };
            var otherBatch = new Batch { Course = otherCourse, TeacherProfileId = batch.TeacherProfileId, Name = "Other batch", Capacity = 5 };
            var newStart = new DateTime(day7.Year, day7.Month, day7.Day, 14, 0, 0, DateTimeKind.Utc);
            var busy = new ClassSession
            {
                Batch = otherBatch,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = newStart,
                ScheduledEndAtUtc = newStart.AddMinutes(45),
            };
            _db.Context.AddRange(category, otherCourse, otherBatch, busy);
            await _db.Context.SaveChangesAsync();

            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                Slots = [new GenerateScheduleSlot { DayOfWeek = originalStart.DayOfWeek, StartTimeUtc = new TimeOnly(14, 0) }],
            }));
            Assert.Contains("already has a session", ex.Message);

            _db.Context.ChangeTracker.Clear();
            var reloaded = await _db.Context.ClassSessions.FirstAsync(s => s.Id == moving.Id);
            Assert.Equal(TimeOnly.FromDateTime(originalStart), TimeOnly.FromDateTime(reloaded.ScheduledStartAtUtc));
        }

        [Fact]
        public async Task UpdateFutureSchedule_BlocksWhenTheNewTimeFallsInApprovedLeave()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var day7 = DateTime.UtcNow.AddDays(7);
            var originalStart = new DateTime(day7.Year, day7.Month, day7.Day, 10, 0, 0, DateTimeKind.Utc);
            _db.Context.Add(new ClassSession
            {
                BatchId = batch.Id, TeacherProfileId = batch.TeacherProfileId, Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = originalStart, ScheduledEndAtUtc = originalStart.AddMinutes(45),
            });
            // Approved leave covering the whole day the class would move to.
            _db.Context.Add(new LeaveRequest
            {
                TeacherProfileId = batch.TeacherProfileId, StartAtUtc = originalStart.Date, EndAtUtc = originalStart.Date.AddDays(1),
                Reason = "x", Status = LeaveStatus.Approved,
            });
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                Slots = [new GenerateScheduleSlot { DayOfWeek = originalStart.DayOfWeek, StartTimeUtc = new TimeOnly(14, 0) }],
            }));
            Assert.Contains("approved leave", ex.Message);
        }

        [Fact]
        public async Task UpdateFutureSchedule_ReassignsTeacherAgainstTheReplacementTimesAtomically()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var (incomingTeachersBatch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var incomingTeacherId = incomingTeachersBatch.TeacherProfileId;
            var day7 = DateTime.UtcNow.AddDays(7);
            var oldStart = new DateTime(day7.Year, day7.Month, day7.Day, 10, 0, 0, DateTimeKind.Utc);

            var moving = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = oldStart,
                ScheduledEndAtUtc = oldStart.AddMinutes(45),
            };
            // The incoming teacher is busy at the obsolete time. Saving the teacher first used to
            // fail here even though the same dialog was moving this batch to a free 2 PM slot.
            var busyAtOldTime = new ClassSession
            {
                BatchId = incomingTeachersBatch.Id,
                TeacherProfileId = incomingTeacherId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = oldStart,
                ScheduledEndAtUtc = oldStart.AddMinutes(45),
            };
            _db.Context.AddRange(moving, busyAtOldTime);
            await _db.Context.SaveChangesAsync();

            var newDay1 = (DayOfWeek)(((int)oldStart.DayOfWeek + 1) % 7);
            var newDay2 = (DayOfWeek)(((int)oldStart.DayOfWeek + 2) % 7);
            await CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                TeacherProfileId = incomingTeacherId,
                Slots =
                [
                    new GenerateScheduleSlot { DayOfWeek = newDay1, StartTimeUtc = new TimeOnly(14, 0) },
                    new GenerateScheduleSlot { DayOfWeek = newDay2, StartTimeUtc = new TimeOnly(14, 0) },
                ],
                RemainingSessionCount = 9,
            });

            _db.Context.ChangeTracker.Clear();
            var updatedBatch = await _db.Context.Batches.FirstAsync(b => b.Id == batch.Id);
            Assert.Equal(incomingTeacherId, updatedBatch.TeacherProfileId);
            Assert.Equal(SessionStatus.Cancelled,
                (await _db.Context.ClassSessions.FirstAsync(s => s.Id == moving.Id)).Status);
            var replacements = await _db.Context.ClassSessions
                .Where(s => s.BatchId == batch.Id && s.Status == SessionStatus.Scheduled)
                .ToListAsync();
            Assert.Equal(9, replacements.Count);
            Assert.All(replacements, s => Assert.Equal(incomingTeacherId, s.TeacherProfileId));
            Assert.All(replacements, s => Assert.Equal(new TimeOnly(14, 0), TimeOnly.FromDateTime(s.ScheduledStartAtUtc)));
            Assert.All(replacements, s => Assert.Contains(s.ScheduledStartAtUtc.DayOfWeek, new[] { newDay1, newDay2 }));
        }

        [Fact]
        public async Task UpdateFutureSchedule_NewPatternKeepsAnOldWeekday_DoesNotCollideWithTheJustCancelledSession()
        {
            // Reproduces a live crash: a batch already met on one weekday (say Friday). Adding
            // extra weekdays alongside it (Tuesday/Friday/Saturday) plus a new remaining-session
            // count takes the "regenerate" path, which cancels the old sessions (status change,
            // not soft-deleted — same convention CancelAsync uses) and re-places fresh ones from
            // today. Because the new pattern still includes Friday at the same time, the first
            // newly-placed Friday session lands on the exact same (batch, start time) the
            // just-cancelled Friday session still occupies. Before this fix the unique index on
            // (batch_id, scheduled_start_at_utc) didn't exclude Cancelled rows, so that insert
            // threw an unhandled DbUpdateException surfaced to the caller as a raw 500.
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 3, includeSession: false);

            var day7 = DateTime.UtcNow.AddDays(7);
            var oldDay = day7.DayOfWeek;
            for (var i = 0; i < 3; i++)
            {
                var d = day7.AddDays(7 * i);
                var start = new DateTime(d.Year, d.Month, d.Day, 11, 30, 0, DateTimeKind.Utc);
                _db.Context.Add(new ClassSession
                {
                    BatchId = batch.Id,
                    TeacherProfileId = batch.TeacherProfileId,
                    Status = SessionStatus.Scheduled,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                });
            }
            await _db.Context.SaveChangesAsync();

            // The day before and the day after, wrapping round the week. (The old Sunday case picked
            // Monday for both, so on any run where day7 fell on a Sunday the request carried a
            // duplicate weekday and the test failed for a reason unrelated to what it checks.)
            var otherDay1 = (DayOfWeek)(((int)oldDay + 6) % 7);
            var otherDay2 = (DayOfWeek)(((int)oldDay + 1) % 7);

            var sessions = await CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                Slots =
                [
                    new GenerateScheduleSlot { DayOfWeek = otherDay1, StartTimeUtc = new TimeOnly(11, 30) },
                    new GenerateScheduleSlot { DayOfWeek = oldDay, StartTimeUtc = new TimeOnly(11, 30) },
                    new GenerateScheduleSlot { DayOfWeek = otherDay2, StartTimeUtc = new TimeOnly(11, 30) },
                ],
                RemainingSessionCount = 6,
            });

            // The 3 just-cancelled originals are kept in the database as history but are no longer
            // in the listing UpdateFutureScheduleAsync returns -- only the 6 fresh ones are shown.
            var scheduled = sessions.Where(s => s.Status == SessionStatus.Scheduled).ToList();
            Assert.Equal(6, scheduled.Count);
            Assert.DoesNotContain(sessions, s => s.Status == SessionStatus.Cancelled);
            Assert.Equal(3, await _db.Context.ClassSessions.CountAsync(s => s.BatchId == batch.Id && s.Status == SessionStatus.Cancelled));
        }

        [Fact]
        public async Task UpdateFutureSchedule_NewPatternLandsOnAnInProgressSlot_SkipsItInsteadOfFailing()
        {
            // Live: a teacher opened a class room weeks early, which flipped that future session
            // to InProgress. The edit only cancels Scheduled/CarriedForward sessions, so the
            // InProgress one stayed, and the new pattern's placement on the same instant hit the
            // unique (batch, start) index -- surfaced as "conflicts with another change".
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 3, includeSession: false);

            var day7 = DateTime.UtcNow.AddDays(7);
            var inProgressStart = new DateTime(day7.Year, day7.Month, day7.Day, 11, 30, 0, DateTimeKind.Utc);
            _db.Context.Add(new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.InProgress,
                ScheduledStartAtUtc = inProgressStart,
                ScheduledEndAtUtc = inProgressStart.AddMinutes(45),
            });
            for (var i = 1; i <= 2; i++)
            {
                var d = day7.AddDays(7 * i);
                var start = new DateTime(d.Year, d.Month, d.Day, 11, 30, 0, DateTimeKind.Utc);
                _db.Context.Add(new ClassSession
                {
                    BatchId = batch.Id,
                    TeacherProfileId = batch.TeacherProfileId,
                    Status = SessionStatus.Scheduled,
                    ScheduledStartAtUtc = start,
                    ScheduledEndAtUtc = start.AddMinutes(45),
                });
            }
            await _db.Context.SaveChangesAsync();

            var otherDay = (DayOfWeek)(((int)day7.DayOfWeek + 1) % 7);
            var sessions = await CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                Slots =
                [
                    new GenerateScheduleSlot { DayOfWeek = day7.DayOfWeek, StartTimeUtc = new TimeOnly(11, 30) },
                    new GenerateScheduleSlot { DayOfWeek = otherDay, StartTimeUtc = new TimeOnly(11, 30) },
                ],
                RemainingSessionCount = 4,
            });

            Assert.Equal(4, sessions.Count(s => s.Status == SessionStatus.Scheduled));
            Assert.Equal(1, await _db.Context.ClassSessions.CountAsync(
                s => s.BatchId == batch.Id && s.ScheduledStartAtUtc == inProgressStart && s.Status != SessionStatus.Cancelled));
        }

        private LeaveCancellationReportService CreateLeaveCancellationReportService() => new(_db.UnitOfWork);

        private void AddCancelledSession(Batch batch, DateTime startUtc, string reason)
        {
            _db.Context.Add(new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Cancelled,
                CancellationReason = reason,
                ScheduledStartAtUtc = startUtc,
                ScheduledEndAtUtc = startUtc.AddMinutes(45),
            });
        }

        [Fact]
        public async Task LeaveCancellationReport_CountsOnlyLeaveCancellations_GroupedByIstDateAndMonth()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 5, includeSession: false);

            // Two leave cancellations on 10 Sep IST (one class-wise), one cancelled by a parent
            // the same day (must not count), and one at 00:30 IST on 1 Oct = 19:00 UTC on 30 Sep
            // (belongs to October, not September).
            AddCancelledSession(batch, new DateTime(2026, 9, 10, 10, 0, 0, DateTimeKind.Utc), "Cancelled by Asha (Teacher): teacher's leave 10 Sep 2026 – 10 Sep 2026, approved by Admin — unwell");
            AddCancelledSession(batch, new DateTime(2026, 9, 10, 12, 0, 0, DateTimeKind.Utc), "Cancelled by Asha (Teacher): teacher's class-wise leave, approved by Admin — unwell");
            AddCancelledSession(batch, new DateTime(2026, 9, 10, 14, 0, 0, DateTimeKind.Utc), "Cancelled by Priya (Parent): travelling");
            AddCancelledSession(batch, new DateTime(2026, 9, 11, 10, 0, 0, DateTimeKind.Utc), "Teacher on approved leave (11 Sep 2026 – 11 Sep 2026).");
            AddCancelledSession(batch, new DateTime(2026, 9, 30, 19, 0, 0, DateTimeKind.Utc), "Cancelled by Asha (Teacher): teacher's leave 1 Oct 2026 – 1 Oct 2026, approved by Admin — unwell");
            await _db.Context.SaveChangesAsync();

            var sep = await CreateLeaveCancellationReportService().GetAsync(2026, 9);
            var oct = await CreateLeaveCancellationReportService().GetAsync(2026, 10);

            Assert.False(sep.IsSnapshot);
            Assert.Equal(3, sep.TotalCancelledClasses); // 2 on 10 Sep + 1 legacy-worded on 11 Sep
            var teacher = Assert.Single(sep.Teachers);
            Assert.Equal(3, teacher.TotalCancelledClasses);
            Assert.Equal(2, teacher.Days.Count);
            var day = teacher.Days[0];
            Assert.Equal(new DateOnly(2026, 9, 10), day.Date);
            Assert.Equal(2, day.CancelledClasses);
            Assert.All(day.Classes, c => Assert.Equal("Group", c.ClassType));
            Assert.Equal(1, oct.TotalCancelledClasses);
        }

        [Fact]
        public async Task LeaveCancellationReport_MonthEndSnapshot_IsWrittenAt2359IstAndNotRewritten()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 5, includeSession: false);
            AddCancelledSession(batch, new DateTime(2026, 9, 10, 10, 0, 0, DateTimeKind.Utc), "Cancelled by Asha (Teacher): teacher's leave 10 Sep 2026 – 10 Sep 2026, approved by Admin — unwell");
            await _db.Context.SaveChangesAsync();
            var service = CreateLeaveCancellationReportService();

            // 23:58 IST on 30 Sep (18:28 UTC): not yet.
            Assert.Empty(await service.EnsureSnapshotsAsync(new DateTime(2026, 9, 30, 18, 28, 0, DateTimeKind.Utc)));

            // 23:59 IST on 30 Sep (18:29 UTC): the September snapshot is written.
            var generated = await service.EnsureSnapshotsAsync(new DateTime(2026, 9, 30, 18, 29, 0, DateTimeKind.Utc));
            Assert.Contains((2026, 9), generated);

            // A class edited afterwards must not change the frozen figures, and a second run is a no-op.
            AddCancelledSession(batch, new DateTime(2026, 9, 12, 10, 0, 0, DateTimeKind.Utc), "Cancelled by Asha (Teacher): teacher's leave 12 Sep 2026 – 12 Sep 2026, approved by Admin — unwell");
            await _db.Context.SaveChangesAsync();
            Assert.DoesNotContain((2026, 9), await service.EnsureSnapshotsAsync(new DateTime(2026, 9, 30, 18, 29, 30, DateTimeKind.Utc)));

            var report = await service.GetAsync(2026, 9);
            Assert.True(report.IsSnapshot);
            Assert.Equal(1, report.TotalCancelledClasses);
            Assert.Single(await service.ListGeneratedAsync());
        }

        [Fact]
        public async Task UpdateFutureSchedule_ThrowsWhenTheBatchHasNoUpcomingSessions()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var past = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Completed,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-3),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-3).AddMinutes(45),
            };
            _db.Context.Add(past);
            await _db.Context.SaveChangesAsync();

            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateSessionService().UpdateFutureScheduleAsync(batch.Id, new UpdateFutureScheduleRequest
            {
                Slots = [new GenerateScheduleSlot { DayOfWeek = DayOfWeek.Monday, StartTimeUtc = new TimeOnly(4, 0) }],
            }));
            Assert.Contains("no upcoming sessions", ex.Message);
        }

        [Fact]
        public async Task CompleteSession_AccruesPayoutEarning_AtConfiguredRate()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1100,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            await CreateSessionService().CompleteAsync(session.Id);

            var payout = Assert.Single(_db.Context.Payouts.ToList());
            var item = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.Equal(PayoutItemType.SessionEarning, item.Type);
            Assert.Equal(49500, item.Amount); // 1100/min * 45 min
            Assert.Equal(49500, payout.TotalAmount);
            Assert.Equal(PayoutStatus.Pending, payout.Status);
        }

        [Fact]
        public async Task StudentNoShow_OnABatchClass_IsCompleted_WithNoMakeUp_AndZeroTeacherPay()
        {
            // Client policy (2026-09-26): unattended (not cancelled before the cut-off, not joined)
            // = Completed, no make-up class, and the teacher earns nothing for it -- even with a
            // pay rate configured.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 2);
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId,
                RatePerMinute = 1100,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });

            var result = await CreateSessionService().MarkNoShowAsync(
                session.Id, new MarkNoShowRequest { Party = NoShowParty.Student });

            Assert.Equal(SessionStatus.Completed, result.Status);
            Assert.Equal(SessionStatus.Completed, (await _db.Context.ClassSessions.FindAsync(session.Id))!.Status);
            Assert.DoesNotContain(_db.Context.ClassSessions.ToList(), s => s.CarriedForwardFromSessionId == session.Id);
            Assert.Empty(_db.Context.PayoutItems.ToList());
        }

        [Fact]
        public async Task RecordEngagement_Allows_AssignedTeacher()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherProfile = await _db.Context.TeacherProfiles.FindAsync(session.TeacherProfileId);
            _db.CurrentUser.UserId = teacherProfile!.UserId;

            await CreateSessionService().RecordEngagementAsync(session.Id, EngagementRequest());

            Assert.Single(_db.Context.EngagementEvents.ToList());
        }

        [Fact]
        public async Task RecordEngagement_Rejects_UnrelatedTeacher()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var otherTeacherUser = await _db.SeedUserAsync($"t2-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.TeacherProfiles.Add(new TeacherProfile { UserId = otherTeacherUser.Id });
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = otherTeacherUser.Id;

            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateSessionService().RecordEngagementAsync(session.Id, EngagementRequest()));
        }

        [Fact]
        public async Task RecordEngagement_Allows_ParentWithChildInBatch()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id });
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = parentUser.Id;

            await CreateSessionService().RecordEngagementAsync(session.Id, EngagementRequest());

            Assert.Single(_db.Context.EngagementEvents.ToList());
        }

        [Fact]
        public async Task RecordEngagement_Rejects_ParentWithoutChildInBatch()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync($"p2-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "Two" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = parentUser.Id;

            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateSessionService().RecordEngagementAsync(session.Id, EngagementRequest()));
        }

        /// <summary>
        /// Makes the acting user a Teacher with no connection to <paramref name="session"/> —
        /// the "any teacher who knows a session id" attacker the session endpoints must reject.
        /// </summary>
        private async Task BecomeUnrelatedTeacherAsync()
        {
            var otherTeacherUser = await _db.SeedUserAsync($"t-other-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.TeacherProfiles.Add(new TeacherProfile { UserId = otherTeacherUser.Id });
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = otherTeacherUser.Id;
        }

        [Fact]
        public async Task CompleteSession_Rejects_UnrelatedTeacher()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await BecomeUnrelatedTeacherAsync();

            // Completing accrues a payout against the session's OWN teacher, so an outsider
            // must not be able to trigger it by naming a session id.
            await Assert.ThrowsAsync<ForbiddenException>(() => CreateSessionService().CompleteAsync(session.Id));

            var untouched = await _db.Context.ClassSessions.FindAsync(session.Id);
            Assert.Equal(SessionStatus.Scheduled, untouched!.Status);
            Assert.Empty(_db.Context.PayoutItems.ToList());
        }

        [Fact]
        public async Task MarkNoShow_Rejects_UnrelatedTeacher()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await BecomeUnrelatedTeacherAsync();

            // A teacher no-show is a deduction on the assigned teacher's pay — one teacher
            // filing it against another's class would be a direct financial attack.
            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateSessionService().MarkNoShowAsync(session.Id, new MarkNoShowRequest { Party = NoShowParty.Teacher }));

            Assert.Empty(_db.Context.PayoutItems.ToList());
            Assert.Equal(SessionStatus.Scheduled, (await _db.Context.ClassSessions.FindAsync(session.Id))!.Status);
        }

        [Fact]
        public async Task SessionAttendance_Rejects_UnrelatedTeacher()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await BecomeUnrelatedTeacherAsync();

            // Attendance rows name real children; reading or writing another class's is
            // neither the outsider's data nor their record to change.
            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateAcademicOpsService().ListAttendanceAsync(session.Id));
            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateAcademicOpsService().CaptureAttendanceAsync(session.Id, new CaptureAttendanceRequest
                {
                    Entries = [new AttendanceEntryDto { TeacherProfileId = session.TeacherProfileId, Status = AttendanceStatus.Present }],
                }));
            Assert.Empty(_db.Context.SessionAttendances.ToList());
        }

        [Fact]
        public async Task SessionRecordings_Reject_UnrelatedTeacher()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await BecomeUnrelatedTeacherAsync();

            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateSessionService().ListRecordingsAsync(session.Id));
            await Assert.ThrowsAsync<ForbiddenException>(
                () => CreateSessionService().AddRecordingAsync(session.Id, new RegisterRecordingRequest
                {
                    StorageUrl = "https://recordings.test/evil.mp4",
                }));
            Assert.Empty(_db.Context.SessionRecordings.ToList());
        }

        [Fact]
        public async Task RequestRefund_Rejects_TransactionThatNeverSucceeded()
        {
            var parentUser = await _db.SeedUserAsync($"ref-pending-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });

            // A cash intent the parent declared but nobody has collected: Pending, so no
            // money has actually reached the platform to give back.
            await billing.InitiateParentPaymentAsync(parentUser.Id, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "cash" });
            var pending = await _db.Context.PaymentTransactions.FirstAsync(t => t.InvoiceId == invoice.Id);
            Assert.Equal(TransactionStatus.Pending, pending.Status);

            await Assert.ThrowsAsync<DomainValidationException>(
                () => billing.RequestRefundAsync(new RequestRefundRequest
                {
                    PaymentTransactionId = pending.Id, Amount = 1000, Reason = "Refund of money never received",
                }));
            Assert.Empty(_db.Context.Refunds.ToList());
        }

        [Fact]
        public async Task ApproveEnrollment_PersistsStatus_UnlocksParent_AndCreatesChild()
        {
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            await _db.Context.SaveChangesAsync();

            var service = CreateEnrollmentService();
            await service.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Kid One\",\"dob\":\"2016-01-01\",\"grade\":\"3\",\"courseInterest\":\"Math\"}" });
            var formId = (await service.ListAsync(null)).Single().Id;

            var result = await service.ReviewAsync(formId, new ReviewEnrollmentFormRequest
            {
                Approve = true,
                ChildFirstName = "Kid",
                ChildLastName = "One",
                ChildDateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-8),
            });

            Assert.Equal(EnrollmentFormStatus.Approved, result.Status);
            var refreshedParent = await _db.Context.ParentProfiles.FirstAsync(p => p.Id == parentProfile.Id);
            Assert.True(refreshedParent.EnrollmentFormCompleted);
            Assert.Single(_db.Context.Children.ToList());
        }

        [Fact]
        public async Task ApproveEnrollment_RejectsAFutureDateOfBirth()
        {
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            await _db.Context.SaveChangesAsync();

            var service = CreateEnrollmentService();
            await service.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Kid One\",\"dob\":\"2016-01-01\",\"grade\":\"3\",\"courseInterest\":\"Math\"}" });
            var formId = (await service.ListAsync(null)).Single().Id;

            await Assert.ThrowsAsync<DomainValidationException>(() => service.ReviewAsync(formId, new ReviewEnrollmentFormRequest
            {
                Approve = true,
                ChildFirstName = "Kid",
                ChildLastName = "One",
                ChildDateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1),
            }));

            Assert.Empty(_db.Context.Children.ToList());
            var form = await _db.Context.EnrollmentForms.FirstAsync(f => f.Id == formId);
            Assert.Equal(EnrollmentFormStatus.Submitted, form.Status); // rejected before anything was mutated
        }

        [Fact]
        public async Task ApproveEnrollment_RequiresADateOfBirth_ButRejectingNeverNeedsOne()
        {
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            await _db.Context.SaveChangesAsync();

            var service = CreateEnrollmentService();
            await service.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Kid One\",\"dob\":\"2016-01-01\",\"grade\":\"3\",\"courseInterest\":\"Math\"}" });
            var formId = (await service.ListAsync(null)).Single().Id;

            // Not [Required] on the DTO — a reject request never touches this field and
            // must not be blocked by its absence.
            var rejected = await service.ReviewAsync(formId, new ReviewEnrollmentFormRequest { Approve = false });
            Assert.Equal(EnrollmentFormStatus.Rejected, rejected.Status);
        }

        [Fact]
        public async Task ApproveEnrollment_WithPackagePlan_StartsSubscription_AndIssuesFirstInvoice()
        {
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "Phonics Monthly", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 2500 };
            _db.Context.AddRange(parentProfile, plan,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var service = CreateEnrollmentService();
            await service.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Kid One\",\"dob\":\"2016-01-01\",\"grade\":\"3\",\"courseInterest\":\"Math\"}" });
            var formId = (await service.ListAsync(null)).Single().Id;

            var result = await service.ReviewAsync(formId, new ReviewEnrollmentFormRequest
            {
                Approve = true,
                ChildFirstName = "Kid",
                ChildLastName = "One",
                ChildDateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-8),
                PackagePlanId = plan.Id,
            });

            Assert.Equal(EnrollmentFormStatus.Approved, result.Status);
            var child = Assert.Single(_db.Context.Children.ToList());
            var subscription = Assert.Single(_db.Context.Subscriptions.ToList());
            Assert.Equal(child.Id, subscription.ChildId);
            Assert.Equal(plan.Id, subscription.PackagePlanId);
            Assert.Equal(SubscriptionStatus.Active, subscription.Status);
            var invoice = Assert.Single(_db.Context.Invoices.ToList());
            Assert.Equal(plan.Price, invoice.Amount);
            Assert.Equal(child.Id, invoice.ChildId);
        }

        [Fact]
        public async Task ApproveEnrollment_WithPlanButNoPaymentAccount_FailsWithoutApproving()
        {
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan { Name = "Unroutable", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 900 };
            _db.Context.AddRange(parentProfile, plan);
            await _db.Context.SaveChangesAsync();

            var service = CreateEnrollmentService();
            await service.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Kid One\",\"dob\":\"2016-01-01\",\"grade\":\"3\",\"courseInterest\":\"Math\"}" });
            var formId = (await service.ListAsync(null)).Single().Id;

            await Assert.ThrowsAsync<DomainValidationException>(() => service.ReviewAsync(formId, new ReviewEnrollmentFormRequest
            {
                Approve = true,
                ChildFirstName = "Kid",
                PackagePlanId = plan.Id,
            }));

            // The bad billing pick must not leave a half-approved form behind.
            Assert.Equal(EnrollmentFormStatus.Submitted, (await service.GetAsync(formId)).Status);
            Assert.Empty(_db.Context.Children.ToList());
            Assert.Empty(_db.Context.Subscriptions.ToList());
        }

        [Fact]
        public async Task AssignStudent_PlacesChildInBatch_AndNotifiesParent()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();

            var service = CreateBatchService();
            var result = await service.AssignStudentAsync(batch.Id, child.Id);

            Assert.Equal(child.Id, result.ChildId);
            Assert.Equal(EnrollmentStatus.Active, result.Status);
            var enrollment = Assert.Single(_db.Context.BatchEnrollments.ToList());
            Assert.Equal(batch.Id, enrollment.BatchId);
            Assert.Equal(1, (await service.GetAsync(batch.Id)).EnrolledCount);
            Assert.Contains(_emailSender.Sent, m => m.To == parentUser.Email && m.Subject.Contains("assigned to a batch"));
        }

        [Fact]
        public async Task AssignStudent_RejectsWhenBatchIsAtCapacity()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course { CourseCategory = category, Name = "Course", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 1, DepartmentId = WellKnownDepartments.Phonics };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Full Batch", Capacity = 1 };
            var parentProfile = new ParentProfile { UserId = (await _db.SeedUserAsync($"p1-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
            var seatedChild = new Child { ParentProfile = parentProfile, FirstName = "Seated", LastName = "Kid", IsActive = true };
            _db.Context.AddRange(teacher, category, course, batch, parentProfile, seatedChild);
            await _db.Context.SaveChangesAsync();

            var service = CreateBatchService();
            await service.AssignStudentAsync(batch.Id, seatedChild.Id);

            var otherParentProfile = new ParentProfile { UserId = (await _db.SeedUserAsync($"p2-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
            var waitingChild = new Child { ParentProfile = otherParentProfile, FirstName = "Waiting", LastName = "Kid", IsActive = true };
            _db.Context.AddRange(otherParentProfile, waitingChild);
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() => service.AssignStudentAsync(batch.Id, waitingChild.Id));
        }

        [Fact]
        public async Task AssignStudent_RejectsDuplicate_ButAllowsReassignAfterRemoval()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();

            var service = CreateBatchService();
            await service.AssignStudentAsync(batch.Id, child.Id);

            // Already-active: rejected, and the unique (BatchId, ChildId) index means a second
            // INSERT would be blocked at the DB level too — the service must catch it earlier.
            await Assert.ThrowsAsync<ConflictException>(() => service.AssignStudentAsync(batch.Id, child.Id));

            await service.RemoveStudentAsync(batch.Id, child.Id);
            Assert.Equal(0, (await service.GetAsync(batch.Id)).EnrolledCount);
            var withdrawn = Assert.Single(_db.Context.BatchEnrollments.ToList());
            Assert.Equal(EnrollmentStatus.Withdrawn, withdrawn.Status);

            // Re-assigning must reactivate the existing (unique-indexed) row, not insert a new one.
            await service.AssignStudentAsync(batch.Id, child.Id);
            Assert.Equal(1, (await service.GetAsync(batch.Id)).EnrolledCount);
            Assert.Single(_db.Context.BatchEnrollments.ToList());
        }

        [Fact]
        public async Task RemoveChild_RefusesByDefault_WhenAnActiveBatchEnrolmentExists()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var parentProfile = new ParentProfile { UserId = (await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One", IsActive = true };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();

            await CreateBatchService().AssignStudentAsync(batch.Id, child.Id);

            var enrollmentService = CreateEnrollmentService();
            await Assert.ThrowsAsync<DomainValidationException>(() => enrollmentService.RemoveChildAsync(child.Id));

            // Still there, still active — a refused delete must not have touched the enrolment.
            var enrollment = Assert.Single(_db.Context.BatchEnrollments.ToList());
            Assert.Equal(EnrollmentStatus.Active, enrollment.Status);
        }

        [Fact]
        public async Task RemoveChild_WithdrawFromBatches_ClearsEveryActiveEnrolmentThenDeletes()
        {
            var (batchA, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var (batchB, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var parentProfile = new ParentProfile { UserId = (await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "Two", IsActive = true };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();

            var batchService = CreateBatchService();
            await batchService.AssignStudentAsync(batchA.Id, child.Id);
            await batchService.AssignStudentAsync(batchB.Id, child.Id);

            // A real request gets its own fresh DbContext -- RemoveChildAsync only ever loads
            // the Child itself and bulk-updates enrolments without tracking them, so this never
            // happens in production. Clearing here just matches that isolation instead of
            // artificially carrying over this test's own AssignStudentAsync-tracked entities.
            _db.Context.ChangeTracker.Clear();
            await CreateEnrollmentService().RemoveChildAsync(child.Id, withdrawFromBatches: true);

            Assert.All(_db.Context.BatchEnrollments.ToList(), e => Assert.Equal(EnrollmentStatus.Withdrawn, e.Status));
            Assert.Null(await _db.Context.Children.FirstOrDefaultAsync(c => c.Id == child.Id));
        }

        [Fact]
        public async Task ListUnassignedStudents_ExcludesAlreadyEnrolled_AndInactiveChildren()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var enrolledParent = new ParentProfile { UserId = (await _db.SeedUserAsync($"p1-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
            var enrolledChild = new Child { ParentProfile = enrolledParent, FirstName = "Enrolled", LastName = "Kid", IsActive = true };
            var inactiveParent = new ParentProfile { UserId = (await _db.SeedUserAsync($"p2-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
            var inactiveChild = new Child { ParentProfile = inactiveParent, FirstName = "Inactive", LastName = "Kid", IsActive = false };
            var eligibleParent = new ParentProfile { UserId = (await _db.SeedUserAsync($"p3-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id };
            var eligibleChild = new Child { ParentProfile = eligibleParent, FirstName = "Eligible", LastName = "Kid", IsActive = true };
            _db.Context.AddRange(enrolledParent, enrolledChild, inactiveParent, inactiveChild, eligibleParent, eligibleChild);
            await _db.Context.SaveChangesAsync();

            var service = CreateBatchService();
            await service.AssignStudentAsync(batch.Id, enrolledChild.Id);

            var unassigned = await service.ListUnassignedStudentsAsync(batch.Id);

            Assert.DoesNotContain(unassigned, c => c.ChildId == enrolledChild.Id);
            Assert.DoesNotContain(unassigned, c => c.ChildId == inactiveChild.Id);
            Assert.Contains(unassigned, c => c.ChildId == eligibleChild.Id);
        }

        [Fact]
        public async Task UpdateEnrollmentForm_PersistsEditedAnswers_AndRejectsApprovedForms()
        {
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });
            await _db.Context.SaveChangesAsync();

            var service = CreateEnrollmentService();
            await service.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Old Name\",\"dob\":\"2016-01-01\",\"grade\":\"1\",\"courseInterest\":\"Math\"}" });
            var formId = (await service.ListAsync(null)).Single().Id;

            var edited = await service.UpdateFormDataAsync(formId, new SubmitEnrollmentFormRequest
            {
                FormDataJson = "{\"childName\":\"New Name\",\"dob\":\"2016-01-01\",\"grade\":\"2\",\"courseInterest\":\"Math\"}",
            });
            Assert.Contains("New Name", edited.FormDataJson);
            var reloaded = await service.GetAsync(formId);
            Assert.Contains("New Name", reloaded.FormDataJson);

            // Once approved, the form is immutable.
            await service.ReviewAsync(formId, new ReviewEnrollmentFormRequest
            {
                Approve = true,
                ChildFirstName = "New",
                ChildLastName = "Name",
                ChildDateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-8),
            });
            await Assert.ThrowsAsync<ConflictException>(
                () => service.UpdateFormDataAsync(formId, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Later\",\"dob\":\"2016-01-01\",\"grade\":\"2\",\"courseInterest\":\"Math\"}" }));
        }

        [Fact]
        public async Task Store_PublicPlans_OnlyListsActivePlans()
        {
            var active = new PackagePlan { Name = "Active Plan", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 1500, IsActive = true };
            var inactive = new PackagePlan { Name = "Retired Plan", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 1200, IsActive = false };
            _db.Context.AddRange(active, inactive);
            await _db.Context.SaveChangesAsync();

            var plans = await CreateStoreService().ListPublicPlansAsync();

            Assert.Contains(plans, p => p.Id == active.Id);
            Assert.DoesNotContain(plans, p => p.Id == inactive.Id);
        }

        [Fact]
        public async Task Store_CreateInquiry_RejectsInactivePlan_AndAdminCanTransitionStatus()
        {
            var plan = new PackagePlan { Name = "Phonics Trial", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 1800, IsActive = true };
            var retired = new PackagePlan { Name = "Old Plan", BillingType = BillingType.Subscription, BillingCycle = BillingCycle.Monthly, Price = 900, IsActive = false };
            _db.Context.AddRange(plan, retired);
            await _db.Context.SaveChangesAsync();

            var service = CreateStoreService();

            await Assert.ThrowsAsync<NotFoundException>(() => service.CreateInquiryAsync(new CreateStoreInquiryRequest
            {
                PackagePlanId = retired.Id,
                ParentName = "Rohit Kapoor",
                ParentEmail = "rohit@example.com",
                ParentPhone = "9876543210",
                ChildName = "Aarav",
            }));

            var inquiry = await service.CreateInquiryAsync(new CreateStoreInquiryRequest
            {
                PackagePlanId = plan.Id,
                ParentName = "Rohit Kapoor",
                ParentEmail = "Rohit@Example.com",
                ParentPhone = "9876543210",
                ChildName = "Aarav",
                ChildAge = 6,
            });
            Assert.Equal(StoreInquiryStatus.New, inquiry.Status);
            Assert.Equal("rohit@example.com", inquiry.ParentEmail); // normalized lowercase

            var listed = await service.ListInquiriesAsync(StoreInquiryStatus.New);
            Assert.Single(listed);

            var updated = await service.UpdateInquiryStatusAsync(inquiry.Id, new UpdateStoreInquiryStatusRequest { Status = StoreInquiryStatus.Contacted });
            Assert.Equal(StoreInquiryStatus.Contacted, updated.Status);

            Assert.Empty(await service.ListInquiriesAsync(StoreInquiryStatus.New));

            // An out-of-range enum (JSON allows raw ints) must be rejected, not persisted.
            await Assert.ThrowsAsync<DomainValidationException>(() => service.UpdateInquiryStatusAsync(
                inquiry.Id, new UpdateStoreInquiryStatusRequest { Status = (StoreInquiryStatus)99 }));
            Assert.Equal(StoreInquiryStatus.Contacted, (await service.ListInquiriesAsync(null)).Single().Status);
        }

        [Fact]
        public async Task Store_BookDemo_AutoAssignsTeacher_AndCreatesSession()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.TeacherProfiles.Add(new TeacherProfile { UserId = teacherUser.Id });
            await _db.Context.SaveChangesAsync();

            var confirmation = await CreateStoreService().BookDemoAsync(new CreateStoreDemoBookingRequest
            {
                ParentName = "Visitor Parent",
                ParentEmail = "visitor@example.com",
                ParentPhone = "9876500000",
                ChildName = "Kid",
                ChildAge = 7,
                PreferredStartAtUtc = DateTime.UtcNow.AddDays(1),
            });

            Assert.Equal(30, (confirmation.ScheduledEndAtUtc - confirmation.ScheduledStartAtUtc).TotalMinutes);
            var booking = await _db.Context.DemoBookings.FirstAsync(b => b.Id == confirmation.Id);
            Assert.NotNull(booking.ClassSessionId);
            var session = await _db.Context.ClassSessions.FirstAsync(s => s.Id == booking.ClassSessionId!.Value);
            Assert.Equal(SessionType.Demo, session.Type);
            Assert.NotEqual(Guid.Empty, session.TeacherProfileId); // auto-assigned, never left blank
        }

        [Fact]
        public async Task Store_BookDemo_ConcurrentRequestsForSameSlot_MustNotDoubleBookTheOnlyTeacher()
        {
            // IMPORTANT SCOPE NOTE — what this does and does not prove. It proves the
            // serialized case: once one booking is committed, a second request for the same
            // slot is refused rather than double-booking the teacher, and the whole flow still
            // works now that it runs inside a SERIALIZABLE transaction. It does NOT prove the
            // genuinely concurrent case, because it cannot: both DbContexts here share one
            // SqliteConnection and a single ADO.NET connection runs one command at a time, so
            // the two requests below execute back to back, never overlapping. The concurrent
            // guarantee comes from where this now runs — CreateAsync wraps the busy-check and
            // the insert in one IUnitOfWork.ExecuteInSerializableTransactionAsync, so on
            // Postgres SSI aborts one of two truly overlapping bookings with SQLSTATE 40001 and
            // the unit of work retries it against the committed state (see that method's docs,
            // and UnitOfWork_SerializableTransaction_* for the retry machinery itself). With no
            // Postgres in this environment that half rests on SSI's documented semantics, not
            // on an observed run.
            var teacherUser = await _db.SeedUserAsync($"race-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.TeacherProfiles.Add(new TeacherProfile { UserId = teacherUser.Id });
            await _db.Context.SaveChangesAsync();

            var start = DateTime.UtcNow.AddDays(1);

            // Two independent service graphs on two independent DbContexts sharing the same
            // underlying SQLite connection — the same shape as two concurrent HTTP requests
            // each getting their own scoped DbContext in ASP.NET Core.
            var (context2, uow2) = _db.CreateConcurrentSession();
            var auditLog2 = new AuditLogService(uow2, _db.CurrentUser);
            var emailTemplates2 = new EmailTemplateService(uow2, auditLog2, new MemoryCache(new MemoryCacheOptions()));
            var notifications2 = new NotificationService(uow2, _emailSender, emailTemplates2, new FakePushSender(), NullLogger<NotificationService>.Instance);
            var userService2 = new UserService(
                uow2, _hasher, notifications2, emailTemplates2, auditLog2, _emailSender, _whatsAppSender, _smsSender, _bulkFileReader, new AesGcmPinVault(Microsoft.Extensions.Options.Options.Create(new PinVaultOptions { Key = "test-key-test-key-test-key-test-key" })), NullLogger<UserService>.Instance);
            var sessionService2 = new SessionService(
                uow2, auditLog2, CreatePayoutService(), notifications2, _db.CurrentUser, new FakeJitsiTokenService(), new ClassSessionEventLogService(uow2), new FakeTokenService(), _presence);
            var service1 = CreateStoreService();
            var service2 = new StoreService(
                uow2, auditLog2,
                new DemoBookingService(uow2, auditLog2, _emailSender, emailTemplates2, new FakeCrmNotifier(), new FakeJitsiTokenService(), notifications2, userService2, sessionService2, new ConfigurationBuilder().Build(), NullLogger<DemoBookingService>.Instance));

            var request1 = new CreateStoreDemoBookingRequest
            {
                ParentName = "Parent One", ParentEmail = "race1@test.com", ParentPhone = "9000000001",
                ChildName = "Kid One", PreferredStartAtUtc = start,
            };
            var request2 = new CreateStoreDemoBookingRequest
            {
                ParentName = "Parent Two", ParentEmail = "race2@test.com", ParentPhone = "9000000002",
                ChildName = "Kid Two", PreferredStartAtUtc = start, // identical, fully-overlapping slot
            };

            var task1 = service1.BookDemoAsync(request1);
            var task2 = service2.BookDemoAsync(request2);

            Exception? failure = null;
            try
            {
                await Task.WhenAll(task1, task2);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            // Ground truth: how many demo sessions actually landed on the single teacher
            // for this exact slot, read fresh from a third, independent context.
            var (verifyContext, _) = _db.CreateConcurrentSession();
            var overlapping = await verifyContext.ClassSessions
                .Where(s => s.Type == SessionType.Demo && s.ScheduledStartAtUtc == start)
                .CountAsync();

            if (overlapping > 1)
            {
                Assert.Fail(
                    $"Double-booking confirmed: {overlapping} overlapping demo sessions were created for the " +
                    "same teacher and time slot, with no rejection. " +
                    $"(Task fault, if any: {failure?.Message ?? "none — both requests succeeded"})");
            }

            // Exactly one request must have succeeded and the other must have been refused with
            // the expected "no teacher available" message — a silent no-op, a mismatched error,
            // or a transaction-plumbing failure (e.g. an unsupported isolation level surfacing
            // as an InvalidOperationException) would all be bugs this catches.
            Assert.Equal(1, overlapping);
            var refusal = failure is AggregateException aggregate ? aggregate.InnerExceptions[0] : failure;
            Assert.IsType<DomainValidationException>(refusal);
            Assert.Contains("No teacher is available", refusal!.Message);

            // The losing request must leave nothing behind: its rolled-back transaction means no
            // orphan DemoBooking for the parent whose session was never created.
            Assert.Equal(1, await verifyContext.DemoBookings.CountAsync(b => b.ChildName == "Kid One" || b.ChildName == "Kid Two"));

            context2.Dispose();
            verifyContext.Dispose();
        }

        [Fact]
        public async Task UnitOfWork_SerializableTransaction_RetriesOnSerializationFailure_AndDiscardsTheFailedAttemptsWrites()
        {
            // The retry machinery the demo-booking fix depends on. SQLite never raises SQLSTATE
            // 40001, so the abort is injected in the shape SSI actually delivers it: the INSERT
            // itself is the statement that loses, so attempt 1 dies with its entity staged but
            // not yet persisted. Those entities stay in the change tracker in the Added state
            // across the rollback, so unless the unit of work forgets them, the retry's
            // SaveChanges inserts BOTH the abandoned entity and the fresh one — which, Name
            // being uniquely indexed, blows up rather than quietly duplicating.
            var attempts = 0;
            var result = await _db.UnitOfWork.ExecuteInSerializableTransactionAsync(async ct =>
            {
                attempts++;
                await _db.UnitOfWork.Repository<CourseCategory>().AddAsync(
                    new CourseCategory { Name = "Retry Category", DepartmentId = WellKnownDepartments.Phonics }, ct);

                if (attempts == 1)
                {
                    throw new FakeSerializationFailure();
                }

                await _db.UnitOfWork.SaveChangesAsync(ct);
                return attempts;
            });

            Assert.Equal(2, result); // retried exactly once, and the retry is what succeeded
            var (verifyContext, _) = _db.CreateConcurrentSession();
            Assert.Equal(1, await verifyContext.CourseCategories.CountAsync(c => c.Name == "Retry Category"));
            verifyContext.Dispose();
        }

        [Fact]
        public async Task UnitOfWork_SerializableTransaction_DoesNotRetryOrdinaryFailures_AndRollsThemBack()
        {
            // Only a serialization failure is safe to redo blindly. A business failure must
            // surface once, unchanged, with everything the attempt wrote rolled back — otherwise
            // "no teacher available" would be retried three more times to the same conclusion.
            var attempts = 0;
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                _db.UnitOfWork.ExecuteInSerializableTransactionAsync<int>(async ct =>
                {
                    attempts++;
                    await _db.UnitOfWork.Repository<CourseCategory>().AddAsync(
                        new CourseCategory { Name = "Doomed Category", DepartmentId = WellKnownDepartments.Phonics }, ct);
                    await _db.UnitOfWork.SaveChangesAsync(ct);
                    throw new DomainValidationException("business rule said no");
                }));

            Assert.Equal(1, attempts);
            var (verifyContext, _) = _db.CreateConcurrentSession();
            Assert.Equal(0, await verifyContext.CourseCategories.CountAsync(c => c.Name == "Doomed Category"));
            verifyContext.Dispose();
        }

        [Fact]
        public async Task Store_BookDemo_RejectsTooSoonAndTooFarOut()
        {
            var service = CreateStoreService();
            var request = new CreateStoreDemoBookingRequest
            {
                ParentName = "Visitor Parent",
                ParentEmail = "visitor2@example.com",
                ParentPhone = "9876500001",
                ChildName = "Kid",
                PreferredStartAtUtc = DateTime.UtcNow.AddMinutes(30), // under the 2-hour lead time
            };

            await Assert.ThrowsAsync<DomainValidationException>(() => service.BookDemoAsync(request));

            request.PreferredStartAtUtc = DateTime.UtcNow.AddDays(90); // past the 30-day window
            await Assert.ThrowsAsync<DomainValidationException>(() => service.BookDemoAsync(request));
        }

        [Fact]
        public async Task ProgressReport_SaveThenSend_LocksContentAndEmailsParent()
        {
            var parentUser = await _db.SeedUserAsync($"pr-parent-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Aarav", LastName = "Kid", IsActive = true };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();

            var service = CreateProgressReportService();
            var created = await service.EnsureMonthlyDraftsAsync(2026, 8);
            Assert.Equal(1, created);

            var draft = (await service.ListAsync(2026, 8, child.Id)).Single();
            Assert.Equal(ProgressReportStatus.Draft, draft.Status);
            Assert.Equal(string.Empty, draft.Content);

            // Sending an empty draft is rejected — there's nothing for the parent to read yet.
            await Assert.ThrowsAsync<DomainValidationException>(() => service.SendAsync(draft.Id));

            var saved = await service.SaveContentAsync(draft.Id, new SaveProgressReportContentRequest
            {
                Content = "Aarav is making great progress with blending sounds this month.",
            });
            Assert.Equal(ProgressReportStatus.Draft, saved.Status);

            var sent = await service.SendAsync(draft.Id);
            Assert.Equal(ProgressReportStatus.Sent, sent.Status);
            Assert.NotNull(sent.SentAtUtc);

            var email = Assert.Single(_emailSender.Sent, e => e.To == parentUser.Email);
            Assert.Contains("blending sounds", email.Body);

            // A sent report is locked: no further content edits, no re-sending.
            await Assert.ThrowsAsync<DomainValidationException>(
                () => service.SaveContentAsync(draft.Id, new SaveProgressReportContentRequest { Content = "Edited after send" }));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.SendAsync(draft.Id));
        }

        [Fact]
        public async Task ProgressReport_EnsureMonthlyDrafts_SkipsInactiveChildrenAndIsIdempotent()
        {
            var parentUser = await _db.SeedUserAsync($"pr-parent2-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var activeChild = new Child { ParentProfile = parentProfile, FirstName = "Active", LastName = "Kid", IsActive = true };
            var inactiveChild = new Child { ParentProfile = parentProfile, FirstName = "Inactive", LastName = "Kid", IsActive = false };
            _db.Context.AddRange(parentProfile, activeChild, inactiveChild);
            await _db.Context.SaveChangesAsync();

            var service = CreateProgressReportService();
            var firstRun = await service.EnsureMonthlyDraftsAsync(2026, 9);
            Assert.Equal(1, firstRun); // only the active child gets a draft

            var secondRun = await service.EnsureMonthlyDraftsAsync(2026, 9);
            Assert.Equal(0, secondRun); // already exists — no duplicate row for the same period

            var reports = await service.ListAsync(2026, 9, null);
            Assert.Single(reports);
            Assert.Equal(activeChild.Id, reports[0].ChildId);
        }

        [Fact]
        public void HtmlText_PlainTextFromHtml_StripsMarkupAndBrandChrome()
        {
            const string rendered =
                "<div style=\"font-family:Arial,Helvetica,sans-serif;\"><div style=\"background:#4F46E5;\">" +
                "<span style=\"color:#ffffff;\">The Reader Nest</span></div><div><p>Your child's class starts at " +
                "<strong>Wed, 05 Aug 2026 3:30 PM (Asia/Kolkata)</strong>.</p><p><a href=\"https://meet.example.com/x\">" +
                "Join Now</a></p></div><p>The Reader Nest &middot; Read &middot; Write &middot; Speak</p></div>";

            var plain = iucs.meettomanage.application.Common.HtmlText.PlainTextFromHtml(rendered);

            Assert.DoesNotContain('<', plain);
            Assert.DoesNotContain('>', plain);
            Assert.Contains("Your child's class starts at Wed, 05 Aug 2026 3:30 PM (Asia/Kolkata) . Join Now", plain);
            Assert.DoesNotContain("The Reader Nest", plain); // header/footer chrome stripped, not just tags
        }

        /// <summary>
        /// Regression test: the DatabaseInitializer backfill filters Notification.Body with
        /// `.Contains('<')` (char overload) which Npgsql can't translate to SQL and crashes the
        /// whole app at startup — caught only by actually running the query through a real EF
        /// provider, not by unit-testing HtmlText in isolation. Mirrors the exact predicate shape
        /// used there so a future regression to the char overload fails here too.
        /// </summary>
        [Fact]
        public async Task NotificationQuery_ContainsStringPredicate_TranslatesAndFiltersCorrectly()
        {
            var user = await _db.SeedUserAsync($"notif-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var staleHtml = new Notification
            {
                RecipientUserId = user.Id,
                Type = NotificationType.SessionReminder,
                Channel = NotificationChannel.Email,
                Subject = "Class starts in 1 hour",
                Body = "<div style=\"padding:28px;\"><p>Your child's class starts soon.</p></div>",
                Status = NotificationStatus.Sent,
            };
            var alreadyPlain = new Notification
            {
                RecipientUserId = user.Id,
                Type = NotificationType.SessionReminder,
                Channel = NotificationChannel.Email,
                Subject = "Class starts in 1 hour",
                Body = "Your child's class starts at Sat, 08 Aug 2026 3:30 PM. Join Now",
                Status = NotificationStatus.Sent,
            };
            _db.Context.AddRange(staleHtml, alreadyPlain);
            await _db.Context.SaveChangesAsync();

            var matched = await _db.Context.Notifications
                .Where(n => n.Body.Contains("<") && n.Body.Contains(">"))
                .ToListAsync();

            Assert.Contains(matched, n => n.Id == staleHtml.Id);
            Assert.DoesNotContain(matched, n => n.Id == alreadyPlain.Id);
        }

        [Fact]
        public async Task ParentDashboard_AggregatesPerChild_WithoutCrossContamination()
        {
            var parentUser = await _db.SeedUserAsync($"dash-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            await _db.Context.SaveChangesAsync();

            var (batchA, _, _) = await SeedBatchWithSessionAsync(10, includeSession: false);
            var (batchB, _, _) = await SeedBatchWithSessionAsync(10, includeSession: false);

            // Alice sits in batch A, Bob in batch B, so a per-child aggregate that leaked
            // across siblings (or across batches) shows up as the wrong count below.
            var alice = new Child { ParentProfileId = parentProfile.Id, FirstName = "Alice", LastName = "A", IsActive = true };
            var bob = new Child { ParentProfileId = parentProfile.Id, FirstName = "Bob", LastName = "B", IsActive = true };
            _db.Context.AddRange(alice, bob);
            await _db.Context.SaveChangesAsync();

            _db.Context.AddRange(
                new BatchEnrollment { BatchId = batchA.Id, ChildId = alice.Id, Status = EnrollmentStatus.Active },
                new BatchEnrollment { BatchId = batchB.Id, ChildId = bob.Id, Status = EnrollmentStatus.Active });

            ClassSession SessionIn(Batch batch, SessionStatus status) => new()
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = status,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(45),
            };

            // Batch A: 2 completed + 1 scheduled. Batch B: 1 completed only.
            var aliceCompleted = SessionIn(batchA, SessionStatus.Completed);
            _db.Context.AddRange(
                aliceCompleted,
                SessionIn(batchA, SessionStatus.Completed),
                SessionIn(batchA, SessionStatus.Scheduled),
                SessionIn(batchB, SessionStatus.Completed));
            await _db.Context.SaveChangesAsync();

            // Alice: 1 of 2 attended → 50%. Bob has no attendance rows → defaults to 100%.
            _db.Context.AddRange(
                new SessionAttendance
                {
                    ClassSessionId = aliceCompleted.Id,
                    ChildId = alice.Id,
                    ParticipantType = ParticipantType.Student,
                    Status = AttendanceStatus.Present,
                },
                new SessionAttendance
                {
                    ClassSessionId = aliceCompleted.Id,
                    ChildId = bob.Id,
                    ParticipantType = ParticipantType.Student,
                    Status = AttendanceStatus.Present,
                });
            await _db.Context.SaveChangesAsync();

            // Bob's single row is Absent, so his percentage must differ from Alice's.
            var bobRow = await _db.Context.SessionAttendances.FirstAsync(a => a.ChildId == bob.Id);
            bobRow.Status = AttendanceStatus.Absent;
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var dashboard = await new ParentPortalService(_db.UnitOfWork).GetDashboardAsync(parentUser.Id);

            var aliceDto = dashboard.Children.Single(c => c.ChildId == alice.Id);
            Assert.Equal(2, aliceDto.ClassesCompleted);
            Assert.Equal(1, aliceDto.ClassesRemaining);
            Assert.Equal(100, aliceDto.AttendancePercent);

            var bobDto = dashboard.Children.Single(c => c.ChildId == bob.Id);
            Assert.Equal(1, bobDto.ClassesCompleted);
            Assert.Equal(0, bobDto.ClassesRemaining);
            Assert.Equal(0, bobDto.AttendancePercent);
        }

        /// <summary>
        /// ClassesCompleted used to count a batch's ENTIRE completed-session history, with no
        /// check against when the child's own enrollment actually started — a child who
        /// transfers into (or is newly assigned to) a batch that's already been running for
        /// weeks would immediately show every session that ran before they ever joined, on a
        /// dashboard the parent has no reason to doubt. A child enrolled BEFORE a session
        /// existed must be credited with it; one enrolled AFTER must not be.
        /// </summary>
        [Fact]
        public async Task ParentDashboard_ClassesCompleted_ExcludesSessionsBeforeTheChildJoinedTheBatch()
        {
            var parentUser = await _db.SeedUserAsync($"latejoin-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.ParentProfiles.Add(parentProfile);
            await _db.Context.SaveChangesAsync();

            var (batch, _, _) = await SeedBatchWithSessionAsync(10, includeSession: false);

            var early = new Child { ParentProfileId = parentProfile.Id, FirstName = "Early", LastName = "Bird", IsActive = true };
            _db.Context.Add(early);
            await _db.Context.SaveChangesAsync();
            // Early's enrollment CreatedAtUtc (auto-stamped "now" on insert) predates the session below.
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = early.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            // A class that ran while only Early was enrolled.
            _db.Context.Add(new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Completed,
                ScheduledStartAtUtc = DateTime.UtcNow,
                ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(45),
            });
            await _db.Context.SaveChangesAsync();

            // Late transfers into the SAME already-running batch after that class already happened.
            var late = new Child { ParentProfileId = parentProfile.Id, FirstName = "Late", LastName = "Comer", IsActive = true };
            _db.Context.Add(late);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = late.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var dashboard = await new ParentPortalService(_db.UnitOfWork).GetDashboardAsync(parentUser.Id);

            var earlyDto = dashboard.Children.Single(c => c.ChildId == early.Id);
            Assert.Equal(1, earlyDto.ClassesCompleted); // was enrolled for it

            var lateDto = dashboard.Children.Single(c => c.ChildId == late.Id);
            Assert.Equal(0, lateDto.ClassesCompleted); // joined after it already ran — must not inherit the batch's history
        }

        [Fact]
        public async Task MarkAllRead_StampsEveryUnreadRow_AndLeavesOtherRecipientsAlone()
        {
            var user = await _db.SeedUserAsync($"notif-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var otherUser = await _db.SeedUserAsync($"notif-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);

            Notification Unread(Guid recipientId) => new()
            {
                RecipientUserId = recipientId,
                Type = NotificationType.SessionReminder,
                Channel = NotificationChannel.InApp,
                Subject = "Class starts in 1 hour",
                Body = "Your child's class starts soon.",
                Status = NotificationStatus.Sent,
            };

            var alreadyRead = Unread(user.Id);
            alreadyRead.ReadAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            var mine = new[] { Unread(user.Id), Unread(user.Id) };
            var theirs = Unread(otherUser.Id);
            _db.Context.AddRange([.. mine, alreadyRead, theirs]);
            await _db.Context.SaveChangesAsync();

            // MarkAllReadAsync is a single ExecuteUpdate, which bypasses the change tracker —
            // so this also pins that the audit interceptor's UpdatedAtUtc stamp is applied by
            // hand, and that the conditional WHERE really is scoped to one recipient's unread.
            var marked = await _notifications.MarkAllReadAsync(user.Id);
            Assert.Equal(mine.Length, marked);

            _db.Context.ChangeTracker.Clear();
            var rows = await _db.Context.Notifications.ToListAsync();

            foreach (var expected in mine)
            {
                var row = rows.Single(n => n.Id == expected.Id);
                Assert.NotNull(row.ReadAtUtc);
                Assert.NotNull(row.UpdatedAtUtc);
            }

            // An already-read row keeps its original timestamp, and another user's is untouched.
            Assert.Equal(alreadyRead.ReadAtUtc, rows.Single(n => n.Id == alreadyRead.Id).ReadAtUtc);
            Assert.Null(rows.Single(n => n.Id == theirs.Id).ReadAtUtc);

            // Second call has nothing left to do.
            Assert.Equal(0, await _notifications.MarkAllReadAsync(user.Id));
        }

        // ---- QA pass: object-level authorization on id-keyed teacher endpoints ----

        /// <summary>A demo booking with a real class session assigned to its own teacher.</summary>
        private async Task<(DemoBooking Booking, TeacherProfile OwningTeacher, User OtherTeacherUser)> SeedDemoBookingAsync()
        {
            var owningTeacherUser = await _db.SeedUserAsync($"demo-own-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var owningTeacher = new TeacherProfile { UserId = owningTeacherUser.Id };
            var otherTeacherUser = await _db.SeedUserAsync($"demo-other-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var otherTeacher = new TeacherProfile { UserId = otherTeacherUser.Id };
            _db.Context.AddRange(owningTeacher, otherTeacher);
            await _db.Context.SaveChangesAsync();

            var booking = await CreateDemoBookingService().CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Lead Parent",
                ParentEmail = $"lead-{Guid.NewGuid():N}@test.com",
                ChildName = "Kid",
                TeacherProfileId = owningTeacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            });

            var entity = await _db.Context.DemoBookings.AsNoTracking().FirstAsync(b => b.Id == booking.Id);
            return (entity, owningTeacher, otherTeacherUser);
        }

        [Fact]
        public async Task SubmitDemoFeedback_Rejects_UnrelatedTeacher()
        {
            // Same shape as the session IDOR fixed in 8895924: the endpoint is gated on
            // "is a Teacher" but the demo booking id comes straight from the caller. The
            // feedback is the permanent, admission-facing evaluation of a named child
            // (it carries RecommendedCourseId/SuggestedBatchType and drives enrollment),
            // it is filed under the CALLER's teacher profile, and it is one-shot — so a
            // teacher who never ran the demo can both falsify the record and permanently
            // lock the real teacher out of the mandatory post-demo step.
            var (booking, _, otherTeacherUser) = await SeedDemoBookingAsync();

            await Assert.ThrowsAsync<ForbiddenException>(() =>
                CreateDemoBookingService().SubmitFeedbackAsync(booking.Id, otherTeacherUser.Id, new SubmitDemoFeedbackRequest
                {
                    AcademicLevel = "Level 2",
                    Strengths = "Injected by a teacher who never taught this child",
                    ImprovementAreas = "n/a",
                }));

            // Ground truth: nothing was written, so the assigned teacher can still file theirs.
            var (verifyContext, _) = _db.CreateConcurrentSession();
            Assert.Empty(await verifyContext.DemoFeedbacks.Where(f => f.DemoBookingId == booking.Id).ToListAsync());
            verifyContext.Dispose();
        }

        [Fact]
        public async Task SubmitDemoFeedback_Allows_AssignedTeacher_AndIsOneShot()
        {
            var (booking, owningTeacher, _) = await SeedDemoBookingAsync();
            var owningTeacherUserId = (await _db.Context.TeacherProfiles.AsNoTracking()
                .FirstAsync(t => t.Id == owningTeacher.Id)).UserId;

            var request = new SubmitDemoFeedbackRequest
            {
                AcademicLevel = "Level 2",
                Strengths = "Confident reader",
                ImprovementAreas = "Blends",
            };

            var feedback = await CreateDemoBookingService().SubmitFeedbackAsync(booking.Id, owningTeacherUserId, request);
            Assert.Equal(booking.Id, feedback.DemoBookingId);

            // Feedback closes the demo stage of the conversion pipeline.
            var (verifyContext, _) = _db.CreateConcurrentSession();
            Assert.Equal(
                ConversionStatus.DemoCompleted,
                (await verifyContext.DemoBookings.FirstAsync(b => b.Id == booking.Id)).ConversionStatus);
            verifyContext.Dispose();

            // Still one-shot for the legitimate teacher.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                CreateDemoBookingService().SubmitFeedbackAsync(booking.Id, owningTeacherUserId, request));
        }

        // ---- QA pass: state-machine guards (invalid transitions must be refused, not no-op'd) ----

        [Fact]
        public async Task CashIntent_CannotBeConfirmedOrRejectedTwice()
        {
            var (billing, invoice) = await SeedInvoiceAsync(amount: 1000);
            var parentUserId = await _db.Context.ParentProfiles.AsNoTracking()
                .Where(p => p.Id == invoice.ParentProfileId).Select(p => p.UserId).FirstAsync();

            await billing.InitiateParentPaymentAsync(parentUserId, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "cash" });
            var intent = await _db.Context.PaymentTransactions.AsNoTracking()
                .FirstAsync(t => t.InvoiceId == invoice.Id && t.Method == PaymentMethod.Cash);

            await billing.ConfirmCashIntentAsync(intent.Id, new ConfirmCashIntentRequest());

            // Re-confirming must not credit the invoice a second time.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                billing.ConfirmCashIntentAsync(intent.Id, new ConfirmCashIntentRequest()));
            // Nor may a settled intent be walked backwards into Failed.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                billing.RejectCashIntentAsync(intent.Id, new RejectCashIntentRequest { Reason = "changed my mind" }));

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var settled = await verifyContext.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(1000m, settled.AmountPaid); // credited exactly once
            Assert.Equal(InvoiceStatus.Paid, settled.Status);
            Assert.Equal(
                TransactionStatus.Success,
                (await verifyContext.PaymentTransactions.FirstAsync(t => t.Id == intent.Id)).Status);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task Refund_RejectedThenApproved_IsRefused_AndNeverReachesTheGateway()
        {
            var gateway = new FakePaymentGateway();
            var refund = await SeedRequestedRefundAsync(gateway);
            var billing = CreateBillingService(gateway);

            await billing.ReviewRefundAsync(refund.Id, new ReviewRefundRequest { Approve = false });

            // AppException, not a specific subclass: which of the two guards refuses this depends
            // on whether the caller's DbContext still holds the pre-rejection tracked entity.
            // In production each request is a fresh scope, so the friendly in-memory check wins
            // (400 "already Rejected"); reusing one scope as this test does leaves that read
            // stale — ExecuteUpdateAsync bypasses the change tracker — and the conditional UPDATE
            // catches it instead (409). Both are correct refusals; the invariant under test is
            // that a rejected refund is never resurrected and never reaches the gateway.
            await Assert.ThrowsAsync<ConflictException>(() =>
                billing.ReviewRefundAsync(refund.Id, new ReviewRefundRequest { Approve = true }));

            Assert.Equal(0, gateway.RefundCallCount); // no money left the platform
            var (verifyContext, _) = _db.CreateConcurrentSession();
            Assert.Equal(RefundStatus.Rejected, (await verifyContext.Refunds.FirstAsync(r => r.Id == refund.Id)).Status);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task Session_TerminalStatuses_RefuseCompleteAndNoShowAndAttendance()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 3);
            var sessions = CreateSessionService();

            await sessions.CompleteAsync(session.Id, new CompleteSessionRequest());

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                sessions.CompleteAsync(session.Id, new CompleteSessionRequest()));
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                sessions.MarkNoShowAsync(session.Id, new MarkNoShowRequest { Party = NoShowParty.Teacher }));

            // Exactly one payout earning accrued, not two — the guard is what protects the
            // teacher's statement from a double-click on "complete".
            var (verifyContext, _) = _db.CreateConcurrentSession();
            var items = await verifyContext.PayoutItems.Where(i => i.ClassSessionId == session.Id).ToListAsync();
            Assert.Single(items);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task Payout_FinalizeAndMarkPaid_RefuseOutOfOrderAndRepeatTransitions()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var payouts = CreatePayoutService();
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                RatePerMinute = 500, EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            });
            await SeedFullTeacherAttendanceAsync(session);
            await CreateSessionService().CompleteAsync(session.Id, new CompleteSessionRequest());
            var payout = await _db.Context.Payouts.AsNoTracking().FirstAsync();

            // Paying before finalizing skips the lock on the month's total.
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.MarkPaidAsync(payout.Id));

            await payouts.FinalizeAsync(payout.Id);
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.FinalizeAsync(payout.Id));

            await payouts.MarkPaidAsync(payout.Id);
            // A second mark-paid would email a duplicate salary slip against the same money.
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.MarkPaidAsync(payout.Id));

            var (verifyContext, _) = _db.CreateConcurrentSession();
            Assert.Equal(PayoutStatus.Paid, (await verifyContext.Payouts.FirstAsync(p => p.Id == payout.Id)).Status);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task FeeSuspension_CannotBeLiftedTwice()
        {
            var parentUser = await _db.SeedUserAsync($"susp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var account = new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" };
            _db.Context.AddRange(parentProfile, account);
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 500,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            });
            var suspension = new FeeSuspension
            {
                ParentProfileId = parentProfile.Id, InvoiceId = invoice.Id,
                Reason = "Overdue", SuspendedAtUtc = DateTime.UtcNow,
            };
            _db.Context.FeeSuspensions.Add(suspension);
            await _db.Context.SaveChangesAsync();

            var lifted = await billing.LiftSuspensionAsync(suspension.Id);
            Assert.Equal(SuspensionStatus.Lifted, lifted.Status);

            // Regression: NotificationType.FeeSuspension existed with zero templates wired to it --
            // a manually-lifted suspension told the parent nothing about their restored access.
            Assert.Contains(_emailSender.Sent, m => m.To == parentUser.Email && m.Subject.Contains("restored"));

            await Assert.ThrowsAsync<DomainValidationException>(() => billing.LiftSuspensionAsync(suspension.Id));
        }

        [Fact]
        public async Task ConfirmCashIntent_RecordsTheCollectedMoneyAsASuccessfulTransaction()
        {
            // Regression: confirming a cash intent that FULLY settles its invoice used to leave
            // the very transaction being confirmed marked Failed ("settled by another payment"),
            // because ApplyPaymentToInvoiceAsync's stale-intent sweep re-read it from the DB —
            // where the flip to Success was not committed yet — and swept it up as if it were a
            // competing intent. The invoice looked right, but the money's own row did not exist
            // as a successful payment: it disappeared from the invoice's receipt list and could
            // never be refunded. Only full settlement triggered it (a partial payment never
            // enters that branch), which is the common case for a cash intent.
            var (billing, invoice) = await SeedInvoiceAsync(amount: 1000);
            var parentUserId = await _db.Context.ParentProfiles.AsNoTracking()
                .Where(p => p.Id == invoice.ParentProfileId).Select(p => p.UserId).FirstAsync();

            await billing.InitiateParentPaymentAsync(parentUserId, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "cash" });
            var intent = await _db.Context.PaymentTransactions.AsNoTracking()
                .FirstAsync(t => t.InvoiceId == invoice.Id && t.Method == PaymentMethod.Cash);

            var confirmed = await billing.ConfirmCashIntentAsync(intent.Id, new ConfirmCashIntentRequest());
            Assert.Equal(1000m, confirmed.Amount);

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var row = await verifyContext.PaymentTransactions.FirstAsync(t => t.Id == intent.Id);
            Assert.Equal(TransactionStatus.Success, row.Status);
            Assert.Null(row.FailureReason);
            Assert.NotNull(row.PaidAtUtc);
            Assert.NotNull(row.ReceiptNumber); // the receipt handed to the parent at the centre
            verifyContext.Dispose();

            // The two things that consume Success transactions must both see the cash payment.
            var listed = Assert.Single(await billing.ListInvoiceTransactionsAsync(invoice.Id));
            Assert.Equal(intent.Id, listed.Id);

            var refund = await billing.RequestRefundAsync(new RequestRefundRequest
            {
                PaymentTransactionId = intent.Id, Amount = 250, Reason = "Goodwill on collected cash",
            });
            Assert.Equal(RefundStatus.Requested, refund.Status);
        }

        [Fact]
        public async Task RecordPayment_SettlingAPendingCashIntentInFull_KeepsItSuccessful()
        {
            // Same defect, sibling call site: RecordPaymentAsync reuses the parent's pending cash
            // intent instead of inserting a duplicate row, so it hit the identical sweep.
            var (billing, invoice) = await SeedInvoiceAsync(amount: 800);
            var parentUserId = await _db.Context.ParentProfiles.AsNoTracking()
                .Where(p => p.Id == invoice.ParentProfileId).Select(p => p.UserId).FirstAsync();

            await billing.InitiateParentPaymentAsync(parentUserId, invoice.Id, new InitiateParentPaymentRequest { MethodKey = "cash" });

            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 800, Method = PaymentMethod.Cash });

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var rows = await verifyContext.PaymentTransactions.Where(t => t.InvoiceId == invoice.Id).ToListAsync();
            var row = Assert.Single(rows); // reused, not duplicated
            Assert.Equal(TransactionStatus.Success, row.Status);
            Assert.Equal(InvoiceStatus.Paid, (await verifyContext.Invoices.FirstAsync(i => i.Id == invoice.Id)).Status);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task MyCollections_CountsOnlyTheCounselorsOwnPayments_IncludingHerDemoLeadsPaidOnline()
        {
            // Client: "we don't want all payments recorded together for all the counsellors."
            var counselorA = await _db.SeedUserAsync($"counsel-a-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var counselorB = await _db.SeedUserAsync($"counsel-b-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var (billing, leadInvoice) = await SeedInvoiceAsync(amount: 5000);
            var ownDto = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = leadInvoice.ParentProfileId, DepartmentId = WellKnownDepartments.Phonics, Amount = 3000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            var ownInvoice = await _db.Context.Invoices.AsNoTracking().FirstAsync(i => i.Id == ownDto.Id);

            // A's demo lead paid online: the invoice itself has no staff creator.
            var booking = new DemoBooking { ParentName = "Lead Parent", ParentEmail = $"lead-{Guid.NewGuid():N}@test.com", ChildName = "Dhiya", InvoiceId = leadInvoice.Id };
            _db.Context.DemoBookings.Add(booking);
            await _db.Context.SaveChangesAsync();
            booking.CreatedBy = counselorA.Id;
            (await _db.Context.Invoices.FirstAsync(i => i.Id == leadInvoice.Id)).CreatedBy = null;
            (await _db.Context.Invoices.FirstAsync(i => i.Id == ownInvoice.Id)).CreatedBy = counselorB.Id;
            foreach (var (invoice, amount) in new[] { (leadInvoice, 5000m), (ownInvoice, 3000m) })
            {
                _db.Context.PaymentTransactions.Add(new PaymentTransaction
                {
                    InvoiceId = invoice.Id, PaymentAccountId = invoice.PaymentAccountId, Amount = amount, Currency = invoice.Currency,
                    Status = TransactionStatus.Success, PaidAtUtc = DateTime.UtcNow, Method = PaymentMethod.Upi,
                });
            }
            await _db.Context.SaveChangesAsync();

            var reports = new ReportsService(_db.UnitOfWork, _notifications);
            var a = await reports.GetMyCollectionsAsync(counselorA.Id);
            var b = await reports.GetMyCollectionsAsync(counselorB.Id);
            Assert.Equal(5000m, a.ThisMonth);
            Assert.Equal(1, a.ThisMonthPayments);
            Assert.Equal(3000m, b.ThisMonth);
            Assert.Single(b.Payments);
        }

        [Fact]
        public async Task MonthlyFinance_CreditsCounselorUntilEnrollment_ThenLaterInstallmentsAreOthers()
        {
            // Client: 4,000 collected while enrolling is the counselor's; the remaining 4,000 the
            // parent pays after the child is enrolled goes under "Others", not her collection.
            var counselor = await _db.SeedUserAsync($"counsel-m-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var (_, invoice) = await SeedInvoiceAsync(amount: 8000);
            var now = DateTime.UtcNow;
            var booking = new DemoBooking
            {
                ParentName = "Lead Parent", ParentEmail = $"lead-{Guid.NewGuid():N}@test.com", ChildName = "Ira",
                InvoiceId = invoice.Id, ConversionStatus = ConversionStatus.ReadyForEnrollment,
                PaymentVerifiedAtUtc = now.AddSeconds(-20),
            };
            _db.Context.DemoBookings.Add(booking);
            await _db.Context.SaveChangesAsync();
            booking.CreatedBy = counselor.Id;
            foreach (var paidAt in new[] { now.AddSeconds(-40), now })
            {
                _db.Context.PaymentTransactions.Add(new PaymentTransaction
                {
                    InvoiceId = invoice.Id, PaymentAccountId = invoice.PaymentAccountId, Amount = 4000m, Currency = invoice.Currency,
                    Status = TransactionStatus.Success, PaidAtUtc = paidAt, Method = PaymentMethod.Upi,
                });
            }
            await _db.Context.SaveChangesAsync();

            var reports = new ReportsService(_db.UnitOfWork, _notifications);
            var ist = TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
            var summary = await reports.GetMonthlyFinanceSummaryAsync(ist.Year, ist.Month);

            var row = Assert.Single(summary.Counselors, c => c.UserId == counselor.Id);
            Assert.Equal(4000m, row.AmountCollected);
            Assert.True(summary.OthersCollected >= 4000m);
            Assert.Equal(summary.TotalCollected, summary.CounselorCollected + summary.OthersCollected);
            Assert.Equal(4000m, (await reports.GetMyCollectionsAsync(counselor.Id)).ThisMonth);
        }

        [Fact]
        public async Task ConfirmCashIntent_StillClosesAGenuinelyCompetingIntent()
        {
            // The guard above must not blunt what the sweep is actually for: a DIFFERENT pending
            // cash intent on the same invoice still has to be closed when the money arrives by
            // another route, or it lingers in the staff confirmation queue and can be collected
            // a second time.
            var (billing, invoice) = await SeedInvoiceAsync(amount: 600);

            // Two pending cash intents on one invoice (an older declaration plus a fresh one).
            // Seeded directly: InitiateParentPaymentAsync deliberately supersedes prior intents.
            var older = new PaymentTransaction
            {
                InvoiceId = invoice.Id, PaymentAccountId = invoice.PaymentAccountId, Amount = 600,
                Currency = invoice.Currency, Status = TransactionStatus.Pending,
                GatewayTransactionId = $"CASH-{Guid.NewGuid():N}", Method = PaymentMethod.Cash,
            };
            var newer = new PaymentTransaction
            {
                InvoiceId = invoice.Id, PaymentAccountId = invoice.PaymentAccountId, Amount = 600,
                Currency = invoice.Currency, Status = TransactionStatus.Pending,
                GatewayTransactionId = $"CASH-{Guid.NewGuid():N}", Method = PaymentMethod.Cash,
            };
            _db.Context.PaymentTransactions.AddRange(older, newer);
            await _db.Context.SaveChangesAsync();

            await billing.ConfirmCashIntentAsync(newer.Id, new ConfirmCashIntentRequest());

            var (verifyContext, _) = _db.CreateConcurrentSession();
            Assert.Equal(TransactionStatus.Success, (await verifyContext.PaymentTransactions.FirstAsync(t => t.Id == newer.Id)).Status);
            var swept = await verifyContext.PaymentTransactions.FirstAsync(t => t.Id == older.Id);
            Assert.Equal(TransactionStatus.Failed, swept.Status);
            Assert.Contains("settled by another payment", swept.FailureReason!);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task RequestRefund_ConcurrentRequests_MustNotStackBeyondTheTransactionAmount()
        {
            // SCOPE NOTE: as with the other concurrency tests here, SQLite serializes the two
            // contexts onto one connection, so this stages the interleaving rather than racing
            // it — request 2 computes its "already refunded" total from the same committed state
            // request 1 saw. That is exactly the read the check-then-insert depends on; on
            // Postgres two overlapping requests reach it by timing instead.
            var gateway = new FakePaymentGateway();
            var parentUser = await _db.SeedUserAsync($"ref-stack-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing1 = CreateBillingService(gateway);
            var invoice = await billing1.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = 1000,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            await billing1.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000 });
            var txn = await _db.Context.PaymentTransactions.AsNoTracking().FirstAsync(t => t.InvoiceId == invoice.Id);

            // A second scoped DbContext, as a concurrent HTTP request would get.
            var (context2, uow2) = _db.CreateConcurrentSession();
            var auditLog2 = new AuditLogService(uow2, _db.CurrentUser);
            var emailTemplates2 = new EmailTemplateService(uow2, auditLog2, new MemoryCache(new MemoryCacheOptions()));
            var notifications2 = new NotificationService(uow2, _emailSender, emailTemplates2, new FakePushSender(), NullLogger<NotificationService>.Instance);
            var billing2 = new BillingService(uow2, auditLog2, gateway, notifications2, _db.CurrentUser, _bulkFileReader, _invoicePdfGenerator);

            var request = () => new RequestRefundRequest
            {
                PaymentTransactionId = txn.Id, Amount = 1000, Reason = "Full refund",
            };

            var task1 = billing1.RequestRefundAsync(request());
            var task2 = billing2.RequestRefundAsync(request());

            try
            {
                await Task.WhenAll(task1, task2);
            }
            catch
            {
                // One of the two being refused is the correct outcome; the assertion below is
                // on the persisted total, not on which request won.
            }

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var live = await verifyContext.Refunds
                .Where(r => r.PaymentTransactionId == txn.Id && r.Status != RefundStatus.Rejected)
                .ToListAsync();
            var total = live.Sum(r => r.Amount);
            verifyContext.Dispose();
            context2.Dispose();

            // The ceiling RequestRefundAsync exists to enforce. Two live refunds of 1000 against
            // one 1000 transaction are each individually approvable, and ReviewRefundAsync's
            // atomic claim is per-refund-row, so it would disburse 2000 against 1000 collected.
            Assert.True(
                total <= txn.Amount,
                $"Refund requests stacked past the transaction: {live.Count} live refund(s) totalling {total} against a {txn.Amount} payment.");
        }

        // ---- QA pass: persisted data consistency after multi-step operations ----

        [Fact]
        public async Task ApproveEnrollment_PersistsAnInternallyConsistentChildSubscriptionAndInvoice()
        {
            // The existing coverage asserts the three rows exist. This asserts they actually
            // hang together once committed — read back through a fresh context, so nothing is
            // satisfied by the seeding context's change tracker.
            var actingAdmin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            _db.CurrentUser.UserId = actingAdmin.Id;

            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var plan = new PackagePlan
            {
                Name = "Phonics Monthly", BillingType = BillingType.Subscription,
                BillingCycle = BillingCycle.Monthly, Price = 2500,
            };
            var account = new PaymentAccount
            {
                Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p",
            };
            _db.Context.AddRange(parentProfile, plan, account);
            await _db.Context.SaveChangesAsync();

            var service = CreateEnrollmentService();
            await service.SubmitAsync(parentUser.Id, new SubmitEnrollmentFormRequest { FormDataJson = "{\"childName\":\"Kid One\",\"dob\":\"2016-01-01\",\"grade\":\"3\",\"courseInterest\":\"Math\"}" });
            var formId = (await service.ListAsync(null)).Single().Id;
            await service.ReviewAsync(formId, new ReviewEnrollmentFormRequest
            {
                Approve = true, ChildFirstName = "Kid", ChildLastName = "One",
                ChildDateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-8), PackagePlanId = plan.Id,
            });

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var child = await verifyContext.Children.SingleAsync();
            var subscription = await verifyContext.Subscriptions.SingleAsync();
            var invoice = await verifyContext.Invoices.SingleAsync();

            // Every foreign key points at the row it claims to.
            Assert.Equal(parentProfile.Id, child.ParentProfileId);
            Assert.Equal(parentProfile.Id, subscription.ParentProfileId);
            Assert.Equal(child.Id, subscription.ChildId);
            Assert.Equal(plan.Id, subscription.PackagePlanId);
            Assert.Equal(parentProfile.Id, invoice.ParentProfileId);
            Assert.Equal(child.Id, invoice.ChildId);
            Assert.Equal(subscription.Id, invoice.SubscriptionId);
            Assert.Equal(account.Id, invoice.PaymentAccountId); // routed to the department's account

            // Money and billing pointers agree with the plan.
            Assert.Equal(plan.Price, invoice.Amount);
            Assert.Equal(0m, invoice.AmountPaid);
            Assert.Equal(InvoiceStatus.Pending, invoice.Status);
            Assert.False(string.IsNullOrWhiteSpace(invoice.InvoiceNumber));
            Assert.Equal(SubscriptionStatus.Active, subscription.Status);
            Assert.NotNull(subscription.NextBillingAtUtc);
            Assert.True(subscription.NextBillingAtUtc > DateTime.UtcNow, "the first renewal must be in the future");

            // Audit fields on the AuditEntity rows are actually stamped, not left default.
            Assert.NotEqual(default, invoice.CreatedAtUtc);
            Assert.Equal(actingAdmin.Id, invoice.CreatedBy);
            Assert.Equal(actingAdmin.Id, subscription.CreatedBy);
            Assert.False(invoice.IsDeleted);

            // The approved form is linked to the child it created.
            var form = await verifyContext.EnrollmentForms.SingleAsync(f => f.Id == formId);
            Assert.Equal(EnrollmentFormStatus.Approved, form.Status);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task SoftDeletedChild_IsExcludedFromParentDashboardAndBatchAssignment()
        {
            var parentUser = await _db.SeedUserAsync($"sd-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.Add(parentProfile);
            await _db.Context.SaveChangesAsync();

            var kept = new Child { ParentProfileId = parentProfile.Id, FirstName = "Kept", LastName = "Child" };
            var removed = new Child { ParentProfileId = parentProfile.Id, FirstName = "Removed", LastName = "Child" };
            _db.Context.Children.AddRange(kept, removed);
            await _db.Context.SaveChangesAsync();

            // Repository.Remove is transparently converted to a soft delete by the interceptor.
            _db.UnitOfWork.Repository<Child>().Remove(removed);
            await _db.UnitOfWork.SaveChangesAsync();

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var stored = await verifyContext.Children.IgnoreQueryFilters().SingleAsync(c => c.Id == removed.Id);
            Assert.True(stored.IsDeleted);
            Assert.NotNull(stored.DeletedAtUtc); // the row survives for history, it is not erased
            verifyContext.Dispose();

            // The global query filter must keep it out of everything user-facing.
            var dashboard = await new ParentPortalService(_db.UnitOfWork).GetDashboardAsync(parentUser.Id);
            var only = Assert.Single(dashboard.Children);
            Assert.Equal(kept.Id, only.ChildId);
        }

        [Fact]
        public async Task ParentDashboard_EnrollmentGate_IsOpenForAParentWhoseChildWasImportedRatherThanApproved()
        {
            // A bulk-imported child (the wise.live migration) never passes through an approved
            // enrollment form, so the stored flag stays false -- but the family is already
            // onboarded and must not be sent back to fill the enrollment form again.
            var parentUser = await _db.SeedUserAsync($"imp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.Add(parentProfile);
            await _db.Context.SaveChangesAsync();
            _db.Context.Children.Add(new Child { ParentProfileId = parentProfile.Id, FirstName = "Imported", LastName = "Kid", IsActive = true });
            await _db.Context.SaveChangesAsync();
            Assert.False((await _db.Context.ParentProfiles.FirstAsync(p => p.Id == parentProfile.Id)).EnrollmentFormCompleted);

            var dashboard = await new ParentPortalService(_db.UnitOfWork).GetDashboardAsync(parentUser.Id);

            Assert.True(dashboard.EnrollmentFormCompleted);
        }

        [Fact]
        public async Task ParentDashboard_EnrollmentGate_StaysClosedWithoutAnActiveChild()
        {
            var noChildUser = await _db.SeedUserAsync($"nochild-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.Add(new ParentProfile { UserId = noChildUser.Id });

            var inactiveUser = await _db.SeedUserAsync($"inactive-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var inactiveProfile = new ParentProfile { UserId = inactiveUser.Id };
            _db.Context.Add(inactiveProfile);
            await _db.Context.SaveChangesAsync();
            _db.Context.Children.Add(new Child { ParentProfileId = inactiveProfile.Id, FirstName = "Withdrawn", LastName = "Kid", IsActive = false });
            await _db.Context.SaveChangesAsync();

            var service = new ParentPortalService(_db.UnitOfWork);
            Assert.False((await service.GetDashboardAsync(noChildUser.Id)).EnrollmentFormCompleted);
            Assert.False((await service.GetDashboardAsync(inactiveUser.Id)).EnrollmentFormCompleted);
        }

        // ---- QA pass: cross-account isolation on the parent portal ----

        [Fact]
        public async Task ParentPortal_NeverLeaksAnotherParentsInvoicesOrRecordings()
        {
            var (billingA, invoiceA) = await SeedInvoiceAsync(amount: 1000);
            var parentAUserId = await _db.Context.ParentProfiles.AsNoTracking()
                .Where(p => p.Id == invoiceA.ParentProfileId).Select(p => p.UserId).FirstAsync();

            var intruderUser = await _db.SeedUserAsync($"intruder-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = intruderUser.Id });
            await _db.Context.SaveChangesAsync();

            var portal = new ParentPortalService(_db.UnitOfWork);

            // Listing is scoped to the caller's own profile.
            Assert.Empty(await portal.GetInvoicesAsync(intruderUser.Id));
            Assert.Single(await portal.GetInvoicesAsync(parentAUserId));

            // And every id-keyed read/write on someone else's invoice is refused, not served.
            await Assert.ThrowsAsync<NotFoundException>(() => billingA.GenerateParentInvoicePdfAsync(intruderUser.Id, invoiceA.Id));
            await Assert.ThrowsAsync<NotFoundException>(() =>
                billingA.InitiateParentPaymentAsync(intruderUser.Id, invoiceA.Id, new InitiateParentPaymentRequest { MethodKey = "cash" }));
            await Assert.ThrowsAsync<NotFoundException>(() =>
                billingA.StartParentInlineCheckoutAsync(intruderUser.Id, invoiceA.Id, new InitiateParentPaymentRequest { MethodKey = "upi" }));
            await Assert.ThrowsAsync<NotFoundException>(() => billingA.ReconcileInvoicePaymentAsync(intruderUser.Id, invoiceA.Id));

            // Recordings of a class the intruder's child is not enrolled in.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await CreateSessionService().AddRecordingAsync(session.Id, new RegisterRecordingRequest
            {
                StorageUrl = "https://recordings.test/private.mp4", DurationSeconds = 600,
            });
            await Assert.ThrowsAsync<NotFoundException>(() => portal.GetRecordingsAsync(intruderUser.Id, session.Id));
        }

        // ---- QA pass: input validation at the service boundary ----

        [Fact]
        public async Task RecordPayment_RejectsNonPositiveAndOverpayingAmounts()
        {
            var (billing, invoice) = await SeedInvoiceAsync(amount: 1000);

            // Overpayment is already refused; the boundary cases are the interesting ones.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000.01m }));

            await billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1000 });

            // A settled invoice takes no further payment at all.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                billing.RecordPaymentAsync(invoice.Id, new RecordPaymentRequest { Amount = 1 }));

            var (verifyContext, _) = _db.CreateConcurrentSession();
            var settled = await verifyContext.Invoices.FirstAsync(i => i.Id == invoice.Id);
            Assert.Equal(1000m, settled.AmountPaid);
            Assert.NotNull(settled.PaidAtUtc);
            verifyContext.Dispose();
        }

        [Fact]
        public async Task SubmitLeave_RejectsInvertedAndZeroLengthWindows()
        {
            var teacherUser = await _db.SeedUserAsync($"lv-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            _db.Context.TeacherProfiles.Add(new TeacherProfile { UserId = teacherUser.Id });
            await _db.Context.SaveChangesAsync();

            var ops = CreateAcademicOpsService();
            var start = DateTime.UtcNow.AddDays(5);

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                ops.SubmitLeaveAsync(teacherUser.Id, new SubmitLeaveRequest
                {
                    StartAtUtc = start, EndAtUtc = start.AddDays(-1), Reason = "Inverted window",
                }));

            await Assert.ThrowsAsync<DomainValidationException>(() =>
                ops.SubmitLeaveAsync(teacherUser.Id, new SubmitLeaveRequest
                {
                    StartAtUtc = start, EndAtUtc = start, Reason = "Zero-length window",
                }));

            Assert.Empty(await _db.Context.LeaveRequests.ToListAsync());
        }

        [Fact]
        public async Task Gamification_RejectsSelfMintedMilestonesAndNonParticipants()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var outsiderUser = await _db.SeedUserAsync($"out-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = outsiderUser.Id });
            await _db.Context.SaveChangesAsync();

            var gamification = CreateGamificationService();

            // A client must never be able to mint a milestone directly — they are server-computed.
            await Assert.ThrowsAsync<DomainValidationException>(() =>
                gamification.GrantAsync(outsiderUser.Id, new GrantAwardRequest
                {
                    SessionId = session.Id, ParticipantName = "Kid", Kind = AwardKind.Milestone, Points = 0,
                }));

            // A parent with no child in this batch is not a participant.
            await Assert.ThrowsAsync<ForbiddenException>(() =>
                gamification.GrantAsync(outsiderUser.Id, new GrantAwardRequest
                {
                    SessionId = session.Id, ParticipantName = "Kid", Kind = AwardKind.Star, Points = 1,
                }));

            // Nor may a non-staff caller award outside any session at all.
            await Assert.ThrowsAsync<ForbiddenException>(() =>
                gamification.GrantAsync(outsiderUser.Id, new GrantAwardRequest
                {
                    ParticipantName = "Kid", Kind = AwardKind.Star, Points = 1,
                }));

            Assert.Empty(await _db.Context.StudentAwards.ToListAsync());
        }

        [Fact]
        public async Task Gamification_ParentReportsStarForOwnEnrolledChild_Succeeds()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Aarav", LastName = "Kapoor" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id });
            await _db.Context.SaveChangesAsync();

            var gamification = CreateGamificationService();
            var granted = await gamification.GrantAsync(parentUser.Id, new GrantAwardRequest
            {
                SessionId = session.Id, ParticipantName = "Aarav Kapoor", Kind = AwardKind.Star, Points = 1,
            });

            Assert.Single(granted);
            Assert.Equal("Aarav Kapoor", Assert.Single(await _db.Context.StudentAwards.ToListAsync()).ParticipantName);
        }

        /// <summary>
        /// A live-quiz self-report used to take ParticipantName as free text with no check it
        /// was actually the caller's own child — any parent with a child in the batch could post
        /// a Star under a classmate's name, inflating that classmate's persisted award history
        /// and leaderboard rank.
        /// </summary>
        [Fact]
        public async Task Gamification_ParentReportsStarUnderAnotherChildsName_IsForbidden()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var ownChild = new Child { ParentProfile = parentProfile, FirstName = "Aarav", LastName = "Kapoor" };
            _db.Context.AddRange(parentProfile, ownChild);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = ownChild.Id });
            await _db.Context.SaveChangesAsync();

            var gamification = CreateGamificationService();
            await Assert.ThrowsAsync<ForbiddenException>(() =>
                gamification.GrantAsync(parentUser.Id, new GrantAwardRequest
                {
                    // A genuinely-enrolled parent, but naming a different child than their own.
                    SessionId = session.Id, ParticipantName = "Some Classmate", Kind = AwardKind.Star, Points = 1,
                }));

            Assert.Empty(await _db.Context.StudentAwards.ToListAsync());
        }

        /// <summary>A parent with a payment account and one open invoice, plus a live BillingService.</summary>
        private async Task<(BillingService Billing, Invoice Invoice)> SeedInvoiceAsync(decimal amount)
        {
            var parentUser = await _db.SeedUserAsync($"inv-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.AddRange(parentProfile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();

            var billing = CreateBillingService();
            var dto = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = parentProfile.Id, DepartmentId = WellKnownDepartments.Phonics, Amount = amount,
                DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            });
            return (billing, await _db.Context.Invoices.AsNoTracking().FirstAsync(i => i.Id == dto.Id));
        }

        // ---- QA pass: input validation on financially-sensitive fields ----

        [Fact]
        public async Task PayoutRate_RejectsNegativeRateAndOutOfRangeNoShowPenalty()
        {
            var payouts = CreatePayoutService();
            var effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

            // A negative per-minute rate makes every completed class DEDUCT from the teacher.
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.SetRateAsync(new SavePayoutRateRequest
            {
                RatePerMinute = -500, EffectiveFrom = effectiveFrom,
            }));

            // A negative penalty percent inverts the sign of the no-show deduction
            // (-(rate * -100 / 100) = +rate), turning a missed class into a BONUS.
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.SetRateAsync(new SavePayoutRateRequest
            {
                RatePerMinute = 500, TeacherNoShowPenaltyPercent = -100, EffectiveFrom = effectiveFrom,
            }));

            // Deducting many times the session's worth is not a configuration, it's a typo.
            await Assert.ThrowsAsync<DomainValidationException>(() => payouts.SetRateAsync(new SavePayoutRateRequest
            {
                RatePerMinute = 500, TeacherNoShowPenaltyPercent = 10_000, EffectiveFrom = effectiveFrom,
            }));

            // The legitimate range still saves: 0% is a warning-only no-show, and >100% stays
            // allowed on purpose — deducting more than the session was worth is a supported
            // policy (WBS p.31), which is why the guard bounds the sign and typos, not the policy.
            var saved = await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                RatePerMinute = 500, TeacherNoShowPenaltyPercent = 0, EffectiveFrom = effectiveFrom,
            });
            Assert.Equal(0m, saved.TeacherNoShowPenaltyPercent);

            var punitive = await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                RatePerMinute = 500, TeacherNoShowPenaltyPercent = 150, EffectiveFrom = effectiveFrom,
            });
            Assert.Equal(150m, punitive.TeacherNoShowPenaltyPercent);
        }

        [Fact]
        public async Task CompletingASession_AccruesRatePerMinuteTimesTheSessionsScheduledDuration()
        {
            // Rate cards price per minute now, not a flat amount per session -- the same
            // configured rate must NOT pay a 30-minute class and a 50-minute class the same
            // amount. This is the actual proof: two sessions at one rate, priced strictly
            // by each session's own scheduled duration.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Mixed Length Course", Type = CourseType.Group,
                DurationMinutes = 50, Price = 100, TotalSessions = 2, DepartmentId = WellKnownDepartments.Phonics,
            };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch", Capacity = 5 };
            var shortSession = new ClassSession
            {
                Batch = batch, TeacherProfile = teacher,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            };
            var longSession = new ClassSession
            {
                Batch = batch, TeacherProfile = teacher,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(2),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(2).AddMinutes(50),
            };
            _db.Context.AddRange(teacher, category, course, batch, shortSession, longSession);
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = teacherUser.Id;

            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                RatePerMinute = 15, EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            });
            await SeedFullTeacherAttendanceAsync(shortSession);
            await SeedFullTeacherAttendanceAsync(longSession);
            await CreateSessionService().CompleteAsync(shortSession.Id, new CompleteSessionRequest());
            await CreateSessionService().CompleteAsync(longSession.Id, new CompleteSessionRequest());

            var shortItem = await _db.Context.PayoutItems.AsNoTracking().FirstAsync(i => i.ClassSessionId == shortSession.Id);
            var longItem = await _db.Context.PayoutItems.AsNoTracking().FirstAsync(i => i.ClassSessionId == longSession.Id);
            Assert.Equal(450m, shortItem.Amount); // 15/min * 30 min
            Assert.Equal(750m, longItem.Amount); // 15/min * 50 min
        }

        [Fact]
        public async Task TeacherEarnings_ClassCompletedBeforeBatchRateWasSet_IsRepricedFromTheBatchRate()
        {
            // Regression: a class completed while the batch had no per-class payout accrued at 0
            // and stayed 0 after the rate was entered ("Rate 150, 4 classes, earned 0").
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Course", Type = CourseType.Group,
                DurationMinutes = 30, Price = 100, TotalSessions = 1, DepartmentId = WellKnownDepartments.Phonics,
            };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch", Capacity = 5 };
            var session = new ClassSession
            {
                Batch = batch, TeacherProfile = teacher,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-1), ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-1).AddMinutes(30),
            };
            _db.Context.AddRange(teacher, category, course, batch, session);
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = teacherUser.Id;

            await SeedFullTeacherAttendanceAsync(session);
            await CreateSessionService().CompleteAsync(session.Id, new CompleteSessionRequest());
            Assert.Equal(0m, (await _db.Context.PayoutItems.AsNoTracking().FirstAsync(i => i.ClassSessionId == session.Id)).Amount);

            // The admin only now enters the batch's per-class payout.
            var trackedBatch = await _db.Context.Batches.FirstAsync(b => b.Id == batch.Id);
            trackedBatch.TeacherPayoutPerClass = 150m;
            var item = await _db.Context.PayoutItems.FirstAsync(i => i.ClassSessionId == session.Id);
            var originalNote = new string('x', PayoutItem.NoteMaxLength);
            item.Note = originalNote;
            await _db.Context.SaveChangesAsync();

            var summary = await CreatePayoutService().GetMyEarningsSummaryAsync(teacherUser.Id, session.ScheduledStartAtUtc.Year, session.ScheduledStartAtUtc.Month);

            var row = Assert.Single(summary.Batches);
            Assert.Equal(1, row.ClassesTaken);
            Assert.Equal(150m, row.TotalEarned);
            Assert.Equal(150m, summary.TotalAmount);
            Assert.Equal(originalNote, item.Note);

            // Idempotent: reading again must not price it twice.
            var again = await CreatePayoutService().GetMyEarningsSummaryAsync(teacherUser.Id, session.ScheduledStartAtUtc.Year, session.ScheduledStartAtUtc.Month);
            Assert.Equal(150m, again.TotalAmount);
        }

        [Fact]
        public async Task TeacherEarnings_KeepsManualZeroAndShowsDemoAddition()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacher = (await _db.Context.TeacherProfiles.FindAsync(session.TeacherProfileId))!;
            batch.TeacherPayoutPerClass = 150m;
            await _db.Context.SaveChangesAsync();
            await SeedFullTeacherAttendanceAsync(session);
            await CreateSessionService().CompleteAsync(session.Id, new CompleteSessionRequest());

            var payout = await _db.Context.Payouts.AsNoTracking().SingleAsync();
            var item = await _db.Context.PayoutItems.AsNoTracking().SingleAsync();
            Assert.False(item.RequiresReview);
            Assert.Equal(150m, item.Amount);

            var service = CreatePayoutService();
            var reason = new string('x', 500);
            var corrected = await service.AdjustItemAsync(payout.Id, item.Id,
                new AdjustPayoutItemRequest { NewAmount = 0m, Reason = reason });
            Assert.True(Assert.Single(corrected.Items).Note!.Length <= PayoutItem.NoteMaxLength);
            Assert.Equal(reason, Assert.Single(await service.GetHistoryAsync(payout.Id)).Reason);

            // Reproduce a row already corrupted by the legacy background repricer: its audit
            // note still proves the latest manual choice was zero, but the structured marker was
            // absent and the amount/total had been put back to the batch rate.
            var legacyItem = await _db.Context.PayoutItems.FirstAsync(i => i.Id == item.Id);
            legacyItem.AmountBeforeReview = null;
            legacyItem.Amount = 150m;
            legacyItem.Note = "Adjusted from 150.00 to 0.00: Coordinator class (re-priced at the batch's per-class payout, set after this class was completed)";
            var legacyPayout = await _db.Context.Payouts.FirstAsync(p => p.Id == payout.Id);
            legacyPayout.TotalAmount = 150m;
            await _db.Context.SaveChangesAsync();

            await service.AddItemAsync(payout.Id,
                new AddPayoutItemRequest { Amount = 500m, Reason = "Demo payout" });

            var listed = Assert.Single(await service.ListAsync(payout.PeriodYear, payout.PeriodMonth, teacher.Id));
            Assert.Equal(500m, listed.TotalAmount);
            var adjusted = Assert.Single(listed.Items, i => i.Id == item.Id);
            Assert.Equal(0m, adjusted.Amount);
            Assert.Equal(150m, adjusted.OriginalAmount);
            Assert.True(adjusted.Note!.Length <= PayoutItem.NoteMaxLength);

            var summary = await service.GetMyEarningsSummaryAsync(teacher.UserId, payout.PeriodYear, payout.PeriodMonth);
            Assert.Equal(500m, summary.TotalAmount);
            Assert.Equal(0m, Assert.Single(summary.Batches).TotalEarned);
            var addition = Assert.Single(summary.Adjustments);
            Assert.Equal(PayoutItemType.Bonus, addition.Type);
            Assert.Equal("Demo payout", addition.Note);
            Assert.Equal(500m, addition.Amount);
        }

        [Fact]
        public async Task PayoutRate_HistoricalVersioning_PricesEachSessionAtTheRateEffectiveOnItsOwnDate()
        {
            // "The rate effective on the session date" (AccrueForSessionAsync's own comment) is a
            // real invariant with no direct test anywhere before this: a rate change must only
            // affect sessions from its effective date forward -- never retroactively repricing a
            // session that already happened under the old rate.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Course", Type = CourseType.Group,
                DurationMinutes = 30, Price = 100, TotalSessions = 2, DepartmentId = WellKnownDepartments.Phonics,
            };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch", Capacity = 5 };
            var oldSession = new ClassSession
            {
                Batch = batch, TeacherProfile = teacher,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-10), ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-10).AddMinutes(30),
            };
            var newSession = new ClassSession
            {
                Batch = batch, TeacherProfile = teacher,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1), ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(30),
            };
            _db.Context.AddRange(teacher, category, course, batch, oldSession, newSession);
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = teacherUser.Id;

            var payouts = CreatePayoutService();
            // Original rate, effective well in the past -- covers oldSession.
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = teacher.Id, RatePerMinute = 10,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
            });
            // A raise, effective from today -- must NOT retroactively touch oldSession, dated 10 days ago.
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = teacher.Id, RatePerMinute = 20,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow),
            });

            await SeedFullTeacherAttendanceAsync(oldSession);
            await SeedFullTeacherAttendanceAsync(newSession);
            await CreateSessionService().CompleteAsync(oldSession.Id);
            await CreateSessionService().CompleteAsync(newSession.Id);

            var oldItem = await _db.Context.PayoutItems.AsNoTracking().FirstAsync(i => i.ClassSessionId == oldSession.Id);
            var newItem = await _db.Context.PayoutItems.AsNoTracking().FirstAsync(i => i.ClassSessionId == newSession.Id);
            Assert.Equal(300m, oldItem.Amount); // 10/min * 30 min -- the rate in force 10 days ago
            Assert.Equal(600m, newItem.Amount); // 20/min * 30 min -- the raise now in force
        }

        [Fact]
        public async Task PayoutRate_FutureDatedRate_DoesNotApplyToASessionCompletedBeforeItsEffectiveDate()
        {
            // The reverse of the versioning test above: a rate scheduled to take effect NEXT
            // month must not retroactively price a session completing today. "Effective on the
            // session date" cuts both ways -- old rates still apply to old sessions, and a
            // future rate doesn't apply early just because a row for it already exists.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45-minute session
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId, RatePerMinute = 50,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)),
            });
            await SeedFullTeacherAttendanceAsync(session);

            await CreateSessionService().CompleteAsync(session.Id);

            var item = await _db.Context.PayoutItems.AsNoTracking().FirstAsync(i => i.ClassSessionId == session.Id);
            Assert.Equal(0m, item.Amount); // no rate is actually in force yet
            Assert.Contains("No payout rate configured", item.Note);
        }

        [Fact]
        public async Task AccrueForSession_RoundsAFractionalScheduledDurationToTheNearestMinute()
        {
            // Session lengths aren't always a clean whole number of minutes once custom
            // durations are involved -- pins the actual rounding behaviour (Math.Round's default
            // MidpointRounding.ToEven, i.e. banker's rounding) so a future change to it is caught
            // rather than silently shifting every affected teacher's pay by a few paise. Worth a
            // second look if session lengths should instead round in the teacher's favour
            // (AwayFromZero) rather than to the nearest even minute.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Course", Type = CourseType.Group,
                DurationMinutes = 30, Price = 100, TotalSessions = 1, DepartmentId = WellKnownDepartments.Phonics,
            };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch", Capacity = 5 };
            var start = DateTime.UtcNow.AddDays(1);
            var session = new ClassSession
            {
                Batch = batch, TeacherProfile = teacher,
                ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddSeconds(30 * 60 + 30), // 30 min 30 sec
            };
            _db.Context.AddRange(teacher, category, course, batch, session);
            await _db.Context.SaveChangesAsync();
            _db.CurrentUser.UserId = teacherUser.Id;

            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = teacher.Id, RatePerMinute = 10,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            });
            await SeedFullTeacherAttendanceAsync(session);

            await CreateSessionService().CompleteAsync(session.Id);

            var item = await _db.Context.PayoutItems.AsNoTracking().FirstAsync(i => i.ClassSessionId == session.Id);
            Assert.Equal(300m, item.Amount); // 10/min * 30 min -- 30.5 rounds DOWN to the even number
        }

        [Fact]
        public async Task CaptureJoinAttendance_MultipleReconnects_KeepsOriginalJoinAcrossThreeDropCycles()
        {
            // The single-reconnect regression test (TeacherRejoinAfterDrop...) only proves one
            // drop/reconnect cycle. A genuinely shaky connection drops and reconnects several
            // times over one class -- this must still never bump JoinedAtUtc forward, and must
            // never leave a stale LeftAtUtc behind after the final reconnect.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherProfile = await _db.Context.TeacherProfiles.FindAsync(session.TeacherProfileId);
            var ops = CreateAcademicOpsService();

            await ops.CaptureJoinAttendanceAsync(session.Id, teacherProfile!.UserId);
            var originalJoin = _db.Context.SessionAttendances.AsNoTracking().Single(a => a.ClassSessionId == session.Id).JoinedAtUtc;

            for (var i = 0; i < 3; i++)
            {
                await ops.CaptureLeaveAttendanceAsync(session.Id, teacherProfile.UserId);
                Assert.NotNull(_db.Context.SessionAttendances.AsNoTracking().Single(a => a.ClassSessionId == session.Id).LeftAtUtc);
                await ops.CaptureJoinAttendanceAsync(session.Id, teacherProfile.UserId);
            }

            var row = _db.Context.SessionAttendances.AsNoTracking().Single(a => a.ClassSessionId == session.Id);
            Assert.Equal(originalJoin, row.JoinedAtUtc);
            Assert.Null(row.LeftAtUtc);
        }

        [Fact]
        public async Task AdjustItemAsync_ClearsReviewFlag_WhenConfirmingTheSameAmount()
        {
            // AdjustItemAsync's own comment: it clears RequiresReview whether or not the amount
            // actually changes, so "reviewed, full amount stands" is a real recorded admin
            // decision -- not something FinalizeAsync's guard could otherwise be worked around by
            // leaving the flagged item untouched. The only existing coverage always changes the
            // amount; this is the "confirm as-is" path.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // 45-minute session
            var payouts = CreatePayoutService();
            await payouts.SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId, RatePerMinute = 1000,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            });
            // No attendance at all recorded -- flags for review per AccrueForSessionAsync.
            await CreateSessionService().CompleteAsync(session.Id);

            var payout = await _db.Context.Payouts.AsNoTracking().FirstAsync();
            var flaggedItem = Assert.Single(_db.Context.PayoutItems.ToList());
            Assert.True(flaggedItem.RequiresReview);

            var confirmed = await payouts.AdjustItemAsync(payout.Id, flaggedItem.Id, new AdjustPayoutItemRequest
            {
                NewAmount = flaggedItem.Amount, // admin verified it; the full scheduled amount stands
                Reason = "Verified with the teacher directly; class did run as scheduled.",
            });
            var confirmedItem = Assert.Single(confirmed.Items);
            Assert.False(confirmedItem.RequiresReview);
            Assert.Equal(flaggedItem.Amount, confirmedItem.Amount);

            var finalized = await payouts.FinalizeAsync(payout.Id);
            Assert.Equal(flaggedItem.Amount, finalized.TotalAmount);
        }

        private static RecordEngagementRequest EngagementRequest() => new()
        {
            Events = [new EngagementEntryDto { ParticipantName = "Tester", Type = EngagementEventType.HandRaise }],
        };

        private async Task<(Batch Batch, Course Course, ClassSession Session)> SeedBatchWithSessionAsync(
            int totalSessions,
            bool includeSession = true)
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category,
                Name = "Course",
                Type = CourseType.Group,
                DurationMinutes = 45,
                Price = 100,
                TotalSessions = totalSessions,
                DepartmentId = WellKnownDepartments.Phonics,
            };
            var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch", Capacity = 5 };
            _db.Context.AddRange(teacher, category, course, batch);

            ClassSession session = null!;
            if (includeSession)
            {
                session = new ClassSession
                {
                    Batch = batch,
                    TeacherProfile = teacher,
                    ScheduledStartAtUtc = DateTime.UtcNow.AddDays(1),
                    ScheduledEndAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(45),
                };
                _db.Context.Add(session);
            }

            await _db.Context.SaveChangesAsync();

            // Session write/read paths (complete, no-show, attendance, recordings, engagement)
            // are scoped to the session's own teacher, so the acting user defaults to exactly
            // that teacher here — the realistic caller. Tests that need a different actor
            // (an unrelated teacher, a parent) overwrite this after seeding.
            _db.CurrentUser.UserId = teacherUser.Id;
            return (batch, course, session);
        }

        /// <summary>
        /// For tests whose own concern is downstream of accrual (finalize, mark-paid, ...) and
        /// just need CompleteAsync to accrue a plain, unflagged SessionEarning -- without this,
        /// completing a seeded session with no SessionAttendance row trips the "no attendance was
        /// ever recorded" review flag (see PayoutService.AccrueForSessionAsync), which is correct
        /// behavior but not what these tests are about.
        /// </summary>
        private async Task SeedFullTeacherAttendanceAsync(ClassSession session)
        {
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = session.ScheduledStartAtUtc,
                LeftAtUtc = session.ScheduledEndAtUtc,
            });
            await _db.Context.SaveChangesAsync();
        }

        // ---- QA round 7: regression coverage ----

        /// <summary>
        /// BUG-001. A cancelled subscription whose child has since been re-subscribed to the
        /// same plan cannot be renewed — that would be a second Active row for the same
        /// child+plan, which CreateSubscriptionAsync forbids and the DB's partial unique index
        /// blocks. RenewSubscriptionAsync made neither check, so the index violation escaped as
        /// a raw DbUpdateException (HTTP 500) instead of the 409 the admin should have seen.
        /// </summary>
        [Fact]
        public async Task RenewSubscription_Conflicts_WhenChildAlreadyHasAnActiveSubscriptionOnThatPlan()
        {
            var (parentProfile, child, plan) = await SeedSubscriptionFixtureAsync();
            var billing = CreateBillingService();

            var first = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id,
                ChildId = child.Id,
                PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            await billing.CancelSubscriptionAsync(first.Id);

            // Free to re-subscribe now that the first one is Cancelled.
            var second = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id,
                ChildId = child.Id,
                PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            Assert.Equal(SubscriptionStatus.Active, second.Status);

            await Assert.ThrowsAsync<ConflictException>(() => billing.RenewSubscriptionAsync(first.Id));

            // The rejected renewal must leave nothing behind: the old subscription stays
            // Cancelled and — critically — no renewal invoice was raised for it.
            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                var stored = await context.Subscriptions.FirstAsync(s => s.Id == first.Id);
                Assert.Equal(SubscriptionStatus.Cancelled, stored.Status);
                Assert.Null(stored.NextBillingAtUtc);
                // Only the invoice raised when it was first created — the rejected renewal
                // must not have billed the parent for a cycle that never restarted.
                Assert.Equal(1, await context.Invoices.CountAsync(i => i.SubscriptionId == first.Id));
            }
        }

        /// <summary>A genuinely renewable subscription still renews — the new guard must not block the happy path.</summary>
        [Fact]
        public async Task RenewSubscription_StillRenews_WhenNoOtherActiveSubscriptionExists()
        {
            var (parentProfile, child, plan) = await SeedSubscriptionFixtureAsync();
            var billing = CreateBillingService();

            var subscription = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id,
                ChildId = child.Id,
                PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            await billing.CancelSubscriptionAsync(subscription.Id);

            var renewed = await billing.RenewSubscriptionAsync(subscription.Id);

            Assert.Equal(SubscriptionStatus.Active, renewed.Status);
            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                var stored = await context.Subscriptions.FirstAsync(s => s.Id == subscription.Id);
                Assert.Equal(SubscriptionStatus.Active, stored.Status);
                Assert.Null(stored.CancelledAtUtc);
                Assert.NotNull(stored.NextBillingAtUtc);
                // One invoice from the original start, one from the renewal.
                Assert.Equal(2, await context.Invoices.CountAsync(i => i.SubscriptionId == subscription.Id));
            }
        }

        /// <summary>
        /// RenewSubscriptionAsync bills the renewal at the plan's *current* price
        /// (Amount = plan.Price, no proration) — none of the other renewal tests actually
        /// assert the amount, only status/counts. Pins that both the original and the renewal
        /// invoice were raised for exactly the plan price, and that the renewal invoice is a
        /// distinct, still-open row rather than a mutation of the first one.
        /// </summary>
        [Fact]
        public async Task RenewSubscription_InvoicesTheRenewalForExactlyThePlanPrice()
        {
            var (parentProfile, child, plan) = await SeedSubscriptionFixtureAsync();
            var billing = CreateBillingService();

            var subscription = await billing.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                ParentProfileId = parentProfile.Id,
                ChildId = child.Id,
                PackagePlanId = plan.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            await billing.CancelSubscriptionAsync(subscription.Id);
            await billing.RenewSubscriptionAsync(subscription.Id);

            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                var invoices = await context.Invoices
                    .Where(i => i.SubscriptionId == subscription.Id)
                    .OrderBy(i => i.CreatedAtUtc)
                    .ToListAsync();
                Assert.Equal(2, invoices.Count);
                Assert.All(invoices, i => Assert.Equal(plan.Price, i.Amount));

                // The renewal must be its own fresh, unpaid invoice — not the original row
                // relabeled — so the parent is billed once per cycle, not once total.
                Assert.NotEqual(invoices[0].Id, invoices[1].Id);
                Assert.Equal(InvoiceStatus.Pending, invoices[1].Status);
                Assert.Equal(0, invoices[1].AmountPaid);
            }
        }

        /// <summary>
        /// BUG-002. AppSetting.Key is uniquely indexed, so the same key twice in one bulk
        /// upsert inserted two colliding rows and failed at SaveChanges as a 500 — taking every
        /// other setting in the same request with it.
        /// </summary>
        [Fact]
        public async Task UpsertSettings_RejectsADuplicateKeyInTheSamePayload_WithoutPartiallySaving()
        {
            var settings = new SettingsService(_db.UnitOfWork, _auditLog);

            await Assert.ThrowsAsync<DomainValidationException>(() => settings.UpsertAsync(
            [
                new UpdateSettingRequest { Key = "brand.name", Value = "First", Category = SettingCategory.Branding },
                new UpdateSettingRequest { Key = "brand.name", Value = "Second", Category = SettingCategory.Branding },
                new UpdateSettingRequest { Key = "brand.colour", Value = "#fff", Category = SettingCategory.Branding },
            ]));

            // Validation runs before anything is staged, so the unrelated third key must not
            // have been written either — a half-applied settings save is worse than none.
            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                Assert.False(await context.AppSettings.AnyAsync(s => s.Key == "brand.name"));
                Assert.False(await context.AppSettings.AnyAsync(s => s.Key == "brand.colour"));
            }
        }

        /// <summary>
        /// BUG-002 (same fix). UpdateSettingRequest carries no length attributes, so a key or
        /// value longer than the column would pass model validation and fail as a 500 on
        /// Postgres. Both are now bounded in the service, matching the entity.
        /// </summary>
        [Fact]
        public async Task UpsertSettings_RejectsAnOverLongKeyOrValue()
        {
            var settings = new SettingsService(_db.UnitOfWork, _auditLog);

            await Assert.ThrowsAsync<DomainValidationException>(() => settings.UpsertAsync(
                [new UpdateSettingRequest { Key = new string('k', 101), Value = "x", Category = SettingCategory.General }]));

            await Assert.ThrowsAsync<DomainValidationException>(() => settings.UpsertAsync(
                [new UpdateSettingRequest { Key = "brand.blurb", Value = new string('v', 2001), Category = SettingCategory.General }]));

            // Exactly at the limit is still accepted — the guard bounds, it doesn't over-reject.
            var saved = await settings.UpsertAsync(
                [new UpdateSettingRequest { Key = new string('k', 100), Value = new string('v', 2000), Category = SettingCategory.General }]);
            Assert.Contains(saved, s => s.Key.Length == 100 && s.Value!.Length == 2000);
        }

        /// <summary>
        /// BUG-003. SubAdminPermission is uniquely indexed on (UserId, Module). RoleService
        /// already rejected a duplicated module in the role-level matrix; the per-user matrix
        /// didn't, so the same module twice failed at SaveChanges as a 500.
        /// </summary>
        [Fact]
        public async Task SetPermissions_RejectsADuplicateModule_WithoutClearingExistingGrants()
        {
            var admin = await _db.SeedUserAsync($"pa-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var sub = await _db.SeedUserAsync($"ps-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var users = CreateUserService();

            await users.SetPermissionsAsync(sub.Id, admin.Id,
                [new PermissionDto { Module = PermissionModule.Admission.ToString(), CanView = true }]);

            await Assert.ThrowsAsync<DomainValidationException>(() => users.SetPermissionsAsync(sub.Id, admin.Id,
            [
                new PermissionDto { Module = PermissionModule.Settings.ToString(), CanView = true },
                new PermissionDto { Module = PermissionModule.Settings.ToString(), CanEdit = true },
            ]));

            // SetPermissionsAsync is replace-all: rejecting late (at SaveChanges) would have
            // meant the existing grants were already staged for removal. The guard runs first,
            // so the sub-admin keeps the access they had.
            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                var grants = await context.SubAdminPermissions.Where(p => p.UserId == sub.Id).ToListAsync();
                Assert.Single(grants);
                Assert.Equal(PermissionModule.Admission.ToString(), grants[0].Module);
                Assert.True(grants[0].CanView);
            }
        }

        /// <summary>
        /// Regression for a68b1a1: the status filter has to compose with paging and with the
        /// parentProfileId filter. The commit's own test only paged a parentProfileId-filtered
        /// set, so the status branch was never proven to survive Skip/Take or to be reflected
        /// in TotalCount (which is counted off a separate query from the page itself).
        /// </summary>
        [Fact]
        public async Task ListInvoices_ComposesTheStatusFilterWithPagingAndTheParentFilter()
        {
            var (mine, _) = await SeedInvoiceOwnerAsync();
            var (other, _) = await SeedInvoiceOwnerAsync();
            var billing = CreateBillingService();

            // 5 invoices for the parent under test, plus 2 for an unrelated parent that must
            // never leak into a parent-filtered page or its TotalCount.
            var minesIds = new List<Guid>();
            for (var i = 0; i < 5; i++)
            {
                var invoice = await billing.CreateInvoiceAsync(new CreateInvoiceRequest
                {
                    ParentProfileId = mine.Id,
                    DepartmentId = WellKnownDepartments.Phonics,
                    Amount = 100 + i,
                    DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
                });
                minesIds.Add(invoice.Id);
            }

            for (var i = 0; i < 2; i++)
            {
                await billing.CreateInvoiceAsync(new CreateInvoiceRequest
                {
                    ParentProfileId = other.Id,
                    DepartmentId = WellKnownDepartments.Phonics,
                    Amount = 900,
                    DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
                });
            }

            // Settle two of this parent's invoices so the two statuses are genuinely mixed.
            await billing.RecordPaymentAsync(minesIds[0], new RecordPaymentRequest
            {
                Amount = 100,
                Method = PaymentMethod.Cash,
            });
            await billing.RecordPaymentAsync(minesIds[1], new RecordPaymentRequest
            {
                Amount = 101,
                Method = PaymentMethod.Cash,
            });

            // Status filter alone: TotalCount counts the filtered set, not the whole table.
            var paid = await billing.ListInvoicesAsync(InvoiceStatus.Paid, null, page: 1, pageSize: 50);
            Assert.Equal(2, paid.TotalCount);
            Assert.All(paid.Items, i => Assert.Equal(InvoiceStatus.Paid, i.Status));

            // Status + parent together, paged: 3 Pending rows for this parent over 2-row pages.
            var firstPage = await billing.ListInvoicesAsync(InvoiceStatus.Pending, mine.Id, page: 1, pageSize: 2);
            Assert.Equal(3, firstPage.TotalCount);
            Assert.Equal(2, firstPage.Items.Count);
            Assert.All(firstPage.Items, i => Assert.Equal(InvoiceStatus.Pending, i.Status));
            Assert.All(firstPage.Items, i => Assert.Equal(mine.Id, i.ParentProfileId));

            var secondPage = await billing.ListInvoicesAsync(InvoiceStatus.Pending, mine.Id, page: 2, pageSize: 2);
            Assert.Single(secondPage.Items);
            Assert.Equal(3, secondPage.TotalCount);

            // The Id tiebreaker has to hold under the filtered query too, not just the
            // unfiltered one — every row appears exactly once across the two pages.
            var paged = firstPage.Items.Concat(secondPage.Items).Select(i => i.Id).ToList();
            Assert.Equal(3, paged.Distinct().Count());
            Assert.DoesNotContain(minesIds[0], paged); // the Paid ones stay filtered out
            Assert.DoesNotContain(minesIds[1], paged);

            // Past the last page is empty, but TotalCount still reports the filtered total.
            var beyond = await billing.ListInvoicesAsync(InvoiceStatus.Pending, mine.Id, page: 3, pageSize: 2);
            Assert.Empty(beyond.Items);
            Assert.Equal(3, beyond.TotalCount);
        }

        /// <summary>
        /// Regression for a68b1a1's clamping. page/pageSize arrive straight off the query
        /// string, so page=0 (a 0-indexed client) or a negative page would otherwise produce
        /// Skip(-n) — which EF rejects at translation time — and pageSize=0 an empty page.
        /// </summary>
        [Fact]
        public async Task ListInvoices_ClampsANonPositivePageOrPageSize()
        {
            var (parentProfile, _) = await SeedInvoiceOwnerAsync();
            var billing = CreateBillingService();
            for (var i = 0; i < 3; i++)
            {
                await billing.CreateInvoiceAsync(new CreateInvoiceRequest
                {
                    ParentProfileId = parentProfile.Id,
                    DepartmentId = WellKnownDepartments.Phonics,
                    Amount = 100 + i,
                    DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
                });
            }

            var pageZero = await billing.ListInvoicesAsync(null, parentProfile.Id, page: 0, pageSize: 2);
            Assert.Equal(1, pageZero.Page);
            Assert.Equal(2, pageZero.Items.Count);

            var negativePage = await billing.ListInvoicesAsync(null, parentProfile.Id, page: -5, pageSize: 2);
            Assert.Equal(1, negativePage.Page);
            Assert.Equal(pageZero.Items.Select(i => i.Id), negativePage.Items.Select(i => i.Id));

            // pageSize floors at 1 rather than returning an empty page for a valid request.
            var zeroSize = await billing.ListInvoicesAsync(null, parentProfile.Id, page: 1, pageSize: 0);
            Assert.Equal(1, zeroSize.PageSize);
            Assert.Single(zeroSize.Items);
            Assert.Equal(3, zeroSize.TotalCount);

            var negativeSize = await billing.ListInvoicesAsync(null, parentProfile.Id, page: 1, pageSize: -10);
            Assert.Equal(1, negativeSize.PageSize);
        }

        /// <summary>
        /// Regression for b35e798. AuditLogService.ListAsync gained a ThenBy(Id) tiebreaker;
        /// the commit proved pages don't overlap, but not that the entityName/action filters
        /// still compose with paging, nor that page/pageSize are clamped the same way.
        /// </summary>
        [Fact]
        public async Task AuditLog_ListAsync_ComposesFiltersWithPaging_AndClampsThePage()
        {
            var actor = await _db.SeedUserAsync($"al-f-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var other = await _db.SeedUserAsync($"al-o-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);

            // One batched save, so every row ties on CreatedAtUtc — the exact condition the
            // Id tiebreaker exists for, now applied through a filter as well.
            _db.Context.AuditLogs.AddRange(
            [
                .. Enumerable.Range(0, 5).Select(_ => new AuditLog
                {
                    ActorUserId = actor.Id, Action = AuditAction.Update, EntityName = "FilterProbe",
                }),
                .. Enumerable.Range(0, 3).Select(_ => new AuditLog
                {
                    ActorUserId = actor.Id, Action = AuditAction.Delete, EntityName = "FilterProbe",
                }),
                .. Enumerable.Range(0, 4).Select(_ => new AuditLog
                {
                    ActorUserId = other.Id, Action = AuditAction.Update, EntityName = "OtherEntity",
                }),
            ]);
            await _db.Context.SaveChangesAsync();

            // entityName filter, paged: 8 rows over 3-row pages, no overlap and none missing.
            var p1 = await _auditLog.ListAsync("FilterProbe", null, page: 1, pageSize: 3);
            var p2 = await _auditLog.ListAsync("FilterProbe", null, page: 2, pageSize: 3);
            var p3 = await _auditLog.ListAsync("FilterProbe", null, page: 3, pageSize: 3);
            Assert.Equal(8, p1.TotalCount);
            var walked = p1.Items.Concat(p2.Items).Concat(p3.Items).Select(e => e.Id).ToList();
            Assert.Equal(8, walked.Count);
            Assert.Equal(8, walked.Distinct().Count());

            // entityName + action together.
            var deletes = await _auditLog.ListAsync("FilterProbe", AuditAction.Delete, page: 1, pageSize: 50);
            Assert.Equal(3, deletes.TotalCount);
            Assert.All(deletes.Items, e => Assert.Equal(AuditAction.Delete, e.Action));

            // restrictToActorId (what a non-platform-view caller gets) composes too.
            var mineOnly = await _auditLog.ListAsync(null, null, page: 1, pageSize: 50, restrictToActorId: other.Id);
            Assert.All(mineOnly.Items, e => Assert.Equal(other.Id, e.ActorUserId));
            Assert.Equal(4, mineOnly.TotalCount);

            // Same clamping contract as ListInvoicesAsync.
            var clamped = await _auditLog.ListAsync("FilterProbe", null, page: 0, pageSize: 100_000);
            Assert.Equal(1, clamped.Page);
            Assert.Equal(200, clamped.PageSize);
        }

        /// <summary>
        /// BUG-004. SaveIntegrationRequest / SaveRoleRequest / SaveMenuItemRequest /
        /// UpdateSettingRequest carried no length attributes at all, while their entities'
        /// columns are varchar(N). On Postgres an over-long field passed model validation and
        /// blew up at SaveChanges as an unhandled DbUpdateException (a 500) rather than a 400.
        /// Asserted against the annotations directly: SQLite does not enforce varchar length,
        /// so the 500 itself is only reproducible on the real stack.
        /// </summary>
        [Theory]
        [InlineData(typeof(SaveIntegrationRequest), nameof(SaveIntegrationRequest.Key), 64)]
        [InlineData(typeof(SaveIntegrationRequest), nameof(SaveIntegrationRequest.Name), 100)]
        [InlineData(typeof(SaveIntegrationRequest), nameof(SaveIntegrationRequest.Description), 500)]
        [InlineData(typeof(SaveRoleRequest), nameof(SaveRoleRequest.Name), 64)]
        [InlineData(typeof(SaveRoleRequest), nameof(SaveRoleRequest.DisplayName), 100)]
        [InlineData(typeof(SaveRoleRequest), nameof(SaveRoleRequest.Description), 500)]
        [InlineData(typeof(SaveRoleRequest), nameof(SaveRoleRequest.DefaultRoute), 200)]
        [InlineData(typeof(SaveMenuItemRequest), nameof(SaveMenuItemRequest.Portal), 32)]
        [InlineData(typeof(SaveMenuItemRequest), nameof(SaveMenuItemRequest.Section), 64)]
        [InlineData(typeof(SaveMenuItemRequest), nameof(SaveMenuItemRequest.Label), 100)]
        [InlineData(typeof(SaveMenuItemRequest), nameof(SaveMenuItemRequest.Path), 200)]
        [InlineData(typeof(SaveMenuItemRequest), nameof(SaveMenuItemRequest.Icon), 64)]
        [InlineData(typeof(UpdateSettingRequest), nameof(UpdateSettingRequest.Key), 100)]
        [InlineData(typeof(UpdateSettingRequest), nameof(UpdateSettingRequest.Value), 2000)]
        public void AdminSaveRequests_BoundEveryStringFieldToItsColumnLength(
            Type requestType, string propertyName, int expectedMaxLength)
        {
            var property = requestType.GetProperty(propertyName)!;
            var maxLength = property
                .GetCustomAttributes(typeof(System.ComponentModel.DataAnnotations.MaxLengthAttribute), false)
                .Cast<System.ComponentModel.DataAnnotations.MaxLengthAttribute>()
                .SingleOrDefault();

            Assert.True(maxLength is not null, $"{requestType.Name}.{propertyName} has no [MaxLength].");
            Assert.Equal(expectedMaxLength, maxLength!.Length);
            Assert.False(maxLength.IsValid(new string('x', expectedMaxLength + 1)));
            Assert.True(maxLength.IsValid(new string('x', expectedMaxLength)));
        }

        [Fact]
        public async Task ResetPin_ReturnsAWorkingPin_WithoutSendingAnything()
        {
            var user = await _db.SeedUserAsync($"resetpin-{Guid.NewGuid():N}@test.com", "old-pin", UserRole.Parent);
            var originalHash = user.PinHash;

            var temporaryPin = await CreateUserService().ResetPinAsync(user.Id);

            Assert.False(string.IsNullOrWhiteSpace(temporaryPin));
            var (verifyContext, _) = _db.CreateConcurrentSession();
            var stored = await verifyContext.Users.FirstAsync(u => u.Id == user.Id);
            Assert.NotEqual(originalHash, stored.PinHash); // a real new PIN was set, not a no-op
            Assert.True(_hasher.Verify(temporaryPin, stored.PinHash)); // and it's the one actually returned
            Assert.False(_hasher.Verify("old-pin", stored.PinHash)); // the old PIN no longer works
            verifyContext.Dispose();
        }

        /// <summary>
        /// BUG (authorization audit, 2026-08-22): every account — Admin included — logs in
        /// with email+PIN alone, and ResetPinAsync hands the new PIN straight back in the
        /// response. Without this guard, anyone holding UserManagement:Edit (a routine,
        /// mid-tier grant) could reset the Admin account's PIN and read it off the screen —
        /// a full account takeover. ChangeRoleAsync already refused to touch Admin accounts;
        /// this closes the same hole for the reset/status/delete actions.
        /// </summary>
        [Fact]
        public async Task ResetPin_RefusesAnAdminTarget()
        {
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "old-pin", UserRole.Admin);
            var originalHash = admin.PinHash;

            await Assert.ThrowsAsync<DomainValidationException>(() => CreateUserService().ResetPinAsync(admin.Id));

            var stored = await _db.Context.Users.FirstAsync(u => u.Id == admin.Id);
            Assert.Equal(originalHash, stored.PinHash); // untouched
        }

        [Fact]
        public async Task RevealPin_ReturnsTheSystemIssuedPin_AfterAReset_AndIsAudited()
        {
            var user = await _db.SeedUserAsync($"reveal-{Guid.NewGuid():N}@test.com", "old-pin", UserRole.Parent);
            var service = CreateUserService();

            var issued = await service.ResetPinAsync(user.Id);
            var revealed = await service.RevealPinAsync(user.Id);

            Assert.Equal(issued, revealed);
            var stored = await _db.Context.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
            Assert.NotNull(stored.PinEncrypted);
            Assert.DoesNotContain(issued, stored.PinEncrypted!); // ciphertext, not the digits
            Assert.True(_hasher.Verify(issued, stored.PinHash)); // login still checks the hash
            Assert.True(await _db.Context.AuditLogs.AnyAsync(a => a.EntityId == user.Id.ToString() && (a.ChangesJson ?? "").Contains("System-issued PIN viewed by admin")));
        }

        [Fact]
        public async Task ViewAsParent_IssuesAViewAsTokenForTheParent_WithoutTouchingTheirPin_AndIsAudited()
        {
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "rm-pin", UserRole.SubAdmin);
            var parent = await _db.SeedUserAsync($"viewas-{Guid.NewGuid():N}@test.com", "chosen-by-parent", UserRole.Parent);
            var originalHash = parent.PinHash;
            _db.CurrentUser.UserId = rm.Id;

            var before = DateTime.UtcNow;
            var response = await CreateAuthService().StartViewAsParentAsync(rm.Id, parent.Id);

            Assert.Equal($"test-view-as-token:{parent.Id}:{rm.Id}", response.AccessToken);
            Assert.Equal(parent.Id, response.User.Id);
            Assert.Equal("/parent", response.DefaultRoute);
            Assert.InRange(response.ExpiresAtUtc, before.AddMinutes(29), DateTime.UtcNow.AddMinutes(31)); // short, not the 8h login
            var stored = await _db.Context.Users.AsNoTracking().FirstAsync(u => u.Id == parent.Id);
            Assert.Equal(originalHash, stored.PinHash); // the parent's own PIN keeps working, never revealed
            Assert.True(await _db.Context.AuditLogs.AnyAsync(a =>
                a.ActorUserId == rm.Id && a.EntityId == parent.Id.ToString() && (a.ChangesJson ?? "").Contains("View as parent")));
        }

        [Fact]
        public async Task ViewAsParent_RefusesNonParentAndDeactivatedAccounts()
        {
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "rm-pin", UserRole.SubAdmin);
            var teacher = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "pin", UserRole.Teacher);
            var admin = await _db.SeedUserAsync($"a-{Guid.NewGuid():N}@test.com", "pin", UserRole.Admin);
            var inactive = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "pin", UserRole.Parent);
            var tracked = await _db.Context.Users.FirstAsync(u => u.Id == inactive.Id);
            tracked.Status = UserStatus.Inactive;
            await _db.Context.SaveChangesAsync();

            var service = CreateAuthService();
            await Assert.ThrowsAsync<DomainValidationException>(() => service.StartViewAsParentAsync(rm.Id, teacher.Id));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.StartViewAsParentAsync(rm.Id, admin.Id));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.StartViewAsParentAsync(rm.Id, inactive.Id));
        }

        [Fact]
        public async Task ViewAsParent_RefreshKeepsTheViewAsTokenAndItsOriginalExpiry()
        {
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "rm-pin", UserRole.SubAdmin);
            var parent = await _db.SeedUserAsync($"viewas-{Guid.NewGuid():N}@test.com", "pin", UserRole.Parent);
            var expiresAtUtc = DateTime.UtcNow.AddMinutes(12);

            var response = await CreateAuthService().GetViewAsCurrentUserAsync(parent.Id, rm.Id, expiresAtUtc);

            Assert.Equal($"test-view-as-token:{parent.Id}:{rm.Id}", response.AccessToken); // never a normal parent token
            Assert.Equal(expiresAtUtc, response.ExpiresAtUtc);
        }

        [Fact]
        public async Task ViewAsParent_AuditRowsDuringTheSessionCreditTheStaffMember()
        {
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "rm-pin", UserRole.SubAdmin);
            var parent = await _db.SeedUserAsync($"viewas-{Guid.NewGuid():N}@test.com", "pin", UserRole.Parent);
            _db.CurrentUser.UserId = parent.Id; // a view-as token's subject is the parent...
            _db.CurrentUser.ViewAsActorUserId = rm.Id; // ...but someone else is looking
            try
            {
                await CreateAuthService().EndViewAsParentAsync(parent.Id);
            }
            finally
            {
                _db.CurrentUser.ViewAsActorUserId = null;
            }

            Assert.True(await _db.Context.AuditLogs.AnyAsync(a =>
                a.ActorUserId == rm.Id && a.EntityId == parent.Id.ToString() && (a.ChangesJson ?? "").Contains("Ended")));
        }

        [Fact]
        public async Task RevealPin_FailsWhenNoSystemIssuedPinIsStored()
        {
            // A seeded/legacy account, or one whose user chose their own PIN: only a hash exists.
            var user = await _db.SeedUserAsync($"nopin-{Guid.NewGuid():N}@test.com", "chosen-by-user", UserRole.Parent);

            await Assert.ThrowsAsync<DomainValidationException>(() => CreateUserService().RevealPinAsync(user.Id));
        }

        [Fact]
        public async Task RevealPin_RefusesAnAdminTarget()
        {
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "old-pin", UserRole.Admin);

            await Assert.ThrowsAsync<DomainValidationException>(() => CreateUserService().RevealPinAsync(admin.Id));
        }

        [Fact]
        public async Task UserChoosingTheirOwnPin_DropsTheStoredSystemIssuedOne()
        {
            var user = await _db.SeedUserAsync($"own-{Guid.NewGuid():N}@test.com", "old-pin", UserRole.Parent);
            await CreateUserService().ResetPinAsync(user.Id);
            Assert.NotNull((await _db.Context.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id)).PinEncrypted);

            var auth = CreateAuthService();
            await auth.RequestPinResetAsync(new ForgotPinRequest { Email = user.Email });
            var token = await _db.Context.PinResetTokens.FirstAsync(t => t.UserId == user.Id);
            await auth.ResetPinAsync(new ResetPinRequest { Token = token.Token, NewPin = "7351" });

            var stored = await _db.Context.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
            Assert.Null(stored.PinEncrypted); // the PIN they picked is never kept readable
            await Assert.ThrowsAsync<DomainValidationException>(() => CreateUserService().RevealPinAsync(user.Id));
        }

        [Fact]
        public void FrontendUrl_UsesTheCallersOrigin_OnlyWhenItIsAnAllowedOrigin()
        {
            var allowed = new[] { "https://thereadernest.in", "https://uat.thereadernest.in/" };
            const string configured = "https://thereadernest.in";

            // UAT site calling the UAT API (still configured with the production address).
            Assert.Equal("https://uat.thereadernest.in", iucs.meettomanage.application.Helper.FrontendUrl.Resolve(configured, "https://uat.thereadernest.in", allowed));
            // Production behaves exactly as before.
            Assert.Equal("https://thereadernest.in", iucs.meettomanage.application.Helper.FrontendUrl.Resolve(configured, "https://thereadernest.in", allowed));
            // An origin that is not on the allow-list can never steer the link.
            Assert.Equal(configured, iucs.meettomanage.application.Helper.FrontendUrl.Resolve(configured, "https://evil.example.com", allowed));
            // No Origin header (server-to-server, same-origin GET) -> configured value.
            Assert.Equal(configured, iucs.meettomanage.application.Helper.FrontendUrl.Resolve(configured, null, allowed));
            Assert.Equal("http://localhost:5173", iucs.meettomanage.application.Helper.FrontendUrl.Resolve(null, "", null));
        }

        [Fact]
        public void PinVault_RoundTrips_RejectsTampering_AndAWrongKey()
        {
            iucs.meettomanage.application.Common.Interfaces.IPinVault Vault(string key) => new AesGcmPinVault(Microsoft.Extensions.Options.Options.Create(new PinVaultOptions { Key = key }));
            var vault = Vault("first-secret-first-secret-first-secret");

            var a = vault.Protect("4821");
            var b = vault.Protect("4821");

            Assert.NotEqual(a, b); // fresh nonce each time
            Assert.Equal("4821", vault.TryReveal(a));
            Assert.Null(Vault("other-secret-other-secret-other-secret").TryReveal(a));
            Assert.Null(vault.TryReveal(a.Substring(0, a.Length - 4) + "AAAA")); // tampered
            Assert.Null(vault.TryReveal("not-a-vault-value"));
        }

        [Fact]
        public async Task SetStatus_RefusesAnAdminTarget()
        {
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin, status: UserStatus.Active);

            await Assert.ThrowsAsync<DomainValidationException>(
                () => CreateUserService().SetStatusAsync(admin.Id, UserStatus.Suspended));

            var stored = await _db.Context.Users.FirstAsync(u => u.Id == admin.Id);
            Assert.Equal(UserStatus.Active, stored.Status); // untouched
        }

        /// <summary>
        /// BUG (authorization audit, 2026-08-22): SetPermissionsAsync let any caller holding
        /// UserManagement:Edit hand a Sub Admin colleague a bigger permission matrix than the
        /// caller holds themselves — e.g. a Sub Admin with only UserManagement:Edit granting
        /// BillingFinance:Approve or Settings:Edit to a colleague, escalating privilege by
        /// proxy. A genuine Admin caller is unaffected (bypasses the SubAdminPermission table
        /// entirely per PermissionAuthorizationHandler) and can still grant anything.
        /// </summary>
        [Fact]
        public async Task SetPermissions_RefusesGrantingAModuleTheCallerDoesNotHoldThemselves()
        {
            var caller = await _db.SeedUserAsync($"caller-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var target = await _db.SeedUserAsync($"target-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            _db.Context.SubAdminPermissions.Add(new SubAdminPermission
            {
                UserId = caller.Id,
                Module = PermissionModule.UserManagement.ToString(),
                CanView = true,
                CanEdit = true,
            });
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var service = CreateUserService();
            await Assert.ThrowsAsync<ForbiddenException>(() => service.SetPermissionsAsync(
                target.Id, caller.Id,
                [new PermissionDto { Module = PermissionModule.BillingFinance.ToString(), CanApprove = true }]));

            // Nothing was granted — the target's permission set is untouched.
            Assert.Empty(await _db.Context.SubAdminPermissions.Where(p => p.UserId == target.Id).ToListAsync());

            // Granting exactly what the caller already holds (or less) still works.
            await service.SetPermissionsAsync(
                target.Id, caller.Id,
                [new PermissionDto { Module = PermissionModule.UserManagement.ToString(), CanView = true }]);
            Assert.True(await _db.Context.SubAdminPermissions.AnyAsync(
                p => p.UserId == target.Id && p.Module == PermissionModule.UserManagement.ToString() && p.CanView));
            // Production hands each request its own DbContext; this test's shared one still
            // tracks the row SetPermissionsAsync just added above, so the next call's own
            // Query()/Remove() on that same row needs a clean slate (mirrors the established
            // pattern for repeated SetPermissionsAsync calls against one context elsewhere).
            _db.Context.ChangeTracker.Clear();

            // An Admin caller is unrestricted by their own (nonexistent) SubAdminPermission rows.
            var admin = await _db.SeedUserAsync($"admin-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            await service.SetPermissionsAsync(
                target.Id, admin.Id,
                [new PermissionDto { Module = PermissionModule.BillingFinance.ToString(), CanApprove = true }]);
            Assert.True(await _db.Context.SubAdminPermissions.AnyAsync(
                p => p.UserId == target.Id && p.Module == PermissionModule.BillingFinance.ToString() && p.CanApprove));
        }

        /// <summary>
        /// CourseService.UpdateAsync's two structural guards, neither previously covered:
        /// a course backing a multi-student batch can't become Individual, and TotalSessions /
        /// DurationMinutes can't move once a schedule has been generated from them.
        /// </summary>
        [Fact]
        public async Task UpdateCourse_RefusesToDesyncAnAlreadyGeneratedScheduleOrAMultiStudentBatch()
        {
            var (batch, course, _) = await SeedBatchWithSessionAsync(totalSessions: 4);
            var courses = CreateCourseService();

            Task<CourseDto> Save(CourseType type, int totalSessions, int durationMinutes) =>
                courses.UpdateAsync(course.Id, new SaveCourseRequest
                {
                    CourseCategoryId = course.CourseCategoryId,
                    Name = course.Name,
                    Type = type,
                    DurationMinutes = durationMinutes,
                    Price = course.Price,
                    TotalSessions = totalSessions,
                    DepartmentId = course.DepartmentId,
                    IsActive = true,
                });

            // A session already exists for this batch, so the schedule is generated: neither
            // TotalSessions nor DurationMinutes may move.
            await Assert.ThrowsAsync<DomainValidationException>(() => Save(CourseType.Group, 6, 45));
            await Assert.ThrowsAsync<DomainValidationException>(() => Save(CourseType.Group, 4, 60));

            // Leaving both alone is fine — the guard is about desync, not about editing at all.
            var renamed = await Save(CourseType.Group, 4, 45);
            Assert.Equal(CourseType.Group, renamed.Type);

            // Two active students in the batch blocks the switch to Individual (which would
            // otherwise bypass BatchService's own one-student-per-Individual-batch rule).
            var parentProfile = new ParentProfile
            {
                UserId = (await _db.SeedUserAsync($"cp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent)).Id,
            };
            _db.Context.Add(parentProfile);
            var children = Enumerable.Range(0, 2)
                .Select(i => new Child { ParentProfile = parentProfile, FirstName = $"Kid{i}", LastName = "X" })
                .ToList();
            _db.Context.AddRange(children);
            _db.Context.AddRange(children.Select(c => new BatchEnrollment
            {
                BatchId = batch.Id,
                Child = c,
                Status = EnrollmentStatus.Active,
            }));
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() => Save(CourseType.Individual, 4, 45));

            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                var stored = await context.Courses.FirstAsync(c => c.Id == course.Id);
                Assert.Equal(CourseType.Group, stored.Type); // nothing partially applied
                Assert.Equal(4, stored.TotalSessions);
                Assert.Equal(45, stored.DurationMinutes);
            }
        }

        /// <summary>
        /// BatchService.SetStatusAsync's side effects, previously uncovered: taking a batch
        /// out of service must cancel its still-scheduled future sessions and expire the
        /// subscriptions that were paying for the course it just stopped running.
        /// </summary>
        [Fact]
        public async Task SetBatchDormant_CancelsFutureSessions_AndExpiresTheSubscriptionsPayingForIt()
        {
            var (batch, course, futureSession) = await SeedBatchWithSessionAsync(totalSessions: 4);

            var parentUser = await _db.SeedUserAsync($"bs-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "X" };
            var plan = new PackagePlan
            {
                Name = "Monthly",
                Course = course,
                BillingType = BillingType.Subscription,
                BillingCycle = BillingCycle.Monthly,
                Price = 1000,
            };
            var subscription = new Subscription
            {
                ParentProfile = parentProfile,
                Child = child,
                PackagePlan = plan,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = SubscriptionStatus.Active,
                NextBillingAtUtc = DateTime.UtcNow.AddDays(30),
            };
            // A session already in the past must be left alone — only future ones are dangling.
            var pastSession = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-3),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-3).AddMinutes(45),
                Status = SessionStatus.Scheduled,
            };
            _db.Context.AddRange(parentProfile, child, plan, subscription, pastSession);
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, Child = child, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            await CreateBatchService().SetStatusAsync(batch.Id, BatchStatus.Dormant);

            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                var stored = await context.Batches.FirstAsync(b => b.Id == batch.Id);
                Assert.Equal(BatchStatus.Dormant, stored.Status);
                Assert.NotNull(stored.CompletedAtUtc);

                var future = await context.ClassSessions.FirstAsync(s => s.Id == futureSession.Id);
                Assert.Equal(SessionStatus.Cancelled, future.Status);
                Assert.Contains("Dormant", future.CancellationReason!);

                var past = await context.ClassSessions.FirstAsync(s => s.Id == pastSession.Id);
                Assert.Equal(SessionStatus.Scheduled, past.Status); // history untouched

                var storedSubscription = await context.Subscriptions.FirstAsync(s => s.Id == subscription.Id);
                Assert.Equal(SubscriptionStatus.Expired, storedSubscription.Status);
                Assert.Null(storedSubscription.NextBillingAtUtc); // and the billing job won't re-invoice
            }
        }

        /// <summary>
        /// BatchService.DeleteAsync: a clean batch (no active students) is soft-deleted —
        /// excluded from every future query via the global IsDeleted filter — and any
        /// still-scheduled future session is cancelled the same way SetStatusAsync's
        /// Dormant/Archived transition already does, so nothing is left dangling on a teacher's
        /// calendar for a batch that no longer exists.
        /// </summary>
        [Fact]
        public async Task DeleteBatch_WithNoActiveStudents_SoftDeletesIt_AndCancelsItsFutureSessions()
        {
            var (batch, _, futureSession) = await SeedBatchWithSessionAsync(totalSessions: 4);

            await CreateBatchService().DeleteAsync(batch.Id);

            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                Assert.False(await context.Batches.AnyAsync(b => b.Id == batch.Id)); // excluded by the soft-delete filter
                var stored = await context.Batches.IgnoreQueryFilters().FirstAsync(b => b.Id == batch.Id);
                Assert.True(stored.IsDeleted);
                Assert.NotNull(stored.DeletedAtUtc);

                var session = await context.ClassSessions.FirstAsync(s => s.Id == futureSession.Id);
                Assert.Equal(SessionStatus.Cancelled, session.Status);
                Assert.Contains("deleted", session.CancellationReason!, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// A batch with an active student can't just vanish — that student would be left
        /// enrolled in a batch nobody can see or manage anymore. DeleteAsync must refuse instead
        /// of silently orphaning them, mirroring UpdateAsync's own capacity-below-active-count
        /// guard.
        /// </summary>
        [Fact]
        public async Task DeleteBatch_WithAnActiveStudent_IsRefused()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 4, includeSession: false);
            var parentUser = await _db.SeedUserAsync($"bd-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var child = new Child { ParentProfile = new ParentProfile { UserId = parentUser.Id }, FirstName = "Kid", LastName = "Y" };
            _db.Context.Add(child);
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, Child = child, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<DomainValidationException>(() => CreateBatchService().DeleteAsync(batch.Id));

            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                Assert.True(await context.Batches.AnyAsync(b => b.Id == batch.Id)); // untouched
            }
        }

        /// <summary>
        /// ShortLinkService.CreateAsync is idempotent per (creator, target): the
        /// personal-meeting-room and demo-booking "Copy Link" buttons both call it fresh on
        /// every click, and before this fix each click minted a brand new slug even though the
        /// underlying target never changed -- "your link" looked different every time it was
        /// copied, with no one stable URL the way a Google Meet personal room link works. Also
        /// confirms a genuinely different target, or a different creator, still gets its own row.
        /// </summary>
        [Fact]
        public async Task ShortLink_SameTargetAndCreator_ReusesTheSameSlug()
        {
            var service = new ShortLinkService(_db.UnitOfWork);
            var userId = Guid.NewGuid();
            var farFuture = DateTime.UtcNow.AddYears(10);

            var first = await service.CreateAsync("https://app.test/room-a", farFuture, userId);
            var second = await service.CreateAsync("https://app.test/room-a", farFuture, userId);
            Assert.Equal(first, second);

            var differentTarget = await service.CreateAsync("https://app.test/room-b", farFuture, userId);
            Assert.NotEqual(first, differentTarget);

            var differentCreator = await service.CreateAsync("https://app.test/room-a", farFuture, Guid.NewGuid());
            Assert.NotEqual(first, differentCreator);
        }

        /// <summary>
        /// IntegrationService's secret handling, previously untested and security-relevant:
        /// gateway credentials must never round-trip to the client in the clear, and an admin
        /// saving the form back unchanged must not overwrite the real secret with its mask.
        /// </summary>
        [Fact]
        public async Task Integration_MasksSecretsOnRead_AndPreservesThemWhenTheMaskIsSavedBack()
        {
            var integrations = new IntegrationService(_db.UnitOfWork, _auditLog, new FakePaymentGateway());

            var created = await integrations.CreateAsync(new SaveIntegrationRequest
            {
                Key = "Razorpay",
                Name = "Razorpay",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = true,
                Config = new Dictionary<string, string?>
                {
                    ["apiKey"] = "rzp_live_supersecret1234",
                    ["apiSecret"] = "shhh_abcd",
                    ["webhookUrl"] = "https://hooks.test/rzp",
                },
            });

            Assert.Equal("razorpay", created.Key); // normalized to lower-case
            // All but the last 4 characters bulleted — "rzp_live_supersecret1234" is 24 long.
            Assert.Equal(new string('•', 20) + "1234", created.Config["apiKey"]);
            Assert.Equal("•••••abcd", created.Config["apiSecret"]);
            Assert.Equal("https://hooks.test/rzp", created.Config["webhookUrl"]); // not a secret field

            // The admin edits only the webhook and posts the form back — the secret fields
            // still hold the masks they were rendered with.
            var updated = await integrations.UpdateAsync(created.Id, new SaveIntegrationRequest
            {
                Key = "razorpay",
                Name = "Razorpay",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = true,
                Config = new Dictionary<string, string?>
                {
                    ["apiKey"] = created.Config["apiKey"],
                    ["apiSecret"] = created.Config["apiSecret"],
                    ["webhookUrl"] = "https://hooks.test/rzp-v2",
                },
            });

            Assert.Equal("https://hooks.test/rzp-v2", updated.Config["webhookUrl"]);

            // The stored ciphertext must still be the original, not the bullet string.
            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                var stored = await context.Integrations.FirstAsync(i => i.Id == created.Id);
                Assert.Contains("rzp_live_supersecret1234", stored.ConfigJson!);
                Assert.Contains("shhh_abcd", stored.ConfigJson!);
                Assert.DoesNotContain("•", stored.ConfigJson!);
            }

            // A genuinely new secret still replaces the old one.
            var rotated = await integrations.UpdateAsync(created.Id, new SaveIntegrationRequest
            {
                Key = "razorpay",
                Name = "Razorpay",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = true,
                Config = new Dictionary<string, string?> { ["apiSecret"] = "rotated_wxyz" },
            });
            Assert.Equal("••••••••wxyz", rotated.Config["apiSecret"]);
        }

        /// <summary>
        /// The Configure dialog already warns client-side when a Razorpay Key Id doesn't look
        /// right (most likely the Key Secret pasted into the wrong field) — but nothing
        /// stopped the bad value from actually being saved. Confirmed live: production has an
        /// integration saved with exactly this mixup.
        /// </summary>
        [Fact]
        public async Task Integration_RejectsRazorpayKeyId_ThatDoesNotStartWithRzp()
        {
            var integrations = new IntegrationService(_db.UnitOfWork, _auditLog, new FakePaymentGateway());

            await Assert.ThrowsAsync<DomainValidationException>(() => integrations.CreateAsync(new SaveIntegrationRequest
            {
                Key = "razorpay",
                Name = "Razorpay",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = true,
                Config = new Dictionary<string, string?>
                {
                    // Looks like a Key Secret was pasted into the Key Id field.
                    ["apiKey"] = "shhh_this_is_actually_the_secret",
                    ["apiSecret"] = "rzp_live_realkeyid",
                },
            }));

            // A valid keyId still saves fine — this isn't rejecting Razorpay integrations
            // outright, only a value that can't be a real Key Id.
            var created = await integrations.CreateAsync(new SaveIntegrationRequest
            {
                Key = "razorpay",
                Name = "Razorpay",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = true,
                Config = new Dictionary<string, string?> { ["apiKey"] = "rzp_live_valid1234" },
            });
            Assert.NotEqual(Guid.Empty, created.Id);

            // An update that touches an unrelated field (the keyId's mask round-trips
            // untouched) must not be rejected as if it were a fresh invalid value.
            var updated = await integrations.UpdateAsync(created.Id, new SaveIntegrationRequest
            {
                Key = "razorpay",
                Name = "Razorpay",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = false,
                Config = new Dictionary<string, string?> { ["apiKey"] = created.Config["apiKey"] },
            });
            Assert.False(updated.IsEnabled);
        }

        /// <summary>
        /// Caught live: Razorpay switched on with no API keys yet still showed up as a real
        /// option in the Pay Now popup, because GetEnabledPaymentMethodsAsync only checked
        /// IsEnabled -- a parent picking it got a silently-simulated fake link instead of an
        /// actual checkout. "Cash" has no adapter/config at all and must always be offered.
        /// </summary>
        [Fact]
        public async Task GetEnabledPaymentMethods_ExcludesEnabledButUnconfiguredGateways()
        {
            var gateway = new FakePaymentGateway { UnconfiguredKeys = ["razorpay"] };
            var integrations = new IntegrationService(_db.UnitOfWork, _auditLog, gateway);

            await integrations.CreateAsync(new SaveIntegrationRequest
            {
                Key = "razorpay",
                Name = "Razorpay",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = true,
                Config = new Dictionary<string, string?>(),
            });
            await integrations.CreateAsync(new SaveIntegrationRequest
            {
                Key = "cash",
                Name = "Cash",
                Category = IntegrationCategory.PaymentGateway,
                IsEnabled = true,
                Config = new Dictionary<string, string?>(),
            });

            var methods = await integrations.GetEnabledPaymentMethodsAsync();

            Assert.DoesNotContain(methods, m => m.Key == "razorpay");
            Assert.Contains(methods, m => m.Key == "cash");
        }

        /// <summary>
        /// RoleService's system-role and in-use protections, previously untested. A seeded role
        /// backs the Sub Admin preset flow, so renaming or deleting one would strand every user
        /// assigned to it.
        /// </summary>
        [Fact]
        public async Task RoleService_ProtectsSystemRoles_AndRefusesToDeleteOneStillAssigned()
        {
            var roles = new RoleService(_db.UnitOfWork, _auditLog);

            var systemRole = new RoleDefinition
            {
                Name = "academic-coordinator",
                DisplayName = "Academic Coordinator",
                DefaultRoute = "/coordinator",
                IsSystem = true,
            };
            _db.Context.Add(systemRole);
            await _db.Context.SaveChangesAsync();
            // RoleService loads no-tracking and calls Update(); production hands each request
            // its own DbContext, so the seed instance must not stay tracked here.
            _db.Context.ChangeTracker.Clear();

            SaveRoleRequest Request(string name, string? route = "/coordinator") => new()
            {
                Name = name,
                DisplayName = "Academic Coordinator",
                DefaultRoute = route,
                Permissions = [new PermissionDto { Module = PermissionModule.Admission.ToString(), CanView = true }],
            };

            // Each call stands for its own HTTP request, so each gets a clean tracker.
            Task<RoleDto> Update(SaveRoleRequest request)
            {
                _db.Context.ChangeTracker.Clear();
                return roles.UpdateAsync(systemRole.Id, request);
            }

            await Assert.ThrowsAsync<DomainValidationException>(() => Update(Request("renamed-coordinator")));

            _db.Context.ChangeTracker.Clear();
            await Assert.ThrowsAsync<DomainValidationException>(() => roles.DeleteAsync(systemRole.Id));

            // A system role's permission matrix is still editable — that's the whole point of
            // the preset editor; only its identity is frozen.
            var edited = await Update(Request("academic-coordinator"));
            Assert.Single(edited.Permissions);

            // A route not starting with '/' is rejected, and a duplicated module is too.
            await Assert.ThrowsAsync<DomainValidationException>(
                () => Update(Request("academic-coordinator", "coordinator")));
            await Assert.ThrowsAsync<DomainValidationException>(() => Update(new SaveRoleRequest
            {
                Name = "academic-coordinator",
                DisplayName = "Academic Coordinator",
                Permissions =
                [
                    new PermissionDto { Module = PermissionModule.Admission.ToString(), CanView = true },
                    new PermissionDto { Module = PermissionModule.Admission.ToString(), CanEdit = true },
                ],
            }));
            _db.Context.ChangeTracker.Clear();

            // A custom role in use by a Sub Admin can't be deleted out from under them.
            var custom = await roles.CreateAsync(new SaveRoleRequest
            {
                Name = "Front-Desk",
                DisplayName = "Front Desk",
                Permissions = [],
            });
            Assert.Equal("front-desk", custom.Name);
            await Assert.ThrowsAsync<ConflictException>(() => roles.CreateAsync(new SaveRoleRequest
            {
                Name = "FRONT-DESK",
                DisplayName = "Front Desk Again",
            }));

            var subAdmin = await _db.SeedUserAsync($"rs-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            subAdmin.RoleDefinitionId = custom.Id;
            await _db.Context.SaveChangesAsync();

            await Assert.ThrowsAsync<ConflictException>(() => roles.DeleteAsync(custom.Id));
        }

        [Fact]
        public async Task UpdateRole_CannotSaveAwayARequiredSystemGrant()
        {
            // Reproduces the live bug: saving the "management" preset from the Roles &
            // Permissions screen without the Courses box checked used to wipe
            // CourseBatchManagement:View outright, breaking that role's own Revenue & Courses
            // screen until the process next restarted (the startup-only backfill was the only
            // thing that ever put it back). RoleService.UpdateAsync must not be able to save
            // that grant away, independent of what the submitted matrix says.
            var roles = new RoleService(_db.UnitOfWork, _auditLog);
            var managementRole = new RoleDefinition
            {
                Name = "management",
                DisplayName = "Management",
                DefaultRoute = "/management",
                IsSystem = true,
            };
            _db.Context.Add(managementRole);
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            // Admin edits the role for an unrelated reason (adding Reports access) and submits
            // the matrix as the screen actually would — Courses simply isn't in it.
            var updated = await roles.UpdateAsync(managementRole.Id, new SaveRoleRequest
            {
                Name = "management",
                DisplayName = "Management",
                DefaultRoute = "/management",
                Permissions = [new PermissionDto { Module = PermissionModule.ReportsAnalytics.ToString(), CanView = true }],
            });

            var coursesGrant = Assert.Single(updated.Permissions, p => p.Module == PermissionModule.CourseBatchManagement.ToString());
            Assert.True(coursesGrant.CanView);
            Assert.Contains(updated.Permissions, p => p.Module == PermissionModule.ReportsAnalytics.ToString() && p.CanView);
        }

        /// <summary>
        /// EmailTemplateService's substitution rules, previously exercised only indirectly.
        /// Token values are parent-supplied (child/parent names), so they must be HTML-escaped
        /// in the body and stripped of CR/LF in the subject (mail-header injection).
        /// </summary>
        [Fact]
        public async Task EmailTemplate_EscapesTokenValuesInHtml_AndStripsLineBreaksFromTheSubject()
        {
            var template = new EmailTemplate
            {
                Key = "qa-substitution",
                Name = "QA",
                Category = NotificationType.General,
                Subject = "Welcome {{Name}}",
                HtmlBody = "<p>Hello {{Name}}, see {{Missing}} and {{Note}}</p>",
                PlaceholdersJson = "[\"Name\",\"Note\"]",
                IsActive = true,
            };
            _db.Context.EmailTemplates.Add(template);
            await _db.Context.SaveChangesAsync();

            var (subject, body) = await _emailTemplates.RenderAsync("qa-substitution", new Dictionary<string, string>
            {
                // A name carrying markup, a header-injection attempt, and a value that itself
                // looks like another token (which a naive replace-per-token loop would re-expand).
                ["Name"] = "<script>alert(1)</script>\r\nBcc: attacker@evil.test",
                ["Note"] = "{{Name}}",
            });

            Assert.DoesNotContain("\r", subject);
            Assert.DoesNotContain("\n", subject);
            Assert.Contains("Bcc: attacker@evil.test", subject); // flattened onto one line, not a new header

            Assert.DoesNotContain("<script>", body);
            Assert.Contains("&lt;script&gt;", body);
            // {{Note}}'s value is literally "{{Name}}" — it must survive as text, never be
            // re-substituted with Name's value.
            Assert.Contains("{{Name}}", body);
            Assert.Contains("{{Missing}}", body); // an unsupplied token is left as-is, not blanked

            // An edit invalidates the render cache immediately rather than waiting out the TTL.
            await _emailTemplates.UpdateAsync(template.Id, new SaveEmailTemplateRequest
            {
                Subject = "Updated {{Name}}",
                HtmlBody = "<p>v2 {{Name}}</p>",
                IsActive = true,
            });
            var (afterEdit, afterBody) = await _emailTemplates.RenderAsync(
                "qa-substitution", new Dictionary<string, string> { ["Name"] = "Ann" });
            Assert.Equal("Updated Ann", afterEdit);
            Assert.Contains("v2 Ann", afterBody);

            // Deactivating falls back to the generic message rather than blocking the send.
            await _emailTemplates.UpdateAsync(template.Id, new SaveEmailTemplateRequest
            {
                Subject = "Updated {{Name}}",
                HtmlBody = "<p>v2 {{Name}}</p>",
                IsActive = false,
            });
            var (fallback, _) = await _emailTemplates.RenderAsync(
                "qa-substitution", new Dictionary<string, string> { ["Name"] = "Ann" });
            Assert.Equal("Notification from Meet to Manage", fallback);
        }

        /// <summary>
        /// {{OrgName}} is available to every template without its caller having to pass one —
        /// resolved centrally from the "brand.name" setting (see EmailTemplateSeedData.Wrap's
        /// header/footer, and ReconcileOrgNameEmailTemplatesAsync for already-seeded DBs). A
        /// deployment that renames its brand should see that reflected in outgoing email
        /// without anyone having to touch a single template's own content.
        /// </summary>
        [Fact]
        public async Task EmailTemplate_SubstitutesOrgNameFromBrandSetting_WithoutCallerSupplyingIt()
        {
            _db.Context.EmailTemplates.Add(new EmailTemplate
            {
                Key = "qa-orgname",
                Name = "QA OrgName",
                Category = NotificationType.General,
                Subject = "Hello from {{OrgName}}",
                HtmlBody = "<p>Welcome to {{OrgName}}</p>",
                PlaceholdersJson = "[]",
                IsActive = true,
            });
            _db.Context.AppSettings.Add(new AppSetting
            {
                Category = SettingCategory.Branding,
                Key = "brand.name",
                Value = "Acme Academy",
            });
            await _db.Context.SaveChangesAsync();

            var (subject, body) = await _emailTemplates.RenderAsync("qa-orgname", new Dictionary<string, string>());

            Assert.Equal("Hello from Acme Academy", subject);
            Assert.Contains("Welcome to Acme Academy", body);
        }

        /// <summary>
        /// Bulk email recipient scoping, previously untested. The count shown on the compose
        /// screen has to be exactly who the send reaches, and a batch-scoped send must not
        /// spill into unrelated parents.
        /// </summary>
        [Fact]
        public async Task BulkEmail_PreviewCountMatchesTheSend_AndABatchScopedSendStaysInsideTheBatch()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var reports = new ReportsService(_db.UnitOfWork, _notifications);
            var sender = await _db.SeedUserAsync($"sender-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);

            async Task<ParentProfile> SeedParentWithChildAsync(bool enrol, UserStatus status = UserStatus.Active)
            {
                var user = await _db.SeedUserAsync($"be-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent, status);
                var profile = new ParentProfile { UserId = user.Id };
                var child = new Child { ParentProfile = profile, FirstName = "Kid", LastName = "X" };
                _db.Context.AddRange(profile, child);
                if (enrol)
                {
                    _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, Child = child, Status = EnrollmentStatus.Active });
                }

                await _db.Context.SaveChangesAsync();
                return profile;
            }

            await SeedParentWithChildAsync(enrol: true);
            await SeedParentWithChildAsync(enrol: true);
            await SeedParentWithChildAsync(enrol: false);          // active, but not in this batch
            await SeedParentWithChildAsync(enrol: false, status: UserStatus.Inactive);

            var batchPreview = await reports.PreviewBulkEmailAsync(batch.Id);
            Assert.Equal(2, batchPreview.RecipientCount);

            _emailSender.Sent.Clear();
            var batchSend = await reports.SendBulkEmailAsync(sender.Id, new BulkEmailRequest
            {
                Subject = "Class update",
                Body = "<p>See you Monday.</p>",
                BatchId = batch.Id,
            });
            Assert.Equal(2, batchSend.RecipientCount);
            Assert.Equal(2, _emailSender.Sent.Count); // the preview count is the real reach

            // Unscoped goes to every ACTIVE parent — the inactive one is excluded, and so is
            // any parent whose account was deactivated after enrolling.
            var allPreview = await reports.PreviewBulkEmailAsync(null);
            Assert.Equal(3, allPreview.RecipientCount);

            _emailSender.Sent.Clear();
            var allSend = await reports.SendBulkEmailAsync(sender.Id, new BulkEmailRequest
            {
                Subject = "Newsletter",
                Body = "<p>Hello</p>",
            });
            Assert.Equal(3, allSend.RecipientCount);
            Assert.Equal(3, _emailSender.Sent.Count);

            // Every send is journalled, so a failed delivery is auditable rather than silent.
            var (context, _) = _db.CreateConcurrentSession();
            using (context)
            {
                Assert.Equal(5, await context.Notifications.CountAsync(n => n.Channel == NotificationChannel.Email
                    && (n.Subject == "Class update" || n.Subject == "Newsletter")));
            }
        }

        /// <summary>
        /// "Bulk Email History"'s other view: every individual email, none of a Bulk Email's own
        /// per-recipient copies (those stay covered by GetBulkEmailHistoryAsync/BlastDetail,
        /// grouped by the send event), and the type filter actually narrows the list.
        /// </summary>
        [Fact]
        public async Task GetEmailHistory_ExcludesBulkEmailCopies_AndFiltersByType()
        {
            var reports = new ReportsService(_db.UnitOfWork, _notifications);
            var recipient = await _db.SeedUserAsync($"eh-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);

            await _notifications.SendEmailAsync(recipient.Id, recipient.Email, NotificationType.PaymentReminder, "Fee due", "<p>Please pay.</p>");
            await _notifications.SendEmailAsync(recipient.Id, recipient.Email, NotificationType.SessionReminder, "Class soon", "<p>See you soon.</p>");

            var sender = await _db.SeedUserAsync($"eh-sender-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            await reports.SendBulkEmailAsync(sender.Id, new BulkEmailRequest { Subject = "Newsletter", Body = "<p>Hi</p>" });

            var all = await reports.GetEmailHistoryAsync(null, 500);
            Assert.DoesNotContain(all, e => e.Subject == "Newsletter");
            Assert.Contains(all, e => e.Subject == "Fee due" && e.Type == NotificationType.PaymentReminder);
            Assert.Contains(all, e => e.Subject == "Class soon" && e.Type == NotificationType.SessionReminder);

            var onlyReminders = await reports.GetEmailHistoryAsync(NotificationType.SessionReminder, 500);
            Assert.Single(onlyReminders, e => e.Subject == "Class soon");
            Assert.DoesNotContain(onlyReminders, e => e.Subject == "Fee due");
        }

        [Fact]
        public async Task TeacherPerformance_IncludesLatestPayoutSummary_StatusAndTotalOnly()
        {
            // Management's Teacher Snapshot report reads this (ReportsAnalytics:View, which is
            // all the Management preset actually grants -- GET /api/payouts itself stays
            // Admin-only). A still-Pending payout (accruing this month, not yet finalized) must
            // show here too -- the whole point is visibility into what's owed even before it's
            // locked/paid, not just a finalized/paid history.
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            await CreatePayoutService().SetRateAsync(new SavePayoutRateRequest
            {
                TeacherProfileId = session.TeacherProfileId, RatePerMinute = 10,
                EffectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            });
            await SeedFullTeacherAttendanceAsync(session);
            await CreateSessionService().CompleteAsync(session.Id);

            var payout = await _db.Context.Payouts.AsNoTracking().SingleAsync(p => p.TeacherProfileId == session.TeacherProfileId);
            Assert.Equal(PayoutStatus.Pending, payout.Status); // sanity: not finalized/paid yet

            var reports = new ReportsService(_db.UnitOfWork, _notifications);
            var row = (await reports.GetTeacherPerformanceAsync())
                .Single(t => t.TeacherProfileId == session.TeacherProfileId);

            Assert.Equal(payout.PeriodYear, row.LatestPayoutPeriodYear);
            Assert.Equal(payout.PeriodMonth, row.LatestPayoutPeriodMonth);
            Assert.Equal(PayoutStatus.Pending, row.LatestPayoutStatus);
            Assert.Equal(payout.TotalAmount, row.LatestPayoutAmount);
        }

        [Fact]
        public async Task TeacherPerformance_LeavesLatestPayoutNull_ForATeacherWithNoPayoutOnRecord()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var reports = new ReportsService(_db.UnitOfWork, _notifications);

            var row = (await reports.GetTeacherPerformanceAsync())
                .Single(t => t.TeacherProfileId == batch.TeacherProfileId);

            Assert.Null(row.LatestPayoutPeriodYear);
            Assert.Null(row.LatestPayoutStatus);
            Assert.Null(row.LatestPayoutAmount);
        }

        private async Task<(ParentProfile Parent, User User)> SeedInvoiceOwnerAsync()
        {
            var parentUser = await _db.SeedUserAsync($"inv-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            _db.Context.Add(parentProfile);
            if (!await _db.Context.PaymentAccounts.AnyAsync(a => a.DepartmentId == WellKnownDepartments.Phonics))
            {
                _db.Context.Add(new PaymentAccount
                {
                    Name = "Phonics",
                    DepartmentId = WellKnownDepartments.Phonics,
                    GatewayProvider = "razorpay",
                    GatewayAccountRef = "ph",
                });
            }

            await _db.Context.SaveChangesAsync();
            return (parentProfile, parentUser);
        }

        private async Task<(ParentProfile Parent, Child Child, PackagePlan Plan)> SeedSubscriptionFixtureAsync()
        {
            var parentUser = await _db.SeedUserAsync($"sub-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "One" };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category,
                Name = "Course",
                Type = CourseType.Group,
                DurationMinutes = 45,
                Price = 100,
                TotalSessions = 8,
                DepartmentId = WellKnownDepartments.Phonics,
            };
            var plan = new PackagePlan
            {
                Name = "Monthly",
                Course = course,
                BillingType = BillingType.Subscription,
                BillingCycle = BillingCycle.Monthly,
                Price = 1000,
            };
            var account = new PaymentAccount
            {
                Name = "Phonics",
                DepartmentId = WellKnownDepartments.Phonics,
                GatewayProvider = "razorpay",
                GatewayAccountRef = "ph",
            };
            _db.Context.AddRange(parentProfile, child, category, course, plan, account);
            await _db.Context.SaveChangesAsync();
            return (parentProfile, child, plan);
        }

        /// <summary>
        /// ResourceService.CreateAsync never checked CourseId/BatchId(s) existed before
        /// writing Resource/ResourceBatchVisibility rows referencing them - a stale dropdown
        /// value (or one deleted between page-load and submit) hit the FK constraint at
        /// SaveChanges as an unhandled DbUpdateException, surfacing to the uploader as a raw
        /// 500 with no indication of what was wrong. Reproduced directly against SQLite
        /// (real FK enforcement, same as Postgres) before being fixed.
        /// </summary>
        [Fact]
        public async Task UploadResource_RejectsANonExistentCourseId_WithACleanNotFound()
        {
            var resources = CreateResourceService();
            var ex = await Assert.ThrowsAsync<NotFoundException>(() => resources.CreateAsync(
                new CreateResourceRequest { Title = "R", Type = ResourceType.Worksheet, CourseId = Guid.NewGuid() },
                "some/stored/path.txt", "text/plain", 100));
            Assert.Contains("Course", ex.Message);
            Assert.Empty(await _db.Context.Resources.ToListAsync());
        }

        [Fact]
        public async Task UploadResource_RejectsANonExistentBatchId_WithACleanNotFound()
        {
            var resources = CreateResourceService();
            var ex = await Assert.ThrowsAsync<NotFoundException>(() => resources.CreateAsync(
                new CreateResourceRequest { Title = "R", Type = ResourceType.Worksheet, BatchId = Guid.NewGuid() },
                "some/stored/path.txt", "text/plain", 100));
            Assert.Contains("Batch", ex.Message);
            Assert.Empty(await _db.Context.Resources.ToListAsync());
        }

        [Fact]
        public async Task UploadResource_WithARealCourseAndBatch_StillSucceeds()
        {
            // The guard above must not reject a genuinely valid selection.
            var (batch, course, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var resources = CreateResourceService();
            var dto = await resources.CreateAsync(
                new CreateResourceRequest { Title = "Worksheet", Type = ResourceType.Worksheet, CourseId = course.Id, BatchId = batch.Id },
                "some/stored/path.txt", "text/plain", 100);
            Assert.Equal(course.Id, dto.CourseId);
            Assert.Equal(batch.Id, dto.BatchId);
        }

        [Fact]
        public async Task CreatePermissionModule_ThenGrantOnARole_ThenGateAMenuItem_EndToEnd()
        {
            var modules = CreatePermissionModuleService();
            var created = await modules.CreateAsync(new SavePermissionModuleDefinitionRequest
            {
                Key = "MarketingContent",
                Label = "Marketing Content",
                Description = "Blog posts and landing pages.",
            });
            Assert.False(created.IsSystem);

            var all = await modules.ListAsync();
            Assert.Contains(all, m => m.Key == "MarketingContent" && m.Label == "Marketing Content");
            // Built-ins are seeded rows too, not a separate hardcoded list.
            Assert.Contains(all, m => m.Key == nameof(PermissionModule.CourseBatchManagement) && m.IsSystem);

            var roles = new RoleService(_db.UnitOfWork, _auditLog);
            var role = await roles.CreateAsync(new SaveRoleRequest
            {
                Name = "marketing-editor",
                DisplayName = "Marketing Editor",
                Permissions = [new PermissionDto { Module = "MarketingContent", CanView = true, CanEdit = true }],
            });
            Assert.Contains(role.Permissions, p => p.Module == "MarketingContent" && p.CanEdit);

            var menus = CreateMenuService();
            await menus.CreateAsync(new SaveMenuItemRequest
            {
                Portal = "subadmin",
                Label = "Marketing",
                Path = "/subadmin/marketing",
                Icon = "Megaphone",
                RequiredModule = "MarketingContent",
            });

            var subAdmin = await _db.SeedUserAsync($"mkt-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var withoutGrant = await menus.GetForUserAsync(subAdmin.Id, UserRole.SubAdmin, []);
            Assert.DoesNotContain(withoutGrant, m => m.Path == "/subadmin/marketing");

            var withGrant = await menus.GetForUserAsync(subAdmin.Id, UserRole.SubAdmin, ["MarketingContent"]);
            Assert.Contains(withGrant, m => m.Path == "/subadmin/marketing");
        }

        [Fact]
        public async Task DeletePermissionModule_BlockedWhileReferencedByARole()
        {
            var modules = CreatePermissionModuleService();
            var created = await modules.CreateAsync(new SavePermissionModuleDefinitionRequest { Key = "TempModule", Label = "Temp Module" });

            var roles = new RoleService(_db.UnitOfWork, _auditLog);
            await roles.CreateAsync(new SaveRoleRequest
            {
                Name = "temp-role",
                DisplayName = "Temp Role",
                Permissions = [new PermissionDto { Module = "TempModule", CanView = true }],
            });

            var ex = await Assert.ThrowsAsync<ConflictException>(() => modules.DeleteAsync(created.Id));
            Assert.Contains("referenced", ex.Message);
        }

        [Fact]
        public async Task DeletePermissionModule_UnreferencedCustomModule_Succeeds()
        {
            var modules = CreatePermissionModuleService();
            var created = await modules.CreateAsync(new SavePermissionModuleDefinitionRequest { Key = "UnusedModule", Label = "Unused Module" });

            await modules.DeleteAsync(created.Id);

            var all = await modules.ListAsync();
            Assert.DoesNotContain(all, m => m.Key == "UnusedModule");
        }

        [Fact]
        public async Task DeletePermissionModule_ABuiltInModule_IsRejected()
        {
            var modules = CreatePermissionModuleService();
            var all = await modules.ListAsync();
            var builtIn = all.First(m => m.IsSystem);

            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => modules.DeleteAsync(builtIn.Id));
            Assert.Contains("built-in", ex.Message);
        }

        [Fact]
        public async Task CreatePermissionModule_DuplicateKey_IsRejected()
        {
            var modules = CreatePermissionModuleService();
            await modules.CreateAsync(new SavePermissionModuleDefinitionRequest { Key = "DupeModule", Label = "Dupe Module" });

            // Case-insensitive: a built-in's exact-case name is also off-limits (already seeded).
            await Assert.ThrowsAsync<ConflictException>(() =>
                modules.CreateAsync(new SavePermissionModuleDefinitionRequest { Key = "dupemodule", Label = "Again" }));
            await Assert.ThrowsAsync<ConflictException>(() =>
                modules.CreateAsync(new SavePermissionModuleDefinitionRequest { Key = nameof(PermissionModule.Settings), Label = "Fake Settings" }));
        }

        [Fact]
        public async Task SaveRole_WithAnUnknownModuleKey_IsRejected()
        {
            var roles = new RoleService(_db.UnitOfWork, _auditLog);
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => roles.CreateAsync(new SaveRoleRequest
            {
                Name = "bogus-role",
                DisplayName = "Bogus Role",
                Permissions = [new PermissionDto { Module = "DoesNotExist", CanView = true }],
            }));
            Assert.Contains("Unknown permission module", ex.Message);
        }

        // ---- Teacher-calendar cross-account leak (reported via screen recording, 2026-09-13) ----

        /// <summary>
        /// BUG-005. Reassigning a batch to a different teacher (UpdateAsync's own Teacher field —
        /// not a single-session reschedule) only ever wrote the new TeacherProfileId onto the
        /// Batch row. Every ClassSession already generated for it keeps whatever TeacherProfileId
        /// GenerateScheduleAsync gave it at creation time, and /api/sessions/mine filters on the
        /// session's own TeacherProfileId — so the PREVIOUS teacher kept seeing (and could still
        /// open/start) every one of that batch's not-yet-delivered classes on their own calendar,
        /// under the batch's current name, after it had been handed to someone else entirely.
        /// A real cross-account data leak, confirmed via a client screen recording of exactly
        /// this: a teacher's calendar showing another teacher's sessions.
        /// </summary>
        [Fact]
        public async Task UpdateBatch_ReassigningTeacher_MovesFutureSessions_ButKeepsDeliveredOnesWithWhoeverActuallyTaughtThem()
        {
            var (batch, course, _) = await SeedBatchWithSessionAsync(totalSessions: 2, includeSession: false);
            var originalTeacherId = batch.TeacherProfileId;

            var future = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = originalTeacherId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(3),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(3).AddMinutes(45),
            };
            var alreadyDelivered = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = originalTeacherId,
                Status = SessionStatus.Completed,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-3),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-3).AddMinutes(45),
            };
            _db.Context.AddRange(future, alreadyDelivered);
            await _db.Context.SaveChangesAsync();

            var newTeacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var newTeacher = new TeacherProfile { UserId = newTeacherUser.Id };
            _db.Context.Add(newTeacher);
            await _db.Context.SaveChangesAsync();

            await CreateBatchService().UpdateAsync(batch.Id, new SaveBatchRequest
            {
                CourseId = course.Id,
                TeacherProfileId = newTeacher.Id,
                Name = batch.Name,
                Capacity = batch.Capacity,
            });

            _db.Context.ChangeTracker.Clear();
            Assert.Equal(newTeacher.Id, (await _db.Context.ClassSessions.FirstAsync(s => s.Id == future.Id)).TeacherProfileId);
            Assert.Equal(originalTeacherId, (await _db.Context.ClassSessions.FirstAsync(s => s.Id == alreadyDelivered.Id)).TeacherProfileId);
        }

        [Fact]
        public async Task UpdateBatch_ReassigningTeacher_BlocksWhenTheNewTeacherAlreadyHasASessionAtThatTime()
        {
            var (batch, course, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var slotStart = DateTime.UtcNow.AddDays(5);
            var moving = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(45),
            };
            _db.Context.Add(moving);
            await _db.Context.SaveChangesAsync();

            // A second, unrelated batch whose own teacher is already booked at the exact same time.
            var (otherBatch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var busyTeacherId = otherBatch.TeacherProfileId;
            _db.Context.Add(new ClassSession
            {
                BatchId = otherBatch.Id,
                TeacherProfileId = busyTeacherId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(45),
            });
            await _db.Context.SaveChangesAsync();

            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateBatchService().UpdateAsync(batch.Id, new SaveBatchRequest
            {
                CourseId = course.Id,
                TeacherProfileId = busyTeacherId,
                Name = batch.Name,
                Capacity = batch.Capacity,
            }));
            Assert.Contains("already has a session", ex.Message);

            // Blocked, not half-applied — the session that would have moved stays with its
            // original teacher rather than silently double-booking the new one.
            _db.Context.ChangeTracker.Clear();
            Assert.Equal(batch.TeacherProfileId, (await _db.Context.ClassSessions.FirstAsync(s => s.Id == moving.Id)).TeacherProfileId);
        }

        /// <summary>
        /// BUG-005 (data repair). The cascade in UpdateAsync only protects reassignments made
        /// AFTER it shipped — a batch reassigned earlier still has ClassSession rows stuck on the
        /// old teacher, bypassing UpdateAsync entirely (writing straight to the tracked Batch,
        /// the way the pre-fix bug's own corruption would have been produced) to simulate exactly
        /// that pre-existing bad state. ReconcileStaleSessionTeachersAsync must find and fix it.
        /// </summary>
        [Fact]
        public async Task ReconcileStaleSessionTeachers_MovesOrphanedFutureSessionsOntoTheBatchsCurrentTeacher()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var staleTeacherId = batch.TeacherProfileId;

            var newTeacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var newTeacher = new TeacherProfile { UserId = newTeacherUser.Id };
            _db.Context.Add(newTeacher);

            var future = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = staleTeacherId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(3),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(3).AddMinutes(45),
            };
            var alreadyDelivered = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = staleTeacherId,
                Status = SessionStatus.Completed,
                ScheduledStartAtUtc = DateTime.UtcNow.AddDays(-3),
                ScheduledEndAtUtc = DateTime.UtcNow.AddDays(-3).AddMinutes(45),
            };
            _db.Context.AddRange(future, alreadyDelivered);
            await _db.Context.SaveChangesAsync();

            // Bypasses UpdateAsync on purpose — reproduces a batch whose Batch row moved on to a
            // new teacher while its already-generated sessions were left behind, the exact state
            // a pre-fix reassignment (or any other path that ever wrote Batch.TeacherProfileId
            // directly) would leave.
            batch.TeacherProfileId = newTeacher.Id;
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var result = await CreateBatchService().ReconcileStaleSessionTeachersAsync();

            Assert.Equal(1, result.BatchesFixed);
            Assert.Equal(1, result.SessionsMoved);
            Assert.Empty(result.Conflicts);

            _db.Context.ChangeTracker.Clear();
            Assert.Equal(newTeacher.Id, (await _db.Context.ClassSessions.FirstAsync(s => s.Id == future.Id)).TeacherProfileId);
            Assert.Equal(staleTeacherId, (await _db.Context.ClassSessions.FirstAsync(s => s.Id == alreadyDelivered.Id)).TeacherProfileId);
        }

        [Fact]
        public async Task ReconcileStaleSessionTeachers_SkipsAndReportsABatchThatWouldDoubleBookTheNewTeacher()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var slotStart = DateTime.UtcNow.AddDays(5);
            var stale = new ClassSession
            {
                BatchId = batch.Id,
                TeacherProfileId = batch.TeacherProfileId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(45),
            };
            _db.Context.Add(stale);
            await _db.Context.SaveChangesAsync();

            // The batch's CURRENT teacher (what it was reassigned to) is already busy elsewhere
            // at that exact slot.
            var (otherBatch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var busyTeacherId = otherBatch.TeacherProfileId;
            _db.Context.Add(new ClassSession
            {
                BatchId = otherBatch.Id,
                TeacherProfileId = busyTeacherId,
                Status = SessionStatus.Scheduled,
                ScheduledStartAtUtc = slotStart,
                ScheduledEndAtUtc = slotStart.AddMinutes(45),
            });
            batch.TeacherProfileId = busyTeacherId;
            await _db.Context.SaveChangesAsync();
            _db.Context.ChangeTracker.Clear();

            var result = await CreateBatchService().ReconcileStaleSessionTeachersAsync();

            Assert.Equal(0, result.BatchesFixed);
            Assert.Equal(0, result.SessionsMoved);
            var conflict = Assert.Single(result.Conflicts);
            Assert.Equal(batch.Id, conflict.BatchId);
            Assert.Contains("already has a session", conflict.Reason);

            _db.Context.ChangeTracker.Clear();
            Assert.Equal(stale.TeacherProfileId,
                (await _db.Context.ClassSessions.FirstAsync(s => s.Id == stale.Id)).TeacherProfileId);
        }

        // ---- Demo room mismatch (reported via screen recording, 2026-09-13) ----

        /// <summary>
        /// BUG-006. A Demo scheduled from the generic admin/RM Sessions dialog (SessionsController
        /// -> SessionService.ScheduleAsync) got a brand-new random MeetingRoomId, unrelated to the
        /// teacher's own fixed personal meeting room -- unlike a Demo booked through Admission's
        /// dedicated Demo Booking flow, which already used the teacher's personal room
        /// (DemoBookingService.EnsureTeacherMeetingRoomAsync). The client has been trained to
        /// always share that one stable personal link for a demo, so when a demo was instead
        /// scheduled from here, the teacher joined the (correct) session room while the parent --
        /// handed the teacher's personal link, since this dialog gives nobody any other link to
        /// share -- landed in a completely different, empty room and sat on Jitsi's own "waiting
        /// for a moderator" screen forever, with no knock ever reaching the teacher.
        /// </summary>
        [Fact]
        public async Task ScheduleSession_ADemo_UsesTheTeachersFixedPersonalRoom_NotARandomOne()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.Add(teacher);
            await _db.Context.SaveChangesAsync();
            Assert.Null(teacherUser.PersonalMeetingRoomId); // not minted yet

            var start = DateTime.UtcNow.AddDays(2);
            var dto = await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                TeacherProfileId = teacher.Id,
                Type = SessionType.Demo,
                ScheduledStartAtUtc = start,
                ScheduledEndAtUtc = start.AddMinutes(30),
            });

            _db.Context.ChangeTracker.Clear();
            var mintedRoom = (await _db.Context.Users.FirstAsync(u => u.Id == teacherUser.Id)).PersonalMeetingRoomId;
            Assert.False(string.IsNullOrEmpty(mintedRoom));
            Assert.Equal(mintedRoom, dto.MeetingRoomId);

            // Scheduling a second demo for the same teacher reuses the exact same room rather
            // than minting another one -- the whole point is one stable link per teacher.
            var second = await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                TeacherProfileId = teacher.Id,
                Type = SessionType.Demo,
                ScheduledStartAtUtc = start.AddDays(1),
                ScheduledEndAtUtc = start.AddDays(1).AddMinutes(30),
            });
            Assert.Equal(mintedRoom, second.MeetingRoomId);
        }

        [Fact]
        public async Task ScheduleSession_ARegularSession_StillGetsItsOwnFreshRoom_NotThePersonalOne()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);

            var start = DateTime.UtcNow.AddDays(2);
            var dto = await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                TeacherProfileId = batch.TeacherProfileId,
                BatchId = batch.Id,
                Type = SessionType.Regular,
                ScheduledStartAtUtc = start,
                ScheduledEndAtUtc = start.AddMinutes(45),
            });

            Assert.StartsWith("trn-", dto.MeetingRoomId);
            Assert.DoesNotContain("personal", dto.MeetingRoomId);
        }

        [Fact]
        public async Task RescheduleSession_ADemoMovedToADifferentTeacher_FollowsThatTeachersPersonalRoom()
        {
            var teacherAUser = await _db.SeedUserAsync($"a-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacherA = new TeacherProfile { UserId = teacherAUser.Id };
            var teacherBUser = await _db.SeedUserAsync($"b-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacherB = new TeacherProfile { UserId = teacherBUser.Id };
            _db.Context.AddRange(teacherA, teacherB);
            await _db.Context.SaveChangesAsync();

            var start = DateTime.UtcNow.AddDays(2);
            var demo = await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                TeacherProfileId = teacherA.Id,
                Type = SessionType.Demo,
                ScheduledStartAtUtc = start,
                ScheduledEndAtUtc = start.AddMinutes(30),
            });
            var originalRoom = demo.MeetingRoomId;

            var reassignedStart = start.AddHours(2);
            var replacement = await CreateSessionService().RescheduleAsync(demo.Id, new RescheduleSessionRequest
            {
                TeacherProfileId = teacherB.Id,
                ScheduledStartAtUtc = reassignedStart,
                ScheduledEndAtUtc = reassignedStart.AddMinutes(30),
            });

            _db.Context.ChangeTracker.Clear();
            var teacherBsRoom = (await _db.Context.Users.FirstAsync(u => u.Id == teacherBUser.Id)).PersonalMeetingRoomId;
            Assert.False(string.IsNullOrEmpty(teacherBsRoom));
            Assert.NotEqual(originalRoom, teacherBsRoom); // actually moved, not left pointing at teacher A's room
            Assert.Equal(teacherBsRoom, replacement.MeetingRoomId);
        }

        [Fact]
        public async Task RescheduleSession_ADemoWithTheSameTeacher_KeepsTheSamePersonalRoom()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.Add(teacher);
            await _db.Context.SaveChangesAsync();

            var start = DateTime.UtcNow.AddDays(2);
            var demo = await CreateSessionService().ScheduleAsync(new ScheduleSessionRequest
            {
                TeacherProfileId = teacher.Id,
                Type = SessionType.Demo,
                ScheduledStartAtUtc = start,
                ScheduledEndAtUtc = start.AddMinutes(30),
            });

            var newStart = start.AddHours(3);
            var replacement = await CreateSessionService().RescheduleAsync(demo.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = newStart,
                ScheduledEndAtUtc = newStart.AddMinutes(30),
            });

            Assert.Equal(demo.MeetingRoomId, replacement.MeetingRoomId);
        }

        /// <summary>
        /// BUG-007. Rescheduling a Demo from this generic Sessions-page dialog left its
        /// DemoBooking.ClassSessionId pointing at `original` -- a row that's now terminal
        /// (Status.Rescheduled) and never shown as joinable again. IsSessionParticipantAsync's
        /// parent branch (and ParentPortalService.GetScheduleAsync's own demo-session filter)
        /// both key off exactly that field, not the session's RescheduledFromSessionId chain --
        /// so the parent could only ever be authorized against the stale original, while the
        /// teacher (matched directly via TeacherProfileId) correctly joined the new replacement.
        /// Both landed in the same Jitsi room (MeetingRoomId carries over) so the call itself
        /// looked fine, but two different session ids meant two different ClassroomHub groups --
        /// confirmed live as neither side's People roster nor whiteboard ever syncing with the
        /// other. Reported directly (not screen-recorded) as: after editing a session, teacher
        /// and student joined "fine" but couldn't see each other in People, and the whiteboard
        /// didn't sync in either direction.
        /// </summary>
        [Fact]
        public async Task RescheduleSession_ADemoWithABooking_MovesTheBookingsSessionLink_SoTheParentStaysAuthorized()
        {
            var parentEmail = $"lead-{Guid.NewGuid():N}@test.com";
            var (session, booking) = await SeedDemoSessionAsync(parentEmail);
            var parentUser = await _db.SeedUserAsync(parentEmail, "x", UserRole.Parent);
            _db.Context.ParentProfiles.Add(new ParentProfile { UserId = parentUser.Id });
            await _db.Context.SaveChangesAsync();

            // Sanity: parent is authorized against the original session before any edit.
            Assert.True(await CreateSessionService().IsSessionParticipantAsync(session.Id, parentUser.Id));

            var newStart = session.ScheduledStartAtUtc.AddHours(2);
            var replacement = await CreateSessionService().RescheduleAsync(session.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = newStart,
                ScheduledEndAtUtc = newStart.AddMinutes(30),
            });

            _db.Context.ChangeTracker.Clear();
            Assert.Equal(replacement.Id, (await _db.Context.DemoBookings.FirstAsync(b => b.Id == booking.Id)).ClassSessionId);

            // The actual bug: without the fix, this is the one session id both the teacher's
            // and the parent's own portal now need to agree on -- the parent must be authorized
            // against it too, not just the stale original.
            Assert.True(await CreateSessionService().IsSessionParticipantAsync(replacement.Id, parentUser.Id));

            // And the parent's own schedule listing has to actually surface the new session --
            // authorization alone doesn't help if their portal never shows them a link to it.
            var schedule = await new ParentPortalService(_db.UnitOfWork).GetScheduleAsync(
                parentUser.Id, DateTime.UtcNow, DateTime.UtcNow.AddDays(30));
            Assert.Contains(schedule, s => s.Id == replacement.Id);
        }

        // ---- Session-id resolution across a reschedule (still reported after the DemoBooking
        // fix above -- a stale id can arrive for reasons besides a stale DemoBooking link, e.g.
        // a portal tab that was simply already open when the edit happened) ----

        [Fact]
        public async Task ResolveCurrentSessionId_ANonRescheduledSession_ReturnsItself()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);

            Assert.Equal(session.Id, await CreateSessionService().ResolveCurrentSessionIdAsync(session.Id));
        }

        [Fact]
        public async Task ResolveCurrentSessionId_AMissingSession_ReturnsTheIdUnchanged()
        {
            // Lets the caller's own not-found handling fire against the id it actually asked
            // for, rather than this silently swallowing "that session doesn't exist at all".
            var bogusId = Guid.NewGuid();

            Assert.Equal(bogusId, await CreateSessionService().ResolveCurrentSessionIdAsync(bogusId));
        }

        [Fact]
        public async Task ResolveCurrentSessionId_ARescheduledChain_WalksToTheFinalReplacement_FromAnyLinkInIt()
        {
            var (_, _, original) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var service = CreateSessionService();

            var start = original.ScheduledStartAtUtc.AddDays(1);
            var firstEdit = await service.RescheduleAsync(original.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = start,
                ScheduledEndAtUtc = start.AddMinutes(45),
            });
            var secondStart = start.AddDays(1);
            var secondEdit = await service.RescheduleAsync(firstEdit.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = secondStart,
                ScheduledEndAtUtc = secondStart.AddMinutes(45),
            });

            // Two edits ago, one edit ago, and the current one itself all resolve to the same,
            // final, still-live session.
            Assert.Equal(secondEdit.Id, await service.ResolveCurrentSessionIdAsync(original.Id));
            Assert.Equal(secondEdit.Id, await service.ResolveCurrentSessionIdAsync(firstEdit.Id));
            Assert.Equal(secondEdit.Id, await service.ResolveCurrentSessionIdAsync(secondEdit.Id));
        }

        // ---- Wrong-day pick (live, 6 Oct 2026): a teacher opened next week's class instead of
        // the one on right then; each class has its own video room, so teacher and student never
        // met, and the future class got started + completed a week early ----

        private async Task<ClassSession> AddSiblingSessionAsync(ClassSession of, DateTime startUtc, SessionStatus status = SessionStatus.Scheduled)
        {
            var sibling = new ClassSession
            {
                BatchId = of.BatchId,
                TeacherProfileId = of.TeacherProfileId,
                ScheduledStartAtUtc = startUtc,
                ScheduledEndAtUtc = startUtc.AddMinutes(45),
                Status = status,
            };
            _db.Context.Add(sibling);
            await _db.Context.SaveChangesAsync();
            return sibling;
        }

        [Fact]
        public async Task ResolveCurrentSessionId_AFutureClassPickedWhileTheBatchHasOneOnNow_ReturnsTheOneOnNow()
        {
            var (_, _, nextWeek) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var service = CreateSessionService();

            // 01:58 for a 02:00 class -- exactly the live case.
            var aboutToStart = await AddSiblingSessionAsync(nextWeek, DateTime.UtcNow.AddMinutes(2));
            Assert.Equal(aboutToStart.Id, await service.ResolveCurrentSessionIdAsync(nextWeek.Id));
            // The right class still resolves to itself.
            Assert.Equal(aboutToStart.Id, await service.ResolveCurrentSessionIdAsync(aboutToStart.Id));
        }

        [Fact]
        public async Task ResolveCurrentSessionId_AFutureClassPickedWhileOneIsAlreadyRunning_ReturnsTheRunningOne()
        {
            var (_, _, nextWeek) = await SeedBatchWithSessionAsync(totalSessions: 2);
            var running = await AddSiblingSessionAsync(nextWeek, DateTime.UtcNow.AddMinutes(-20), SessionStatus.InProgress);

            Assert.Equal(running.Id, await CreateSessionService().ResolveCurrentSessionIdAsync(nextWeek.Id));
        }

        [Fact]
        public async Task ResolveCurrentSessionId_AFutureClass_IsLeftAlone_WhenNothingElseIsOnNow()
        {
            var (_, _, tomorrow) = await SeedBatchWithSessionAsync(totalSessions: 4);
            var service = CreateSessionService();

            // Already over, cancelled, finished, or hours away: none of them is "on right now".
            await AddSiblingSessionAsync(tomorrow, DateTime.UtcNow.AddHours(-2));
            await AddSiblingSessionAsync(tomorrow, DateTime.UtcNow.AddMinutes(2), SessionStatus.Cancelled);
            await AddSiblingSessionAsync(tomorrow, DateTime.UtcNow.AddMinutes(-10), SessionStatus.Completed);
            await AddSiblingSessionAsync(tomorrow, DateTime.UtcNow.AddHours(3));

            Assert.Equal(tomorrow.Id, await service.ResolveCurrentSessionIdAsync(tomorrow.Id));
        }

        [Fact]
        public async Task ResolveCurrentSessionId_ASameDayEarlyStart_IsNotRedirected()
        {
            // Teachers do legitimately open a class hours early on the day (seen live: 6-12h).
            var (_, _, tomorrow) = await SeedBatchWithSessionAsync(totalSessions: 3);
            var laterToday = await AddSiblingSessionAsync(tomorrow, DateTime.UtcNow.AddHours(6));
            await AddSiblingSessionAsync(tomorrow, DateTime.UtcNow.AddMinutes(2));

            Assert.Equal(laterToday.Id, await CreateSessionService().ResolveCurrentSessionIdAsync(laterToday.Id));
        }

        [Fact]
        public async Task ResolveCurrentSessionId_AnotherBatchsClassOnNow_DoesNotRedirect()
        {
            var (_, _, tomorrow) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var (_, _, otherBatch) = await SeedBatchWithSessionAsync(totalSessions: 2);
            await AddSiblingSessionAsync(otherBatch, DateTime.UtcNow.AddMinutes(2));

            Assert.Equal(tomorrow.Id, await CreateSessionService().ResolveCurrentSessionIdAsync(tomorrow.Id));
        }

        // ---- Back-to-back classes for one child (live, 17 Oct 2026, Lekshana): at 1:30 the parent
        // kept pressing Join on the 12:30 class, so parent and the 1:30 teacher sat in two rooms ----

        private async Task<(User Parent, ClassSession Earlier, ClassSession Now)> SeedBackToBackClassesAsync(bool secondIsOnNow = true)
        {
            var (_, _, earlier) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var (_, _, next) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var (parent, enrollment) = await SeedFolderParentEnrolledAsync(earlier.BatchId!.Value);
            _db.Context.Add(new BatchEnrollment { BatchId = next.BatchId!.Value, ChildId = enrollment.ChildId, Status = EnrollmentStatus.Active });

            earlier.ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(-60);
            earlier.ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(-15);
            earlier.Status = SessionStatus.Completed;
            earlier.MeetingRoomId = "trn-earlier";
            var start = secondIsOnNow ? DateTime.UtcNow.AddMinutes(-1) : DateTime.UtcNow.AddHours(3);
            next.ScheduledStartAtUtc = start;
            next.ScheduledEndAtUtc = start.AddMinutes(45);
            next.MeetingRoomId = "trn-now";
            _db.Context.UpdateRange(earlier, next);
            await _db.Context.SaveChangesAsync();
            TeacherIsInClassroom(earlier.Id, next.Id);
            return (parent, earlier, next);
        }

        [Fact]
        public async Task GetJitsiJoin_ParentJoiningAFinishedClass_WhileTheirChildHasAnotherOnNow_GetsTheOneOnNow()
        {
            var (parent, earlier, now) = await SeedBackToBackClassesAsync();

            var join = await CreateSessionService().GetJitsiJoinAsync(earlier.Id, parent.Id);

            Assert.Equal(now.Id, join.SessionId);
            Assert.Equal("trn-now", join.Room);
        }

        [Fact]
        public async Task GetJitsiJoin_ParentRejoiningAFinishedClass_WithNothingElseOnNow_StaysInIt()
        {
            // The deliberate "rejoin after the class ended" grace keeps working.
            var (parent, earlier, _) = await SeedBackToBackClassesAsync(secondIsOnNow: false);

            var join = await CreateSessionService().GetJitsiJoinAsync(earlier.Id, parent.Id);

            Assert.Equal(earlier.Id, join.SessionId);
            Assert.Equal("trn-earlier", join.Room);
        }

        [Fact]
        public async Task GetJitsiJoin_ParentJoiningAClassStillRunning_IsNotRedirected()
        {
            var (parent, earlier, _) = await SeedBackToBackClassesAsync();
            earlier.Status = SessionStatus.InProgress;   // ran over -- still going
            _db.Context.Update(earlier);
            await _db.Context.SaveChangesAsync();

            Assert.Equal("trn-earlier", (await CreateSessionService().GetJitsiJoinAsync(earlier.Id, parent.Id)).Room);
        }

        /// <summary>
        /// BUG-008. Reported again after BUG-007's DemoBooking-link fix above, this time for the
        /// far more common cause: a parent's (or teacher's) own portal tab was simply already
        /// open, showing the class's pre-edit session id, when an admin edited/rescheduled it --
        /// nothing about that requires a demo or a stale DemoBooking row at all. GetJitsiJoinAsync
        /// used to look the given id up literally, so this stale id either 403'd outright (once a
        /// batch/teacher change moved eligibility) or, worse, quietly succeeded against a Regular
        /// session's still-valid BatchEnrollment match while the *other* side of the call joined
        /// under the NEW id -- same underlying symptom either way: two different ClassroomHub
        /// groups for what both people think is the one class, so neither's People roster or
        /// whiteboard ever reaches the other, even though both land in the same Jitsi room.
        /// </summary>
        [Fact]
        public async Task GetJitsiJoin_WithAStaleRescheduledSessionId_ResolvesAndAuthorizesAgainstTheCurrentSession()
        {
            var (batch, _, original) = await SeedBatchWithSessionAsync(totalSessions: 1);
            // SeedBatchWithSessionAsync's own session starts tomorrow (outside the 10-minute
            // join window) and has no room yet -- move it to "already started" with a room, so
            // GetJitsiJoinAsync's own window/room checks don't get in the way of what this test
            // is actually checking.
            original.ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(-5);
            original.ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(40);
            original.MeetingRoomId = "room-original";
            await _db.Context.SaveChangesAsync();

            var parentUser = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var parentProfile = new ParentProfile { UserId = parentUser.Id };
            var child = new Child { ParentProfile = parentProfile, FirstName = "Kid", LastName = "Stale" };
            _db.Context.AddRange(parentProfile, child);
            await _db.Context.SaveChangesAsync();
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, ChildId = child.Id, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();

            var service = CreateSessionService();
            var newStart = DateTime.UtcNow.AddMinutes(5);
            var replacement = await service.RescheduleAsync(original.Id, new RescheduleSessionRequest
            {
                ScheduledStartAtUtc = newStart,
                ScheduledEndAtUtc = newStart.AddMinutes(45),
            });

            // The parent's own portal tab still only knows the ORIGINAL id -- it was open
            // before the edit and never reloaded. That's the whole scenario.
            TeacherIsInClassroom(replacement.Id);
            var join = await CreateSessionService().GetJitsiJoinAsync(original.Id, parentUser.Id);

            Assert.Equal(replacement.Id, join.SessionId);
            Assert.Equal(replacement.MeetingRoomId, join.Room);
        }

        private ResourceFolderService CreateFolderService() => new(_db.UnitOfWork, _auditLog);

        private async Task<(ParentProfile Profile, User User)> SeedFolderParentAsync()
        {
            var user = await _db.SeedUserAsync($"fp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = user.Id };
            _db.Context.ParentProfiles.Add(profile);
            await _db.Context.SaveChangesAsync();
            return (profile, user);
        }

        private async Task<Resource> SeedFolderFileAsync(Guid? folderId, bool downloadable = true)
        {
            var file = new Resource { Title = "Worksheets 1-12", Type = ResourceType.Worksheet, FileUrl = "x.pdf", IsDownloadable = downloadable, FolderId = folderId };
            _db.Context.Resources.Add(file);
            await _db.Context.SaveChangesAsync();
            return file;
        }

        [Fact]
        public async Task ResourceFolders_ShareOneFolderWithManyParents_FilesAppearForEachAndSubfoldersInherit()
        {
            var folders = CreateFolderService();
            var level1 = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Phonics Level 1" });
            var worksheets = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Worksheets 1-12", ParentFolderId = level1.Id });
            var file = await SeedFolderFileAsync(worksheets.Id);
            var unshared = await SeedFolderFileAsync(null);

            var parents = new List<(ParentProfile Profile, User User)>();
            for (var i = 0; i < 5; i++) parents.Add(await SeedFolderParentAsync());
            var outsider = await SeedFolderParentAsync();

            // Sharing the PARENT folder reaches the file in its subfolder, for all five parents at once.
            await folders.SetAccessAsync(level1.Id, Guid.NewGuid(), new SetResourceFolderAccessRequest
            {
                AddParentProfileIds = parents.Select(p => p.Profile.Id).ToList(),
            });

            var portal = new ParentPortalService(_db.UnitOfWork);
            foreach (var p in parents)
            {
                var visible = await portal.GetResourcesAsync(p.User.Id);
                Assert.Contains(visible, r => r.Id == file.Id);
                Assert.DoesNotContain(visible, r => r.Id == unshared.Id);
                Assert.Equal(file.Id, (await portal.GetResourceForDownloadAsync(p.User.Id, file.Id)).Id);
            }
            Assert.Empty(await portal.GetResourcesAsync(outsider.User.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => portal.GetResourceForDownloadAsync(outsider.User.Id, file.Id));

            // Unsharing one parent removes just theirs.
            var removed = parents[0];
            await folders.SetAccessAsync(level1.Id, Guid.NewGuid(), new SetResourceFolderAccessRequest { RemoveParentProfileIds = [removed.Profile.Id] });
            Assert.Empty(await portal.GetResourcesAsync(removed.User.Id));
            Assert.Contains(await portal.GetResourcesAsync(parents[1].User.Id), r => r.Id == file.Id);
            Assert.Equal(4, (await folders.ListAccessAsync(level1.Id)).Count);
        }

        [Fact]
        public async Task ResourceFolders_RejectDuplicateNames_MoveIntoOwnSubfolder_AndDeletingANonEmptyFolder()
        {
            var folders = CreateFolderService();
            var a = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Level 1" });
            var b = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Sub", ParentFolderId = a.Id });
            await SeedFolderFileAsync(b.Id);

            await Assert.ThrowsAsync<ConflictException>(() => folders.CreateAsync(new CreateResourceFolderRequest { Name = "level 1" }));
            await Assert.ThrowsAsync<DomainValidationException>(() => folders.UpdateAsync(a.Id, new UpdateResourceFolderRequest { Name = "Level 1", ParentFolderId = b.Id }));
            await Assert.ThrowsAsync<DomainValidationException>(() => folders.DeleteAsync(b.Id)); // has a file
            await Assert.ThrowsAsync<DomainValidationException>(() => folders.DeleteAsync(a.Id)); // has a subfolder
        }

        [Fact]
        public async Task ResourceFolders_MoveFile_ChangesFolder_AndEmptyFolderCanBeDeleted()
        {
            var folders = CreateFolderService();
            var one = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "One" });
            var two = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Two" });
            var file = await SeedFolderFileAsync(one.Id);

            var moved = await folders.MoveResourceAsync(file.Id, new MoveResourceRequest { FolderId = two.Id });
            Assert.Equal(two.Id, moved.FolderId);

            var listed = await folders.ListAsync();
            Assert.Equal(0, listed.Single(f => f.Id == one.Id).FileCount);
            Assert.Equal(1, listed.Single(f => f.Id == two.Id).FileCount);

            await folders.DeleteAsync(one.Id);
            Assert.DoesNotContain(await folders.ListAsync(), f => f.Id == one.Id);
        }

        [Fact]
        public async Task SharedRecording_ParentCanViewButNotDownload_AndOutsiderCanDoNeither()
        {
            var folders = CreateFolderService();
            var folder = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Sold recordings" });
            var recording = await SeedFolderFileAsync(folder.Id, downloadable: false); // recordings are view-only
            var buyer = await SeedFolderParentAsync();
            var outsider = await SeedFolderParentAsync();
            await folders.SetAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderAccessRequest { AddParentProfileIds = [buyer.Profile.Id] });
            var portal = new ParentPortalService(_db.UnitOfWork);

            Assert.Equal(recording.Id, (await portal.GetResourceForViewAsync(buyer.User.Id, recording.Id)).Id);
            await Assert.ThrowsAsync<DomainValidationException>(() => portal.GetResourceForDownloadAsync(buyer.User.Id, recording.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => portal.GetResourceForViewAsync(outsider.User.Id, recording.Id));

            // Unsharing takes the recording away again without touching the file.
            await folders.SetAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderAccessRequest { RemoveParentProfileIds = [buyer.Profile.Id] });
            await Assert.ThrowsAsync<NotFoundException>(() => portal.GetResourceForViewAsync(buyer.User.Id, recording.Id));
        }

        private async Task<(User User, BatchEnrollment Enrollment)> SeedFolderParentEnrolledAsync(Guid batchId)
        {
            var (profile, user) = await SeedFolderParentAsync();
            var child = new Child { ParentProfileId = profile.Id, FirstName = "Kid", LastName = "One" };
            _db.Context.Add(child);
            await _db.Context.SaveChangesAsync();
            var enrollment = new BatchEnrollment { BatchId = batchId, ChildId = child.Id, Status = EnrollmentStatus.Active };
            _db.Context.Add(enrollment);
            await _db.Context.SaveChangesAsync();
            return (user, enrollment);
        }

        [Fact]
        public async Task ResourceFolders_ShareWithSeveralBatches_ReachesEnrolledParentsLive_IncludingLaterEnrolments()
        {
            var folders = CreateFolderService();
            var folder = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Jolly Phonics Level 1" });
            var sub = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Worksheets", ParentFolderId = folder.Id });
            var file = await SeedFolderFileAsync(sub.Id);

            var (batchA, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var (batchB, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var (otherBatch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var inA = await SeedFolderParentEnrolledAsync(batchA.Id);
            var inB = await SeedFolderParentEnrolledAsync(batchB.Id);
            var inOther = await SeedFolderParentEnrolledAsync(otherBatch.Id);
            var portal = new ParentPortalService(_db.UnitOfWork);

            // Nothing is shared yet, so nobody sees the file.
            Assert.Empty(await portal.GetResourcesAsync(inA.User.Id));

            // One call shares with two batches; sharing the parent folder reaches the subfolder's file.
            var shared = await folders.SetBatchAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderBatchAccessRequest { AddBatchIds = [batchA.Id, batchB.Id] });
            Assert.Equal(2, shared.Count);
            Assert.Equal(2, (await folders.ListAsync()).Single(f => f.Id == folder.Id).SharedBatchCount);
            foreach (var parent in new[] { inA, inB })
            {
                Assert.Contains(await portal.GetResourcesAsync(parent.User.Id), r => r.Id == file.Id);
                Assert.Equal(file.Id, (await portal.GetResourceForDownloadAsync(parent.User.Id, file.Id)).Id);
            }
            Assert.Empty(await portal.GetResourcesAsync(inOther.User.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => portal.GetResourceForDownloadAsync(inOther.User.Id, file.Id));

            // Re-sharing is idempotent.
            Assert.Equal(2, (await folders.SetBatchAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderBatchAccessRequest { AddBatchIds = [batchA.Id] })).Count);

            // A parent who enrols in a shared batch AFTER the share still gets it, with no further step.
            var lateJoiner = await SeedFolderParentEnrolledAsync(batchA.Id);
            Assert.Contains(await portal.GetResourcesAsync(lateJoiner.User.Id), r => r.Id == file.Id);

            // A withdrawn enrolment stops counting.
            inA.Enrollment.Status = EnrollmentStatus.Withdrawn;
            await _db.Context.SaveChangesAsync();
            Assert.Empty(await portal.GetResourcesAsync(inA.User.Id));

            // Unsharing one batch removes just that batch's parents.
            await folders.SetBatchAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderBatchAccessRequest { RemoveBatchIds = [batchB.Id] });
            Assert.Empty(await portal.GetResourcesAsync(inB.User.Id));
            Assert.Contains(await portal.GetResourcesAsync(lateJoiner.User.Id), r => r.Id == file.Id);

            await Assert.ThrowsAsync<NotFoundException>(() => folders.SetBatchAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderBatchAccessRequest { AddBatchIds = [Guid.NewGuid()] }));
        }

        private async Task<Guid> TeacherUserIdOfAsync(Guid batchId) =>
            (await _db.Context.Batches.AsNoTracking().Include(b => b.TeacherProfile).FirstAsync(b => b.Id == batchId)).TeacherProfile!.UserId;

        [Fact]
        public async Task ResourceFolders_BatchShareAudience_DecidesWhetherTheTeacherTheParentsOrBothSeeIt()
        {
            var folders = CreateFolderService();
            var resources = CreateResourceService();
            var portal = new ParentPortalService(_db.UnitOfWork);
            var folder = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Level 1" });
            var file = await SeedFolderFileAsync(folder.Id);

            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var (otherBatch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherId = await TeacherUserIdOfAsync(batch.Id);
            var otherTeacherId = await TeacherUserIdOfAsync(otherBatch.Id);
            var parent = await SeedFolderParentEnrolledAsync(batch.Id);

            // Parents only: parent sees it, the batch's teacher does not.
            await folders.SetBatchAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderBatchAccessRequest { AddBatchIds = [batch.Id], Audience = ResourceAudience.ParentsOnly });
            Assert.Contains(await portal.GetResourcesAsync(parent.User.Id), r => r.Id == file.Id);
            Assert.DoesNotContain(await resources.ListForTeacherUserAsync(teacherId, null), r => r.Id == file.Id);
            Assert.Empty(await resources.ListFoldersForTeacherUserAsync(teacherId));
            await Assert.ThrowsAsync<ForbiddenException>(() => resources.GetForTeacherDownloadAsync(teacherId, file.Id));

            // Teachers only (changing the audience of the batch that is already shared): the teacher
            // sees it and may open it, the parent no longer does -- list or download.
            var changed = await folders.SetBatchAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderBatchAccessRequest { AddBatchIds = [batch.Id], Audience = ResourceAudience.TeachersOnly });
            Assert.Single(changed);
            Assert.Equal(ResourceAudience.TeachersOnly, changed[0].Audience);
            Assert.Contains(await resources.ListForTeacherUserAsync(teacherId, null), r => r.Id == file.Id);
            Assert.Equal(file.Id, (await resources.GetForTeacherDownloadAsync(teacherId, file.Id)).Id);
            // The teacher can browse to it: its folder is listed (the other batch's teacher gets none).
            Assert.Contains(await resources.ListFoldersForTeacherUserAsync(teacherId), f => f.Id == folder.Id && f.Name == "Level 1");
            Assert.Empty(await resources.ListFoldersForTeacherUserAsync(otherTeacherId));
            Assert.DoesNotContain(await portal.GetResourcesAsync(parent.User.Id), r => r.Id == file.Id);
            await Assert.ThrowsAsync<NotFoundException>(() => portal.GetResourceForDownloadAsync(parent.User.Id, file.Id));

            // A teacher of some other batch never sees it, whatever the audience.
            Assert.DoesNotContain(await resources.ListForTeacherUserAsync(otherTeacherId, null), r => r.Id == file.Id);
            await Assert.ThrowsAsync<ForbiddenException>(() => resources.GetForTeacherDownloadAsync(otherTeacherId, file.Id));

            // Both: teacher and parent.
            await folders.SetBatchAccessAsync(folder.Id, Guid.NewGuid(), new SetResourceFolderBatchAccessRequest { AddBatchIds = [batch.Id], Audience = ResourceAudience.Both });
            Assert.Contains(await resources.ListForTeacherUserAsync(teacherId, null), r => r.Id == file.Id);
            Assert.Contains(await portal.GetResourcesAsync(parent.User.Id), r => r.Id == file.Id);
        }

        [Fact]
        public async Task Resources_BatchVisibilityAudience_TeachersOnlyHidesItFromParents_ParentsOnlyHidesItFromTheTeacher()
        {
            var resources = CreateResourceService();
            var portal = new ParentPortalService(_db.UnitOfWork);
            var (batch, course, _) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var teacherId = await TeacherUserIdOfAsync(batch.Id);
            var parent = await SeedFolderParentEnrolledAsync(batch.Id);

            async Task<ResourceDto> UploadAsync(string title, ResourceAudience audience) =>
                await resources.CreateAsync(
                    new CreateResourceRequest { Title = title, Type = ResourceType.Worksheet, CourseId = course.Id, BatchId = batch.Id, BatchIds = [batch.Id], Audience = audience },
                    "k.pdf", "application/pdf", 10);

            // A course-only resource (no batch) is not visible to the course's teachers.
            var courseOnly = await resources.CreateAsync(
                new CreateResourceRequest { Title = "Course-wide", Type = ResourceType.Worksheet, CourseId = course.Id },
                "c.pdf", "application/pdf", 10);

            var teachersOnly = await UploadAsync("Teacher notes", ResourceAudience.TeachersOnly);
            var parentsOnly = await UploadAsync("Parent handout", ResourceAudience.ParentsOnly);
            var both = await UploadAsync("Shared", ResourceAudience.Both);

            var forTeacher = (await resources.ListForTeacherUserAsync(teacherId, null)).Select(r => r.Id).ToList();
            Assert.Contains(teachersOnly.Id, forTeacher);
            Assert.Contains(both.Id, forTeacher);
            Assert.DoesNotContain(courseOnly.Id, forTeacher);
            await Assert.ThrowsAsync<ForbiddenException>(() => resources.GetForTeacherDownloadAsync(teacherId, courseOnly.Id));
            Assert.DoesNotContain(parentsOnly.Id, forTeacher); // despite the legacy BatchId pointing at the teacher's batch
            await Assert.ThrowsAsync<ForbiddenException>(() => resources.GetForTeacherDownloadAsync(teacherId, parentsOnly.Id));

            var forParent = (await portal.GetResourcesAsync(parent.User.Id)).Select(r => r.Id).ToList();
            Assert.Contains(parentsOnly.Id, forParent);
            Assert.Contains(both.Id, forParent);
            Assert.DoesNotContain(teachersOnly.Id, forParent);
            await Assert.ThrowsAsync<NotFoundException>(() => portal.GetResourceForViewAsync(parent.User.Id, teachersOnly.Id));
        }

        [Fact]
        public void ResourceLinkLifetime_ShortForDocuments_LongForVideoAndAudio()
        {
            Assert.Equal(TimeSpan.FromMinutes(15), ResourceLinkLifetime.For("application/pdf"));
            Assert.Equal(TimeSpan.FromMinutes(15), ResourceLinkLifetime.For(null));
            Assert.Equal(TimeSpan.FromHours(4), ResourceLinkLifetime.For("video/mp4"));
            Assert.Equal(TimeSpan.FromHours(4), ResourceLinkLifetime.For("audio/mpeg"));
        }

        [Fact]
        public async Task ParentCancel_IsClosedInsideTheCutoff_AndTheCutoffIsConfigurable()
        {
            var (parent, session) = await SeedParentOwnedUpcomingClassAsync();
            var tracked = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            tracked.ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(30);
            tracked.ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(75);
            await _db.Context.SaveChangesAsync();

            // Default cut-off is 60 minutes: a class 30 minutes away can no longer be cancelled online.
            var ex = await Assert.ThrowsAsync<DomainValidationException>(
                () => CreateSessionService().CancelByParentAsync(parent.Id, session.Id, "Unwell"));
            Assert.Contains("60 minutes", ex.Message);
            Assert.Equal(SessionStatus.Scheduled, (await _db.Context.ClassSessions.AsNoTracking().FirstAsync(s => s.Id == session.Id)).Status);

            // An admin lowers the cut-off to 15 minutes: the same class is now cancellable.
            _db.Context.AppSettings.Add(new AppSetting { Category = SettingCategory.Notifications, Key = PolicySettings.CancelCutoffMinutesKey, Value = "15", IsPublic = true });
            await _db.Context.SaveChangesAsync();
            await CreateSessionService().CancelByParentAsync(parent.Id, session.Id, "Unwell");
            Assert.Equal(SessionStatus.Cancelled, (await _db.Context.ClassSessions.AsNoTracking().FirstAsync(s => s.Id == session.Id)).Status);
        }

        [Fact]
        public async Task AdmissionPayment_LinkToPaymentToCounsellorEnroll_CreatesTheLoginAndSendsTheWelcomeEmail()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Super Reader", Type = CourseType.Group,
                DurationMinutes = 45, Price = 16000, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            _db.Context.AddRange(teacher, category, course,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();

            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Asha Rao", ParentEmail = "asha.parent@example.com", ParentPhone = "9876543210", ChildName = "Riya",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });

            var billing = CreateBillingService();
            var admission = new AdmissionPaymentService(
                _db.UnitOfWork, demoService, CreateUserService(), billing, _notifications, _auditLog, AdmissionConfiguration());

            // Nothing to verify before a link exists.
            await Assert.ThrowsAsync<DomainValidationException>(() => admission.VerifyAndEnrollAsync(demo.Id));

            // The agreed amount may exceed the list price (e.g. off-hours classes priced higher);
            // that link is then re-issued below at the discounted amount (nothing was paid on it).
            var above = await admission.SendPaymentLinkAsync(
                demo.Id, new SendAdmissionPaymentLinkRequest { CourseId = course.Id, Amount = 17000 });
            Assert.Equal(17000, above.Amount);

            // Counsellor issues the link at the agreed, discounted amount.
            _emailSender.Sent.Clear();
            var link = await admission.SendPaymentLinkAsync(
                demo.Id, new SendAdmissionPaymentLinkRequest { CourseId = course.Id, Amount = 14000 });
            Assert.Equal(16000, link.ListPrice);
            Assert.Equal(14000, link.Amount);
            Assert.Contains("/pay/", link.PaymentUrl);
            Assert.Equal(ConversionStatus.PaymentPending, link.Booking.ConversionStatus);
            Assert.Equal(14000, link.Booking.InvoiceAmount);

            // The account exists (the invoice needs it) but the parent is NOT sent a login yet.
            var parentUser = await _db.Context.Users.SingleAsync(u => u.Email == "asha.parent@example.com");
            Assert.DoesNotContain(_emailSender.Sent, m => m.To == parentUser.Email && (m.Subject.Contains("account is ready") || m.Subject.Contains("login details")));
            // ...and no "invoice issued" email either: they aren't enrolled (or logged in) yet.
            Assert.DoesNotContain(_emailSender.Sent, m => m.To == parentUser.Email && m.Subject.StartsWith("Invoice "));

            // Until the lead is Enrolled the payment-link invoice is exempt from overdue handling,
            // reminders and fee suspension (a family-level invoice would otherwise block a sibling).
            Assert.Contains(link.Booking.InvoiceId!.Value, await AdmissionInvoices.ExemptFromOverdueHandlingAsync(_db.UnitOfWork));

            // The parent's page shows the discounted amount and won't start until the terms are accepted.
            var token = link.PaymentUrl.Split("/pay/")[1];
            var page = await admission.GetPublicPaymentAsync(token);
            Assert.Equal(14000, page.Amount);
            Assert.False(page.IsPaid);
            await Assert.ThrowsAsync<DomainValidationException>(
                () => admission.StartPublicPaymentAsync(token, new StartPublicAdmissionPaymentRequest { TermsAccepted = false }));
            var started = await admission.StartPublicPaymentAsync(token, new StartPublicAdmissionPaymentRequest { TermsAccepted = true });
            Assert.False(string.IsNullOrEmpty(started.Url));
            Assert.NotNull((await demoService.GetAsync(demo.Id)).TermsAcceptedAtUtc);
            await Assert.ThrowsAsync<NotFoundException>(() => admission.GetPublicPaymentAsync("not-a-real-token"));

            // Terms are asked once, at the first payment: now accepted, the page no longer asks.
            Assert.False((await admission.GetPublicPaymentAsync(token)).TermsRequired);
            Assert.False(string.IsNullOrEmpty(
                (await admission.StartPublicPaymentAsync(token, new StartPublicAdmissionPaymentRequest { TermsAccepted = false })).Url));

            // Nothing to Enroll until a payment has actually been received.
            var invoiceId = link.Booking.InvoiceId!.Value;
            await Assert.ThrowsAsync<DomainValidationException>(() => admission.VerifyAndEnrollAsync(demo.Id));

            // Client rule: even a PART payment counts as received -- no separate verification --
            // and the counsellor can Enroll straight away. The balance stays due on the invoice.
            await billing.RecordPaymentAsync(invoiceId, new RecordPaymentRequest { Amount = 4000 });
            Assert.Equal(ConversionStatus.PaymentReceived, (await demoService.GetAsync(demo.Id)).ConversionStatus);
            var partInvoice = await _db.Context.Invoices.AsNoTracking().SingleAsync(i => i.Id == invoiceId);
            Assert.Equal(InvoiceStatus.PartiallyPaid, partInvoice.Status);
            Assert.Equal(4000, partInvoice.AmountPaid);

            // Counsellor clicks Enroll: the welcome email goes out automatically.
            _emailSender.Sent.Clear();
            var enrolled = await admission.VerifyAndEnrollAsync(demo.Id);
            Assert.Equal(ConversionStatus.ReadyForEnrollment, enrolled.ConversionStatus);
            Assert.NotNull(enrolled.PaymentVerifiedAtUtc);
            Assert.Null(enrolled.IssuedLogin); // an email parent gets their login by email, not WhatsApp
            var welcome = Assert.Single(_emailSender.Sent, m => m.To == parentUser.Email && m.Subject.Contains("login details"));
            var pin = await CreateUserService().RevealPinAsync(parentUser.Id);
            Assert.Contains(pin, welcome.Body);
            Assert.Contains("asha.parent@example.com", welcome.Body);
            Assert.Contains("child", welcome.Body, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Forgot your PIN", welcome.Body);

            // The parent signs in with the emailed PIN, and can't be enrolled twice.
            var login = await CreateAuthService().LoginAsync(new LoginRequest { Email = parentUser.Email, Pin = pin });
            Assert.Equal(UserRole.Parent, login.User.Role);
            await Assert.ThrowsAsync<DomainValidationException>(() => admission.VerifyAndEnrollAsync(demo.Id));

            // The rest of the fee later completes the invoice without disturbing the enrollment.
            await billing.RecordPaymentAsync(invoiceId, new RecordPaymentRequest { Amount = 10000 });
            Assert.Equal(InvoiceStatus.Paid, (await _db.Context.Invoices.AsNoTracking().SingleAsync(i => i.Id == invoiceId)).Status);
            Assert.Equal(ConversionStatus.ReadyForEnrollment, (await demoService.GetAsync(demo.Id)).ConversionStatus);
        }

        [Fact]
        public async Task AdmissionPayment_PhoneOnlyParent_IsEnrolledWithAWhatsAppPin_AndNoEmail()
        {
            // Client rule: email is NOT mandatory -- a parent without one logs in with their mobile
            // number and the counsellor sends the PIN on WhatsApp, exactly as before.
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
            var course = new Course
            {
                CourseCategory = category, Name = "Super Reader", Type = CourseType.Group,
                DurationMinutes = 45, Price = 9000, TotalSessions = 36, DepartmentId = WellKnownDepartments.Phonics,
            };
            _db.Context.AddRange(teacher, category, course,
                new PaymentAccount { Name = "Phonics", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "simulated", GatewayAccountRef = "ph" });
            await _db.Context.SaveChangesAsync();
            var demoService = CreateDemoBookingService();
            var start = DateTime.UtcNow.AddDays(1);
            var demo = await demoService.CreateAsync(new CreateDemoBookingRequest
            {
                ParentName = "Meena Iyer", ParentPhone = "9444444444", ChildName = "Kabir",
                TeacherProfileId = teacher.Id, ScheduledStartAtUtc = start, ScheduledEndAtUtc = start.AddMinutes(30),
            });
            var billing = CreateBillingService();
            var admission = new AdmissionPaymentService(
                _db.UnitOfWork, demoService, CreateUserService(), billing, _notifications, _auditLog, AdmissionConfiguration());

            var link = await admission.SendPaymentLinkAsync(demo.Id, new SendAdmissionPaymentLinkRequest { CourseId = course.Id });
            Assert.Equal(9000, link.Amount); // no discount typed: the course fee
            await billing.RecordPaymentAsync(link.Booking.InvoiceId!.Value, new RecordPaymentRequest { Amount = 9000 });

            _emailSender.Sent.Clear();
            var enrolled = await admission.VerifyAndEnrollAsync(demo.Id);

            Assert.Equal(ConversionStatus.ReadyForEnrollment, enrolled.ConversionStatus);
            Assert.NotNull(enrolled.IssuedLogin);
            Assert.Equal("9444444444", enrolled.IssuedLogin!.LoginId);
            Assert.Contains(enrolled.IssuedLogin.TemporaryPin, enrolled.IssuedLogin.WhatsAppMessage);
            Assert.DoesNotContain(_emailSender.Sent, m => m.Subject.Contains("login details")); // nothing emailed
            var login = await CreateAuthService().LoginAsync(new LoginRequest { Email = "9444444444", Pin = enrolled.IssuedLogin.TemporaryPin });
            Assert.Equal(UserRole.Parent, login.User.Role);
        }

        [Fact]
        public async Task ParentTerms_AreAskedOnlyUntilTheFirstAcceptance()
        {
            var parent = await _db.SeedUserAsync($"pt-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            _db.Context.Add(new ParentProfile { UserId = parent.Id });
            await _db.Context.SaveChangesAsync();
            var portal = new ParentPortalService(_db.UnitOfWork);

            Assert.True(await portal.IsTermsAcceptanceRequiredAsync(parent.Id));
            await portal.AcceptTermsAsync(parent.Id);
            Assert.False(await portal.IsTermsAcceptanceRequiredAsync(parent.Id));

            // Idempotent: a later call keeps the original acceptance time.
            var first = (await _db.Context.ParentProfiles.AsNoTracking().SingleAsync(p => p.UserId == parent.Id)).TermsAcceptedAtUtc;
            await portal.AcceptTermsAsync(parent.Id);
            Assert.Equal(first, (await _db.Context.ParentProfiles.AsNoTracking().SingleAsync(p => p.UserId == parent.Id)).TermsAcceptedAtUtc);
        }

        [Fact]
        public async Task ParentTerms_AreNotAskedOfExistingParentsWhoHavePaidBefore()
        {
            // Client: T&C only for parents enrolling for the first time, not existing parents.
            var parent = await _db.SeedUserAsync($"pe-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parent.Id };
            _db.Context.AddRange(profile,
                new PaymentAccount { Name = "P", DepartmentId = WellKnownDepartments.Phonics, GatewayProvider = "t", GatewayAccountRef = "p" });
            await _db.Context.SaveChangesAsync();
            var portal = new ParentPortalService(_db.UnitOfWork);
            Assert.True(await portal.IsTermsAcceptanceRequiredAsync(parent.Id)); // new parent, nothing paid

            var invoice = await CreateBillingService().CreateInvoiceAsync(new CreateInvoiceRequest
            {
                ParentProfileId = profile.Id, DepartmentId = WellKnownDepartments.Phonics,
                Amount = 5000, DueDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            (await _db.Context.Invoices.SingleAsync(i => i.Id == invoice.Id)).AmountPaid = 2500;
            await _db.Context.SaveChangesAsync();

            Assert.False(await portal.IsTermsAcceptanceRequiredAsync(parent.Id)); // existing, has paid
            Assert.Null((await _db.Context.ParentProfiles.AsNoTracking().SingleAsync(p => p.Id == profile.Id)).TermsAcceptedAtUtc);
        }

        private async Task<(User Parent, ClassSession Session)> SeedParentOwnedUpcomingClassAsync()
        {
            var (batch, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1); // tomorrow, Scheduled
            var parent = await _db.SeedUserAsync($"pc-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parent.Id };
            var child = new Child { ParentProfile = profile, FirstName = "Izaan", LastName = "A" };
            _db.Context.AddRange(profile, child, new BatchEnrollment { BatchId = batch.Id, Child = child, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            return (parent, session);
        }

        [Fact]
        public async Task ParentCancel_OneToOne_AddsTheMakeUpAtTheEndOfTheCourse()
        {
            // T&C §6: a cancelled 1:1 class "will be adjusted at the end of the course".
            var (parent, session) = await SeedParentOwnedUpcomingClassAsync();
            var laterClass = new ClassSession
            {
                BatchId = session.BatchId, TeacherProfileId = session.TeacherProfileId,
                ScheduledStartAtUtc = session.ScheduledStartAtUtc.AddDays(21),
                ScheduledEndAtUtc = session.ScheduledEndAtUtc.AddDays(21),
            };
            _db.Context.Add(laterClass);
            await _db.Context.SaveChangesAsync();

            await CreateSessionService().CancelByParentAsync(parent.Id, session.Id, "Travelling");

            var makeUp = await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.CarriedForwardFromSessionId == session.Id);
            Assert.Equal(laterClass.ScheduledStartAtUtc.AddDays(7), makeUp.ScheduledStartAtUtc);
        }

        [Fact]
        public async Task ParentCancel_GroupClass_IsCancelledOnlyWhenEveryChildHasCancelled()
        {
            // T&C §7: one family = absence only; once every enrolled child has cancelled, the
            // group class itself is cancelled and made up.
            var (parentA, session) = await SeedParentOwnedUpcomingClassAsync();
            var parentB = await _db.SeedUserAsync($"pg-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var childB = new Child { ParentProfile = new ParentProfile { UserId = parentB.Id }, FirstName = "Mira", LastName = "B" };
            _db.Context.AddRange(childB, new BatchEnrollment { BatchId = session.BatchId!.Value, Child = childB, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            var service = CreateSessionService();

            await service.CancelByParentAsync(parentA.Id, session.Id, "Unwell");
            Assert.Equal(SessionStatus.Scheduled, (await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).Status);

            await service.CancelByParentAsync(parentB.Id, session.Id, "Travelling");
            Assert.Equal(SessionStatus.Cancelled, (await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).Status);
            Assert.True(await _db.Context.ClassSessions.AnyAsync(s => s.CarriedForwardFromSessionId == session.Id));
        }

        [Fact]
        public async Task ParentCancel_CancelsImmediately_AndEmailsTheTeacherWithTheReason()
        {
            var (parent, session) = await SeedParentOwnedUpcomingClassAsync();
            var teacherEmail = (await _db.Context.TeacherProfiles.Include(t => t.User).FirstAsync(t => t.Id == session.TeacherProfileId)).User.Email;
            _emailSender.Sent.Clear();

            await CreateSessionService().CancelByParentAsync(parent.Id, session.Id, "  Child is unwell  ");

            var stored = await _db.Context.ClassSessions.AsNoTracking().FirstAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Cancelled, stored.Status);
            // Who cancelled is visible to admin: "Cancelled by {parent name} (Parent): {reason}".
            Assert.StartsWith("Cancelled by ", stored.CancellationReason);
            Assert.Contains("(Parent)", stored.CancellationReason);
            Assert.EndsWith("Child is unwell", stored.CancellationReason);

            // A make-up class is placed automatically, a week later at the same time.
            var makeUp = await _db.Context.ClassSessions.AsNoTracking().SingleAsync(s => s.CarriedForwardFromSessionId == session.Id);
            Assert.Equal(SessionStatus.CarriedForward, makeUp.Status);
            Assert.Equal(stored.ScheduledStartAtUtc.AddDays(7), makeUp.ScheduledStartAtUtc);
            Assert.Equal(stored.ScheduledEndAtUtc - stored.ScheduledStartAtUtc, makeUp.ScheduledEndAtUtc - makeUp.ScheduledStartAtUtc);

            var mail = Assert.Single(_emailSender.Sent, m => m.To == teacherEmail);
            Assert.StartsWith("Class cancelled by parent", mail.Subject);
            Assert.Contains("Child is unwell", mail.Body);
            Assert.Contains("Izaan A", mail.Body);
            Assert.Contains("make-up class has been added at the end of the course", mail.Body);
        }

        [Fact]
        public async Task ParentCancel_InAGroupClass_MarksOnlyTheirChildAbsent_AndTheClassGoesAhead()
        {
            var (parent, session) = await SeedParentOwnedUpcomingClassAsync();
            var service = CreateSessionService();

            await Assert.ThrowsAsync<DomainValidationException>(() => service.CancelByParentAsync(parent.Id, session.Id, "   "));

            var stranger = await _db.SeedUserAsync($"pc-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            await Assert.ThrowsAsync<NotFoundException>(() => service.CancelByParentAsync(stranger.Id, session.Id, "No"));

            // A second family in the same batch makes it a shared group class.
            var otherProfile = new ParentProfile { UserId = stranger.Id };
            var otherChild = new Child { ParentProfile = otherProfile, FirstName = "Other", LastName = "Kid" };
            _db.Context.AddRange(otherProfile, otherChild, new BatchEnrollment { BatchId = session.BatchId!.Value, Child = otherChild, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            _emailSender.Sent.Clear();

            await service.CancelByParentAsync(parent.Id, session.Id, "Travelling");

            Assert.Equal(SessionStatus.Scheduled, (await _db.Context.ClassSessions.AsNoTracking().FirstAsync(s => s.Id == session.Id)).Status);
            Assert.False(await _db.Context.ClassSessions.AnyAsync(s => s.CarriedForwardFromSessionId == session.Id));
            var absence = await _db.Context.SessionAttendances.AsNoTracking().SingleAsync(a => a.ClassSessionId == session.Id);
            Assert.Equal(AttendanceStatus.Absent, absence.Status);
            Assert.NotEqual(otherChild.Id, absence.ChildId);
            Assert.Contains(_emailSender.Sent, m => m.Subject.StartsWith("Izaan A won't attend") && m.Body.Contains("Travelling"));
        }

        /// <summary>
        /// A teacher who leaves without pressing End Class (and never rejoins) used to leave the
        /// class InProgress forever — no payout accrual, so no short-class flag either. The
        /// system completion ends it at the moment the teacher left, so a class cut short lands
        /// in Payout Approvals like any other.
        /// </summary>
        [Fact]
        public async Task CompleteAbandoned_EndsAtTheTeachersLeaveTime_AndFlagsTheShortClass()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var tracked = await _db.Context.ClassSessions.FirstAsync(s => s.Id == session.Id);
            var start = DateTime.UtcNow.AddHours(-2);
            tracked.ScheduledStartAtUtc = start;
            tracked.ScheduledEndAtUtc = start.AddMinutes(30);
            tracked.Status = SessionStatus.InProgress;
            tracked.ActualStartAtUtc = start;
            var leftAt = start.AddMinutes(20);
            _db.Context.SessionAttendances.Add(new SessionAttendance
            {
                ClassSessionId = session.Id,
                ParticipantType = ParticipantType.Teacher,
                TeacherProfileId = session.TeacherProfileId,
                Status = AttendanceStatus.Present,
                JoinedAtUtc = start,
                LeftAtUtc = leftAt,
            });
            await _db.Context.SaveChangesAsync();

            await CreateSessionService().CompleteAbandonedAsync(session.Id, leftAt);

            var stored = await _db.Context.ClassSessions.AsNoTracking().FirstAsync(s => s.Id == session.Id);
            Assert.Equal(SessionStatus.Completed, stored.Status);
            Assert.Equal(leftAt, stored.ActualEndAtUtc);
            var item = Assert.Single(_db.Context.PayoutItems.Where(i => i.ClassSessionId == session.Id).ToList());
            Assert.True(item.RequiresReview);
            Assert.Equal(20, item.DeliveredMinutes);
        }

        private StaffLeaveService CreateStaffLeaveService() =>
            new(_db.UnitOfWork, _auditLog, _notifications, new ConfigurationBuilder().Build(), NullLogger<StaffLeaveService>.Instance);

        [Fact]
        public async Task StaffLeave_ApplyAnyTime_AdminIsAlerted_AndReviewEmailsTheStaffMember()
        {
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var admin = await _db.SeedUserAsync($"adm-{Guid.NewGuid():N}@test.com", "x", UserRole.Admin);
            var service = CreateStaffLeaveService();
            _emailSender.Sent.Clear();

            // Today itself — no minimum notice.
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var leave = await service.SubmitAsync(rm.Id, new SubmitStaffLeaveRequest { StartDate = today, EndDate = today.AddDays(1), Reason = "Family function" });
            Assert.Equal(LeaveStatus.Pending, leave.Status);
            Assert.Equal(2, leave.Days);
            Assert.Contains(_emailSender.Sent, m => m.To == admin.Email && m.Subject.StartsWith("Leave application"));

            // Overlapping days are refused; a teacher can't use staff leave.
            await Assert.ThrowsAsync<ConflictException>(() => service.SubmitAsync(rm.Id,
                new SubmitStaffLeaveRequest { StartDate = today.AddDays(1), EndDate = today.AddDays(2), Reason = "x" }));
            var teacher = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            await Assert.ThrowsAsync<ForbiddenException>(() => service.SubmitAsync(teacher.Id,
                new SubmitStaffLeaveRequest { StartDate = today, EndDate = today, Reason = "x" }));

            _emailSender.Sent.Clear();
            var reviewed = await service.ReviewAsync(admin.Id, leave.Id, new ReviewStaffLeaveRequest { Approve = true, Note = "Enjoy" });
            Assert.Equal(LeaveStatus.Approved, reviewed.Status);
            Assert.Contains(_emailSender.Sent, m => m.To == rm.Email && m.Subject.Contains("approved"));
            await Assert.ThrowsAsync<ConflictException>(() => service.ReviewAsync(admin.Id, leave.Id, new ReviewStaffLeaveRequest { Approve = false }));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.CancelMineAsync(rm.Id, leave.Id)); // only Pending can be withdrawn
        }

        private SupportTicketService CreateSupportTicketService() =>
            new(_db.UnitOfWork, _notifications, new ConfigurationBuilder().Build(), NullLogger<SupportTicketService>.Instance);

        [Fact]
        public async Task SupportTickets_ParentRaises_RmIsAlerted_ReplyThreadAndStatusFlow()
        {
            var parent = await _db.SeedUserAsync($"st-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parent.Id };
            var child = new Child { ParentProfile = profile, FirstName = "Izaan", LastName = "A" };
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var otherSubAdmin = await _db.SeedUserAsync($"co-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            _db.Context.AddRange(profile, child, new SubAdminPermission
            {
                UserId = rm.Id, Module = PermissionModule.SupportTickets.ToString(), CanView = true, CanEdit = true,
            });
            await _db.Context.SaveChangesAsync();
            _emailSender.Sent.Clear();
            var service = CreateSupportTicketService();

            var ticket = await service.CreateAsync(parent.Id, new CreateSupportTicketRequest
            {
                Category = SupportTicketCategory.ClassSchedule,
                Subject = "  Class time looks wrong  ",
                Message = "Email says 4:00 PM, our time is 5:30 PM.",
                ChildId = child.Id,
            });

            Assert.Equal("Class time looks wrong", ticket.Subject);
            Assert.Equal(SupportTicketStatus.Open, ticket.Status);
            Assert.True(ticket.AwaitingStaffReply);
            Assert.Equal("Izaan A", ticket.ChildName);
            Assert.Single(ticket.Messages);
            // Only Sub Admins holding SupportTickets:View are alerted, not every Sub Admin.
            Assert.Contains(_emailSender.Sent, m => m.To == rm.Email && m.Subject.StartsWith("New ticket"));
            Assert.DoesNotContain(_emailSender.Sent, m => m.To == otherSubAdmin.Email);

            // RM reply moves it to In Progress and emails the parent.
            _emailSender.Sent.Clear();
            var replied = await service.StaffReplyAsync(rm.Id, ticket.Id, new ReplySupportTicketRequest { Message = "We'll move it to 7:00 PM IST." });
            Assert.Equal(SupportTicketStatus.InProgress, replied.Status);
            Assert.False(replied.AwaitingStaffReply);
            Assert.True(replied.Messages[1].IsStaff);
            Assert.Contains(_emailSender.Sent, m => m.To == parent.Email && m.Subject.StartsWith("Update on your ticket"));

            // Resolved, then a parent reply reopens it and flags it for the team again.
            await service.UpdateStatusAsync(rm.Id, ticket.Id, SupportTicketStatus.Resolved);
            var reopened = await service.ParentReplyAsync(parent.Id, ticket.Id, new ReplySupportTicketRequest { Message = "Still showing 4 PM." });
            Assert.Equal(SupportTicketStatus.Open, reopened.Status);
            Assert.Null(reopened.ResolvedAtUtc);
            Assert.True(reopened.AwaitingStaffReply);
            Assert.Equal(3, reopened.Messages.Count);

            var counts = await service.GetCountsAsync();
            Assert.True(counts.AwaitingReply >= 1);
            Assert.Contains(await service.ListForStaffAsync(null, "izaan"), t => t.Id == ticket.Id);
        }

        [Fact]
        public async Task SupportTickets_CountsExcludeTicketsHiddenByDeletedParent()
        {
            var parent = await _db.SeedUserAsync($"st-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var service = CreateSupportTicketService();
            await service.CreateAsync(parent.Id, new CreateSupportTicketRequest
            {
                Category = SupportTicketCategory.Other,
                Subject = "Question from parent",
                Message = "Please help",
            });

            parent.IsDeleted = true;
            await _db.Context.SaveChangesAsync();

            var counts = await service.GetCountsAsync();
            Assert.Equal(0, counts.Open);
            Assert.Equal(0, counts.AwaitingReply);
            Assert.Empty(await service.ListForStaffAsync(null, null));
        }

        [Fact]
        public async Task SupportTickets_ParentCannotSeeOrReplyToAnotherFamilysTicket_OrTagSomeoneElsesChild()
        {
            var owner = await _db.SeedUserAsync($"st-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var stranger = await _db.SeedUserAsync($"st-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var strangerProfile = new ParentProfile { UserId = stranger.Id };
            var strangersChild = new Child { ParentProfile = strangerProfile, FirstName = "Other", LastName = "Kid" };
            _db.Context.AddRange(strangerProfile, strangersChild);
            await _db.Context.SaveChangesAsync();
            var service = CreateSupportTicketService();

            var ticket = await service.CreateAsync(owner.Id, new CreateSupportTicketRequest
            {
                Category = SupportTicketCategory.Other, Subject = "Hello", Message = "Question",
            });

            Assert.Empty(await service.ListForParentAsync(stranger.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => service.GetForParentAsync(stranger.Id, ticket.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => service.ParentReplyAsync(
                stranger.Id, ticket.Id, new ReplySupportTicketRequest { Message = "hi" }));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.CreateAsync(owner.Id, new CreateSupportTicketRequest
            {
                Category = SupportTicketCategory.Other, Subject = "x", Message = "y", ChildId = strangersChild.Id,
            }));
            await Assert.ThrowsAsync<DomainValidationException>(() => service.CreateAsync(owner.Id, new CreateSupportTicketRequest
            {
                Category = SupportTicketCategory.Other, Subject = "   ", Message = "y",
            }));
        }

        private ParentFeedbackService CreateParentFeedbackService() =>
            new(_db.UnitOfWork, _notifications, NullLogger<ParentFeedbackService>.Instance);

        [Fact]
        public async Task ParentFeedback_DemoOnlyPromptsOnceItIsCompleted_AndOnlyForThatParent()
        {
            var parentEmail = $"pf-{Guid.NewGuid():N}@test.com";
            var (session, booking) = await SeedDemoSessionAsync(parentEmail);
            var parent = await _db.SeedUserAsync(parentEmail, "x", UserRole.Parent);
            var stranger = await _db.SeedUserAsync($"pf-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var service = CreateParentFeedbackService();

            Assert.Empty(await service.GetPendingAsync(parent.Id)); // demo hasn't happened yet

            session.Status = SessionStatus.Completed;
            session.ActualEndAtUtc = DateTime.UtcNow;
            await _db.Context.SaveChangesAsync();

            var pending = Assert.Single(await service.GetPendingAsync(parent.Id));
            Assert.Equal(ParentFeedbackKind.Demo, pending.Kind);
            Assert.Equal(booking.Id, pending.DemoBookingId);
            Assert.Empty(await service.GetPendingAsync(stranger.Id)); // someone else's demo
        }

        [Fact]
        public async Task ParentFeedback_Submit_SavesOnce_ClearsThePrompt_AndAppearsInTheReport()
        {
            var parentEmail = $"pf-{Guid.NewGuid():N}@test.com";
            var (session, booking) = await SeedDemoSessionAsync(parentEmail);
            var parent = await _db.SeedUserAsync(parentEmail, "x", UserRole.Parent);
            session.Status = SessionStatus.Completed;
            session.ActualEndAtUtc = DateTime.UtcNow;
            await _db.Context.SaveChangesAsync();
            var service = CreateParentFeedbackService();

            await service.SubmitAsync(parent.Id, new SubmitParentFeedbackRequest
            {
                Kind = ParentFeedbackKind.Demo, DemoBookingId = booking.Id, Rating = 5, Comment = "  Loved it  ",
            });

            Assert.Empty(await service.GetPendingAsync(parent.Id));
            var row = Assert.Single(await service.ListAsync(ParentFeedbackKind.Demo));
            Assert.Equal(5, row.Rating);
            Assert.Equal("Loved it", row.Comment);
            Assert.Empty(await service.ListAsync(ParentFeedbackKind.CourseCompletion));

            await Assert.ThrowsAsync<DomainValidationException>(() => service.SubmitAsync(parent.Id, new SubmitParentFeedbackRequest
            {
                Kind = ParentFeedbackKind.Demo, DemoBookingId = booking.Id, Rating = 1,
            })); // no second rating for the same demo
        }

        [Fact]
        public async Task ParentFeedback_CourseCompletion_PromptsWhenBatchCompletes_ForEnrolledParentOnly()
        {
            var (batch, _, _) = await SeedBatchWithSessionAsync(totalSessions: 1, includeSession: false);
            var parent = await _db.SeedUserAsync($"pf-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var other = await _db.SeedUserAsync($"pf-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var profile = new ParentProfile { UserId = parent.Id };
            var child = new Child { ParentProfile = profile, FirstName = "Kid", LastName = "Y" };
            _db.Context.AddRange(profile, child, new ParentProfile { UserId = other.Id });
            _db.Context.Add(new BatchEnrollment { BatchId = batch.Id, Child = child, Status = EnrollmentStatus.Active });
            await _db.Context.SaveChangesAsync();
            var service = CreateParentFeedbackService();

            Assert.Empty(await service.GetPendingAsync(parent.Id)); // batch still running

            var tracked = await _db.Context.Batches.FirstAsync(b => b.Id == batch.Id);
            tracked.CompletedAtUtc = DateTime.UtcNow;
            await _db.Context.SaveChangesAsync();

            var pending = Assert.Single(await service.GetPendingAsync(parent.Id));
            Assert.Equal(ParentFeedbackKind.CourseCompletion, pending.Kind);
            Assert.Equal(child.Id, pending.ChildId);
            Assert.Empty(await service.GetPendingAsync(other.Id));

            await service.SubmitAsync(parent.Id, new SubmitParentFeedbackRequest
            {
                Kind = ParentFeedbackKind.CourseCompletion, BatchId = batch.Id, ChildId = child.Id, Rating = 4,
            });
            Assert.Empty(await service.GetPendingAsync(parent.Id));
        }

        [Fact]
        public async Task GetJitsiJoin_ListsStaffNamesForTheTeacher_ButNeverForAParent()
        {
            var teacherUser = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
            var rm = await _db.SeedUserAsync($"rm-{Guid.NewGuid():N}@test.com", "x", UserRole.SubAdmin);
            var admission = await _db.SeedUserAsync($"ad-{Guid.NewGuid():N}@test.com", "x", UserRole.AdmissionTeam);
            var parentUser = await _db.SeedUserAsync($"pp-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            var lookalikeParent = await _db.SeedUserAsync($"lk-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
            rm.FirstName = "Riya"; rm.LastName = "Menon";
            admission.FirstName = "Arun"; admission.LastName = "Das";
            parentUser.FirstName = "Pooja"; parentUser.LastName = "Shah";
            // A parent sharing a staff member's exact name must not be treated as staff.
            lookalikeParent.FirstName = "Arun"; lookalikeParent.LastName = "Das";
            var teacher = new TeacherProfile { UserId = teacherUser.Id };
            _db.Context.TeacherProfiles.Add(teacher);
            await _db.Context.SaveChangesAsync();
            var session = new ClassSession
            {
                TeacherProfileId = teacher.Id,
                ScheduledStartAtUtc = DateTime.UtcNow.AddMinutes(5),
                ScheduledEndAtUtc = DateTime.UtcNow.AddMinutes(50),
                Status = SessionStatus.Scheduled,
                MeetingRoomId = "trn-staff-names",
            };
            _db.Context.ClassSessions.Add(session);
            await _db.Context.SaveChangesAsync();

            var join = await CreateSessionService().GetJitsiJoinAsync(session.Id, teacherUser.Id);

            Assert.Contains("Riya Menon", join.StaffNames);
            Assert.DoesNotContain("Pooja Shah", join.StaffNames);
            // "Arun Das" is shared with a parent, so it is withheld (manual admit instead).
            Assert.DoesNotContain("Arun Das", join.StaffNames);
        }

        [Fact]
        public async Task ResourceFromRecording_FilesByReferenceOnce_AndDeleteRemovesItWithItsGrants()
        {
            var (_, _, session) = await SeedBatchWithSessionAsync(totalSessions: 1);
            var recording = new SessionRecording { ClassSessionId = session.Id, StorageUrl = "https://cdn.test/sold.mp4" };
            _db.Context.SessionRecordings.Add(recording);
            var folder = await CreateFolderService().CreateAsync(new CreateResourceFolderRequest { Name = "Sold recordings" });
            await _db.Context.SaveChangesAsync();
            var resources = CreateResourceService();

            var first = await resources.CreateFromRecordingAsync(new AddRecordingResourceRequest { RecordingId = recording.Id, FolderId = folder.Id });
            var again = await resources.CreateFromRecordingAsync(new AddRecordingResourceRequest { RecordingId = recording.Id, FolderId = folder.Id });

            Assert.Equal(first.Id, again.Id);
            var stored = await _db.Context.Resources.SingleAsync();
            Assert.Equal("https://cdn.test/sold.mp4", stored.FileUrl);
            Assert.False(stored.IsDownloadable);
            Assert.Equal(folder.Id, stored.FolderId);

            var (profile, _) = await SeedFolderParentAsync();
            _db.Context.ResourceAccesses.Add(new ResourceAccess { ResourceId = stored.Id, ParentProfileId = profile.Id });
            await _db.Context.SaveChangesAsync();

            await resources.DeleteAsync(stored.Id);

            Assert.Empty(await _db.Context.Resources.ToListAsync());
            Assert.Empty(await _db.Context.ResourceAccesses.ToListAsync());
            // The class recording itself is untouched.
            Assert.NotNull(await _db.Context.SessionRecordings.FindAsync(recording.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => resources.DeleteAsync(stored.Id));
        }

        [Fact]
        public async Task ResourceFolder_CanBeDeleted_OnceItsFileIsDeleted()
        {
            var folders = CreateFolderService();
            var folder = await folders.CreateAsync(new CreateResourceFolderRequest { Name = "Jolly Phonics Level 1" });
            var file = await SeedFolderFileAsync(folder.Id);

            await Assert.ThrowsAsync<DomainValidationException>(() => folders.DeleteAsync(folder.Id));
            await CreateResourceService().DeleteAsync(file.Id);
            await folders.DeleteAsync(folder.Id);

            Assert.Empty(await _db.Context.ResourceFolders.ToListAsync());
        }

        /// <summary>
        /// Marketing-site settings (seo.*, analytics.*) belong to the marketing console: the
        /// academy's Settings screen neither lists nor can write them, and the console can write
        /// nothing else.
        /// </summary>
        [Fact]
        public async Task MarketingSettings_AreSplitFromAcademySettings()
        {
            var settings = new SettingsService(_db.UnitOfWork, _auditLog);

            await Assert.ThrowsAsync<DomainValidationException>(() => settings.UpsertAsync(
                [new UpdateSettingRequest { Key = "seo.home.title", Value = "Hijacked", Category = SettingCategory.Seo, IsPublic = true }]));
            await Assert.ThrowsAsync<DomainValidationException>(() => settings.UpsertMarketingAsync(
                [new UpdateSettingRequest { Key = "brand.name", Value = "Hijacked", Category = SettingCategory.Branding }]));

            await settings.UpsertMarketingAsync(
                [new UpdateSettingRequest { Key = "analytics.gaMeasurementId", Value = "G-TEST123", IsPublic = false }]);
            await settings.UpsertAsync(
                [new UpdateSettingRequest { Key = "brand.name", Value = "Academy", Category = SettingCategory.Branding, IsPublic = true }]);

            Assert.DoesNotContain(await settings.GetAllAsync(), s => s.Key.StartsWith("analytics."));
            var marketing = await settings.GetMarketingAsync();
            Assert.Single(marketing);
            Assert.Equal("analytics.gaMeasurementId", marketing[0].Key);
            // Stored public regardless of what the request said: the public site has to read it.
            Assert.Contains(await settings.GetPublicAsync(), s => s.Key == "analytics.gaMeasurementId" && s.Value == "G-TEST123");
        }

        /// <summary>
        /// Marketing-console accounts are the platform owner's, so the academy's user management
        /// can't list, open, reset or delete them, and can't create or convert anyone into one.
        /// </summary>
        [Fact]
        public async Task MarketingUsers_AreInvisibleToAcademyUserManagement()
        {
            var users = CreateUserService();
            var marketer = await _db.SeedUserAsync($"mkt-{Guid.NewGuid():N}@test.com", "x", UserRole.Marketing);
            var teacher = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);

            var all = await users.ListAsync(null, null, 1, 100);
            Assert.DoesNotContain(all.Items, u => u.Id == marketer.Id);
            Assert.Contains(all.Items, u => u.Id == teacher.Id);
            Assert.Empty((await users.ListAsync(UserRole.Marketing, null, 1, 100)).Items);

            await Assert.ThrowsAsync<NotFoundException>(() => users.GetAsync(marketer.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => users.ResetPinAsync(marketer.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => users.SetStatusAsync(marketer.Id, UserStatus.Inactive));
            await Assert.ThrowsAsync<DomainValidationException>(() => users.ChangeRoleAsync(teacher.Id, UserRole.Marketing));
        }

        /// <summary>A post published with a future time stays off the public blog until then.</summary>
        [Fact]
        public async Task Blog_ScheduledPost_IsHiddenUntilItsPublishTime()
        {
            var blog = new BlogService(_db.UnitOfWork, _auditLog);
            var later = DateTime.UtcNow.AddDays(2);

            var scheduled = await blog.CreateAsync(new CreateBlogPostRequest
            {
                Title = "Scheduled post", Excerpt = "Soon", Content = "Body text", IsPublished = true, PublishAtUtc = later,
            });
            var live = await blog.CreateAsync(new CreateBlogPostRequest
            {
                Title = "Live post", Excerpt = "Now", Content = "Body text", IsPublished = true,
            });

            Assert.Equal("Scheduled", scheduled.Status);
            Assert.Equal("Published", live.Status);
            var listed = await blog.ListPublishedAsync();
            Assert.DoesNotContain(listed, p => p.Id == scheduled.Id);
            Assert.Contains(listed, p => p.Id == live.Id);
            await Assert.ThrowsAsync<NotFoundException>(() => blog.GetPublishedBySlugAsync(scheduled.Slug));

            // Editing a live post (the editor resends its existing date) must not move its date.
            var edited = await blog.UpdateAsync(live.Id, new UpdateBlogPostRequest
            {
                Title = "Live post", Slug = live.Slug, Excerpt = "Edited", Content = "Body text", IsPublished = true,
                PublishAtUtc = live.PublishedAtUtc,
            });
            Assert.Equal(live.PublishedAtUtc, edited.PublishedAtUtc);

            // Saving the scheduled one without a future time publishes it now.
            var now = await blog.UpdateAsync(scheduled.Id, new UpdateBlogPostRequest
            {
                Title = "Scheduled post", Slug = scheduled.Slug, Excerpt = "Soon", Content = "Body text", IsPublished = true,
            });
            Assert.Equal("Published", now.Status);
            Assert.Contains(await blog.ListPublishedAsync(), p => p.Id == scheduled.Id);

            await Assert.ThrowsAsync<DomainValidationException>(() => blog.CreateAsync(new CreateBlogPostRequest
            {
                Title = "Too far", Excerpt = "x", Content = "x", IsPublished = true, PublishAtUtc = DateTime.UtcNow.AddYears(2),
            }));
        }

        [Fact]
        public async Task MarketingChatLog_SavesEachConversationInOrder_AndListsIt()
        {
            var log = new MarketingChatLogService(_db.UnitOfWork);
            static SalesChatTurn U(string t) => new() { Role = "user", Text = t };
            static SalesChatTurn A(string t) => new() { Role = "assistant", Text = t };
            var attribution = new MarketingLeadAttributionDto { VisitorId = "visitor-1", Source = "google", Campaign = "launch", LandingPath = "/pricing" };

            // First save: the turns the browser already had come along with it.
            await log.RecordTurnAsync("conv-aaaa-1111", [U("Hi"), A("Hello!"), U("How much does it cost?")], "Plans start at ...", null, attribution);
            // Later turns add only the newest visitor message and the reply.
            await log.RecordTurnAsync("conv-aaaa-1111", [U("Hi"), A("Hello!"), U("How much does it cost?"), A("Plans start at ..."), U("Book a demo for Asha")], "Booked!", "Asha", attribution);
            // A failed reply still keeps the visitor's question.
            await log.RecordTurnAsync("conv-bbbb-2222", [U("Do you support abacus classes?")], null, null, null);

            var all = await log.ListAsync(1, 25, null, false);
            Assert.Equal(2, all.TotalCount);
            var booked = Assert.Single((await log.ListAsync(1, 25, null, true)).Items);
            Assert.Equal("Asha", booked.BookedName);
            Assert.Equal("Hi", booked.FirstMessage);
            Assert.Equal("google", booked.Source);
            Assert.Equal(6, booked.MessageCount);

            var detail = await log.GetAsync(booked.Id);
            Assert.Equal(["Hi", "Hello!", "How much does it cost?", "Plans start at ...", "Book a demo for Asha", "Booked!"], detail.Messages.Select(m => m.Text).ToArray());
            Assert.Equal(["user", "assistant", "user", "assistant", "user", "assistant"], detail.Messages.Select(m => m.Role).ToArray());

            // Search looks inside the whole transcript.
            Assert.Single((await log.ListAsync(1, 25, "abacus", false)).Items);
            Assert.Single((await log.ListAsync(1, 25, "cost", false)).Items);

            await log.DeleteAsync(booked.Id);
            Assert.Equal(1, (await log.ListAsync(1, 25, null, false)).TotalCount);
            Assert.Empty(_db.UnitOfWork.Repository<iucs.meettomanage.domain.Entities.Marketing.MarketingChatMessage>()
                .Query().Where(m => m.ConversationId == booked.Id));
            await Assert.ThrowsAsync<NotFoundException>(() => log.GetAsync(booked.Id));
        }

        [Fact]
        public async Task PlatformDemoRequest_EmailsTheLeadAlert_AndSurvivesAMailFailure()
        {
            var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Marketing:LeadAlertEmail"] = "marketing@meettomanage.cloud, sales@meettomanage.cloud; Marketing@meettomanage.cloud" })
                .Build();
            var mail = new FakeEmailSender();
            var demos = new PlatformDemoRequestService(_db.UnitOfWork, _auditLog, mail, config);

            await demos.CreateAsync(new CreatePlatformDemoRequestRequest
            {
                FullName = "Priya <b>", WorkEmail = "priya@x.com", Phone = "9000000003", AcademyName = "Sunrise Abacus", Message = "200 students", Campaign = "launch",
            });

            // Every listed address gets its own copy; a repeated address only one. The lead gets the acknowledgement.
            Assert.Equal(["marketing@meettomanage.cloud", "sales@meettomanage.cloud"], mail.Sent.Select(m => m.To).Where(t => t.EndsWith("@meettomanage.cloud")).ToArray());
            var ack = Assert.Single(mail.Sent, m => m.To == "priya@x.com");
            Assert.Contains("We got your Meet to Manage demo request", ack.Subject);
            Assert.Contains("Hi Priya,", ack.Body);
            var (_, subject, body) = mail.Sent[0];
            Assert.Contains("Sunrise Abacus", subject);
            Assert.Contains("200 students", body);
            Assert.Contains("Priya &lt;b&gt;", body); // visitor input is HTML-encoded
            Assert.DoesNotContain("Priya <b>", body);

            // A mail failure never loses the lead.
            var failing = new PlatformDemoRequestService(_db.UnitOfWork, _auditLog, new ThrowingEmailSender(), config);
            var saved = await failing.CreateAsync(new CreatePlatformDemoRequestRequest { FullName = "Ravi", WorkEmail = "ravi@x.com", Phone = "9000000004", AcademyName = "Ravi Tuition" });
            Assert.NotNull(await _db.UnitOfWork.Repository<iucs.meettomanage.domain.Entities.Marketing.PlatformDemoRequest>().FirstOrDefaultAsync(r => r.Id == saved.Id));
        }

        [Fact]
        public async Task LeadLifecycle_BookDemo_Recap_AndLost_SendTheRightEmails()
        {
            var mail = new FakeEmailSender();
            var demos = new PlatformDemoRequestService(_db.UnitOfWork, _auditLog, mail);
            var lead = await demos.CreateAsync(new CreatePlatformDemoRequestRequest { FullName = "Kavya Rao", WorkEmail = "kavya@lifecycle.test", Phone = "9000000101", AcademyName = "Kavya Coding Club" });
            Assert.Equal(LeadStage.New, lead.Stage);
            Assert.Contains(mail.Sent, m => m.To == "kavya@lifecycle.test" && m.Subject.Contains("demo request"));

            await Assert.ThrowsAsync<DomainValidationException>(() => demos.SetStageAsync(lead.Id, new SetLeadStageRequest { Stage = LeadStage.DemoBooked }));
            var at = DateTime.UtcNow.AddDays(2);
            var booked = await demos.SetStageAsync(lead.Id, new SetLeadStageRequest { Stage = LeadStage.DemoBooked, DemoAtUtc = at, Note = "Wants fee reminders" });
            Assert.Equal(LeadStage.DemoBooked, booked.Stage);
            Assert.Equal(StoreInquiryStatus.Contacted, booked.Status);
            Assert.NotNull(booked.FirstContactedAtUtc);
            Assert.Contains(mail.Sent, m => m.To == "kavya@lifecycle.test" && m.Subject.StartsWith("Your Meet to Manage demo:"));

            mail.Sent.Clear();
            await demos.SetStageAsync(lead.Id, new SetLeadStageRequest { Stage = LeadStage.DemoDone, RecapNote = "You run 6 coding batches" });
            var recap = Assert.Single(mail.Sent);
            Assert.Contains("/signup?plan=trial", recap.Body);
            Assert.Contains("6 coding batches", recap.Body);
            // Marking the demo done again never sends a second recap.
            await demos.SetStageAsync(lead.Id, new SetLeadStageRequest { Stage = LeadStage.Contacted });
            await demos.SetStageAsync(lead.Id, new SetLeadStageRequest { Stage = LeadStage.DemoDone });
            Assert.Single(mail.Sent);

            await Assert.ThrowsAsync<DomainValidationException>(() => demos.SetStageAsync(lead.Id, new SetLeadStageRequest { Stage = LeadStage.Lost }));
            var lost = await demos.SetStageAsync(lead.Id, new SetLeadStageRequest { Stage = LeadStage.Lost, LostReason = "Chose another tool" });
            Assert.Equal(StoreInquiryStatus.Closed, lost.Status);
            Assert.Equal("Chose another tool", lost.LostReason);

            // The older status control keeps the stage in step.
            var reopened = await demos.UpdateStatusAsync(lead.Id, new UpdatePlatformDemoRequestStatusRequest { Status = StoreInquiryStatus.Converted });
            Assert.Equal(LeadStage.Customer, reopened.Stage);
        }

        [Fact]
        public async Task LeadLifecycle_AutomationsCanBeSwitchedOff()
        {
            var settings = _db.UnitOfWork.Repository<iucs.meettomanage.domain.Entities.Settings.AppSetting>();
            await settings.AddAsync(new() { Id = Guid.NewGuid(), Key = LeadLifecycle.AutoAcknowledge, Value = "false", Category = SettingCategory.General });
            await _db.UnitOfWork.SaveChangesAsync();
            try
            {
                var mail = new FakeEmailSender();
                await new PlatformDemoRequestService(_db.UnitOfWork, _auditLog, mail).CreateAsync(new CreatePlatformDemoRequestRequest { FullName = "Off Switch", WorkEmail = "off@lifecycle.test", Phone = "9000000102", AcademyName = "Quiet Academy" });
                Assert.DoesNotContain(mail.Sent, m => m.To == "off@lifecycle.test");
            }
            finally
            {
                var row = await settings.TrackedQuery().FirstAsync(x => x.Key == LeadLifecycle.AutoAcknowledge);
                settings.Remove(row);
                await _db.UnitOfWork.SaveChangesAsync();
            }
        }

        [Fact]
        public async Task SiteBehaviour_FunnelExitRatesAndTimeOnPage_FeedImprovements()
        {
            var analytics = new MarketingAnalyticsService(_db.UnitOfWork);
            var repo = _db.UnitOfWork.Repository<iucs.meettomanage.domain.Entities.Marketing.MarketingEvent>();
            var start = DateTime.UtcNow.AddHours(-3);
            // Visitor A: home (60s) -> pricing (120s) -> get-started, then leaves.
            // Visitor B: home only. Visitor C: home (30s) -> pricing, leaves.
            var plan = new (string Visitor, string Path, int Second)[]
            {
                ("visitor-behave-a", "/", 0), ("visitor-behave-a", "/pricing", 60), ("visitor-behave-a", "/get-started", 180),
                ("visitor-behave-b", "/", 10),
                ("visitor-behave-c", "/", 20), ("visitor-behave-c", "/pricing", 50),
            };
            var rows = plan.Select(x => new iucs.meettomanage.domain.Entities.Marketing.MarketingEvent
            {
                Id = Guid.NewGuid(), Type = "page_view", Path = x.Path, VisitorId = x.Visitor, Device = "desktop", Country = "IN",
            }).ToList();
            foreach (var row in rows) await repo.AddAsync(row);
            var contentClick = new iucs.meettomanage.domain.Entities.Marketing.MarketingEvent
            {
                Id = Guid.NewGuid(), Type = iucs.meettomanage.domain.Entities.Marketing.MarketingEvent.ContentCtaClicked,
                Path = "/blog/admissions-crm", VisitorId = "visitor-behave-a", Device = "desktop", Country = "IN",
            };
            await repo.AddAsync(contentClick);
            var salesClick = new iucs.meettomanage.domain.Entities.Marketing.MarketingEvent
            {
                Id = Guid.NewGuid(), Type = iucs.meettomanage.domain.Entities.Marketing.MarketingEvent.SalesCtaClicked,
                Path = "/pricing", VisitorId = "visitor-behave-a", Device = "desktop", Country = "IN", Variant = "sales-intent:demo",
            };
            await repo.AddAsync(salesClick);
            await _db.UnitOfWork.SaveChangesAsync();
            for (var i = 0; i < rows.Count; i++) rows[i].CreatedAtUtc = start.AddSeconds(plan[i].Second);
            contentClick.CreatedAtUtc = start.AddSeconds(30);
            salesClick.CreatedAtUtc = start.AddSeconds(120);
            await _db.UnitOfWork.SaveChangesAsync();

            // 2 days, not 1: "1 day" means today in the given time zone (UTC here), and visits seeded
            // 3 hours ago fall on yesterday between 00:00 and 03:00 UTC, which made this fail every morning in India.
            var b = await analytics.GetSiteBehaviourAsync(2, 0, "IN");

            Assert.Equal(3, b.Visitors);
            Assert.Equal(3, b.Visits);
            Assert.Equal(1, b.SinglePageVisits);
            Assert.Equal([3, 0, 1, 2, 1, 1, 0, 0, 0, 0], b.Funnel.Select(f => f.Visitors).ToArray());
            var home = Assert.Single(b.Pages, p => p.Path == "/");
            Assert.Equal(45, home.AvgSeconds);          // (60 + 30) / 2; B's lone view is not timed
            Assert.Equal(33.3, home.ExitRate);          // 1 of 3 home views ended a visit
            var pricing = Assert.Single(b.Pages, p => p.Path == "/pricing");
            Assert.Equal(120, pricing.AvgSeconds);
            Assert.Equal(50, pricing.ExitRate);

            var assistant = new iucs.meettomanage.api.Services.HetznerSalesAssistant(
                new NoHttpClientFactory(), new PlatformDemoRequestService(_db.UnitOfWork, _auditLog),
                Microsoft.Extensions.Options.Options.Create(new iucs.meettomanage.application.Common.Options.HetznerAiOptions()),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<iucs.meettomanage.api.Services.HetznerSalesAssistant>.Instance);
            var tips = await assistant.SuggestSiteImprovementsAsync(b);
            Assert.False(tips.AiPowered);
            // Under 20 visitors the assistant refuses to rank page changes and asks for more traffic first.
            Assert.Contains(tips.Improvements, t => t.Page == "Analytics" && t.Impact == "Low");
            Assert.DoesNotContain(tips.Improvements, t => t.Impact == "High");
        }

        [Fact]
        public void SalesAssistant_QuotesTheLivePlans_NotPerStudentPricing()
        {
            var basic = new iucs.meettomanage.domain.Entities.Saas.Plan { Code = "basic", Name = "Basic" };
            basic.Prices.Add(new() { BillingInterval = iucs.meettomanage.domain.Entities.Saas.BillingInterval.Month, Amount = 999m });
            basic.Prices.Add(new() { BillingInterval = iucs.meettomanage.domain.Entities.Saas.BillingInterval.Year, Amount = 9_990m });
            basic.Prices.Add(new() { BillingInterval = iucs.meettomanage.domain.Entities.Saas.BillingInterval.Year, Amount = 7_999m, IsActive = false });
            basic.Entitlements.Add(new() { Key = "max_students", Value = 75 });
            basic.Entitlements.Add(new() { Key = "recording_retention_days", Value = 7 });
            basic.Entitlements.Add(new() { Key = "feature_whatsapp", Value = 0 });
            basic.Entitlements.Add(new() { Key = "feature_payment_gateway", Value = 1 });
            basic.Entitlements.Add(new() { Key = "module_Admission", Value = 0 });
            var free = new iucs.meettomanage.domain.Entities.Saas.Plan { Code = "free", Name = "Free" };
            free.Prices.Add(new() { BillingInterval = iucs.meettomanage.domain.Entities.Saas.BillingInterval.Month, Amount = 0m });
            var unpriced = new iucs.meettomanage.domain.Entities.Saas.Plan { Code = "x", Name = "Hidden" };

            var text = iucs.meettomanage.api.Services.HetznerSalesAssistant.DescribePlans([free, basic, unpriced])!;

            Assert.Contains("- Free: free forever.", text);
            Assert.Contains("- Basic: ₹999/month or ₹9,990/year. Up to 75 active students, recordings kept 7 days. Includes online fee collection. Not included: admissions.", text);
            Assert.DoesNotContain("7,999", text);           // retired price
            Assert.DoesNotContain("WhatsApp", text);        // switched-off feature
            Assert.DoesNotContain("Hidden", text);          // a plan without prices is not quoted
            Assert.Contains("not per student", text);
            Assert.Null(iucs.meettomanage.api.Services.HetznerSalesAssistant.DescribePlans([unpriced]));
            Assert.DoesNotContain("Pay As You Grow", iucs.meettomanage.api.Services.HetznerSalesAssistant.FallbackPricing);
        }

        [Fact]
        public void BlogDraft_IsKeptInTheBlogsOwnFormat()
        {
            var cleaned = iucs.meettomanage.api.Services.HetznerSalesAssistant.CleanDraft(
                "# Big title\r\n\r\n### Step one\n* first\n* second\nSee [our pricing](https://x.y/pricing) today.");
            Assert.Equal("## Big title\n\n## Step one\n- first\n- second\nSee our pricing today.", cleaned);
            Assert.Equal("", iucs.meettomanage.api.Services.HetznerSalesAssistant.CleanDraft("   "));
        }

        [Fact]
        public void LeadJourneyScore_RewardsBuyingIntent_NotPageReloads()
        {
            var lead = new DateTime(2026, 10, 20, 10, 0, 0, DateTimeKind.Utc);
            (string, string, DateTime) View(string path, int dayOffset, int minute = 0) => ("page_view", path, lead.AddDays(dayOffset).AddMinutes(minute));

            var reloader = PlatformDemoRequestService.JourneyScore([View("/", 0), View("/", 0, 1), View("/", 0, 2), View("/", 0, 3), View("/", 0, 4)], lead);
            var shopper = PlatformDemoRequestService.JourneyScore(
                [View("/", -2), View("/pricing", -2, 1), View("/blog/kpis", -1), View("/get-started", 0), ("chat_started", "/pricing", lead), View("/pricing", 1)], lead);

            Assert.True(reloader.Points <= 2);
            Assert.Empty(reloader.Reasons);
            Assert.True(shopper.Points >= 35);
            Assert.Contains("Looked at pricing", shopper.Reasons);
            Assert.Contains("Came back on 3 other days", shopper.Reasons); // 4 different days in all
            Assert.Contains("Used the website chat", shopper.Reasons);
            Assert.Contains("Returned to the site after requesting a demo", shopper.Reasons);
            Assert.True(PlatformDemoRequestService.JourneyScore(Enumerable.Range(0, 30).Select(i => View("/pricing", -i)), lead).Points <= 40);
        }

        [Fact]
        public async Task MarketingVisitorDetail_SplitsVisitsAndLinksChatsAndLeads()
        {
            var analytics = new MarketingAnalyticsService(_db.UnitOfWork);
            var repo = _db.UnitOfWork.Repository<iucs.meettomanage.domain.Entities.Marketing.MarketingEvent>();
            var start = DateTime.UtcNow.AddDays(-2);
            var rows = new[]
            {
                (Min: 0, Type: "page_view", Path: "/", Source: "google.com"),
                (Min: 2, Type: "page_view", Path: "/blog/kpis", Source: (string?)null),
                (Min: 5, Type: "chat_started", Path: "/blog/kpis", Source: null),
                (Min: 6 * 60, Type: "page_view", Path: "/pricing", Source: null), // 6 hours later: a second visit
            }.Select(r => new iucs.meettomanage.domain.Entities.Marketing.MarketingEvent
            {
                Id = Guid.NewGuid(), Type = r.Type, Path = r.Path, VisitorId = "visitor-detail-1234", Source = r.Source, Device = "mobile", Country = "IN",
            }).ToList();
            foreach (var row in rows) await repo.AddAsync(row);
            await _db.UnitOfWork.SaveChangesAsync();
            int[] minutes = [0, 2, 5, 6 * 60];
            for (var i = 0; i < rows.Count; i++) rows[i].CreatedAtUtc = start.AddMinutes(minutes[i]);
            await _db.UnitOfWork.SaveChangesAsync();
            await new PlatformDemoRequestService(_db.UnitOfWork, _auditLog).CreateAsync(new CreatePlatformDemoRequestRequest { FullName = "Meena", WorkEmail = "m@x.com", Phone = "9000000011", AcademyName = "Meena Phonics", VisitorId = "visitor-detail-1234" });
            await new MarketingChatLogService(_db.UnitOfWork).RecordTurnAsync("conv-detail-1234", [new SalesChatTurn { Role = "user", Text = "Fees?" }], "Here's how fees work", null, new MarketingLeadAttributionDto { VisitorId = "visitor-detail-1234" });

            var detail = await analytics.GetVisitorDetailAsync("visitor-detail-1234");

            Assert.NotNull(detail);
            Assert.Equal(3, detail!.PageViews);
            Assert.Equal(2, detail.Visits.Count);
            var first = detail.Visits[^1]; // newest visit first
            Assert.Equal("google.com", first.Source);
            Assert.Equal(["/", "/blog/kpis"], first.Pages.Select(p => p.Path).ToArray());
            Assert.True(first.StartedChat);
            Assert.Equal("/pricing", Assert.Single(detail.Visits[0].Pages).Path);
            Assert.Equal("Meena", Assert.Single(detail.DemoRequests).FullName);
            Assert.Equal("Fees?", Assert.Single(detail.Chats).FirstMessage);
            Assert.Null(await analytics.GetVisitorDetailAsync("visitor-unknown-0000"));

            // Without an AI key the visitor read falls back to rules over the same signals.
            var assistant = new iucs.meettomanage.api.Services.HetznerSalesAssistant(
                new NoHttpClientFactory(), new PlatformDemoRequestService(_db.UnitOfWork, _auditLog),
                Microsoft.Extensions.Options.Options.Create(new iucs.meettomanage.application.Common.Options.HetznerAiOptions()),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<iucs.meettomanage.api.Services.HetznerSalesAssistant>.Instance);
            var insight = await assistant.AnalyzeVisitorAsync(detail);
            Assert.False(insight.AiPowered);
            Assert.Equal("Hot", insight.Intent); // requested a demo
            Assert.Contains("Pricing", insight.Interests);
            Assert.NotEmpty(insight.NextActions);
        }

        private sealed class NoHttpClientFactory : System.Net.Http.IHttpClientFactory
        {
            public System.Net.Http.HttpClient CreateClient(string name) => throw new InvalidOperationException("No HTTP in tests.");
        }

        [Fact]
        public async Task MarketingContentPerformance_RanksPostsByWhatReadersDidNext()
        {
            var analytics = new MarketingAnalyticsService(_db.UnitOfWork);
            const string ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/130.0";
            Task Track(string visitor, string type, string path) => analytics.TrackAsync(new TrackMarketingEventRequest { Type = type, Path = path, VisitorId = visitor }, ua);
            Task View(string visitor, string path) => Track(visitor, "page_view", path);
            await View("visitor-content-1", "/blog/kpis");
            await View("visitor-content-1", "/pricing");
            await View("visitor-content-1", "/get-started");
            await Track("visitor-content-1", "form_started", "/get-started");
            await Track("visitor-content-1", "form_submit_attempted", "/get-started");
            await Track("visitor-content-1", "form_submitted", "/get-started");
            var demoService = new PlatformDemoRequestService(_db.UnitOfWork, _auditLog);
            var savedThenDeleted = await demoService.CreateAsync(new CreatePlatformDemoRequestRequest
            {
                FullName = "Content Reader", WorkEmail = "reader@x.com", Phone = "9000000012",
                AcademyName = "Reader Academy", VisitorId = "visitor-content-1"
            });
            await View("visitor-content-2", "/blog/kpis");
            await View("visitor-content-3", "/blog/gamification");
            await View("visitor-content-3", "/blog/kpis");
            await View("visitor-content-4", "/blog/old-guide");
            await View("visitor-content-4", "/blog/kpis");
            await View("visitor-content-4", "/pricing");
            await View("visitor-content-5", "/blog/old-guide");
            await View("visitor-content-5", "/blog/kpis");
            await new PlatformDemoRequestService(_db.UnitOfWork, _auditLog).CreateAsync(new CreatePlatformDemoRequestRequest
            {
                FullName = "Explicit Source", WorkEmail = "explicit-source@x.com", Phone = "+91 90000 00013",
                AcademyName = "Source Academy", VisitorId = "visitor-content-5", LandingPath = "/get-started?from=old-guide"
            });
            var deletedLead = await _db.UnitOfWork.Repository<iucs.meettomanage.domain.Entities.Marketing.PlatformDemoRequest>()
                .TrackedQuery().FirstAsync(x => x.Id == savedThenDeleted.Id);
            deletedLead.IsDeleted = true;
            deletedLead.DeletedAtUtc = DateTime.UtcNow;
            await _db.UnitOfWork.SaveChangesAsync(); // CRM deletion must not erase anonymous conversion history.

            var result = await analytics.GetContentPerformanceAsync(7, 330);
            Assert.Equal(5, result.BlogReaders);
            var kpis = result.Posts[0];
            Assert.Equal("/blog/kpis", kpis.Path);
            Assert.Equal(5, kpis.Readers);
            Assert.Equal(2, kpis.WentOn);         // visitors 1 and 4 acted while kpis was last-touch content
            Assert.Equal(2, kpis.ToBuyingPages);
            Assert.Equal(2, kpis.ToPricing);
            Assert.Equal(1, kpis.ToDemoPage);
            Assert.Equal(1, kpis.FormStarted);
            Assert.Equal(1, kpis.FormSubmitted);
            Assert.Equal(1, kpis.BookedDemo);
            var games = Assert.Single(result.Posts, p => p.Path == "/blog/gamification");
            Assert.Equal(1, games.WentOn);
            Assert.Equal(0, games.ToBuyingPages);
            var old = Assert.Single(result.Posts, p => p.Path == "/blog/old-guide");
            Assert.Equal(2, old.Readers);
            Assert.Equal(0, old.ToBuyingPages);   // a later article gets last-touch page credit
            Assert.Equal(1, old.BookedDemo);      // explicit ?from= source wins for the saved lead

            var dashboard = await analytics.GetDashboardAsync(7, 330);
            Assert.Equal(1, dashboard.Totals.FormSubmitAttemptedVisitors);
            Assert.Equal(0, dashboard.Totals.FormSubmitFailedVisitors);
            Assert.Equal(2, dashboard.Totals.DemoRequests);
            Assert.Equal(5, dashboard.ConversionDetail.Visitors);
            Assert.Equal(2, dashboard.ConversionDetail.HighIntentPageVisitors);
            Assert.Equal(2, dashboard.ConversionDetail.PricingVisitors);
            Assert.Equal(1, dashboard.ConversionDetail.DemoPageVisitors);
            Assert.Equal(1, dashboard.ConversionDetail.FormStartedVisitors);
            Assert.Equal(1, dashboard.ConversionDetail.SubmitAttemptedVisitors);
            Assert.Equal(1, dashboard.ConversionDetail.SavedFormLeadVisitors);
            Assert.Equal(2, dashboard.ConversionDetail.TotalSavedLeadVisitors);
            Assert.True(dashboard.TrafficQuality.KnownBotsExcluded);
            Assert.Equal(5, dashboard.TrafficQuality.TotalVisitors);
            Assert.Equal(0, dashboard.TrafficQuality.CampaignVisitors);
            Assert.Equal(5, dashboard.TrafficQuality.DirectVisitors);
            Assert.Equal(4, dashboard.TrafficQuality.EngagedVisitors);
            Assert.Equal(2, dashboard.TrafficQuality.QualifiedProspects);
            Assert.Equal(1, dashboard.TrafficQuality.LowEngagementVisitors);

            // Visitor text sent to the AI never carries contact details.
            Assert.Equal("Call me on [phone] or [email] about fees", MarketingAnalyticsService.RedactContact("Call me on +91 98765 43210 or asha@x.com about fees"));
        }

        [Fact]
        public async Task MarketingInsights_DoNotCelebratePredominantlyLowQualityTraffic()
        {
            var assistant = new iucs.meettomanage.api.Services.HetznerSalesAssistant(
                new NoHttpClientFactory(), new PlatformDemoRequestService(_db.UnitOfWork, _auditLog),
                Microsoft.Extensions.Options.Options.Create(new iucs.meettomanage.application.Common.Options.HetznerAiOptions()),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<iucs.meettomanage.api.Services.HetznerSalesAssistant>.Instance);
            var dashboard = new MarketingDashboardDto
            {
                Days = 1,
                Totals = new MarketingTotalsDto { Visitors = 17, PageViews = 18 },
                Previous = new MarketingTotalsDto { Visitors = 2, PageViews = 2 },
                TrafficQuality = new MarketingTrafficQualityDto
                {
                    TotalVisitors = 17, DirectVisitors = 17, EngagedVisitors = 1,
                    QualifiedProspects = 0, LowEngagementVisitors = 16,
                },
            };

            var insight = await assistant.AnalyzeMarketingAsync(dashboard);

            Assert.False(insight.AiPowered);
            Assert.Contains("17 raw browser identities", insight.Summary);
            Assert.Contains("16 were low-engagement", insight.Summary);
            Assert.Contains("not evidence of meaningful audience growth", insight.Summary);
        }

        [Fact]
        public async Task PlatformDemoRequest_IsValidatedAndRecentRetriesAreIdempotent()
        {
            var invalid = new CreatePlatformDemoRequestRequest { FullName = "Invalid", Phone = "call-me", AcademyName = "Test" };
            var validation = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
            Assert.False(System.ComponentModel.DataAnnotations.Validator.TryValidateObject(invalid, new(invalid), validation, true));
            Assert.Contains(validation, x => x.ErrorMessage!.Contains("valid phone"));

            var service = new PlatformDemoRequestService(_db.UnitOfWork, _auditLog);
            var request = new CreatePlatformDemoRequestRequest
            {
                FullName = "Retry Test", Phone = "+91 98765 40123", AcademyName = "Retry Academy",
                VisitorId = "visitor-idempotent-1234", LandingPath = "/get-started?from=kpis"
            };
            var first = await service.CreateAsync(request);
            var retry = await service.CreateAsync(request);
            Assert.Equal(first.Id, retry.Id);
            Assert.Equal("+919876540123", retry.Phone);
        }

        [Fact]
        public async Task MarketingVisitorJourneys_ShowEachVisitorsPagesInOrder()
        {
            var analytics = new MarketingAnalyticsService(_db.UnitOfWork);
            const string desktop = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/130.0";
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/", VisitorId = "visitor-journey-aaaa", Country = "IN", ReferrerHost = "www.google.com" }, desktop);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/", VisitorId = "visitor-journey-aaaa", Country = "IN" }, desktop);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/pricing", VisitorId = "visitor-journey-aaaa", Country = "IN" }, desktop);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "chat_started", Path = "/pricing", VisitorId = "visitor-journey-aaaa", Country = "IN" }, desktop);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/policy", VisitorId = "visitor-journey-bbbb", Country = "US" }, desktop);
            var demos = new PlatformDemoRequestService(_db.UnitOfWork, _auditLog);
            await demos.CreateAsync(new CreatePlatformDemoRequestRequest { FullName = "J", WorkEmail = "j@x.com", Phone = "9000000009", AcademyName = "J Academy", VisitorId = "visitor-journey-aaaa" });

            var all = await analytics.GetVisitorJourneysAsync(7, 330, 1, 25);
            Assert.Equal(2, all.TotalVisitors);
            Assert.Equal(1, all.SinglePageVisitors);
            var journey = Assert.Single(all.Visitors, v => v.PageViews == 3);
            Assert.Equal(["/", "/", "/pricing"], journey.Pages.Select(p => p.Path).ToArray());
            Assert.Equal("aaaa", journey.Visitor[^4..]);
            Assert.Equal("google.com", journey.Source);
            Assert.True(journey.StartedChat);
            Assert.True(journey.BookedDemo);
            Assert.Equal("/ → /pricing", Assert.Single(all.TopJourneys).Name); // repeats collapsed
            Assert.Equal(24, all.VisitsByHour.Count);
            Assert.Equal(2, all.VisitsByHour.Sum(h => h.Count));

            var us = await analytics.GetVisitorJourneysAsync(7, 330, 1, 25, "us");
            Assert.Equal("/policy", Assert.Single(us.Visitors).Pages[0].Path);
            Assert.Equal(2, us.Countries.Count); // the filter list always shows every country
        }

        [Fact]
        public async Task MarketingAnalytics_CountsVisitorsSourcesAndBookings_AndDropsBots()
        {
            var analytics = new MarketingAnalyticsService(_db.UnitOfWork);
            const string desktop = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/130.0";
            const string phone = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) Mobile/15E148";

            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/", VisitorId = "visitor-aaaa", ReferrerHost = "www.google.com", UtmMedium = "cpc", Country = "in" }, desktop);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/pricing?x=1", VisitorId = "visitor-aaaa" }, desktop);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/blog/five-signs/", VisitorId = "visitor-bbbb", UtmSource = "Instagram", UtmMedium = "social", UtmCampaign = "launch", Country = "US" }, phone);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "chat_started", Path = "/", VisitorId = "visitor-bbbb" }, phone);
            // An analytics start without a persisted transcript must not appear as a viewable chat.
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "chat_started", Path = "/pricing", VisitorId = "visitor-aaaa" }, desktop);
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/", VisitorId = "visitor-cccc" }, "Googlebot/2.1 (+http://www.google.com/bot.html)");
            // Modern scraping services often identify their automation framework without using
            // the word "bot". These must not inflate Direct traffic in the marketing dashboard.
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/privacy", VisitorId = "visitor-playwright" }, "Mozilla/5.0 Playwright/1.57 Chrome/140.0");
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/policy", VisitorId = "visitor-scrapy" }, "Scrapy/2.13 (+https://scrapy.org)");
            await analytics.TrackAsync(new TrackMarketingEventRequest { Type = "page_view", Path = "/<script>", VisitorId = "visitor-dddd" }, desktop);

            await new MarketingChatLogService(_db.UnitOfWork).RecordTurnAsync(
                "analytics-chat-bbbb",
                [new SalesChatTurn { Role = "user", Text = "How much does it cost?" }],
                "Here are the plans.", null,
                new MarketingLeadAttributionDto { VisitorId = "visitor-bbbb", Source = "Instagram", LandingPath = "/" });

            var demos = new PlatformDemoRequestService(_db.UnitOfWork, _auditLog);
            await demos.CreateAsync(new CreatePlatformDemoRequestRequest { FullName = "A", WorkEmail = "a@x.com", Phone = "9000000001", AcademyName = "A Academy", VisitorId = "visitor-aaaa" });
            await demos.CreateAsync(new CreatePlatformDemoRequestRequest
            {
                FullName = "B", WorkEmail = "b@x.com", Phone = "9000000002", AcademyName = "B School",
                Message = "Booked by the website chat assistant. Notes: 200 students", VisitorId = "visitor-bbbb",
            });
            // CRM imports/manual additions are prospects, not website demo conversions.
            await demos.CreateAsync(new CreatePlatformDemoRequestRequest { FullName = "Imported", WorkEmail = "imported@x.com", Phone = "9000000003", AcademyName = "Imported Academy", Source = "spreadsheet_import" });

            var dashboard = await analytics.GetDashboardAsync(30, 330);

            // Custom from–to range: today (IST) holds everything; an earlier range holds nothing,
            // a reversed range is swapped, and a future end date is capped at today.
            var todayIst = DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
            var todayOnly = await analytics.GetDashboardAsync(30, 330, default, todayIst, todayIst);
            Assert.Equal(3, todayOnly.Totals.PageViews);
            Assert.Single(todayOnly.Daily);
            var lastWeek = await analytics.GetDashboardAsync(30, 330, default, todayIst.AddDays(-1), todayIst.AddDays(-7));
            Assert.Equal(0, lastWeek.Totals.PageViews);
            Assert.Equal(7, lastWeek.Days);
            Assert.Equal(todayIst.AddDays(-1).ToString("yyyy-MM-dd"), lastWeek.EndDate);
            var future = await analytics.GetDashboardAsync(30, 330, default, todayIst.AddDays(-2), todayIst.AddDays(30));
            Assert.Equal(todayIst.ToString("yyyy-MM-dd"), future.EndDate);
            Assert.Equal(3, future.Days);

            Assert.Equal(3, dashboard.Totals.PageViews);
            Assert.Equal(2, dashboard.Totals.Visitors);
            Assert.Equal(1, dashboard.Totals.ChatsStarted);
            Assert.Equal(2, dashboard.Totals.DemoRequests);
            Assert.Equal(1, dashboard.Daily.Sum(d => d.ChatsStarted));
            Assert.Equal(2, dashboard.Daily.Sum(d => d.DemoRequests));
            Assert.Equal(1, dashboard.Totals.ChatsStarted);
            Assert.Equal(2, dashboard.Totals.DemoRequests);
            Assert.Equal(1, dashboard.Totals.ChatBookings);
            Assert.Equal(100, dashboard.Totals.ConversionRate);
            Assert.Equal(1.5, dashboard.Totals.PagesPerVisitor);
            Assert.Equal(50, dashboard.Totals.ChatStartRate);
            Assert.Equal(0, dashboard.Totals.DemoPipelineConversionRate);
            Assert.False(string.IsNullOrWhiteSpace(dashboard.StartDate));
            Assert.False(string.IsNullOrWhiteSpace(dashboard.EndDate));
            Assert.Equal(30, dashboard.Daily.Count);
            Assert.Equal(3, dashboard.Daily.Sum(d => d.PageViews));
            Assert.Contains(dashboard.TopPages, p => p.Name == "/pricing");
            Assert.Contains(dashboard.TopBlogPosts, p => p.Name == "/blog/five-signs" && p.Count == 1);
            Assert.Contains(dashboard.Sources, s => s.Name == "Google" && s.Count == 1);
            Assert.Contains(dashboard.Sources, s => s.Name == "Instagram" && s.Count == 1);
            Assert.Contains(dashboard.Campaigns, c => c.Name == "launch");
            Assert.Contains(dashboard.Mediums, m => m.Name == "cpc" && m.Count == 1);
            Assert.Contains(dashboard.Mediums, m => m.Name == "social" && m.Count == 1);
            Assert.Contains(dashboard.Countries, c => c.Name == "IN" && c.Count == 1);
            Assert.Contains(dashboard.Countries, c => c.Name == "US" && c.Count == 1);
            Assert.Contains(dashboard.Devices, d => d.Name == "mobile" && d.Count == 1);
            Assert.Contains(dashboard.Devices, d => d.Name == "desktop" && d.Count == 1);
        }

        public void Dispose() => _db.Dispose();
    }
}
