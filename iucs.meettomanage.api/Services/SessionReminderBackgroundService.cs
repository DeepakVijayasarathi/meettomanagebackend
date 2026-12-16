using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Helper;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Admission;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// Email reminders and alerts around class time. Runs every 10 minutes; each cycle
    /// reminds for sessions starting inside the next 10-minute-wide window one hour out
    /// (stateless de-duplication: a session falls into exactly one window), and raises
    /// delayed-session alerts for classes that never started.
    /// </summary>
    public class SessionReminderBackgroundService : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan ReminderLead = TimeSpan.FromHours(1);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SessionReminderBackgroundService> _logger;

        public SessionReminderBackgroundService(
            IServiceScopeFactory scopeFactory,
            ILogger<SessionReminderBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunCycleAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Session reminder cycle failed; retrying next interval.");
                }

                await Task.Delay(Interval, stoppingToken);
            }
        }

        private async Task RunCycleAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
            var emailTemplates = scope.ServiceProvider.GetRequiredService<IEmailTemplateService>();
            var emailSender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
            var sessionService = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

            var now = DateTime.UtcNow;

            try
            {
                await SendStartingSoonAsync(unitOfWork, notifications, now, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Starting-soon reminders failed; continuing with the hourly ones.");
            }

            // One-hour reminders: sessions starting in [lead, lead + interval)
            var windowStart = now.Add(ReminderLead);
            var windowEnd = windowStart.Add(Interval);
            var upcoming = await unitOfWork.Repository<ClassSession>().Query()
                .Include(s => s.TeacherProfile).ThenInclude(t => t.User)
                .Where(s => (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.CarriedForward)
                            && s.ScheduledStartAtUtc >= windowStart
                            && s.ScheduledStartAtUtc < windowEnd)
                .ToListAsync(cancellationToken);

            // Reported live: parents saw a class as cancelled yet got "your class starts in one
            // hour". A class whose teacher has leave still awaiting review is about to be
            // cancelled, so no reminder goes out for it (approval cancels it; if rejected, it runs).
            // Approved leave counts too: approval cancels the sessions that existed at the time, but
            // a session created inside an approved window afterwards (schedule extended/adjusted,
            // make-up or carry-forward landing there) is still Scheduled while its teacher is away.
            if (upcoming.Count > 0)
            {
                var pendingLeaves = await unitOfWork.Repository<LeaveRequest>().Query()
                    .Where(l => l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved)
                    .Select(l => new { l.TeacherProfileId, l.IsClassWise, l.StartAtUtc, l.EndAtUtc, SessionIds = l.Sessions.Select(x => x.ClassSessionId).ToList() })
                    .ToListAsync(cancellationToken);
                if (pendingLeaves.Count > 0)
                {
                    upcoming = upcoming
                        .Where(s => !pendingLeaves.Any(l => l.IsClassWise
                            ? l.SessionIds.Contains(s.Id)
                            : l.TeacherProfileId == s.TeacherProfileId && l.StartAtUtc < s.ScheduledEndAtUtc && l.EndAtUtc > s.ScheduledStartAtUtc))
                        .ToList();
                }
            }

            var demoBookingsBySessionId = new Dictionary<Guid, DemoBooking>();
            var parentUsersByBatchId = new Dictionary<Guid, List<User>>();
            // Parents whose every child in the class is marked absent (they cancelled a group class
            // for their child, so their portal shows it as cancelled) get no reminder for it.
            var absentParentsBySessionId = new Dictionary<Guid, HashSet<Guid>>();
            if (upcoming.Count > 0)
            {
                // Both recipient lookups are resolved for the whole window up front. Done
                // inside the loop they cost one query per session, so a busy hour's reminder
                // fan-out scaled its round trips with the number of classes starting at once.
                var demoSessionIds = upcoming.Where(s => s.BatchId is null).Select(s => s.Id).ToList();
                if (demoSessionIds.Count > 0)
                {
                    demoBookingsBySessionId = await unitOfWork.Repository<DemoBooking>().Query()
                        .Where(b => b.ClassSessionId != null && demoSessionIds.Contains(b.ClassSessionId.Value))
                        .ToDictionaryAsync(b => b.ClassSessionId!.Value, cancellationToken);
                }

                var batchIds = upcoming.Where(s => s.BatchId is not null)
                    .Select(s => s.BatchId!.Value).Distinct().ToList();
                if (batchIds.Count > 0)
                {
                    var enrolments = await unitOfWork.Repository<BatchEnrollment>().Query()
                        .Where(e => batchIds.Contains(e.BatchId) && e.Status == EnrollmentStatus.Active)
                        .Select(e => new { e.BatchId, e.ChildId, User = e.Child.ParentProfile.User })
                        .ToListAsync(cancellationToken);
                    parentUsersByBatchId = enrolments
                        .GroupBy(e => e.BatchId)
                        .ToDictionary(
                            g => g.Key,
                            g => g.Select(e => e.User).DistinctBy(u => u.Id).ToList());

                    var batchSessionIds = upcoming.Where(s => s.BatchId is not null).Select(s => s.Id).ToList();
                    var absent = (await unitOfWork.Repository<SessionAttendance>().Query()
                            .Where(a => batchSessionIds.Contains(a.ClassSessionId) && a.ChildId != null && a.Status == AttendanceStatus.Absent)
                            .Select(a => new { a.ClassSessionId, ChildId = a.ChildId!.Value })
                            .ToListAsync(cancellationToken))
                        .ToLookup(a => a.ClassSessionId, a => a.ChildId);
                    foreach (var session in upcoming.Where(s => s.BatchId is not null && absent.Contains(s.Id)))
                    {
                        var absentChildren = absent[session.Id].ToHashSet();
                        var absentParents = enrolments
                            .Where(e => e.BatchId == session.BatchId)
                            .GroupBy(e => e.User.Id)
                            .Where(g => g.All(e => absentChildren.Contains(e.ChildId)))
                            .Select(g => g.Key)
                            .ToHashSet();
                        if (absentParents.Count > 0)
                        {
                            absentParentsBySessionId[session.Id] = absentParents;
                        }
                    }
                }
            }

            var failedReminderCount = 0;
            foreach (var session in upcoming)
            {
                // The reminder window is stateless de-duplication: each session falls into
                // exactly one 10-minute window, and the next cycle has moved past it. So an
                // exception here does not just delay the remaining sessions' reminders, it
                // loses them permanently — hence per-session isolation rather than letting
                // one bad recipient abort the batch.
                try
                {
                    // The list above is a snapshot from the start of this cycle; re-check the live
                    // status so a class cancelled in the meantime (teacher leave approved, parent
                    // cancelled, rescheduled) never still gets its "starts in one hour" email.
                    var liveStatus = await unitOfWork.Repository<ClassSession>().Query()
                        .Where(s => s.Id == session.Id)
                        .Select(s => (SessionStatus?)s.Status)
                        .FirstOrDefaultAsync(cancellationToken);
                    if (liveStatus is not (SessionStatus.Scheduled or SessionStatus.CarriedForward))
                    {
                        continue;
                    }

                    await SendRemindersForSessionAsync(
                        session, demoBookingsBySessionId, parentUsersByBatchId, absentParentsBySessionId.GetValueOrDefault(session.Id),
                        notifications, emailTemplates, emailSender, sessionService, configuration, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failedReminderCount++;
                    _logger.LogWarning(
                        ex, "Session reminder failed for session {SessionId}; continuing with the rest of the window.",
                        session.Id);
                }
            }

            // Delayed-session alerts: still Scheduled although the start fell in the last window
            var delayed = await unitOfWork.Repository<ClassSession>().Query()
                .Include(s => s.TeacherProfile).ThenInclude(t => t.User)
                .Where(s => s.Status == SessionStatus.Scheduled
                            && s.ActualStartAtUtc == null
                            && s.ScheduledStartAtUtc < now.Subtract(Interval)
                            && s.ScheduledStartAtUtc >= now.Subtract(Interval + Interval))
                .ToListAsync(cancellationToken);

            if (delayed.Count > 0)
            {
                var admins = await unitOfWork.Repository<User>().Query()
                    .Where(u => u.Role == UserRole.Admin && u.Status == UserStatus.Active)
                    .ToListAsync(cancellationToken);
                foreach (var session in delayed)
                {
                    foreach (var admin in admins)
                    {
                        try
                        {
                            await notifications.SendTemplatedEmailAsync(
                                admin.Id, admin.Email, NotificationType.DelayedSessionAlert,
                                "delayed-session-alert",
                                new Dictionary<string, string>
                                {
                                    ["StartLocal"] = FormatLocal(session.ScheduledStartAtUtc, admin.TimeZoneId),
                                    ["TeacherName"] = $"{session.TeacherProfile.User.FirstName} {session.TeacherProfile.User.LastName}".Trim(),
                                },
                                cancellationToken);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogWarning(
                                ex, "Delayed-session alert failed for session {SessionId} to {AdminId}; continuing.",
                                session.Id, admin.Id);
                        }
                    }
                }
            }

            if (upcoming.Count > 0 || delayed.Count > 0)
            {
                _logger.LogInformation(
                    "Reminders: {ReminderCount} session reminder group(s) ({FailedCount} failed), {DelayedCount} delayed alert(s).",
                    upcoming.Count, failedReminderCount, delayed.Count);
            }
        }

        private const string StartingSoonSubject = application.Common.PushPreferences.StartingSoonSubject;

        /// <summary>Bell + push (no email) about ten minutes before a batch class, to its teacher and the parents of attending children.</summary>
        private async Task SendStartingSoonAsync(IUnitOfWork unitOfWork, INotificationService notifications, DateTime now, CancellationToken ct)
        {
            var from = now.AddMinutes(5);
            var to = from.Add(Interval);
            var sessions = await unitOfWork.Repository<ClassSession>().Query()
                .Include(s => s.TeacherProfile).ThenInclude(t => t.User)
                .Where(s => (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.CarriedForward)
                            && s.BatchId != null && s.ScheduledStartAtUtc >= from && s.ScheduledStartAtUtc < to)
                .ToListAsync(ct);
            foreach (var session in sessions)
            {
                // Same rule as the hourly reminder: a class whose teacher has leave pending or approved is not running.
                var onLeave = await unitOfWork.Repository<LeaveRequest>().Query()
                    .AnyAsync(l => (l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved)
                        && (l.IsClassWise
                            ? l.Sessions.Any(x => x.ClassSessionId == session.Id)
                            : l.TeacherProfileId == session.TeacherProfileId && l.StartAtUtc < session.ScheduledEndAtUtc && l.EndAtUtc > session.ScheduledStartAtUtc), ct);
                if (onLeave) continue;

                var enrolled = await unitOfWork.Repository<BatchEnrollment>().Query()
                    .Where(e => e.BatchId == session.BatchId && e.Status == EnrollmentStatus.Active)
                    .Select(e => new { e.ChildId, UserId = e.Child.ParentProfile.User.Id })
                    .ToListAsync(ct);
                var absent = (await unitOfWork.Repository<SessionAttendance>().Query()
                        .Where(a => a.ClassSessionId == session.Id && a.ChildId != null && a.Status == AttendanceStatus.Absent)
                        .Select(a => a.ChildId!.Value)
                        .ToListAsync(ct)).ToHashSet();
                var recipients = enrolled.Where(e => !absent.Contains(e.ChildId)).Select(e => e.UserId)
                    .Append(session.TeacherProfile.User.Id).Distinct().ToList();

                // A restart inside the window must not send it twice.
                var already = await unitOfWork.Repository<Notification>().Query()
                    .Where(n => n.TargetId == session.Id && n.Subject == StartingSoonSubject)
                    .Select(n => n.RecipientUserId)
                    .ToListAsync(ct);
                foreach (var userId in recipients.Except(already))
                {
                    await notifications.NotifyInAppAsync(userId, NotificationType.SessionReminder, StartingSoonSubject,
                        "Your class starts in about 10 minutes. Tap to join.", NotificationTargets.Class, session.Id, ct);
                }
            }
        }

        private static async Task SendRemindersForSessionAsync(
            ClassSession session,
            Dictionary<Guid, DemoBooking> demoBookingsBySessionId,
            Dictionary<Guid, List<User>> parentUsersByBatchId,
            HashSet<Guid>? absentParentIds,
            INotificationService notifications,
            IEmailTemplateService emailTemplates,
            IEmailSender emailSender,
            ISessionService sessionService,
            IConfiguration configuration,
            CancellationToken cancellationToken)
        {
            var teacherUser = session.TeacherProfile.User;
            await notifications.SendTemplatedEmailAsync(
                teacherUser.Id, teacherUser.Email, NotificationType.SessionReminder,
                "session-reminder-teacher",
                new Dictionary<string, string>
                {
                    ["TeacherFirstName"] = teacherUser.FirstName,
                    ["SessionType"] = session.Type.ToString(),
                    ["StartLocal"] = FormatLocal(session.ScheduledStartAtUtc, teacherUser.TimeZoneId),
                },
                cancellationToken);

            // 2026-09-15 fix: this used to build a bare Jitsi link (JitsiLinkBuilder.BuildJoinUrl)
            // for every parent recipient — same "no Whiteboard/Slides, the interactive layer only
            // ever renders over an authenticated ClassroomHub connection" gap already fixed for
            // the demo confirmation email and the RM/Admin/Coordinator "Copy Guest Link" feature
            // (see DemoBookingService.ResolveLiveJoinUrlAsync's own doc comment). A batch parent
            // already has a real login, so their reminder link goes straight at the authenticated
            // in-app classroom (mirrors BuildTeacherDemoAppJoinUrl's own reasoning) rather than
            // needing a token-carrying bridge at all; a demo lead still has no account, so theirs
            // routes through the same Guest Link bridge the confirmation email now uses.
            var frontendBaseUrl = (configuration["Frontend:BaseUrl"] ?? "http://localhost:5173").TrimEnd('/');

            if (session.BatchId is null)
            {
                // Demo sessions have no batch — the lead is tracked via DemoBooking.ParentEmail,
                // which may not correspond to a real account yet, so this bypasses the
                // user-bound notification log the same way the initial confirmation email does.
                demoBookingsBySessionId.TryGetValue(session.Id, out var demoBooking);
                if (demoBooking is not null)
                {
                    var guestLink = await sessionService.CreateGuestLinkForParticipantAsync(
                        session.Id, demoBooking.ParentName, demoBooking.ParentEmail, cancellationToken);
                    var (subject, body) = await emailTemplates.RenderAsync(
                        "session-reminder-parent",
                        new Dictionary<string, string>
                        {
                            ["StartLocal"] = FormatLocal(session.ScheduledStartAtUtc, "Asia/Kolkata"),
                            ["JoinUrl"] = $"{frontendBaseUrl}/guest-join?token={Uri.EscapeDataString(guestLink.Token)}",
                        },
                        cancellationToken);
                    await emailSender.SendAsync(demoBooking.ParentEmail, subject, body, cancellationToken);
                }

                return;
            }

            if (!parentUsersByBatchId.TryGetValue(session.BatchId.Value, out var parentUsers))
            {
                return;
            }

            var appJoinUrl = $"{frontendBaseUrl}/parent/live/{session.Id}";
            foreach (var parent in parentUsers)
            {
                if (absentParentIds is not null && absentParentIds.Contains(parent.Id))
                {
                    continue; // their child is marked absent: the class is cancelled for them
                }

                await notifications.SendTemplatedEmailAsync(
                    parent.Id, parent.Email, NotificationType.SessionReminder,
                    "session-reminder-parent",
                    new Dictionary<string, string>
                    {
                        ["StartLocal"] = FormatLocal(session.ScheduledStartAtUtc, parent.TimeZoneId),
                        ["JoinUrl"] = appJoinUrl,
                    },
                    cancellationToken);
            }
        }

        /// <summary>Multi-timezone support: renders a UTC instant in the recipient's own zone.</summary>
        private static string FormatLocal(DateTime utc, string timeZoneId) => DateTimeDisplay.ToLocal(utc, timeZoneId);
    }
}
