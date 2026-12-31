using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Common;
using iucs.meettomanage.application.Dto.Sessions;
using iucs.meettomanage.application.Helper;
using iucs.meettomanage.application.Mappings;
using iucs.meettomanage.domain.Common;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Admission;
using iucs.meettomanage.domain.Entities.Billing;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public class SessionService : ISessionService
    {
        /// <summary>How many times an unresolved no-show is allowed to silently reschedule
        /// itself one week later before the chain stops and a human gets asked to look at it
        /// instead — see MarkNoShowCoreAsync's own comment for the incident that motivated this.</summary>
        private const int MaxAutoCarryForwards = 3;
        // A class marked Completed (e.g. the teacher's own End Class) hard-blocked every rejoin
        // attempt from that instant on, even a teacher or student who disconnected seconds earlier
        // and was simply trying to get back in -- confirmed live as "marks as completed and cannot
        // rejoin." A short grace window after the real completion moment (ActualEndAtUtc) covers
        // that without reopening an old, genuinely-over class to rejoining indefinitely.
        private static readonly TimeSpan RejoinGraceAfterCompleted = TimeSpan.FromMinutes(10);

        /// <summary>How long after its scheduled end a teacher can still join her own class (matches the join button's grace).</summary>
        private static readonly TimeSpan TeacherLateJoinGrace = TimeSpan.FromHours(3);

        private static readonly SessionStatus[] TerminalStatuses =
        [
            SessionStatus.Completed,
            SessionStatus.Cancelled,
            SessionStatus.Rescheduled,
            SessionStatus.TeacherNoShow,
            SessionStatus.StudentNoShow,
        ];

        private readonly IUnitOfWork _unitOfWork;
        private readonly IAuditLogService _auditLog;
        private readonly IPayoutService _payoutService;
        private readonly INotificationService _notificationService;
        private readonly ICurrentUserService _currentUser;
        private readonly IJitsiTokenService _jitsiTokenService;
        private readonly IClassSessionEventLogService _eventLog;
        private readonly ITokenService _tokenService;
        private readonly IDirectUploadStorage? _directUploads;
        private readonly IClassroomPresenceTracker _presenceTracker;

        public SessionService(
            IUnitOfWork unitOfWork,
            IAuditLogService auditLog,
            IPayoutService payoutService,
            INotificationService notificationService,
            ICurrentUserService currentUser,
            IJitsiTokenService jitsiTokenService,
            IClassSessionEventLogService eventLog,
            ITokenService tokenService,
            IClassroomPresenceTracker presenceTracker,
            IDirectUploadStorage? directUploads = null)
        {
            _directUploads = directUploads;
            _unitOfWork = unitOfWork;
            _auditLog = auditLog;
            _payoutService = payoutService;
            _notificationService = notificationService;
            _currentUser = currentUser;
            _jitsiTokenService = jitsiTokenService;
            _eventLog = eventLog;
            _tokenService = tokenService;
            _presenceTracker = presenceTracker;
        }

        public async Task<IReadOnlyList<ClassSessionDto>> ListAsync(
            DateTime fromUtc,
            DateTime toUtc,
            Guid? teacherProfileId,
            Guid? batchId,
            CancellationToken cancellationToken = default)
        {
            var query = BaseQuery()
                .Where(s => s.ScheduledStartAtUtc < toUtc && s.ScheduledEndAtUtc > fromUtc)
                .Where(SessionVisibility.IsShownInSchedule);

            if (teacherProfileId.HasValue)
            {
                query = query.Where(s => s.TeacherProfileId == teacherProfileId.Value);
            }

            if (batchId.HasValue)
            {
                query = query.Where(s => s.BatchId == batchId.Value);
            }

            // Demos are account-specific (DemoOwnershipScope): an Admission Counselor or RM sees
            // only the demos they scheduled on Sessions/Calendar/dashboards too, not just on the
            // demo list — regular classes stay visible to the whole team. A demo's owner is whoever
            // booked it (DemoBooking.CreatedBy), or whoever scheduled the bare demo session.
            if (await DemoOwnershipScope.GetAsync(_unitOfWork, _currentUser.UserId, cancellationToken) is { } owner)
            {
                var bookings = _unitOfWork.Repository<DemoBooking>().Query();
                query = query.Where(s => s.Type != SessionType.Demo
                    || bookings.Any(b => b.ClassSessionId == s.Id && b.CreatedBy == owner)
                    || (!bookings.Any(b => b.ClassSessionId == s.Id) && s.CreatedBy == owner));
            }

            var sessions = await query.OrderBy(s => s.ScheduledStartAtUtc).ToListAsync(cancellationToken);
            var activeRecordings = await SessionRecordingLookup.ActiveRecordingsBySessionAsync(
                _unitOfWork, sessions.Select(s => s.Id), cancellationToken);
            var dtos = sessions
                .Select(s => s.ToDto(activeRecordings.GetValueOrDefault(s.Id), activeRecordings.ContainsKey(s.Id)))
                .ToList();
            await FillStudentNamesAsync(dtos, cancellationToken);
            return dtos;
        }

        /// <summary>
        /// Staff calendars showed "No students assigned" for every class (reported live by a
        /// coordinator): ChildIds is parent-portal-only, and staff screens had no names at all.
        /// Batch classes get their active students; demos get the booked child (and any extra
        /// children invited), also exposed as DemoChildName.
        /// </summary>
        private async Task FillStudentNamesAsync(List<ClassSessionDto> dtos, CancellationToken cancellationToken)
        {
            if (dtos.Count == 0)
            {
                return;
            }

            var batchIds = dtos.Where(d => d.BatchId.HasValue).Select(d => d.BatchId!.Value).Distinct().ToList();
            var batchStudents = batchIds.Count == 0
                ? []
                : await _unitOfWork.Repository<BatchEnrollment>().Query()
                    .Where(e => batchIds.Contains(e.BatchId) && e.Status == EnrollmentStatus.Active)
                    .Select(e => new { e.BatchId, e.Child.FirstName, e.Child.LastName, ParentTimeZone = e.Child.ParentProfile.User.TimeZoneId })
                    .ToListAsync(cancellationToken);
            var namesByBatch = batchStudents
                .GroupBy(e => e.BatchId)
                .ToDictionary(g => g.Key, g => g.Select(e => $"{e.FirstName} {e.LastName}".Trim()).OrderBy(n => n).ToList());
            // Reported live: staff schedule in India time, and an early-morning IST slot is the
            // previous evening for a family in the Americas -- the parent saw classes on different
            // days than agreed and staff couldn't see it. Staff views show the family's own local
            // day/time from this.
            var zonesByBatch = batchStudents
                .GroupBy(e => e.BatchId)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ParentTimeZone).Where(z => !string.IsNullOrWhiteSpace(z)).Distinct().ToList());
            foreach (var dto in dtos)
            {
                if (dto.BatchId is { } id && zonesByBatch.TryGetValue(id, out var zones))
                {
                    dto.ParentTimeZones = zones;
                }
            }

            var demoIds = dtos.Where(d => d.Type == SessionType.Demo).Select(d => d.Id).ToList();
            var demosBySession = demoIds.Count == 0
                ? new Dictionary<Guid, List<string>>()
                : (await _unitOfWork.Repository<DemoBooking>().Query()
                        .Where(b => b.ClassSessionId != null && demoIds.Contains(b.ClassSessionId.Value))
                        .Select(b => new
                        {
                            SessionId = b.ClassSessionId!.Value,
                            b.ChildName,
                            Extra = b.Participants.Where(p => p.IsChild).Select(p => p.Name).ToList(),
                        })
                        .ToListAsync(cancellationToken))
                    .GroupBy(b => b.SessionId)
                    .ToDictionary(g => g.Key, g => g.SelectMany(b => new[] { b.ChildName }.Concat(b.Extra)).ToList());

            foreach (var dto in dtos)
            {
                if (dto.BatchId is { } batchId && namesByBatch.TryGetValue(batchId, out var names))
                {
                    dto.StudentNames = names;
                }
                else if (demosBySession.TryGetValue(dto.Id, out var demoNames))
                {
                    dto.StudentNames = demoNames;
                    dto.DemoChildName ??= demoNames.FirstOrDefault();
                }
            }
        }

        public async Task<IReadOnlyList<ClassSessionDto>> ListForTeacherUserAsync(
            Guid userId,
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken cancellationToken = default)
        {
            var teacher = await _unitOfWork.Repository<TeacherProfile>()
                .FirstOrDefaultAsync(t => t.UserId == userId, cancellationToken)
                ?? throw new NotFoundException("No teacher profile is linked to the current account.");

            return await ListAsync(fromUtc, toUtc, teacher.Id, null, cancellationToken);
        }

        public async Task<ClassSessionDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var session = await BaseQuery().FirstOrDefaultAsync(s => s.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            var activeRecordings = await SessionRecordingLookup.ActiveRecordingsBySessionAsync(_unitOfWork, [id], cancellationToken);
            var dto = session.ToDto(activeRecordings.GetValueOrDefault(id), activeRecordings.ContainsKey(id));
            await FillStudentNamesAsync([dto], cancellationToken);
            return dto;
        }

        public async Task<ClassSessionDto> ScheduleAsync(ScheduleSessionRequest request, CancellationToken cancellationToken = default)
        {
            ValidateWindow(request.ScheduledStartAtUtc, request.ScheduledEndAtUtc);
            await EnsureNotHolidayAsync(request.ScheduledStartAtUtc, cancellationToken);

            if (request.Type == SessionType.Regular && request.BatchId is null)
            {
                throw new DomainValidationException("A regular session must belong to a batch.");
            }

            if (request.BatchId.HasValue)
            {
                var batchExists = await _unitOfWork.Repository<Batch>()
                    .ExistsAsync(b => b.Id == request.BatchId.Value, cancellationToken);
                if (!batchExists)
                {
                    throw new NotFoundException(nameof(Batch), request.BatchId.Value);
                }
            }

            var teacherExists = await _unitOfWork.Repository<TeacherProfile>()
                .ExistsAsync(t => t.Id == request.TeacherProfileId, cancellationToken);
            if (!teacherExists)
            {
                throw new NotFoundException(nameof(TeacherProfile), request.TeacherProfileId);
            }

            await EnsureTeacherIsFreeAsync(
                request.TeacherProfileId, request.ScheduledStartAtUtc, request.ScheduledEndAtUtc, cancellationToken);
            await EnsureBatchSlotFreeAsync(request.BatchId, request.ScheduledStartAtUtc, null, cancellationToken);

            // Confirmed live via a client screen recording: a Demo scheduled from this generic
            // Sessions-page dialog (as opposed to Admission's dedicated Demo Booking flow, which
            // already does this — see DemoBookingService.EnsureTeacherMeetingRoomAsync) got a
            // brand-new random room here, unrelated to the teacher's own fixed personal meeting
            // room. The client has since been trained to always share that one stable personal
            // link for a demo (WBS "One teacher -> one fixed demo link"), so whenever a demo was
            // instead scheduled from here, the teacher joined the (correct, freshly-generated)
            // session room while the parent — handed the teacher's personal link, the only link
            // this dialog ever gave anyone a reason to share — landed in a completely different,
            // empty room and sat on Jitsi's own "waiting for a moderator" screen forever, with no
            // knock/notification ever reaching the teacher (she was never in that room to see one).
            // Routing every Demo through the same fixed personal room this teacher already shares
            // for every other demo means whichever screen scheduled it, the link she hands out
            // always points at wherever she's actually going to be.
            var meetingRoomId = request.Type == SessionType.Demo
                ? (await EnsureTeacherMeetingRoomAsync(request.TeacherProfileId, cancellationToken)).User.PersonalMeetingRoomId!
                : $"trn-{Guid.NewGuid():N}";

            var session = new ClassSession
            {
                BatchId = request.BatchId,
                TeacherProfileId = request.TeacherProfileId,
                Type = request.Type,
                ScheduledStartAtUtc = request.ScheduledStartAtUtc,
                ScheduledEndAtUtc = request.ScheduledEndAtUtc,
                MeetingRoomId = meetingRoomId,
            };
            await _unitOfWork.Repository<ClassSession>().AddAsync(session, cancellationToken);
            await _auditLog.StageAsync(AuditAction.Create, nameof(ClassSession), session.Id.ToString(), cancellationToken: cancellationToken);
            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains(
                "ix_class_sessions_batch_id_scheduled_start_at_utc", StringComparison.Ordinal) == true)
            {
                // Backstop for EnsureBatchSlotFreeAsync's check-then-insert race.
                throw new DomainValidationException("This batch already has a session at that date and time.");
            }

            await SendBookingConfirmationAsync(session, cancellationToken);

            return await GetAsync(session.Id, cancellationToken);
        }

        public async Task<ClassSessionDto> RescheduleAsync(
            Guid id,
            RescheduleSessionRequest request,
            CancellationToken cancellationToken = default)
        {
            ValidateWindow(request.ScheduledStartAtUtc, request.ScheduledEndAtUtc);
            // Same rule ScheduleAsync enforces — a reschedule is a new calendar entry too,
            // and was previously the one path that could land a class on a holiday.
            await EnsureNotHolidayAsync(request.ScheduledStartAtUtc, cancellationToken);

            var original = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            // A missed demo is no longer carried forward automatically (see MarkNoShowCoreAsync),
            // so rescheduling it is how the counselor books the new time. Its own no-show status
            // stays as the record of what happened; only the new session is added.
            var missedDemo = original.Type == SessionType.Demo
                && original.Status is SessionStatus.TeacherNoShow or SessionStatus.StudentNoShow;
            if (TerminalStatuses.Contains(original.Status) && !missedDemo)
            {
                throw new DomainValidationException($"A session in status '{original.Status}' cannot be rescheduled.");
            }

            // "Edit session" (WBS Round 2 feedback): a reschedule was time-only before — moving
            // a session to a different teacher or batch meant cancelling and rebooking from
            // scratch, losing the link to the original. Both are optional overrides on top of
            // the same reschedule flow rather than a separate action, since this already creates
            // a fresh linked calendar entry either way (see the comment below).
            var newTeacherId = request.TeacherProfileId ?? original.TeacherProfileId;
            var newBatchId = request.BatchId ?? original.BatchId;

            if (original.Type == SessionType.Regular && newBatchId is null)
            {
                throw new DomainValidationException("A regular session must belong to a batch.");
            }

            if (newBatchId.HasValue && newBatchId != original.BatchId)
            {
                var batchExists = await _unitOfWork.Repository<Batch>()
                    .ExistsAsync(b => b.Id == newBatchId.Value, cancellationToken);
                if (!batchExists)
                {
                    throw new NotFoundException(nameof(Batch), newBatchId.Value);
                }
            }

            if (newTeacherId != original.TeacherProfileId)
            {
                var teacherExists = await _unitOfWork.Repository<TeacherProfile>()
                    .ExistsAsync(t => t.Id == newTeacherId, cancellationToken);
                if (!teacherExists)
                {
                    throw new NotFoundException(nameof(TeacherProfile), newTeacherId);
                }
            }

            // Checked against whichever teacher the session will actually end up with —
            // the original teacher's own free/busy slot is irrelevant once they're being
            // swapped out.
            await EnsureTeacherIsFreeAsync(
                newTeacherId, request.ScheduledStartAtUtc, request.ScheduledEndAtUtc,
                cancellationToken, excludeSessionId: original.Id);
            await EnsureBatchSlotFreeAsync(newBatchId, request.ScheduledStartAtUtc, original.Id, cancellationToken);

            if (!missedDemo)
            {
                original.Status = SessionStatus.Rescheduled;
            }

            // A Demo's room is the assigned teacher's own fixed personal room (see ScheduleAsync
            // and DemoBookingService's own reassignment path), so it has to follow a teacher swap
            // here too — otherwise the parent's already-shared link keeps pointing at the OLD
            // teacher's room while the new teacher joins from her own, and nobody ends up in the
            // same place. A Regular session's room has no such meaning (just a one-off generated
            // id), so it always just carries over unchanged.
            var meetingRoomId = original.Type == SessionType.Demo && newTeacherId != original.TeacherProfileId
                ? (await EnsureTeacherMeetingRoomAsync(newTeacherId, cancellationToken)).User.PersonalMeetingRoomId!
                : original.MeetingRoomId;

            // A reschedule is a new calendar entry linked to the original,
            // so history and colour coding stay traceable.
            var replacement = new ClassSession
            {
                BatchId = newBatchId,
                TeacherProfileId = newTeacherId,
                Type = original.Type,
                ScheduledStartAtUtc = request.ScheduledStartAtUtc,
                ScheduledEndAtUtc = request.ScheduledEndAtUtc,
                MeetingRoomId = meetingRoomId,
                RescheduledFromSessionId = original.Id,
            };
            await _unitOfWork.Repository<ClassSession>().AddAsync(replacement, cancellationToken);

            // Confirmed live: a Demo rescheduled from this generic Sessions-page dialog (as
            // opposed to Admission's own Demo Booking reschedule, which already keeps this in
            // sync) left the DemoBooking's ClassSessionId pointing at `original` — a row that's
            // now terminal (Status.Rescheduled) and never shown as joinable again. The parent
            // side of IsSessionParticipantAsync (and ParentPortalService.GetScheduleAsync's own
            // demo-session filter) both key off THIS field, not the session's own
            // RescheduledFromSessionId chain, so the parent could only ever see/join the stale
            // original — while the teacher, matched directly via TeacherProfileId, correctly
            // joined the new `replacement`. Both landed in the same Jitsi room (MeetingRoomId
            // carries over) so the call itself looked fine, but two different session ids meant
            // two different ClassroomHub groups: neither side's roster or whiteboard ever synced
            // with the other. Following the booking to the new row fixes both at once.
            if (original.Type == SessionType.Demo)
            {
                var demoBooking = await _unitOfWork.Repository<DemoBooking>().TrackedQuery()
                    .FirstOrDefaultAsync(b => b.ClassSessionId == original.Id, cancellationToken);
                if (demoBooking is not null)
                {
                    demoBooking.ClassSessionId = replacement.Id;
                }
            }

            await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), original.Id.ToString(),
                changesJson: $"{{\"rescheduledTo\":\"{replacement.Id}\"}}", cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return await GetAsync(replacement.Id, cancellationToken);
        }

        public async Task<ClassSessionDto> CancelAsync(
            Guid id,
            CancelSessionRequest request,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            if (TerminalStatuses.Contains(session.Status))
            {
                throw new DomainValidationException($"A session in status '{session.Status}' cannot be cancelled.");
            }

            session.Status = SessionStatus.Cancelled;
            session.CancellationReason = CancelledBy.Reason(
                await CancelledBy.DescribeAsync(_unitOfWork, _currentUser.UserId, cancellationToken), request.Reason);

            await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return await GetAsync(session.Id, cancellationToken);
        }

        public async Task<ClassSessionDto> CancelByParentAsync(
            Guid parentUserId,
            Guid sessionId,
            string reason,
            CancellationToken cancellationToken = default)
        {
            reason = reason?.Trim() ?? string.Empty;
            if (reason.Length == 0)
            {
                throw new DomainValidationException("Please tell us why you're cancelling this class.");
            }

            var parent = await _unitOfWork.Repository<User>().Query()
                .FirstOrDefaultAsync(u => u.Id == parentUserId && u.Role == UserRole.Parent, cancellationToken)
                ?? throw new NotFoundException("Parent account not found.");

            var session = await _unitOfWork.Repository<ClassSession>().TrackedQuery()
                .Include(s => s.Batch)
                .Include(s => s.TeacherProfile).ThenInclude(t => t.User)
                .FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            // Someone else's class answers 404 (not 403), so session ids can't be probed.
            if (session.BatchId is not { } batchId)
            {
                throw new NotFoundException(nameof(ClassSession), sessionId);
            }

            var enrolled = await _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => e.BatchId == batchId && e.Status == EnrollmentStatus.Active)
                .Select(e => new { e.ChildId, ParentUserId = e.Child.ParentProfile.UserId, e.Child.FirstName, e.Child.LastName })
                .ToListAsync(cancellationToken);
            var mine = enrolled.Where(e => e.ParentUserId == parentUserId).ToList();
            if (mine.Count == 0)
            {
                throw new NotFoundException(nameof(ClassSession), sessionId);
            }

            if (session.Status is not (SessionStatus.Scheduled or SessionStatus.CarriedForward))
            {
                throw new DomainValidationException("Only an upcoming class can be cancelled.");
            }

            if (session.ScheduledStartAtUtc <= DateTime.UtcNow)
            {
                throw new DomainValidationException("This class has already started, so it can't be cancelled.");
            }

            // Cut-off: cancelling/applying for leave closes a set time before the class (default
            // 60 minutes; Settings -> parent.cancelCutoffMinutes). After it the class stays as
            // scheduled and the parent must contact the centre.
            var cutoffMinutes = await PolicySettings.GetCancelCutoffMinutesAsync(_unitOfWork, cancellationToken);
            if (session.ScheduledStartAtUtc - DateTime.UtcNow < TimeSpan.FromMinutes(cutoffMinutes))
            {
                throw new DomainValidationException(
                    $"Cancellations close {cutoffMinutes} minutes before the class starts, so this class can no longer be cancelled online.");
            }

            // No admin approval: a parent's cancellation takes effect immediately, the mirror of a
            // teacher's cancellation reaching parents automatically.
            var parentName = $"{parent.FirstName} {parent.LastName}".Trim();
            var childNames = string.Join(", ", mine.Select(m => $"{m.FirstName} {m.LastName}".Trim()));
            var teacher = session.TeacherProfile.User;
            string headline;
            string outcome;

            // T&C §7: a group class is cancelled only when every enrolled child has cancelled;
            // a 1:1 (or siblings-only) class is the family's own and is cancelled outright.
            var isGroupClass = enrolled.Any(e => e.ParentUserId != parentUserId);
            var cancelWholeClass = !isGroupClass;
            headline = string.Empty;
            outcome = string.Empty;

            if (isGroupClass)
            {
                // A shared group class: one family can't call it off for everyone else, so their
                // cancellation means "my child won't attend" — marked Absent up front (so the
                // teacher and the attendance record know it's a planned absence) while the class
                // goes ahead for the other students.
                var myChildIds = mine.Select(m => m.ChildId).ToList();
                var existing = await _unitOfWork.Repository<SessionAttendance>().TrackedQuery()
                    .Where(a => a.ClassSessionId == session.Id && a.ChildId != null && myChildIds.Contains(a.ChildId.Value))
                    .ToListAsync(cancellationToken);
                foreach (var childId in myChildIds)
                {
                    var row = existing.FirstOrDefault(a => a.ChildId == childId);
                    if (row is null)
                    {
                        await _unitOfWork.Repository<SessionAttendance>().AddAsync(new SessionAttendance
                        {
                            ClassSessionId = session.Id,
                            ParticipantType = ParticipantType.Student,
                            ChildId = childId,
                            Status = AttendanceStatus.Absent,
                        }, cancellationToken);
                    }
                    else
                    {
                        row.Status = AttendanceStatus.Absent;
                    }
                }

                await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(),
                    changesJson: "{\"parentCancelledAttendance\":true}", cancellationToken: cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                headline = $"{childNames} won't attend";
                outcome = $"{childNames} will not attend this class. It is a group class, so it still goes ahead as scheduled for the other students.";

                // Every enrolled child has now cancelled → nobody is left to teach, so the group
                // class itself is cancelled (and made up) exactly like a 1:1 cancellation.
                var allChildIds = enrolled.Select(e => e.ChildId).Distinct().ToList();
                var absentCount = await _unitOfWork.Repository<SessionAttendance>().Query()
                    .CountAsync(a => a.ClassSessionId == session.Id && a.ChildId != null
                        && allChildIds.Contains(a.ChildId.Value) && a.Status == AttendanceStatus.Absent, cancellationToken);
                cancelWholeClass = absentCount >= allChildIds.Count;
            }

            if (cancelWholeClass)
            {
                // Cancelled outright, with the reason recorded on the class so staff see who
                // cancelled and why. T&C §6: the class is not lost -- a make-up is added at the END
                // of the course (after the batch's last scheduled class), skipping holidays and the
                // batch's other classes.
                session.Status = SessionStatus.Cancelled;
                session.CancellationReason = isGroupClass
                    ? CancelledBy.Reason("every parent in the group", $"last to cancel was {parentName} — {reason}")
                    : CancelledBy.Reason($"{parentName} (Parent)", reason);

                var duration = session.ScheduledEndAtUtc - session.ScheduledStartAtUtc;
                var lastClassStart = await _unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.BatchId == session.BatchId && s.Id != session.Id
                        && (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.CarriedForward))
                    .MaxAsync(s => (DateTime?)s.ScheduledStartAtUtc, cancellationToken);
                // Same weekday/time, one week after whichever is later: this class or the course's
                // last remaining one.
                var anchor = lastClassStart is { } last && last > session.ScheduledStartAtUtc ? last : session.ScheduledStartAtUtc;
                var makeUpStart = await NextAvailableCarryForwardSlotAsync(
                    anchor.AddDays(7), session.BatchId, duration, cancellationToken);
                var makeUp = new ClassSession
                {
                    BatchId = session.BatchId,
                    TeacherProfileId = session.TeacherProfileId,
                    Type = session.Type,
                    Status = SessionStatus.CarriedForward,
                    ScheduledStartAtUtc = makeUpStart,
                    ScheduledEndAtUtc = makeUpStart.Add(duration),
                    MeetingRoomId = session.MeetingRoomId,
                    CarriedForwardFromSessionId = session.Id,
                };
                await _unitOfWork.Repository<ClassSession>().AddAsync(makeUp, cancellationToken);

                await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(),
                    changesJson: "{\"cancelledBy\":\"parent\",\"makeUpSession\":\"" + makeUp.Id + "\"}", cancellationToken: cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                headline = isGroupClass ? "Group class cancelled — every student cancelled" : "Class cancelled by parent";
                outcome = $"The class has been cancelled and a make-up class has been added at the end of the course: {DateTimeDisplay.ToLocalRange(makeUp.ScheduledStartAtUtc, makeUp.ScheduledEndAtUtc, teacher.TimeZoneId)}.";
            }

            try
            {
                await _notificationService.SendTemplatedEmailAsync(
                    teacher.Id, teacher.Email, NotificationType.General, "class-cancelled-by-parent",
                    new Dictionary<string, string>
                    {
                        ["Headline"] = headline,
                        ["TeacherFirstName"] = teacher.FirstName,
                        ["ParentName"] = parentName,
                        ["ChildName"] = childNames,
                        ["ClassName"] = session.Batch?.Name ?? "Class",
                        ["StartLocal"] = DateTimeDisplay.ToLocalRange(session.ScheduledStartAtUtc, session.ScheduledEndAtUtc, teacher.TimeZoneId),
                        ["Reason"] = reason,
                        ["Outcome"] = outcome,
                    },
                    cancellationToken);
            }
            catch (Exception)
            {
                // Best-effort: the cancellation is already saved and shows on the teacher's
                // schedule; a mail failure must not make the parent think it didn't go through.
            }

            return await GetAsync(session.Id, cancellationToken);
        }

        public async Task<ClassSessionDto> CompleteAsync(
            Guid id,
            CompleteSessionRequest? request = null,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            // Completing a class accrues that session's teacher payout, so being *a* teacher
            // is not enough — the caller must be this session's own teacher (or an Admin).
            await EnsureSessionParticipantAsync(session, cancellationToken);

            return await CompleteCoreAsync(session, request?.Summary, null, cancellationToken);
        }

        public async Task<ClassSessionDto> CompleteAbandonedAsync(
            Guid id,
            DateTime teacherLeftAtUtc,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            // The class ended when the teacher left, not when the background job noticed.
            return await CompleteCoreAsync(session, null, teacherLeftAtUtc, cancellationToken);
        }

        /// <summary>
        /// Shared by the teacher/admin "End Class" and the system completion of a class the
        /// teacher abandoned: status, summary, payout accrual (short-class flag + approval
        /// alert), event log and the parents' summary email.
        /// </summary>
        private async Task<ClassSessionDto> CompleteCoreAsync(
            ClassSession session,
            string? summary,
            DateTime? endedAtUtc,
            CancellationToken cancellationToken)
        {
            if (TerminalStatuses.Contains(session.Status))
            {
                throw new DomainValidationException($"A session in status '{session.Status}' cannot be completed.");
            }

            session.Status = SessionStatus.Completed;
            session.ActualStartAtUtc ??= session.ScheduledStartAtUtc;
            session.ActualEndAtUtc ??= endedAtUtc ?? DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(summary))
            {
                session.Summary = summary.Trim();
            }
            else
            {
                // PDF's "Session Summary Generated" (p.19) is an unconditional step — a teacher
                // who completes a class without typing notes still gets a real summary, built
                // from the same engagement data GetEngagementSummaryAsync already computes.
                var engagement = await BuildEngagementSummaryAsync(session.Id, cancellationToken);
                session.Summary = BuildAutoSummary(engagement);
            }

            if (session.BatchId.HasValue)
            {
                await MoveBatchToDormantIfCourseCompletedAsync(session, cancellationToken);
            }

            // Auto payout calculation post-class: the earning accrues in the same unit of work
            var earning = await _payoutService.AccrueForSessionAsync(
                session, PayoutItemType.SessionEarning,
                session.Type == SessionType.Demo ? "Demo session" : null,
                cancellationToken);

            await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // A class that ran shorter than scheduled goes to Payout Approvals — alert Admin and
            // Management straight away (best-effort, after the completion is durably saved).
            if (earning.RequiresReview)
            {
                await _payoutService.NotifyPayoutReviewAsync(earning.Id, cancellationToken);
            }

            // The definitive "End Class" timestamp for the Class Session Logs screen — best
            // effort, after the real completion has already durably saved.
            await _eventLog.LogClassEndedAsync(session, cancellationToken);

            // Performance summary: the teacher's class notes go straight to the batch's parents
            if (!string.IsNullOrWhiteSpace(session.Summary) && session.BatchId.HasValue)
            {
                await SendSummaryToParentsAsync(session, cancellationToken);
            }

            return await GetAsync(session.Id, cancellationToken);
        }

        /// <summary>Teacher feedback: "the report-writing option is also not visible after the
        /// session if we do not complete the report immediately at the end of the class." A
        /// completed session's Summary could only ever be set once, at CompleteAsync time -- a
        /// teacher who skipped it there (or only got the auto-generated engagement-stats
        /// fallback) had no way back in. This is the way back in: same session-participant
        /// ownership check as CompleteAsync, but only touches Summary, and re-emails it to the
        /// batch's parents the same way a same-time summary already does -- a class's real notes
        /// showing up a day late is still far more useful to a parent than never.</summary>
        public async Task<ClassSessionDto> UpdateSummaryAsync(
            Guid id,
            string summary,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().TrackedQuery()
                .FirstOrDefaultAsync(s => s.Id == id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            await EnsureSessionParticipantAsync(session, cancellationToken);

            if (session.Status != SessionStatus.Completed)
            {
                throw new DomainValidationException("Only a completed session's notes can be edited this way — use Complete Class to end and record notes for an in-progress one.");
            }

            session.Summary = summary.Trim();
            await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            if (session.BatchId.HasValue)
            {
                await SendSummaryToParentsAsync(session, cancellationToken);
            }

            return await GetAsync(session.Id, cancellationToken);
        }

        private async Task SendSummaryToParentsAsync(ClassSession session, CancellationToken cancellationToken)
        {
            var parents = await _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => e.BatchId == session.BatchId && e.Status == EnrollmentStatus.Active)
                .Select(e => new
                {
                    ChildName = e.Child.FirstName,
                    ParentUserId = e.Child.ParentProfile.User.Id,
                    ParentEmail = e.Child.ParentProfile.User.Email,
                })
                .ToListAsync(cancellationToken);

            foreach (var parent in parents)
            {
                await _notificationService.SendTemplatedEmailAsync(
                    parent.ParentUserId,
                    parent.ParentEmail,
                    NotificationType.PerformanceSummary,
                    "class-summary",
                    new Dictionary<string, string>
                    {
                        ["ChildName"] = parent.ChildName,
                        ["SessionDate"] = DateTimeDisplay.ToLocalDate(session.ScheduledStartAtUtc),
                        ["Summary"] = session.Summary ?? string.Empty,
                    },
                    cancellationToken);
            }
        }

        public async Task<ClassSessionDto> MarkNoShowAsync(
            Guid id,
            MarkNoShowRequest request,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            // A teacher no-show is a payout deduction against this session's teacher — any
            // teacher being able to file one on someone else's class is a direct financial
            // attack on a colleague, so the caller must own this session (or be an Admin).
            await EnsureSessionParticipantAsync(session, cancellationToken);

            return await MarkNoShowCoreAsync(session, request.Party, request.Note, cancellationToken);
        }

        /// <summary>
        /// System-initiated equivalent of <see cref="MarkNoShowAsync"/> — identical carry-forward
        /// and payout behaviour, but skips <see cref="EnsureSessionParticipantAsync"/> since there
        /// is no signed-in caller to check: this exists solely for
        /// <c>NoShowDetectionBackgroundService</c>, which flags a session once its grace period
        /// has elapsed with one side never having joined. Not exposed on any controller — nothing
        /// but the background job may call this, or any authenticated user could no-show any
        /// class and trigger its payout/carry-forward side effects for free.
        /// </summary>
        public async Task<ClassSessionDto> MarkNoShowSystemAsync(
            Guid id,
            NoShowParty party,
            string note,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            return await MarkNoShowCoreAsync(session, party, note, cancellationToken);
        }

        public async Task FlagOrphanedDemoSessionAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(id, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), id);

            var admins = await _unitOfWork.Repository<User>().Query()
                .Where(u => u.Role == UserRole.Admin && u.Status == UserStatus.Active)
                .ToListAsync(cancellationToken);

            foreach (var admin in admins)
            {
                await _notificationService.SendTemplatedEmailAsync(
                    admin.Id,
                    admin.Email,
                    NotificationType.NoShowAlert,
                    "demo-orphaned-noshow-alert",
                    new Dictionary<string, string> { ["StartAtLocal"] = DateTimeDisplay.ToLocal(session.ScheduledStartAtUtc, admin.TimeZoneId) },
                    cancellationToken);
            }

            // De-duplicates like RecordingMissingAlertSentAtUtc does for the recording-gap alert:
            // this session's status never changes (nobody was ever booked into it, so there is no
            // no-show/carry-forward to apply), so without this it would keep matching the
            // background service's query and re-alert admins every 10-minute cycle forever.
            session.OrphanedDemoAlertSentAtUtc = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        /// <summary>
        /// The unattended-class rule: Completed, no carry-forward (make-up) session, and no payout
        /// item at all -- so the teacher's pay for it is zero. Deliberately does not go through
        /// <see cref="CompleteCoreAsync"/>: that would accrue the normal session earning and email
        /// a class summary to the parents for a class nobody attended.
        /// </summary>
        private async Task<ClassSessionDto> CompleteUnattendedClassAsync(
            ClassSession session,
            string? note,
            CancellationToken cancellationToken)
        {
            session.Status = SessionStatus.Completed;
            session.Summary = "Marked completed: the family did not join and had not cancelled before the cut-off. No make-up class is given.";

            // Still recorded on the class session log so the miss is visible, best-effort.
            await _eventLog.LogNoShowAsync(session, NoShowParty.Student, cancellationToken);

            // The class counts towards the course like any completed one.
            await MoveBatchToDormantIfCourseCompletedAsync(session, cancellationToken);

            await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(),
                changesJson: "{\"unattended\":\"completed\",\"makeUp\":false,\"teacherPay\":0}",
                cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return await GetAsync(session.Id, cancellationToken);
        }

        private async Task<ClassSessionDto> MarkNoShowCoreAsync(
            ClassSession session,
            NoShowParty party,
            string? note,
            CancellationToken cancellationToken)
        {
            if (TerminalStatuses.Contains(session.Status))
            {
                throw new DomainValidationException($"A session in status '{session.Status}' cannot be marked as a no-show.");
            }

            // Client policy (2026-09-26): a batch class the family neither cancelled before the
            // cut-off nor joined counts as Completed -- the class is used up, no make-up is given
            // and the teacher earns nothing for it. (A parent who DID cancel is handled by
            // CancelByParentAsync and never reaches here.) Demos keep the old no-show handling.
            if (party == NoShowParty.Student && session.BatchId.HasValue)
            {
                return await CompleteUnattendedClassAsync(session, note, cancellationToken);
            }

            session.Status = party == NoShowParty.Teacher
                ? SessionStatus.TeacherNoShow
                : SessionStatus.StudentNoShow;

            // Best-effort; covers both exit paths below (capped chain vs. normal carry-forward).
            await _eventLog.LogNoShowAsync(session, party, cancellationToken);

            if (party == NoShowParty.Student)
            {
                // Teacher waited for the student: the waiting amount still accrues
                await _payoutService.AccrueForSessionAsync(
                    session, PayoutItemType.StudentNoShowWaiting,
                    note ?? "Student no-show waiting amount", cancellationToken);
            }
            else
            {
                await _payoutService.AccrueForSessionAsync(
                    session, PayoutItemType.TeacherNoShowDeduction,
                    note ?? "Teacher no-show deduction", cancellationToken);
                await NotifyAdminsOfTeacherNoShowAsync(session, cancellationToken);
            }

            // Client requirement (2026-10-09): a missed demo is never booked again on its own.
            // It used to carry forward to the same weekday/time a week later, so a Friday 7 PM
            // demo nobody held (and nobody cancelled) silently reappeared every Friday. It now
            // stays as a no-show, still linked to its booking, and the counselor decides:
            // Reschedule (DemoBookingService.RescheduleAsync) or Cancel.
            if (session.Type == SessionType.Demo)
            {
                await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(),
                    changesJson: "{\"noShow\":\"" + party + "\",\"carriedForward\":false}",
                    cancellationToken: cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return await GetAsync(session.Id, cancellationToken);
            }

            // An abandoned booking (a stale/orphaned lead, a batch nobody ever pulled off the
            // calendar) previously carried itself forward one week later, forever — confirmed
            // live: one stale demo booking auto-rescheduled itself as a fresh no-show every
            // single week for 9 straight weeks with nobody ever noticing, since each occurrence
            // looked like an unremarkable, isolated miss rather than part of a chain. Past this
            // cap, stop silently rescheduling and hand it to a human instead: the class stays
            // in its terminal no-show status (still fully visible/actionable from Sessions) and
            // admins get a one-time "this needs a decision" alert rather than another identical
            // weekly email indistinguishable from the previous eight.
            if (session.CarryForwardCount >= MaxAutoCarryForwards)
            {
                await NotifyAdminsOfStalledNoShowChainAsync(session, cancellationToken);
                await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(),
                    changesJson: "{\"noShow\":\"" + party + "\",\"carryForwardCapped\":true}",
                    cancellationToken: cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return await GetAsync(session.Id, cancellationToken);
            }

            // The missed class is never lost: a carried-forward session is placed one week
            // later at the same slot, keeping the traceability link for calendar and payouts.
            // Unlike fresh scheduling, marking a no-show must never hard-fail, so this never
            // throws — but it does still honour the "no class on a holiday" rule (walking
            // forward a day at a time, bounded, to the next non-holiday date) and it checks
            // for a teacher-schedule collision so that risk is recorded rather than silently
            // invisible, even though it doesn't block the placement.
            var duration = session.ScheduledEndAtUtc - session.ScheduledStartAtUtc;
            var carriedForwardStart = await NextAvailableCarryForwardSlotAsync(
                session.ScheduledStartAtUtc.AddDays(7), session.BatchId, duration, cancellationToken);
            var carriedForwardEnd = carriedForwardStart.Add(duration);
            var carriedForwardHasConflict = await _unitOfWork.Repository<ClassSession>().ExistsAsync(
                s => s.TeacherProfileId == session.TeacherProfileId
                    && (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.InProgress || s.Status == SessionStatus.CarriedForward)
                    && s.ScheduledStartAtUtc < carriedForwardEnd
                    && s.ScheduledEndAtUtc > carriedForwardStart,
                cancellationToken);

            var carriedForward = new ClassSession
            {
                BatchId = session.BatchId,
                TeacherProfileId = session.TeacherProfileId,
                Type = session.Type,
                Status = SessionStatus.CarriedForward,
                ScheduledStartAtUtc = carriedForwardStart,
                ScheduledEndAtUtc = carriedForwardEnd,
                MeetingRoomId = session.MeetingRoomId,
                CarriedForwardFromSessionId = session.Id,
                CarryForwardCount = session.CarryForwardCount + 1,
            };
            await _unitOfWork.Repository<ClassSession>().AddAsync(carriedForward, cancellationToken);

            await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession), session.Id.ToString(),
                changesJson: "{\"noShow\":\"" + party + "\",\"carriedForwardTo\":\"" + carriedForward.Id + "\""
                    + (carriedForwardHasConflict ? ",\"carriedForwardScheduleConflict\":true" : "") + "}",
                cancellationToken: cancellationToken);

            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains(
                "ix_class_sessions_batch_id_scheduled_start_at_utc", StringComparison.Ordinal) == true)
            {
                // Must never hard-fail a no-show (see the 9-straight-weeks incident above), so
                // even the residual race the slot search above can't fully close — two no-shows
                // resolving to the same slot at the exact same instant — can't surface as an
                // error. Whatever session is already sitting in that slot already covers the
                // class; there's nothing left for this carried-forward row to do, so drop it and
                // save the no-show status itself on its own.
                _unitOfWork.Repository<ClassSession>().Remove(carriedForward);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return await GetAsync(session.Id, cancellationToken);
            }

            return await GetAsync(carriedForward.Id, cancellationToken);
        }

        /// <summary>Walks forward a day at a time (bounded) to the next date that isn't a holiday
        /// and doesn't collide with this batch's own already-scheduled session.</summary>
        private async Task<DateTime> NextAvailableCarryForwardSlotAsync(
            DateTime candidateUtc, Guid? batchId, TimeSpan duration, CancellationToken cancellationToken)
        {
            // The whole 14-day window is fetched in one query rather than probed a day at a
            // time — the walk itself is unchanged, but it no longer costs up to 14 sequential
            // round trips (one per candidate day) to find a date that is usually the first one.
            var windowStart = DateOnly.FromDateTime(candidateUtc);
            var windowEnd = DateOnly.FromDateTime(candidateUtc.AddDays(13));
            var holidayDates = (await _unitOfWork.Repository<Holiday>().Query()
                    .Where(h => h.Date >= windowStart && h.Date <= windowEnd)
                    .Select(h => h.Date)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            // A no-show's carried-forward slot lands one week later at the same time of day —
            // which is also exactly when this batch's own regular weekly class already recurs.
            // Without checking that, the naive "+7 days" placement collides with the batch's
            // already-scheduled session for that day, producing two rows (one Scheduled, one
            // CarriedForward) for what's really one class slot — confirmed live across 19
            // batches. Fetched once for the window rather than queried per candidate day, same
            // as the holiday lookup above.
            // Both bounds MUST be DateTimeKind.Utc: PostgreSQL's driver refuses an Unspecified
            // DateTime against a timestamptz column and throws before anything is saved. Reported
            // live as "Couldn't cancel the class -- something went wrong on our side": every
            // parent cancellation (and every no-show carry-forward) failed right here. SQLite, used
            // by the tests, accepts either kind, which is how this slipped through.
            var windowStartUtc = windowStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var windowEndExclusive = windowEnd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1);
            var batchSessions = batchId is null
                ? new List<DateTime[]>()
                : await _unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.BatchId == batchId
                        && s.ScheduledStartAtUtc >= windowStartUtc
                        && s.ScheduledStartAtUtc < windowEndExclusive)
                    .Select(s => new[] { s.ScheduledStartAtUtc, s.ScheduledEndAtUtc })
                    .ToListAsync(cancellationToken);

            for (var i = 0; i < 14; i++)
            {
                var candidateStart = candidateUtc.AddDays(i);
                var candidateEnd = candidateStart.Add(duration);
                if (holidayDates.Contains(DateOnly.FromDateTime(candidateStart)))
                {
                    continue;
                }

                var collidesWithBatch = batchSessions.Any(s => s[0] < candidateEnd && s[1] > candidateStart);
                if (!collidesWithBatch)
                {
                    return candidateStart;
                }
            }

            // 14 consecutive holidays/batch collisions isn't realistic — fall back rather than
            // search forever. The unique index on (batch_id, scheduled_start_at_utc) still
            // prevents an actual duplicate row from being committed even in this fallback case.
            return candidateUtc;
        }

        public async Task EnsureCanAttachRecordingAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);
            await EnsureSessionParticipantAsync(session, cancellationToken);
        }

        private IDirectUploadStorage RequireDirectUploads() =>
            _directUploads ?? throw new DomainValidationException("Recording uploads aren't available on this server.");

        public async Task<(string Key, string UploadId, long PartSizeBytes)> StartBrowserRecordingAsync(
            Guid sessionId, string contentType, CancellationToken cancellationToken = default)
        {
            await EnsureCanAttachRecordingAsync(sessionId, cancellationToken);
            var type = contentType.Split(';')[0].Trim().ToLowerInvariant();
            var extension = type switch { "video/mp4" => ".mp4", "video/webm" => ".webm", _ => null }
                ?? throw new DomainValidationException("Recordings must be video/mp4 or video/webm.");
            var upload = await RequireDirectUploads().StartMultipartAsync($"class-recording{extension}", type, cancellationToken);
            await _unitOfWork.Repository<BrowserRecordingUpload>().AddAsync(new BrowserRecordingUpload
            {
                ClassSessionId = sessionId,
                StorageKey = upload.Key,
                UploadId = upload.UploadId,
                LastActivityAtUtc = DateTime.UtcNow,
                StartedByUserId = _currentUser.UserId,
            }, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return (upload.Key, upload.UploadId, upload.PartSizeBytes);
        }

        /// <summary>The tracked upload for this class with this key and id — anything else is refused.</summary>
        private async Task<BrowserRecordingUpload> TrackedUploadAsync(Guid sessionId, string key, string uploadId, CancellationToken cancellationToken)
        {
            // Tracked: the caller updates it (activity time, completion).
            var upload = await _unitOfWork.Repository<BrowserRecordingUpload>().TrackedQuery()
                .FirstOrDefaultAsync(u => u.StorageKey == key && u.ClassSessionId == sessionId, cancellationToken);
            if (upload is null || upload.UploadId != uploadId)
            {
                throw new DomainValidationException("That recording upload doesn't belong to this class.");
            }

            return upload;
        }

        public async Task<IReadOnlyList<(int PartNumber, string Url)>> BrowserRecordingPartUrlsAsync(
            Guid sessionId, string key, string uploadId, IReadOnlyList<int> partNumbers, CancellationToken cancellationToken = default)
        {
            await EnsureCanAttachRecordingAsync(sessionId, cancellationToken);
            var upload = await TrackedUploadAsync(sessionId, key, uploadId, cancellationToken);
            if (upload.CompletedAtUtc is not null)
            {
                throw new DomainValidationException("This recording has already been saved.");
            }

            upload.LastActivityAtUtc = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return RequireDirectUploads().GetPartUrls(key, uploadId, partNumbers).Select(p => (p.PartNumber, p.Url)).ToList();
        }

        public async Task<SessionRecordingDto> CompleteBrowserRecordingAsync(
            Guid sessionId, string key, string uploadId, IReadOnlyList<(int PartNumber, string ETag)> parts, int? durationSeconds, CancellationToken cancellationToken = default)
        {
            await EnsureCanAttachRecordingAsync(sessionId, cancellationToken);
            var upload = await TrackedUploadAsync(sessionId, key, uploadId, cancellationToken);
            if (upload.CompletedAtUtc is not null)
            {
                // Already saved (a retry, or the background recovery got there first).
                var existing = await _unitOfWork.Repository<SessionRecording>().Query()
                    .FirstOrDefaultAsync(r => r.ClassSessionId == sessionId && r.StorageUrl == key, cancellationToken);
                if (existing is not null) return ToRecordingDto(existing);
                throw new DomainValidationException("This recording upload was closed without being saved.");
            }

            var size = await RequireDirectUploads().CompleteMultipartAsync(
                key, uploadId, parts.OrderBy(p => p.PartNumber).Select(p => new UploadedPart { PartNumber = p.PartNumber, ETag = p.ETag }).ToList(), cancellationToken);
            var recording = await SaveBrowserRecordingAsync(upload, durationSeconds, size, cancellationToken);
            return ToRecordingDto(recording);
        }

        public async Task AbortBrowserRecordingAsync(Guid sessionId, string key, string uploadId, CancellationToken cancellationToken = default)
        {
            await EnsureCanAttachRecordingAsync(sessionId, cancellationToken);
            var upload = await TrackedUploadAsync(sessionId, key, uploadId, cancellationToken);
            if (upload.CompletedAtUtc is not null) return;
            await RequireDirectUploads().AbortMultipartAsync(key, uploadId, cancellationToken);
            _unitOfWork.Repository<BrowserRecordingUpload>().Remove(upload);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        /// <summary>Registers a finished browser recording and closes its upload (no caller check: callers do that).</summary>
        private async Task<SessionRecording> SaveBrowserRecordingAsync(BrowserRecordingUpload upload, int? durationSeconds, long? sizeBytes, CancellationToken cancellationToken)
        {
            var recording = new SessionRecording
            {
                ClassSessionId = upload.ClassSessionId,
                StorageUrl = upload.StorageKey,
                DurationSeconds = durationSeconds,
                FileSizeBytes = sizeBytes,
                // Safe legacy default; the entitlement interceptor applies the tenant's retention.
                ExpiresAtUtc = DateTime.UtcNow.AddDays(15),
            };
            await _unitOfWork.Repository<SessionRecording>().AddAsync(recording, cancellationToken);
            upload.CompletedAtUtc = DateTime.UtcNow;
            await _auditLog.StageAsync(AuditAction.Create, nameof(SessionRecording), recording.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return recording;
        }

        public async Task<int> RecoverStalledBrowserRecordingsAsync(TimeSpan stalledAfter, CancellationToken cancellationToken = default)
        {
            var saved = 0;
            foreach (var (id, _) in await ListStalledBrowserRecordingsAsync(stalledAfter, 20, cancellationToken))
            {
                if (await RecoverBrowserRecordingAsync(id, cancellationToken)) saved++;
            }

            return saved;
        }

        public async Task<IReadOnlyList<(Guid Id, DateTime LastActivityAtUtc)>> ListStalledBrowserRecordingsAsync(
            TimeSpan stalledAfter, int max, CancellationToken cancellationToken = default)
        {
            var cutoff = DateTime.UtcNow - stalledAfter;
            var rows = await _unitOfWork.Repository<BrowserRecordingUpload>().Query()
                .Where(u => u.CompletedAtUtc == null && u.LastActivityAtUtc < cutoff)
                .OrderBy(u => u.LastActivityAtUtc)
                .Take(max)
                .Select(u => new { u.Id, u.LastActivityAtUtc })
                .ToListAsync(cancellationToken);
            return rows.Select(r => (r.Id, r.LastActivityAtUtc)).ToList();
        }

        public async Task CloseBrowserRecordingAsync(Guid uploadRowId, CancellationToken cancellationToken = default)
        {
            var upload = await _unitOfWork.Repository<BrowserRecordingUpload>().TrackedQuery()
                .FirstOrDefaultAsync(u => u.Id == uploadRowId && u.CompletedAtUtc == null, cancellationToken);
            if (upload is null) return;
            if (_directUploads is not null)
            {
                try
                {
                    await _directUploads.AbortMultipartAsync(upload.StorageKey, upload.UploadId, cancellationToken);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Already gone from storage.
                }
            }

            _unitOfWork.Repository<BrowserRecordingUpload>().Remove(upload);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<bool> RecoverBrowserRecordingAsync(Guid uploadRowId, CancellationToken cancellationToken = default)
        {
            if (_directUploads is null) return false;
            var now = DateTime.UtcNow;
            var upload = await _unitOfWork.Repository<BrowserRecordingUpload>().TrackedQuery()
                .FirstOrDefaultAsync(u => u.Id == uploadRowId && u.CompletedAtUtc == null, cancellationToken);
            if (upload is null) return false;
            {
                var stored = await _directUploads.ListPartsAsync(upload.StorageKey, upload.UploadId, cancellationToken);
                // Parts must run 1, 2, 3...: keep the unbroken run from the start.
                var run = new List<UploadedPart>();
                foreach (var part in stored.OrderBy(p => p.PartNumber))
                {
                    if (part.PartNumber != run.Count + 1) break;
                    run.Add(part);
                }

                if (run.Count > 0)
                {
                    var size = await _directUploads.CompleteMultipartAsync(upload.StorageKey, upload.UploadId, run, cancellationToken);
                    var seconds = (int)Math.Max(0, (upload.LastActivityAtUtc - upload.CreatedAtUtc).TotalSeconds);
                    await SaveBrowserRecordingAsync(upload, seconds, size, cancellationToken);
                    return true;
                }

                if (now - upload.LastActivityAtUtc > TimeSpan.FromDays(1))
                {
                    // Nothing ever arrived (or storage already discarded it): close it out.
                    await CloseBrowserRecordingAsync(upload.Id, cancellationToken);
                }

                return false;
            }
        }

        public async Task<SessionRecordingDto> AddRecordingAsync(
            Guid sessionId,
            RegisterRecordingRequest request,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            // A recording is served on to the batch's parents, so only this session's own
            // teacher (or an Admin) may attach one — not any teacher who knows a session id.
            await EnsureSessionParticipantAsync(session, cancellationToken);

            var recording = new SessionRecording
            {
                ClassSessionId = sessionId,
                StorageUrl = request.StorageUrl,
                DurationSeconds = request.DurationSeconds,
                FileSizeBytes = request.FileSizeBytes,
                // Safe legacy default; the entitlement interceptor applies the configured
                // tenant retention value before the row is saved.
                ExpiresAtUtc = DateTime.UtcNow.AddDays(15),
            };
            await _unitOfWork.Repository<SessionRecording>().AddAsync(recording, cancellationToken);
            await _auditLog.StageAsync(AuditAction.Create, nameof(SessionRecording), recording.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return ToRecordingDto(recording);
        }

        public async Task<SessionRecordingDto?> FinalizeJibriRecordingAsync(
            string roomName,
            string? bearerToken,
            string storageUrl,
            int? durationSeconds,
            CancellationToken cancellationToken = default,
            long? fileSizeBytes = null)
        {
            var jitsiConfigJson = await _unitOfWork.Repository<Integration>().Query()
                .Where(i => i.Key == "jitsi")
                .Select(i => i.ConfigJson)
                .FirstOrDefaultAsync(cancellationToken);

            if (!_jitsiTokenService.ValidateFinalizeToken(bearerToken, jitsiConfigJson, roomName))
            {
                throw new UnauthorizedException("Invalid or missing recording-finalize token.");
            }

            // Not every room maps to a ClassSession — Jibri records those the same as any
            // other room, but there's no session row here to attach the recording to. A
            // Personal Meeting Room's recording goes to its owner (below); anything else is a
            // no-op rather than a NotFoundException: the finalize script has no session id to
            // have gotten wrong, only a room name that's legitimately outside this feature's scope.
            //
            // A personal room's MeetingRoomId is a permanent per-teacher identifier reused
            // across every demo/1-on-1 class that teacher ever runs -- NOT unique per occurrence
            // the way a batch's room id effectively is. Matching on MeetingRoomId alone with
            // FirstOrDefault silently piled every one of that teacher's recordings, forever,
            // onto whichever session row happened to sort first -- confirmed in production as
            // multiple unrelated recordings stacked on one old session while every later class
            // using that room showed "no recording". Disambiguate by picking the candidate whose
            // scheduled end is closest to now: finalize always fires within minutes of the class
            // that was actually recorded ending, so that's the one this recording belongs to.
            var candidates = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.MeetingRoomId == roomName)
                .ToListAsync(cancellationToken);

            var now = DateTime.UtcNow;
            var session = candidates.Count <= 1
                ? candidates.FirstOrDefault()
                : candidates.MinBy(s => Math.Abs(((s.ActualEndAtUtc ?? s.ScheduledEndAtUtc) - now).Ticks))!;

            // A personal room is also where its owner's demo classes run, so "closest class"
            // alone would hang a recording of an ordinary personal meeting on some unrelated
            // demo -- and show it to that demo's reviewers. Only keep the class when the
            // recording actually overlaps it; otherwise it's the owner's own meeting.
            var personalRoomOwnerId = await _unitOfWork.Repository<User>().Query()
                .Where(u => u.PersonalMeetingRoomId != null && u.PersonalMeetingRoomId == roomName)
                .Select(u => (Guid?)u.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (personalRoomOwnerId is { } ownerId && (session is null || !RecordingOverlapsSession(session, now, durationSeconds)))
            {
                // Same retry-safety as the class path below: one row per file.
                var alreadySaved = await _unitOfWork.Repository<PersonalRoomRecording>()
                    .ExistsAsync(r => r.OwnerId == ownerId && r.StorageUrl == storageUrl, cancellationToken);
                if (!alreadySaved)
                {
                    var personalRecording = new PersonalRoomRecording
                    {
                        OwnerId = ownerId,
                        StorageUrl = storageUrl,
                        DurationSeconds = durationSeconds,
                        FileSizeBytes = fileSizeBytes,
                    };
                    await _unitOfWork.Repository<PersonalRoomRecording>().AddAsync(personalRecording, cancellationToken);
                    await _auditLog.StageAsync(AuditAction.Create, nameof(PersonalRoomRecording), personalRecording.Id.ToString(), cancellationToken: cancellationToken);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                }

                return null;
            }

            if (session is null)
            {
                return null;
            }

            // The finalize-recording.sh script on the video server retries this call once on any
            // failure, including a plain network timeout -- confirmed real in production: a slow
            // response (e.g. the backend under load) can mean the first attempt actually
            // succeeded here before the caller ever saw that, so the retry arrives as a genuine
            // second call for a file already registered. Without this check each retry created
            // another SessionRecording row for the exact same file, which is exactly what turned
            // one real recording into 3-5 duplicate "Recording" entries on a single class in the
            // admin/teacher UI. Same file for the same session is the identity here, not a new id
            // each register call earns.
            var existing = await _unitOfWork.Repository<SessionRecording>().Query()
                .FirstOrDefaultAsync(r => r.ClassSessionId == session.Id && r.StorageUrl == storageUrl, cancellationToken);
            if (existing is not null)
            {
                if (existing.FileSizeBytes is null && fileSizeBytes is not null)
                {
                    existing.FileSizeBytes = fileSizeBytes;
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                }
                return ToRecordingDto(existing);
            }

            var recording = new SessionRecording
            {
                ClassSessionId = session.Id,
                StorageUrl = storageUrl,
                DurationSeconds = durationSeconds,
                FileSizeBytes = fileSizeBytes,
                // Safe legacy default as in AddRecordingAsync; the entitlement interceptor
                // applies the configured tenant retention value before the row is saved.
                ExpiresAtUtc = DateTime.UtcNow.AddDays(15),
            };
            await _unitOfWork.Repository<SessionRecording>().AddAsync(recording, cancellationToken);
            await _auditLog.StageAsync(AuditAction.Create, nameof(SessionRecording), recording.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return ToRecordingDto(recording);
        }

        /// <summary>Whether a recording that just finished (finalize fires within minutes of it
        /// ending) was running during this class. The slack covers Jibri's own upload/finalize
        /// delay; it is wider when the hook didn't report a duration, since the recording's
        /// start time is then unknown.</summary>
        private static bool RecordingOverlapsSession(ClassSession session, DateTime now, int? durationSeconds)
        {
            if (session.Status == SessionStatus.InProgress)
            {
                return true;
            }

            var slack = durationSeconds is null ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(10);
            var recordingStart = now.AddSeconds(-(durationSeconds ?? 0));
            var sessionStart = session.ActualStartAtUtc ?? session.ScheduledStartAtUtc;
            var sessionEnd = session.ActualEndAtUtc ?? session.ScheduledEndAtUtc;
            return recordingStart <= sessionEnd + slack && now >= sessionStart - slack;
        }

        public async Task<IReadOnlyList<PersonalRoomRecordingDto>> ListPersonalRoomRecordingsAsync(
            Guid ownerUserId,
            CancellationToken cancellationToken = default)
        {
            return await ToPersonalRoomRecordingDtos(
                    _unitOfWork.Repository<PersonalRoomRecording>().Query()
                        .Where(r => r.OwnerId == ownerUserId)
                        .OrderByDescending(r => r.CreatedAtUtc))
                .ToListAsync(cancellationToken);
        }

        public async Task<PagedResult<PersonalRoomRecordingDto>> ListAllPersonalRoomRecordingsAsync(
            int page,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);

            var query = _unitOfWork.Repository<PersonalRoomRecording>().Query().OrderByDescending(r => r.CreatedAtUtc);
            var totalCount = await query.CountAsync(cancellationToken);
            var items = await ToPersonalRoomRecordingDtos(query.Skip((page - 1) * pageSize).Take(pageSize))
                .ToListAsync(cancellationToken);

            return new PagedResult<PersonalRoomRecordingDto>
            {
                Items = items,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize,
            };
        }

        private static IQueryable<PersonalRoomRecordingDto> ToPersonalRoomRecordingDtos(IQueryable<PersonalRoomRecording> recordings) =>
            recordings.Select(r => new PersonalRoomRecordingDto
            {
                Id = r.Id,
                OwnerId = r.OwnerId,
                OwnerName = (r.Owner.FirstName + " " + r.Owner.LastName).Trim(),
                StorageUrl = r.StorageUrl,
                DurationSeconds = r.DurationSeconds,
                FileSizeBytes = r.FileSizeBytes,
                CreatedAtUtc = r.CreatedAtUtc,
            });

        public async Task DeletePersonalRoomRecordingAsync(
            Guid? ownerUserId,
            Guid recordingId,
            CancellationToken cancellationToken = default)
        {
            var recording = await _unitOfWork.Repository<PersonalRoomRecording>().TrackedQuery()
                .FirstOrDefaultAsync(r => r.Id == recordingId && (ownerUserId == null || r.OwnerId == ownerUserId), cancellationToken)
                ?? throw new NotFoundException(nameof(PersonalRoomRecording), recordingId);

            _unitOfWork.Repository<PersonalRoomRecording>().Remove(recording);
            await _auditLog.StageAsync(AuditAction.Delete, nameof(PersonalRoomRecording), recording.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<SessionRecordingDto>> ListRecordingsAsync(
            Guid sessionId,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            // Recordings show real children in a live class; scoping to this session's own
            // participants keeps one teacher out of another teacher's classroom footage.
            await EnsureSessionParticipantAsync(session, cancellationToken);

            var now = DateTime.UtcNow;
            var recordings = await _unitOfWork.Repository<SessionRecording>().Query()
                .Where(r => r.ClassSessionId == sessionId && (r.ExpiresAtUtc == null || r.ExpiresAtUtc > now))
                .OrderByDescending(r => r.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            return recordings.Select(ToRecordingDto).ToList();
        }

        /// <summary>Admin-wide (teacherUserId null) or one teacher's own (teacherUserId set)
        /// Recordings page: every registered recording in scope, one query instead of a
        /// completed-session list plus one ListRecordingsAsync call per session (confirmed live
        /// as the admin page's actual "Loading recordings..." bottleneck once there were enough
        /// completed classes -- TeacherRecordings.tsx had the identical N+1 shape, just scoped
        /// to "my classes", so it was only ever a matter of time before the same slowdown showed
        /// up there too as any one teacher's own history grew). Unlike ListRecordingsAsync
        /// (parent-facing), this deliberately does NOT filter out expired recordings -- both an
        /// admin and a teacher managing their own past classes need to find one regardless of
        /// whether a parent could still view it.</summary>
        public async Task<PagedResult<RecordingListItemDto>> ListAllRecordingsAsync(
            int page,
            int pageSize,
            DateOnly? date,
            Guid? teacherUserId,
            CancellationToken cancellationToken = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);

            var query = _unitOfWork.Repository<SessionRecording>().Query()
                .Include(r => r.ClassSession).ThenInclude(s => s.Batch)
                .Include(r => r.ClassSession).ThenInclude(s => s.TeacherProfile).ThenInclude(t => t.User)
                .AsQueryable();

            if (teacherUserId is { } tuid)
            {
                query = query.Where(r => r.ClassSession.TeacherProfile.UserId == tuid);
            }

            if (date is { } d)
            {
                var startUtc = d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                var endUtc = startUtc.AddDays(1);
                query = query.Where(r => r.ClassSession.ScheduledStartAtUtc >= startUtc && r.ClassSession.ScheduledStartAtUtc < endUtc);
            }

            query = query.OrderByDescending(r => r.CreatedAtUtc);

            var totalCount = await query.CountAsync(cancellationToken);
            var page_ = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);

            return new PagedResult<RecordingListItemDto>
            {
                Items = page_.Select(r => new RecordingListItemDto
                {
                    Id = r.Id,
                    ClassSessionId = r.ClassSessionId,
                    StorageUrl = RecordingPlayback.Url(_directUploads, r.StorageUrl),
                    DurationSeconds = r.DurationSeconds,
                    FileSizeBytes = r.FileSizeBytes,
                    ExpiresAtUtc = r.ExpiresAtUtc,
                    CreatedAtUtc = r.CreatedAtUtc,
                    BatchName = r.ClassSession.Batch?.Name,
                    SessionType = r.ClassSession.Type,
                    TeacherName = $"{r.ClassSession.TeacherProfile.User.FirstName} {r.ClassSession.TeacherProfile.User.LastName}".Trim(),
                    ScheduledStartAtUtc = r.ClassSession.ScheduledStartAtUtc,
                }).ToList(),
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize,
            };
        }

        public async Task DeleteRecordingAsync(
            Guid sessionId,
            Guid recordingId,
            CancellationToken cancellationToken = default)
        {
            // The delete permission is enforced by the controller's [HasPermission] — this just has to
            // exist and belong to the session named in the route.
            var recording = await _unitOfWork.Repository<SessionRecording>().TrackedQuery()
                .FirstOrDefaultAsync(r => r.Id == recordingId && r.ClassSessionId == sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(SessionRecording), recordingId);

            // Only unregisters the DB row — IFileStorage has no delete operation, and a
            // recording may live in storage the Jibri pipeline wrote to directly rather than
            // through this app's own upload path, so there's nothing safe to reach in and purge.
            _unitOfWork.Repository<SessionRecording>().Remove(recording);
            await _auditLog.StageAsync(AuditAction.Delete, nameof(SessionRecording), recording.Id.ToString(), cancellationToken: cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<GenerateSchedulePreviewDto> PreviewGenerateScheduleAsync(
            Guid batchId,
            GenerateScheduleRequest request,
            CancellationToken cancellationToken = default)
        {
            var plan = await PlanScheduleAsync(batchId, request, cancellationToken);
            return new GenerateSchedulePreviewDto
            {
                ToCreate = plan.Starts,
                SkippedExisting = plan.Skipped,
            };
        }

        private sealed record SchedulePlan(
            Batch Batch,
            int DurationMinutes,
            List<DateTime> Starts,
            List<SkippedSessionSlotDto> Skipped);

        /// <summary>Works out which sessions a generate would create and which pattern slots
        /// it would leave alone because the batch already has a session there. Writes nothing.</summary>
        private async Task<SchedulePlan> PlanScheduleAsync(
            Guid batchId,
            GenerateScheduleRequest request,
            CancellationToken cancellationToken)
        {
            var batch = await _unitOfWork.Repository<Batch>().GetByIdAsync(batchId, cancellationToken)
                ?? throw new NotFoundException(nameof(Batch), batchId);
            var course = await _unitOfWork.Repository<Course>().GetByIdAsync(batch.CourseId, cancellationToken)
                ?? throw new NotFoundException(nameof(Course), batch.CourseId);

            // Only refused while sessions are still upcoming (those are adjusted via the
            // future-schedule edit). Once every existing session is completed or cancelled --
            // e.g. a 12-session block delivered and the parent has now paid for the next block --
            // more can be appended; this used to refuse forever after the first generation, so a
            // finished batch could never be extended.
            var now = DateTime.UtcNow;
            var hasUpcomingSessions = await _unitOfWork.Repository<ClassSession>()
                .ExistsAsync(s => s.BatchId == batchId
                    && (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.CarriedForward)
                    && s.ScheduledStartAtUtc > now, cancellationToken);
            if (hasUpcomingSessions)
            {
                throw new DomainValidationException("This batch already has upcoming sessions; adjust the remaining schedule instead.");
            }

            var slotDays = request.Slots.Select(s => s.DayOfWeek).ToList();
            if (slotDays.Count != slotDays.Distinct().Count())
            {
                throw new DomainValidationException("Each weekday can only have one time — remove the duplicate before generating.");
            }
            // Each weekday runs at its own time — e.g. Monday/Wednesday at 5 PM but Friday at
            // noon — rather than one time applying to every selected day.
            var timeByDay = request.Slots.ToDictionary(s => s.DayOfWeek, s => s.StartTimeUtc);
            var holidays = (await _unitOfWork.Repository<Holiday>().Query()
                    .Select(h => h.Date)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            var sessionRepository = _unitOfWork.Repository<ClassSession>();
            var durationMinutes = batch.DurationMinutesOverride ?? course.DurationMinutes;

            // Defaults to every session of the course (the only behaviour before SessionCount
            // existed); overridable for a batch that's continuing mid-course under this portal
            // (e.g. migrated from another system with some sessions already delivered there) —
            // there was previously no way to generate only the sessions actually still owed.
            var targetSessionCount = request.SessionCount ?? course.TotalSessions;

            // Live, 26 Oct 2026 (Mokshit Jain, Preet ma'am): one Friday of a 12-class block fell
            // inside the teacher's approved 12-15 Nov leave, and EnsureTeacherIsFreeAsync below
            // refused the WHOLE schedule ("teacher is on approved leave"), so the paid classes
            // could not be booked at all. A class that would land in an approved (date-range)
            // leave is now skipped like a holiday and the block runs on past it, so the child
            // still gets every class. Class-wise leaves cover existing classes, not new ones.
            var leaveWindows = await _unitOfWork.Repository<LeaveRequest>().Query()
                .Where(l => l.TeacherProfileId == batch.TeacherProfileId
                    && l.Status == LeaveStatus.Approved
                    && !l.IsClassWise
                    && l.EndAtUtc > now)
                .Select(l => new { l.StartAtUtc, l.EndAtUtc })
                .ToListAsync(cancellationToken);
            bool InLeave(DateTime startUtc) =>
                leaveWindows.Any(l => l.StartAtUtc < startUtc.AddMinutes(durationMinutes) && l.EndAtUtc > startUtc);

            // Live, 3 Nov 2026 (Jashwika Sree, Phonics L2/3, Mon/Wed/Fri): extending a finished
            // 12-class block failed because a non-cancelled session (a Rescheduled/Completed/
            // NoShow row — not "upcoming", so the check above doesn't see it) already sat on one
            // of the new slots. The unique (batch, start) index then rejected the whole insert.
            // Those slots are already covered, so place the new sessions around them, same as
            // UpdateFutureScheduleAsync does.
            var startDateUtc = request.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var occupiedRows = await sessionRepository.Query()
                .Where(s => s.BatchId == batchId
                    && s.Status != SessionStatus.Cancelled
                    && s.ScheduledStartAtUtc >= startDateUtc)
                .Select(s => new { s.ScheduledStartAtUtc, s.Status })
                .ToListAsync(cancellationToken);
            var occupiedStarts = occupiedRows.Select(o => o.ScheduledStartAtUtc).ToHashSet();

            var starts = PlaceSessionStartTimes(request.StartDate, timeByDay, targetSessionCount,
                holidays, occupiedStarts, inLeave: InLeave);
            if (starts.Count < targetSessionCount)
            {
                throw new DomainValidationException("Could not place all sessions within two years; check the selected weekdays.");
            }

            // Pattern slots up to the last new session that were left alone because the batch
            // already has a session there — shown to the admin to confirm before anything is created.
            var lastStart = starts.Count == 0 ? DateTime.MinValue : starts.Max();
            var holidayZone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);
            var skipped = occupiedRows
                .Where(o => o.ScheduledStartAtUtc <= lastStart
                    && timeByDay.TryGetValue(o.ScheduledStartAtUtc.DayOfWeek, out var t)
                    && TimeOnly.FromDateTime(o.ScheduledStartAtUtc) == t
                    && !holidays.Contains(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(o.ScheduledStartAtUtc, holidayZone)))
                    && !InLeave(o.ScheduledStartAtUtc))
                .OrderBy(o => o.ScheduledStartAtUtc)
                .Select(o => new SkippedSessionSlotDto { StartAtUtc = o.ScheduledStartAtUtc, Status = o.Status.ToString() })
                .ToList();

            return new SchedulePlan(batch, durationMinutes, starts, skipped);
        }

        public async Task<IReadOnlyList<ClassSessionDto>> GenerateScheduleAsync(
            Guid batchId,
            GenerateScheduleRequest request,
            CancellationToken cancellationToken = default)
        {
            var (batch, durationMinutes, starts, _) = await PlanScheduleAsync(batchId, request, cancellationToken);
            var sessionRepository = _unitOfWork.Repository<ClassSession>();

            DateOnly? lastDate = null;
            foreach (var startUtc in starts)
            {
                await EnsureTeacherIsFreeAsync(
                    batch.TeacherProfileId, startUtc, startUtc.AddMinutes(durationMinutes), cancellationToken);
                await sessionRepository.AddAsync(
                    new ClassSession
                    {
                        BatchId = batch.Id,
                        TeacherProfileId = batch.TeacherProfileId,
                        ScheduledStartAtUtc = startUtc,
                        ScheduledEndAtUtc = startUtc.AddMinutes(durationMinutes),
                        MeetingRoomId = $"trn-{Guid.NewGuid():N}",
                    },
                    cancellationToken);
                lastDate = DateOnly.FromDateTime(startUtc);
            }

            var created = starts.Count;
            batch.StartDate ??= request.StartDate;
            batch.EndDate = lastDate;

            await _auditLog.StageAsync(AuditAction.Create, nameof(ClassSession),
                changesJson: $"{{\"batchId\":\"{batch.Id}\",\"generated\":{created}}}",
                entityId: batch.Id.ToString(), cancellationToken: cancellationToken);

            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains(
                "ix_class_sessions_batch_id_scheduled_start_at_utc", StringComparison.Ordinal) == true)
            {
                // Backstop for the hasSessions check above, which is check-then-insert with no
                // locking: two near-simultaneous calls for the same batch can both see "no
                // sessions yet" before either commits, so both build a full schedule. The unique
                // index is what actually stops the second insert; this just turns that raw
                // constraint violation into the same 409 the hasSessions check already gives a
                // caller who retries a moment later, instead of an unhandled 500.
                throw new DomainValidationException(
                    "This batch already has scheduled sessions; reschedule or cancel them individually.");
            }

            return await ListAsync(DateTime.MinValue, DateTime.MaxValue, null, batch.Id, cancellationToken);
        }

        /// <summary>Pure calendar walk shared by GenerateScheduleAsync and
        /// UpdateFutureScheduleAsync: the UTC start times of <paramref name="targetCount"/>
        /// sessions on the given weekday/time pattern, walking forward from
        /// <paramref name="startDate"/> and skipping holidays. Stops early (returning fewer than
        /// requested) if a two-year walk never places them all — callers decide what that means.</summary>
        private static List<DateTime> PlaceSessionStartTimes(
            DateOnly startDate,
            IReadOnlyDictionary<DayOfWeek, TimeOnly> timeByDay,
            int targetCount,
            IReadOnlySet<DateOnly> holidays,
            IReadOnlySet<DateTime>? occupiedStarts = null,
            DateTime? earliestStartUtc = null,
            Func<DateTime, bool>? inLeave = null)
        {
            var result = new List<DateTime>();
            var date = startDate;
            var safetyLimit = startDate.AddYears(2);
            var holidayZone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);
            while (result.Count < targetCount && date < safetyLimit)
            {
                if (timeByDay.TryGetValue(date.DayOfWeek, out var timeForDay))
                {
                    var start = date.ToDateTime(timeForDay, DateTimeKind.Utc);
                    var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(start, holidayZone));
                    if ((!earliestStartUtc.HasValue || start >= earliestStartUtc.Value)
                        && !holidays.Contains(localDate)
                        && (occupiedStarts is null || !occupiedStarts.Contains(start))
                        && inLeave?.Invoke(start) != true)
                    {
                        result.Add(start);
                    }
                }

                date = date.AddDays(1);
            }

            return result;
        }

        /// <summary>
        /// Edits a batch's schedule from now on — the "Manage" dialog's only prior option once
        /// any session existed was GenerateScheduleAsync, which refuses to run at all in that
        /// case, forcing staff to cancel and manually re-book every remaining session one at a
        /// time to change even just the class time (impractical at hundreds of children). Never
        /// touches a session that's already Completed/InProgress/terminal — only ones still
        /// Scheduled/CarriedForward and in the future move.
        /// </summary>
        public async Task<IReadOnlyList<ClassSessionDto>> UpdateFutureScheduleAsync(
            Guid batchId,
            UpdateFutureScheduleRequest request,
            CancellationToken cancellationToken = default)
        {
            var batch = await _unitOfWork.Repository<Batch>().GetByIdAsync(batchId, cancellationToken)
                ?? throw new NotFoundException(nameof(Batch), batchId);
            var course = await _unitOfWork.Repository<Course>().GetByIdAsync(batch.CourseId, cancellationToken)
                ?? throw new NotFoundException(nameof(Course), batch.CourseId);

            var previousTeacherProfileId = batch.TeacherProfileId;
            var targetTeacherProfileId = request.TeacherProfileId ?? previousTeacherProfileId;
            var teacherChanged = targetTeacherProfileId != previousTeacherProfileId;
            if (teacherChanged)
            {
                _ = await _unitOfWork.Repository<TeacherProfile>().GetByIdAsync(targetTeacherProfileId, cancellationToken)
                    ?? throw new NotFoundException(nameof(TeacherProfile), targetTeacherProfileId);
            }

            var slotDays = request.Slots.Select(s => s.DayOfWeek).ToList();
            if (slotDays.Count != slotDays.Distinct().Count())
            {
                throw new DomainValidationException("Each weekday can only have one time — remove the duplicate before saving.");
            }
            var timeByDay = request.Slots.ToDictionary(s => s.DayOfWeek, s => s.StartTimeUtc);
            var durationMinutes = batch.DurationMinutesOverride ?? course.DurationMinutes;

            var now = DateTime.UtcNow;
            var remainingSessions = await _unitOfWork.Repository<ClassSession>().TrackedQuery()
                .Where(s => s.BatchId == batchId
                    && (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.CarriedForward)
                    && s.ScheduledStartAtUtc > now)
                .OrderBy(s => s.ScheduledStartAtUtc)
                .ToListAsync(cancellationToken);
            if (remainingSessions.Count == 0)
            {
                throw new DomainValidationException("This batch has no upcoming sessions to adjust — use Generate class schedule instead.");
            }

            var currentDays = remainingSessions.Select(s => s.ScheduledStartAtUtc.DayOfWeek).ToHashSet();
            var targetCount = request.RemainingSessionCount ?? remainingSessions.Count;

            if (timeByDay.Keys.ToHashSet().SetEquals(currentDays) && targetCount == remainingSessions.Count)
            {
                // Fast path — same weekdays, same count: only the time-of-day changed (or
                // nothing did). Every remaining session keeps its own calendar date; only its
                // start/end time move, exactly like the reported "12 PM -> 2 PM" request.
                var newStartBySessionId = remainingSessions.ToDictionary(
                    s => s.Id,
                    s => DateOnly.FromDateTime(s.ScheduledStartAtUtc)
                        .ToDateTime(timeByDay[s.ScheduledStartAtUtc.DayOfWeek], DateTimeKind.Utc));

                var windowStart = newStartBySessionId.Values.Min();
                var windowEnd = newStartBySessionId.Values.Max().AddMinutes(durationMinutes);
                var otherTeacherSessions = await _unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.TeacherProfileId == targetTeacherProfileId
                        && s.BatchId != batchId
                        && (s.Status == SessionStatus.Scheduled
                            || s.Status == SessionStatus.InProgress
                            || s.Status == SessionStatus.CarriedForward)
                        && s.ScheduledStartAtUtc < windowEnd
                        && s.ScheduledEndAtUtc > windowStart)
                    .ToListAsync(cancellationToken);

                foreach (var session in remainingSessions)
                {
                    var newStart = newStartBySessionId[session.Id];
                    var newEnd = newStart.AddMinutes(durationMinutes);
                    var conflict = otherTeacherSessions.FirstOrDefault(
                        o => o.ScheduledStartAtUtc < newEnd && o.ScheduledEndAtUtc > newStart);
                    if (conflict is not null)
                    {
                        throw new DomainValidationException(
                            $"Can't apply this time — the teacher already has a session from " +
                            $"{DateTimeDisplay.ToLocal(conflict.ScheduledStartAtUtc)} to {DateTimeDisplay.ToLocal(conflict.ScheduledEndAtUtc)}.");
                    }
                    await EnsureTeacherNotOnLeaveAsync(targetTeacherProfileId, newStart, newEnd, cancellationToken);
                }

                foreach (var session in remainingSessions)
                {
                    var newStart = newStartBySessionId[session.Id];
                    session.ScheduledStartAtUtc = newStart;
                    session.ScheduledEndAtUtc = newStart.AddMinutes(durationMinutes);
                    session.TeacherProfileId = targetTeacherProfileId;
                }

                await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession),
                    changesJson: $"{{\"batchId\":\"{batch.Id}\",\"scheduleTimeAdjusted\":true,\"sessionCount\":{remainingSessions.Count}}}",
                    cancellationToken: cancellationToken);
            }
            else
            {
                // General path — the weekday pattern and/or the remaining count changed, so the
                // old remaining sessions' dates no longer mean anything: cancel them (not
                // deleted — same convention CancelAsync uses, so history/audit stays intact) and
                // re-place `targetCount` fresh sessions on the new pattern starting today.
                var holidays = (await _unitOfWork.Repository<Holiday>().Query()
                        .Select(h => h.Date)
                        .ToListAsync(cancellationToken))
                    .ToHashSet();
                var today = DateOnly.FromDateTime(now);
                // Slots this batch already holds that the edit leaves alone (a class already
                // InProgress/Completed/NoShow, today's earlier slot, ...). The unique
                // (batch, start) index covers every non-cancelled session, so placing a fresh
                // one on the same instant used to fail the whole save with the misleading
                // "conflicts with another change" message on every retry. Treat them as already
                // covered and place the new sessions around them.
                var remainingIds = remainingSessions.Select(s => s.Id).ToList();
                var todayStartUtc = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                var occupiedStarts = (await _unitOfWork.Repository<ClassSession>().Query()
                        .Where(s => s.BatchId == batchId
                            && s.Status != SessionStatus.Cancelled
                            && s.ScheduledStartAtUtc >= todayStartUtc
                            && !remainingIds.Contains(s.Id))
                        .Select(s => s.ScheduledStartAtUtc)
                        .ToListAsync(cancellationToken))
                    .ToHashSet();
                var newStarts = PlaceSessionStartTimes(today, timeByDay, targetCount, holidays, occupiedStarts, now);
                if (newStarts.Count < targetCount)
                {
                    throw new DomainValidationException("Could not place all remaining sessions within two years; check the selected weekdays.");
                }

                var windowStart = newStarts.Min();
                var windowEnd = newStarts.Max().AddMinutes(durationMinutes);
                var otherTeacherSessions = await _unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.TeacherProfileId == targetTeacherProfileId
                        && s.BatchId != batchId
                        && (s.Status == SessionStatus.Scheduled
                            || s.Status == SessionStatus.InProgress
                            || s.Status == SessionStatus.CarriedForward)
                        && s.ScheduledStartAtUtc < windowEnd
                        && s.ScheduledEndAtUtc > windowStart)
                    .ToListAsync(cancellationToken);

                foreach (var startUtc in newStarts)
                {
                    var endUtc = startUtc.AddMinutes(durationMinutes);
                    var conflict = otherTeacherSessions.FirstOrDefault(
                        o => o.ScheduledStartAtUtc < endUtc && o.ScheduledEndAtUtc > startUtc);
                    if (conflict is not null)
                    {
                        throw new DomainValidationException(
                            $"Can't apply this schedule — the teacher already has a session from " +
                            $"{DateTimeDisplay.ToLocal(conflict.ScheduledStartAtUtc)} to {DateTimeDisplay.ToLocal(conflict.ScheduledEndAtUtc)}.");
                    }
                    await EnsureTeacherNotOnLeaveAsync(targetTeacherProfileId, startUtc, endUtc, cancellationToken);
                }

                foreach (var session in remainingSessions)
                {
                    session.Status = SessionStatus.Cancelled;
                    session.CancellationReason = SessionVisibility.ScheduleAdjustedReason;
                }

                var sessionRepository = _unitOfWork.Repository<ClassSession>();
                DateOnly? lastDate = null;
                foreach (var startUtc in newStarts)
                {
                    await sessionRepository.AddAsync(
                        new ClassSession
                        {
                            BatchId = batch.Id,
                            TeacherProfileId = targetTeacherProfileId,
                            ScheduledStartAtUtc = startUtc,
                            ScheduledEndAtUtc = startUtc.AddMinutes(durationMinutes),
                            MeetingRoomId = $"trn-{Guid.NewGuid():N}",
                        },
                        cancellationToken);
                    lastDate = DateOnly.FromDateTime(startUtc);
                }
                batch.EndDate = lastDate;

                await _auditLog.StageAsync(AuditAction.Update, nameof(ClassSession),
                    changesJson: $"{{\"batchId\":\"{batch.Id}\",\"scheduleRegenerated\":true,\"cancelledCount\":{remainingSessions.Count},\"newCount\":{newStarts.Count}}}",
                    cancellationToken: cancellationToken);
            }

            // The Manage dialog edits these together. Persist them together so validation uses
            // the selected teacher at the replacement times instead of the batch's obsolete plan.
            batch.TeacherProfileId = targetTeacherProfileId;
            if (teacherChanged)
            {
                await _auditLog.StageAsync(AuditAction.Update, nameof(Batch), batch.Id.ToString(),
                    changesJson: $"{{\"teacherReassignedWithSchedule\":true,\"from\":\"{previousTeacherProfileId}\",\"to\":\"{targetTeacherProfileId}\"}}",
                    cancellationToken: cancellationToken);
            }

            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains(
                "ix_class_sessions_batch_id_scheduled_start_at_utc", StringComparison.Ordinal) == true)
            {
                // Same backstop GenerateScheduleAsync uses: the slot search above already avoids
                // this batch's own active sessions, so a violation here means something else (a
                // concurrent edit to this same batch, most likely) landed on the identical slot
                // between that check and this save. Surface it as a message the caller can act
                // on — refresh and retry — instead of an unhandled 500.
                throw new DomainValidationException(
                    "This schedule change conflicts with another change just made to this batch; refresh and try again.");
            }

            return await ListAsync(DateTime.MinValue, DateTime.MaxValue, null, batch.Id, cancellationToken);
        }

        // A join longer before the class than this (someone trying the link days ahead, or a
        // join from before the class was moved) doesn't count towards the class timer.
        private static readonly TimeSpan ClassTimerEarlyJoin = TimeSpan.FromMinutes(15);

        public async Task MarkStudentInClassAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken);
            if (session is null)
            {
                return;
            }

            var now = DateTime.UtcNow;
            var earliest = session.ScheduledStartAtUtc - ClassTimerEarlyJoin;
            if (now < earliest || session.FirstStudentJoinedAtUtc >= earliest)
            {
                return;
            }

            session.FirstStudentJoinedAtUtc = now;
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        public async Task<int?> GetClassTimerSecondsAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken);
            if (session?.FirstStudentJoinedAtUtc is not DateTime joined || joined < session.ScheduledStartAtUtc - ClassTimerEarlyJoin)
            {
                return null;
            }

            var start = joined > session.ScheduledStartAtUtc ? joined : session.ScheduledStartAtUtc;
            return (int)Math.Floor((DateTime.UtcNow - start).TotalSeconds);
        }

        private async Task MoveBatchToDormantIfCourseCompletedAsync(ClassSession current, CancellationToken cancellationToken)
        {
            var batch = await _unitOfWork.Repository<Batch>().GetByIdAsync(current.BatchId!.Value, cancellationToken);
            if (batch is null || batch.Status != BatchStatus.Active)
            {
                return;
            }

            var course = await _unitOfWork.Repository<Course>().GetByIdAsync(batch.CourseId, cancellationToken);
            if (course is null)
            {
                return;
            }

            var completedBefore = await _unitOfWork.Repository<ClassSession>().Query()
                .CountAsync(s => s.BatchId == batch.Id && s.Status == SessionStatus.Completed, cancellationToken);

            // +1 for the session being completed in this unit of work (not yet saved)
            if (completedBefore + 1 >= course.TotalSessions)
            {
                batch.Status = BatchStatus.Dormant;
                batch.CompletedAtUtc = DateTime.UtcNow;
                await ExpireSubscriptionsForCompletedBatchAsync(batch, cancellationToken);
            }
        }

        /// <summary>
        /// A Subscription has no direct link to a Batch — only ChildId + PackagePlanId — so
        /// there's no FK this could join on directly. Instead: find the children who were
        /// actively enrolled in this (now finished) batch, then find their Active subscriptions
        /// whose plan is for the SAME course this batch just ran. Those subscriptions were
        /// paying for a course that has now finished, so leaving them Active would let
        /// BillingBackgroundService keep invoicing for it indefinitely.
        /// Edge case accepted: a child enrolled in two concurrent batches of the same course
        /// would have that subscription expired when either batch finishes first.
        /// </summary>
        private async Task ExpireSubscriptionsForCompletedBatchAsync(Batch batch, CancellationToken cancellationToken)
        {
            var childIds = await _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => e.BatchId == batch.Id && e.Status == EnrollmentStatus.Active)
                .Select(e => e.ChildId)
                .ToListAsync(cancellationToken);
            if (childIds.Count == 0)
            {
                return;
            }

            var subscriptions = await _unitOfWork.Repository<Subscription>().TrackedQuery()
                .Where(s => childIds.Contains(s.ChildId)
                    && s.Status == SubscriptionStatus.Active
                    && s.PackagePlan.CourseId == batch.CourseId)
                .ToListAsync(cancellationToken);

            foreach (var subscription in subscriptions)
            {
                subscription.Status = SubscriptionStatus.Expired;
                subscription.NextBillingAtUtc = null;
            }
        }

        /// <summary>
        /// Every teacher's fixed demo room: their permanent personal meeting room (the same one
        /// GET /api/users/me/meeting-room mints), so a demo's join link is stable regardless of
        /// which screen scheduled it, rather than a new random room each time. Mints the room on
        /// first use, same convention as UsersController.MyMeetingRoom and
        /// DemoBookingService.EnsureTeacherMeetingRoomAsync (this is that same helper,
        /// duplicated rather than shared — the two services don't have a common base to hang a
        /// shared helper off of). Caller is responsible for SaveChangesAsync.
        /// </summary>
        private async Task<TeacherProfile> EnsureTeacherMeetingRoomAsync(Guid teacherProfileId, CancellationToken cancellationToken)
        {
            var teacher = await _unitOfWork.Repository<TeacherProfile>().TrackedQuery()
                .Include(t => t.User)
                .FirstOrDefaultAsync(t => t.Id == teacherProfileId, cancellationToken)
                ?? throw new NotFoundException(nameof(TeacherProfile), teacherProfileId);

            if (string.IsNullOrEmpty(teacher.User.PersonalMeetingRoomId))
            {
                teacher.User.PersonalMeetingRoomId = $"trn-personal-{Guid.NewGuid():N}";
                _unitOfWork.Repository<User>().Update(teacher.User);
            }

            return teacher;
        }

        /// <summary>
        /// Scheduling conflict / availability check: blocks double-booking a teacher across
        /// batches, and blocks slots inside an approved leave window.
        /// </summary>
        private async Task EnsureTeacherIsFreeAsync(
            Guid teacherProfileId,
            DateTime startUtc,
            DateTime endUtc,
            CancellationToken cancellationToken,
            Guid? excludeSessionId = null)
        {
            var conflict = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.TeacherProfileId == teacherProfileId
                            && s.Id != excludeSessionId
                            && (s.Status == SessionStatus.Scheduled
                                || s.Status == SessionStatus.InProgress
                                || s.Status == SessionStatus.CarriedForward)
                            && s.ScheduledStartAtUtc < endUtc
                            && s.ScheduledEndAtUtc > startUtc)
                .OrderBy(s => s.ScheduledStartAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
            if (conflict is not null)
            {
                throw new DomainValidationException(
                    $"The teacher already has a session from {DateTimeDisplay.ToLocal(conflict.ScheduledStartAtUtc)} to {DateTimeDisplay.ToLocal(conflict.ScheduledEndAtUtc)}.");
            }

            await EnsureTeacherNotOnLeaveAsync(teacherProfileId, startUtc, endUtc, cancellationToken);
        }

        /// <summary>Blocks a slot inside an approved leave window (also used by bulk schedule edits).</summary>
        private async Task EnsureTeacherNotOnLeaveAsync(
            Guid teacherProfileId, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
        {
            var onLeave = await _unitOfWork.Repository<LeaveRequest>().ExistsAsync(
                l => l.TeacherProfileId == teacherProfileId
                     && l.Status == LeaveStatus.Approved
                     && (l.IsClassWise
                         // A class-wise leave's own Start/End is just the min/max of the picked
                         // classes, so the span between them is NOT leave — only the picked
                         // classes' own slots are.
                         ? l.Sessions.Any(ls => ls.ClassSession.ScheduledStartAtUtc < endUtc
                                                && ls.ClassSession.ScheduledEndAtUtc > startUtc)
                         : l.StartAtUtc < endUtc && l.EndAtUtc > startUtc),
                cancellationToken);
            if (onLeave)
            {
                throw new DomainValidationException("The teacher is on approved leave during this slot.");
            }
        }

        /// <summary>
        /// The unique (batch, start) index covers every non-cancelled session, so booking a slot a
        /// batch already has a session on (e.g. a completed or rescheduled one) used to surface as
        /// a bare 500 ("Something went wrong on our side"). Fails with the actual reason instead.
        /// </summary>
        private async Task EnsureBatchSlotFreeAsync(
            Guid? batchId, DateTime startUtc, Guid? excludeSessionId, CancellationToken cancellationToken)
        {
            if (batchId is null)
            {
                return;
            }

            var existing = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.BatchId == batchId
                    && s.Id != excludeSessionId
                    && s.Status != SessionStatus.Cancelled
                    && s.ScheduledStartAtUtc == startUtc)
                .Select(s => new { s.Status })
                .FirstOrDefaultAsync(cancellationToken);
            if (existing is not null)
            {
                throw new DomainValidationException(
                    $"This batch already has a {existing.Status} session at {DateTimeDisplay.ToLocal(startUtc)}. " +
                    "Pick a different time, or cancel that session first.");
            }
        }

        /// <summary>Booking confirmation email to the teacher (and demo parents get theirs via DemoBookingService).</summary>
        private async Task SendBookingConfirmationAsync(ClassSession session, CancellationToken cancellationToken)
        {
            var teacher = await _unitOfWork.Repository<TeacherProfile>().Query()
                .Include(t => t.User)
                .FirstOrDefaultAsync(t => t.Id == session.TeacherProfileId, cancellationToken);
            if (teacher is null)
            {
                return;
            }

            await _notificationService.SendTemplatedEmailAsync(
                teacher.User.Id,
                teacher.User.Email,
                NotificationType.BookingConfirmation,
                "class-scheduled",
                new Dictionary<string, string>
                {
                    ["TeacherFirstName"] = teacher.User.FirstName,
                    ["SessionType"] = session.Type.ToString(),
                    ["StartAtLocal"] = DateTimeDisplay.ToLocal(session.ScheduledStartAtUtc, teacher.User.TimeZoneId),
                    ["EndAtLocal"] = DateTimeDisplay.ToLocal(session.ScheduledEndAtUtc, teacher.User.TimeZoneId),
                },
                cancellationToken);
        }

        public async Task RecordEngagementAsync(
            Guid sessionId,
            RecordEngagementRequest request,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            await EnsureSessionParticipantAsync(session, cancellationToken);

            var repository = _unitOfWork.Repository<EngagementEvent>();
            foreach (var entry in request.Events)
            {
                await repository.AddAsync(
                    new EngagementEvent
                    {
                        ClassSessionId = sessionId,
                        ChildId = entry.ChildId,
                        ParticipantName = entry.ParticipantName.Trim(),
                        Type = entry.Type,
                        Value = entry.Value,
                    },
                    cancellationToken);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        /// <summary>
        /// Engagement is posted by whoever is actually in the live class (teacher or
        /// a parent/student), so this endpoint stays open to any signed-in role —
        /// but the caller must genuinely belong to this specific session, or anyone
        /// could spam engagement history for a class they have no part in.
        /// </summary>
        private async Task EnsureSessionParticipantAsync(ClassSession session, CancellationToken cancellationToken)
        {
            var userId = _currentUser.UserId
                ?? throw new UnauthorizedException("Not signed in.");

            if (!await IsSessionParticipantAsync(session, userId, cancellationToken))
            {
                throw new ForbiddenException("You do not have access to this session.");
            }
        }

        public async Task<bool> IsSessionParticipantAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken);
            return session is not null && await IsSessionParticipantAsync(session, userId, cancellationToken);
        }

        private async Task<bool> IsSessionParticipantAsync(ClassSession session, Guid userId, CancellationToken cancellationToken)
        {
            var user = await _unitOfWork.Repository<User>().GetByIdAsync(userId, cancellationToken);
            if (user is null)
            {
                return false;
            }

            if (user.Role == UserRole.Admin)
            {
                return true;
            }

            if (user.Role == UserRole.Teacher)
            {
                return await _unitOfWork.Repository<TeacherProfile>()
                    .ExistsAsync(t => t.Id == session.TeacherProfileId && t.UserId == userId, cancellationToken);
            }

            if (user.Role == UserRole.Parent && session.BatchId.HasValue)
            {
                // Active only: a withdrawn/completed enrollment must not keep live-room
                // access — mirrors AcademicOpsService.CaptureJoinAttendanceAsync's own filter,
                // which this check used to be looser than (attendance wasn't captured for a
                // non-active enrollment even though the room let them in).
                var enrolledChildren = await _unitOfWork.Repository<BatchEnrollment>().Query()
                    .Where(e => e.BatchId == session.BatchId.Value && e.Status == EnrollmentStatus.Active)
                    .Join(_unitOfWork.Repository<Child>().Query(), e => e.ChildId, c => c.Id, (e, c) => new { c.Id, c.ParentProfileId, ParentUserId = c.ParentProfile.UserId })
                    .Where(c => c.ParentUserId == userId)
                    .ToListAsync(cancellationToken);
                if (enrolledChildren.Count == 0)
                {
                    return false;
                }

                // FeeSuspension existed but nothing here ever checked it -- a suspended parent
                // could already join their child's live class via this exact path despite the
                // entity's own doc comment ("cannot join live sessions"). Blocked only when
                // EVERY one of this parent's enrolled children in this specific batch is
                // suspended -- a sibling sharing the batch with fees current still gets in.
                foreach (var child in enrolledChildren)
                {
                    if (!await SuspensionCheck.IsChildBlockedAsync(_unitOfWork, child.ParentProfileId, child.Id, cancellationToken))
                    {
                        return true;
                    }
                }
                return false;
            }

            // A demo session has no batch — the lead is a DemoBooking (parent may not have
            // an account yet), so a registered parent joining their own demo is matched by
            // email instead of a BatchEnrollment. Covers both the primary contact and any
            // additional invited parent/guardian on the booking (DemoParticipant.Email).
            if (user.Role == UserRole.Parent && session.BatchId is null && !string.IsNullOrWhiteSpace(user.Email))
            {
                return await _unitOfWork.Repository<DemoBooking>().Query()
                    .Where(b => b.ClassSessionId == session.Id)
                    .AnyAsync(
                        b => b.ParentEmail.ToLower() == user.Email.ToLower()
                            || b.Participants.Any(p => p.Email != null && p.Email.ToLower() == user.Email.ToLower()),
                        cancellationToken);
            }

            // The admin team (RM, Coordinator, Management, Founder, ...) can drop into any
            // ongoing/upcoming class or demo as a monitor — not scoped to a specific
            // batch/session the way Parent/Teacher are. Client requirement: "no additional
            // permission or approval" beyond being an authorised admin member, so seeing the
            // academy calendar (SessionCalendarManagement:View, baseline for every admin-team
            // preset — see RequiredSystemRolePermissions) is the whole test; it used to demand
            // the scheduling Edit grant only the Coordinator preset carried. A Sub Admin with no
            // calendar access at all (e.g. a billing-only account) is still refused.
            if (user.Role == UserRole.SubAdmin)
            {
                return await _unitOfWork.Repository<SubAdminPermission>().ExistsAsync(
                    p => p.UserId == userId && p.Module == nameof(PermissionModule.SessionCalendarManagement) && p.CanView,
                    cancellationToken);
            }

            // Admission team: always carries SessionCalendarManagement:View (required grant) and
            // runs the demo pipeline, so it can monitor any class the same way.
            if (user.Role == UserRole.AdmissionTeam)
            {
                return true;
            }

            return false;
        }

        public async Task<Guid> ResolveCurrentSessionIdAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            var currentId = sessionId;
            // Bounded, not a plain "follow until null": a data bug that somehow formed a cycle
            // must not hang this request forever — no genuine reschedule chain should ever get
            // remotely this deep.
            for (var hop = 0; hop < 50; hop++)
            {
                var status = await _unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.Id == currentId)
                    .Select(s => (SessionStatus?)s.Status)
                    .FirstOrDefaultAsync(cancellationToken);
                if (status is null or not SessionStatus.Rescheduled)
                {
                    // Doesn't exist (let the caller's own not-found handling fire against the
                    // ORIGINAL id) or isn't rescheduled — this is the current, live session.
                    return await ResolveWrongDayPickAsync(currentId, cancellationToken);
                }

                var next = await _unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.RescheduledFromSessionId == currentId)
                    .Select(s => (Guid?)s.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (next is null)
                {
                    // Rescheduled but nothing claims to be its replacement — shouldn't happen
                    // (RescheduleAsync always creates one in the same transaction) — stop on
                    // this data inconsistency rather than loop.
                    return currentId;
                }
                currentId = next.Value;
            }
            return currentId;
        }

        // How far ahead a not-yet-started class has to be before a join to it is treated as a
        // wrong-day pick, and how early before its start a class counts as "on right now".
        private static readonly TimeSpan WrongDayPickMinLead = TimeSpan.FromHours(12);
        private static readonly TimeSpan OpenNowLeadIn = TimeSpan.FromMinutes(30);

        /// <summary>
        /// Confirmed live (6 Oct 2026, batch "zayd"): Join is open at all times, so at 01:58 the
        /// teacher opened NEXT week's class (13 Oct 02:00) instead of that day's 02:00 one. Each
        /// class has its own video room, so teacher and student sat in two different rooms; the
        /// real class was marked Teacher No-Show, and the 13 Oct class was started + completed a
        /// week early -- so on 13 Oct the parent had no class to join and it all happened again.
        /// When the class asked for hasn't started and is more than half a day away, but the same
        /// batch has a class on right now, that one is what the caller meant. Anything else --
        /// no batch, nothing on now, a same-day early start -- is returned untouched.
        /// </summary>
        private async Task<Guid> ResolveWrongDayPickAsync(Guid sessionId, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            var asked = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.Id == sessionId)
                .Select(s => new { s.BatchId, s.Status, s.ScheduledStartAtUtc })
                .FirstOrDefaultAsync(cancellationToken);
            if (asked?.BatchId is not Guid batchId
                || asked.Status is not (SessionStatus.Scheduled or SessionStatus.CarriedForward)
                || asked.ScheduledStartAtUtc - now < WrongDayPickMinLead)
            {
                return sessionId;
            }

            var opensBy = now + OpenNowLeadIn;
            var onNow = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.BatchId == batchId
                    && s.Id != sessionId
                    && (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.CarriedForward || s.Status == SessionStatus.InProgress)
                    && s.ScheduledStartAtUtc <= opensBy
                    && s.ScheduledEndAtUtc >= now)
                .OrderBy(s => s.ScheduledStartAtUtc)
                .Select(s => (Guid?)s.Id)
                .FirstOrDefaultAsync(cancellationToken);
            return onNow ?? sessionId;
        }

        /// <summary>
        /// Confirmed live (17 Oct 2026, Lekshana): two classes back to back for one child, in two
        /// different batches. Join stays open for hours after a class ends, so at 1:30 the parent
        /// kept pressing Join on the 12:30 class -- its own room -- while the 1:30 teacher waited in
        /// the 1:30 room; neither could see the other. When a parent joins a class that is already
        /// over and one of their children (enrolled in that class's batch) has another class on
        /// right now, that is the class they meant. Returns null when there is nothing to redirect.
        /// </summary>
        private async Task<ClassSession?> FindChildsClassOnNowAsync(ClassSession asked, Guid parentUserId, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            var isOver = asked.Status == SessionStatus.Completed
                || (asked.Status != SessionStatus.InProgress && now > asked.ScheduledEndAtUtc);
            if (!isOver || asked.BatchId is not Guid batchId)
            {
                return null;
            }

            var childIds = await _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => e.BatchId == batchId && e.Status == EnrollmentStatus.Active)
                .Join(_unitOfWork.Repository<Child>().Query(), e => e.ChildId, c => c.Id, (e, c) => c)
                .Join(_unitOfWork.Repository<ParentProfile>().Query(), c => c.ParentProfileId, p => p.Id, (c, p) => new { c.Id, p.UserId })
                .Where(x => x.UserId == parentUserId)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
            if (childIds.Count == 0)
            {
                return null;
            }

            var theirBatchIds = _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => childIds.Contains(e.ChildId) && e.Status == EnrollmentStatus.Active)
                .Select(e => e.BatchId);
            var opensBy = now + OpenNowLeadIn;
            return await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.Id != asked.Id
                    && s.BatchId != null && theirBatchIds.Contains(s.BatchId.Value)
                    && (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.CarriedForward || s.Status == SessionStatus.InProgress)
                    && !string.IsNullOrEmpty(s.MeetingRoomId)
                    && s.ScheduledStartAtUtc <= opensBy
                    && s.ScheduledEndAtUtc >= now)
                .OrderBy(s => s.ScheduledStartAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
        }

        private static DateTime JoinClosesAtUtc(ClassSession session)
        {
            var afterEnd = session.ScheduledEndAtUtc + TeacherLateJoinGrace;
            var endOfDay = ClassDay.EndOfDayUtc(session.ScheduledStartAtUtc);
            return session.Status switch
            {
                SessionStatus.Scheduled or SessionStatus.CarriedForward => afterEnd > endOfDay ? afterEnd : endOfDay,
                SessionStatus.TeacherNoShow => endOfDay,
                _ => afterEnd,
            };
        }

        public async Task<JitsiJoinDto> GetJitsiJoinAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default)
        {
            // Confirmed live: a teacher and a student, each joining from their own portal after
            // an admin edited (rescheduled) the class, ended up with two different-but-both-
            // "valid" session ids for what they both thought was the same class — most often
            // because one of them still had the page open from before the edit and never
            // reloaded the now-stale list it was showing. Both landed in the same Jitsi video
            // room regardless (MeetingRoomId carries over on a reschedule), so the call itself
            // looked completely fine to both — but the ClassroomHub group is keyed by session
            // id, so neither's People roster or whiteboard ever synced with the other. Resolving
            // to the current session before doing anything else means it no longer matters which
            // id either side started from — same fix for the exact same symptom already found
            // and shipped for one specific cause (a stale DemoBooking link) now covers every
            // cause of it, including a browser tab that's simply been open since before the edit.
            var resolvedSessionId = await ResolveCurrentSessionIdAsync(sessionId, cancellationToken);
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(resolvedSessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            if (string.IsNullOrWhiteSpace(session.MeetingRoomId))
            {
                throw new DomainValidationException("This session has no meeting room yet.");
            }

            var user = await _unitOfWork.Repository<User>().GetByIdAsync(userId, cancellationToken)
                ?? throw new UnauthorizedException("Not signed in.");

            if (!await IsSessionParticipantAsync(session, userId, cancellationToken))
            {
                throw new ForbiddenException("You do not have access to this session.");
            }

            if (user.Role == UserRole.Parent
                && await FindChildsClassOnNowAsync(session, userId, cancellationToken) is ClassSession onNow)
            {
                session = onNow;
            }

            // Mirrors the frontend's own join-window rule (parent/utils.ts isJoinable: 10
            // minutes before start until the scheduled end) — only enforced client-side before
            // this, so a real, usable room + token was one direct GET away for any session at
            // any time, past or weeks out, regardless of what the join button showed.
            //
            // Admin/SubAdmin-monitor is the one exception: admin/Sessions.tsx and
            // coordinator/Calendar.tsx both deliberately show "Join" for every
            // scheduled/demo session regardless of how far out it is — "Admin had no way at
            // all to drop into a live class from this screen" is that feature's own comment —
            // so this check applying to them too silently broke the button with "This class
            // hasn't opened for joining yet." on anything more than 10 minutes away. A genuine
            // participant (Teacher/Parent) still only gets the real join window.
            var isMonitor = user.Role is UserRole.Admin or UserRole.SubAdmin or UserRole.AdmissionTeam;
            // Client (reported live, repeatedly): Join must be open "at all times for everyone" --
            // teachers and parents (staff monitors already had no window). A genuine participant
            // (checked above) can join any time before the class and until 3 hours after its end,
            // even once it was ended. Only a class that was cancelled or moved is closed. A class
            // nobody has started stays open until midnight of its day, then expires (ClassDay).
            var isParticipant = !isMonitor;
            var now = DateTime.UtcNow;
            if (isParticipant)
            {
                if (session.Status is SessionStatus.Cancelled or SessionStatus.Rescheduled)
                {
                    throw new DomainValidationException("This class was cancelled or moved, so it can't be joined.");
                }
                if (session.Status != SessionStatus.InProgress && now > JoinClosesAtUtc(session))
                {
                    throw new DomainValidationException("This class has already ended.");
                }
            }
            // This deployment's Jitsi has no duration cap (see docs/LONG_DURATION_SESSIONS.md) and
            // JitsiLive.tsx's own "Continue Class" flow exists specifically so classes can legitimately
            // run past ScheduledEndAtUtc — but this check, enforced against the wall clock alone, still
            // refused a rejoin for anyone (teacher or student) who disconnected after that instant, even
            // with the class actively InProgress. Confirmed live gap, not a Jitsi limitation. InProgress
            // sessions get no time cutoff at all now; a still-Scheduled session (never actually started)
            // keeps the original cutoff so a stale/abandoned booking can't be joined indefinitely.
            var withinCompletedGrace = session.Status == SessionStatus.Completed
                && now <= (session.ActualEndAtUtc ?? session.ScheduledEndAtUtc) + RejoinGraceAfterCompleted;
            if (!isMonitor && !isParticipant && !withinCompletedGrace && session.Status != SessionStatus.InProgress && now > session.ScheduledEndAtUtc)
            {
                throw new DomainValidationException("This class has already ended.");
            }

            // Only the teacher admits students: Jitsi hands the host role to whoever is first into an
            // empty room, so a child arriving before the teacher became the moderator and could let
            // others in. A parent/student therefore gets no join token until the teacher is in the
            // class; the classroom screen keeps asking (409) until she arrives.
            if (user.Role == UserRole.Parent && !IsTeacherInClassroom(session.Id))
            {
                throw new ConflictException("Waiting for the teacher to start the class. You'll be let in once the teacher is in the room.");
            }

            var jitsiConfigJson = await _unitOfWork.Repository<Integration>().Query()
                .Where(i => i.Key == "jitsi")
                .Select(i => i.ConfigJson)
                .FirstOrDefaultAsync(cancellationToken);
            var domain = JitsiLinkBuilder.ResolveDomain(jitsiConfigJson);
            // Admin-team monitors join as moderators too: a non-moderator lands in the class's
            // lobby (DefaultLobbyEnabled) and has to wait for the teacher to admit them, which
            // is exactly the "approval to enter" the client asked to remove for the admin team.
            var moderator = isMonitor || user.Role == UserRole.Teacher;

            var token = _jitsiTokenService.CreateToken(
                domain,
                jitsiConfigJson,
                session.MeetingRoomId,
                $"{user.FirstName} {user.LastName}".Trim(),
                user.Email,
                moderator,
                // A couple of hours past the scheduled end covers overruns without leaving a
                // token that's valid indefinitely — it dies with the class, not with the link.
                // QA-04: never already expired — an InProgress class that overran its scheduled end by
                // more than 2h (allowed to rejoin, see above) used to get a token dead on arrival.
                session.ScheduledEndAtUtc.AddHours(2) > now.AddHours(2) ? session.ScheduledEndAtUtc.AddHours(2) : now.AddHours(2));

            var staffNames = new List<string>();
            // The host (teacher/admin) classroom is what answers knocks, so only it needs the list —
            // staff monitors are moderators too now, but never admit anyone from their raw Jitsi tab.
            if (user.Role is UserRole.Teacher or UserRole.Admin)
            {
                // Staff (Admin/RM/Coordinator/Counselor/Admission/Management) enter without
                // knocking: the moderator's classroom screen auto-admits these names from the
                // waiting room. Name-matched because Jitsi's knock event carries only a display
                // name; the real fix is server-side lobby bypass (see JITSI_ARCHITECTURE.md).
                var staff = (await _unitOfWork.Repository<User>().Query()
                        .Where(u => u.Id != user.Id && u.Status == UserStatus.Active
                            && (u.Role == UserRole.Admin || u.Role == UserRole.SubAdmin || u.Role == UserRole.AdmissionTeam))
                        .Select(u => new { u.FirstName, u.LastName })
                        .ToListAsync(cancellationToken))
                    .Select(u => $"{u.FirstName} {u.LastName}".Trim())
                    .Where(n => n.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // A name is only usable as a "this is staff" signal if nobody outside staff
                // (a parent or a teacher) carries the same one — otherwise that person would be
                // waved in from the waiting room too. Such a name falls back to a manual admit.
                var firstNames = staff.Select(n => n.Split(' ')[0].ToLower()).Distinct().ToList();
                var nonStaff = (await _unitOfWork.Repository<User>().Query()
                        .Where(u => (u.Role == UserRole.Parent || u.Role == UserRole.Teacher) && firstNames.Contains(u.FirstName.ToLower()))
                        .Select(u => new { u.FirstName, u.LastName })
                        .ToListAsync(cancellationToken))
                    .Select(u => $"{u.FirstName} {u.LastName}".Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                staffNames = staff.Where(n => !nonStaff.Contains(n)).ToList();
            }

            return new JitsiJoinDto
            {
                SessionId = session.Id,
                Room = session.MeetingRoomId,
                Domain = domain,
                Token = token,
                ScheduledStartAtUtc = session.ScheduledStartAtUtc,
                ScheduledEndAtUtc = session.ScheduledEndAtUtc,
                IsDemo = session.Type == SessionType.Demo,
                DisplayName = $"{user.FirstName} {user.LastName}".Trim(),
                IsMonitor = isMonitor,
                IsSessionTeacher = user.Role == UserRole.Teacher
                    && await _unitOfWork.Repository<TeacherProfile>().ExistsAsync(t => t.Id == session.TeacherProfileId && t.UserId == user.Id, cancellationToken),
                StaffNames = staffNames,
            };
        }

        /// <summary>True while the session's own teacher (or an admin hosting it) is connected to the
        /// classroom -- or was, within the last few minutes (a blink in her connection must not lock
        /// children out for the whole class).</summary>
        private bool IsTeacherInClassroom(Guid sessionId) =>
            _presenceTracker.IsPresentOrRecentlyLeft(sessionId.ToString(), "teacher", TeacherPresenceGrace);

        private static readonly TimeSpan TeacherPresenceGrace = TimeSpan.FromMinutes(5);

        public async Task<IReadOnlyList<GuestLinkStudentDto>> GetGuestLinkStudentsAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            var resolvedSessionId = await ResolveCurrentSessionIdAsync(sessionId, cancellationToken);
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(resolvedSessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            if (session.BatchId is not Guid batchId)
            {
                return Array.Empty<GuestLinkStudentDto>();
            }

            return await _unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => e.BatchId == batchId && e.Status == EnrollmentStatus.Active)
                .Join(_unitOfWork.Repository<Child>().Query(), e => e.ChildId, c => c.Id, (e, c) => c)
                .Join(_unitOfWork.Repository<ParentProfile>().Query(), c => c.ParentProfileId, p => p.Id, (c, p) => new { Child = c, ParentUserId = p.UserId })
                .Join(_unitOfWork.Repository<User>().Query(), cp => cp.ParentUserId, u => u.Id, (cp, u) => new GuestLinkStudentDto
                {
                    ChildId = cp.Child.Id,
                    ChildName = (cp.Child.FirstName + " " + cp.Child.LastName).Trim(),
                    ParentName = (u.FirstName + " " + u.LastName).Trim(),
                    ParentPhone = u.Phone,
                })
                .OrderBy(s => s.ChildName)
                .ToListAsync(cancellationToken);
        }

        public async Task<GuestLinkDto> CreateGuestLinkAsync(Guid sessionId, Guid? childId, CancellationToken cancellationToken = default)
        {
            var resolvedSessionId = await ResolveCurrentSessionIdAsync(sessionId, cancellationToken);
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(resolvedSessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            if (string.IsNullOrWhiteSpace(session.MeetingRoomId))
            {
                throw new DomainValidationException("This session has no meeting room yet.");
            }

            if (childId is Guid cid)
            {
                var isActiveEnrollment = session.BatchId is Guid batchId && await _unitOfWork.Repository<BatchEnrollment>()
                    .ExistsAsync(e => e.BatchId == batchId && e.ChildId == cid && e.Status == EnrollmentStatus.Active, cancellationToken);
                if (!isActiveEnrollment)
                {
                    throw new DomainValidationException("That student isn't enrolled in this session's batch.");
                }
            }

            // Outer safety bound only -- GetGuestJoinAsync re-checks the session's live status/
            // time on every open, so this just stops a never-used link from staying mintable
            // indefinitely rather than being the thing that actually governs reuse.
            //
            // Bug fixed 2026-09-16: for a session whose scheduled end is already more than a day
            // in the past (nothing stops an admin/RM from opening "Copy Guest Link" on an old,
            // completed session), ScheduledEndAtUtc.AddDays(1) lands BEFORE DateTime.UtcNow --
            // JwtSecurityToken's constructor requires expires > notBefore (notBefore being "now"
            // below in JwtTokenService) and throws otherwise, which surfaced as an unhandled 500
            // ("Couldn't create the guest link — An unexpected error occurred") in production.
            // Clamped to never be earlier than a short margin past now, same "still bounded, not
            // a real gate" reasoning as this comment already describes -- GetGuestJoinAsync's own
            // live-status check is what actually rejects joining a long-over class, not this.
            var guestLinkExpiresAtUtc = session.ScheduledEndAtUtc.AddDays(1);
            if (guestLinkExpiresAtUtc <= DateTime.UtcNow)
            {
                guestLinkExpiresAtUtc = DateTime.UtcNow.AddHours(1);
            }
            var guestToken = _tokenService.CreateGuestJoinToken(session.Id, childId, guestLinkExpiresAtUtc);
            return new GuestLinkDto { Token = guestToken.AccessToken, ExpiresAtUtc = guestLinkExpiresAtUtc };
        }

        public async Task<GuestLinkDto> CreateGuestLinkForParticipantAsync(Guid sessionId, string guestName, string? guestEmail, CancellationToken cancellationToken = default)
        {
            var resolvedSessionId = await ResolveCurrentSessionIdAsync(sessionId, cancellationToken);
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(resolvedSessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            if (string.IsNullOrWhiteSpace(session.MeetingRoomId))
            {
                throw new DomainValidationException("This session has no meeting room yet.");
            }

            // A long-lived outer bound, not the AddDays(1)-past-scheduled-end one
            // CreateGuestLinkAsync above uses -- GetGuestJoinAsync deliberately skips its own
            // live-status gate for this "named guest" token shape (see that method's own
            // comment), so this outer expiry is the only thing bounding it at all, and it needs
            // to outlive "revisited weeks later" the same way the DemoBookingService redirect
            // this replaces always has (its own old JoinTokenLifetime was 5 years, for the same
            // "still bounded, not literally forever" reasoning).
            var guestToken = _tokenService.CreateGuestJoinToken(
                session.Id, childId: null, DateTime.UtcNow.AddYears(5), guestName, guestEmail);
            return new GuestLinkDto { Token = guestToken.AccessToken };
        }

        public async Task<GuestJoinDto> GetGuestJoinAsync(string token, CancellationToken cancellationToken = default)
        {
            var parsed = _tokenService.ValidateGuestJoinToken(token)
                ?? throw new DomainValidationException("This link is invalid or has expired.");

            var resolvedSessionId = await ResolveCurrentSessionIdAsync(parsed.SessionId, cancellationToken);
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(resolvedSessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), resolvedSessionId);

            if (string.IsNullOrWhiteSpace(session.MeetingRoomId))
            {
                throw new DomainValidationException("This class has no meeting room yet.");
            }

            // A "named guest" link (DemoBookingService.CreateGuestLinkForParticipantAsync -- a
            // Demo lead's own join link, no Child/BatchEnrollment row to check) deliberately
            // skips the live status/time gate below entirely: it replaces the old raw-Jitsi demo
            // redirect, which had no such gate either ("Deliberately no time-based cutoff: a demo
            // that ran long, got revisited weeks later for a recap, or whose invite just sat
            // unopened all still resolve" -- see ResolveLiveJoinUrlAsync's own doc comment). Only
            // a childId-bound or generic RM/Admin/Coordinator Guest Link -- the client's explicit
            // "expires at session end/Completed" requirement -- gets the strict check.
            var isNamedGuest = !string.IsNullOrWhiteSpace(parsed.GuestName);
            if (!isNamedGuest)
            {
                // Live status/time check -- deliberately NOT relying on the guest token's own
                // (generous) expiry alone, so a link dies the instant the class is marked
                // Completed or Cancelled even if that happens well before its outer expiry bound.
                var now = DateTime.UtcNow;
                if (session.Status == SessionStatus.Cancelled)
                {
                    throw new DomainValidationException("This class was cancelled.");
                }
                if (session.Status == SessionStatus.Completed)
                {
                    throw new DomainValidationException("This class has already ended.");
                }
                if (now < session.ScheduledStartAtUtc.AddMinutes(-10))
                {
                    throw new DomainValidationException("This class hasn't opened for joining yet.");
                }
                var notStarted = session.Status is SessionStatus.Scheduled or SessionStatus.CarriedForward;
                var closesAt = notStarted ? ClassDay.EndOfDayUtc(session.ScheduledStartAtUtc) : session.ScheduledEndAtUtc;
                if (session.Status != SessionStatus.InProgress && now > closesAt && now > session.ScheduledEndAtUtc)
                {
                    throw new DomainValidationException("This class has already ended.");
                }
            }

            var childId = parsed.ChildId;
            var displayName = "Guest";
            string? participantEmail = null;
            if (childId is Guid cid)
            {
                var stillEnrolled = session.BatchId is Guid batchId && await _unitOfWork.Repository<BatchEnrollment>()
                    .ExistsAsync(e => e.BatchId == batchId && e.ChildId == cid && e.Status == EnrollmentStatus.Active, cancellationToken);
                var child = stillEnrolled ? await _unitOfWork.Repository<Child>().GetByIdAsync(cid, cancellationToken) : null;
                if (child is not null)
                {
                    displayName = $"{child.FirstName} {child.LastName}".Trim();
                }
                else
                {
                    // Defensive: the student was un-enrolled (or their record removed) after
                    // this link was generated. Fall back to a generic guest join rather than
                    // failing outright -- the class itself is still perfectly joinable.
                    childId = null;
                }
            }
            else if (isNamedGuest)
            {
                displayName = parsed.GuestName!;
                participantEmail = parsed.GuestEmail;
            }

            var jitsiConfigJson = await _unitOfWork.Repository<Integration>().Query()
                .Where(i => i.Key == "jitsi")
                .Select(i => i.ConfigJson)
                .FirstOrDefaultAsync(cancellationToken);
            var domain = JitsiLinkBuilder.ResolveDomain(jitsiConfigJson);

            // Based on "now", not session.ScheduledEndAtUtc: a named-guest (demo) join can
            // legitimately happen weeks after that timestamp (see isNamedGuest's own comment
            // above), and a token minted with an already-past expiry would be DOA. A couple of
            // hours past the moment of THIS open still covers a live class running long, same
            // intent the old ScheduledEndAtUtc-based expiry had for the still-time-gated case.
            var perOpenExpiresAtUtc = DateTime.UtcNow.AddHours(2);

            var jitsiToken = _jitsiTokenService.CreateToken(
                domain,
                jitsiConfigJson,
                session.MeetingRoomId,
                displayName,
                participantEmail,
                moderator: false,
                perOpenExpiresAtUtc);

            // Lets the landing page join the same interactive classroom (whiteboard, quiz,
            // roster, gamification) an ordinary logged-in student would -- see
            // CreateGuestClassroomHubToken's own doc comment for why this is a second, distinct
            // token from jitsiToken above (Jitsi's own call vs. this app's ClassroomHub).
            var hubToken = _tokenService.CreateGuestClassroomHubToken(
                session.Id, childId, displayName, perOpenExpiresAtUtc);

            return new GuestJoinDto
            {
                ScheduledStartAtUtc = session.ScheduledStartAtUtc,
                SessionId = session.Id,
                ChildId = childId,
                Room = session.MeetingRoomId,
                Domain = domain,
                Token = jitsiToken,
                DisplayName = displayName,
                SkipPrejoin = childId is not null || isNamedGuest,
                IsDemoGuest = isNamedGuest,
                HubToken = hubToken.AccessToken,
            };
        }

        public async Task<RecordingObserverJoinDto?> GetLiveObserverJoinAsync(string roomName, CancellationToken cancellationToken = default)
        {
            // Disambiguation is simpler than FinalizeJibriRecordingAsync's closest-scheduled-end
            // heuristic: "InProgress right now" is unambiguous for a room that can only be one
            // class at a time on this deployment, whereas finalize runs after the fact against
            // every historical session that ever used the room.
            var candidates = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.MeetingRoomId == roomName && s.Status == SessionStatus.InProgress)
                .ToListAsync(cancellationToken);

            // No live class in the room: if it's someone's Personal Meeting Room, the observer
            // joins that owner's own room instead -- its ClassroomHub group is keyed by the
            // owner's account id (see ClassroomHub.JoinSession's isPersonalRoomOwner check).
            Guid? personalRoomOwnerId = null;
            if (candidates.Count == 0)
            {
                personalRoomOwnerId = await _unitOfWork.Repository<User>().Query()
                    .Where(u => u.PersonalMeetingRoomId != null && u.PersonalMeetingRoomId == roomName)
                    .Select(u => (Guid?)u.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (personalRoomOwnerId is null)
                {
                    return null;
                }
            }

            // Shouldn't happen -- but FinalizeJibriRecordingAsync's own history shows "shouldn't
            // happen" has happened before for this same MeetingRoomId-sharing pattern. Earliest
            // start keeps this deterministic rather than throwing, since Jibri can't react to an
            // error here anyway.
            var hubSessionId = personalRoomOwnerId
                ?? (candidates.Count == 1
                    ? candidates[0]
                    : candidates.MinBy(s => s.ActualStartAtUtc ?? s.ScheduledStartAtUtc)!).Id;

            var jitsiConfigJson = await _unitOfWork.Repository<Integration>().Query()
                .Where(i => i.Key == "jitsi")
                .Select(i => i.ConfigJson)
                .FirstOrDefaultAsync(cancellationToken);
            var domain = JitsiLinkBuilder.ResolveDomain(jitsiConfigJson);
            // A generous ceiling rather than tied to ScheduledEndAtUtc like a real participant's
            // token -- a class running long shouldn't have its own recording observer's access
            // expire mid-capture.
            var expiresAtUtc = DateTime.UtcNow.AddHours(4);

            var token = _jitsiTokenService.CreateRecordingObserverToken(domain, jitsiConfigJson, roomName, expiresAtUtc);
            var hubToken = _tokenService.CreateRecordingObserverHubToken(hubSessionId, expiresAtUtc).AccessToken;

            return new RecordingObserverJoinDto
            {
                SessionId = hubSessionId,
                IsPersonalRoom = personalRoomOwnerId is not null,
                Room = roomName,
                Domain = domain,
                Token = token,
                HubToken = hubToken,
                ExpiresAtUtc = expiresAtUtc,
            };
        }

        public async Task<ClassroomSettingsDto> GetClassroomSettingsAsync(CancellationToken cancellationToken = default)
        {
            var configJson = await _unitOfWork.Repository<Integration>().Query()
                .Where(i => i.Key == "jitsi")
                .Select(i => i.ConfigJson)
                .FirstOrDefaultAsync(cancellationToken);

            return new ClassroomSettingsDto
            {
                Domain = JitsiLinkBuilder.ResolveDomain(configJson),
                AutoRecordEnabled = ReadAutoRecordEnabled(configJson),
                DefaultLobbyEnabled = ReadDefaultLobbyEnabled(configJson),
                RecordingMode = ReadRecordingMode(configJson),
                TeacherCanChooseRecording = ReadConfigFlag(configJson, "teacherRecordingChoice", true),
            };
        }

        /// <summary>Admin, or specifically this session's own assigned teacher — narrower than
        /// <see cref="IsSessionParticipantAsync"/>, which also lets an enrolled parent through.</summary>
        private async Task EnsurePresentationModeratorAsync(ClassSession session, Guid userId, CancellationToken cancellationToken)
        {
            var user = await _unitOfWork.Repository<User>().GetByIdAsync(userId, cancellationToken)
                ?? throw new UnauthorizedException("Not signed in.");

            if (user.Role == UserRole.Admin)
            {
                return;
            }

            var isAssignedTeacher = user.Role == UserRole.Teacher
                && await _unitOfWork.Repository<TeacherProfile>()
                    .ExistsAsync(t => t.Id == session.TeacherProfileId && t.UserId == userId, cancellationToken);
            if (!isAssignedTeacher)
            {
                throw new ForbiddenException("Only this class's own teacher can present a deck here.");
            }
        }

        public async Task<SessionPresentationDto> UploadPresentationAsync(
            Guid sessionId,
            Guid userId,
            string storageUrl,
            string originalFileName,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);
            await EnsurePresentationModeratorAsync(session, userId, cancellationToken);

            var repository = _unitOfWork.Repository<SessionPresentation>();
            // Replaces any prior deck for this session rather than accumulating one row per
            // upload — a teacher swapping decks mid-prep shouldn't leave orphaned old ones
            // behind, and there's only ever one "current" deck to present.
            var existing = await repository.TrackedQuery().FirstOrDefaultAsync(p => p.ClassSessionId == sessionId, cancellationToken);
            if (existing is not null)
            {
                existing.StorageUrl = storageUrl;
                existing.OriginalFileName = originalFileName;
            }
            else
            {
                existing = new SessionPresentation
                {
                    ClassSessionId = sessionId,
                    StorageUrl = storageUrl,
                    OriginalFileName = originalFileName,
                };
                await repository.AddAsync(existing, cancellationToken);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return ToPresentationDto(existing);
        }

        public async Task<SessionPresentationDto?> GetPresentationAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);
            if (!await IsSessionParticipantAsync(session, userId, cancellationToken))
            {
                throw new ForbiddenException("You do not have access to this session.");
            }

            var presentation = await _unitOfWork.Repository<SessionPresentation>().Query()
                .FirstOrDefaultAsync(p => p.ClassSessionId == sessionId, cancellationToken);
            return presentation is null ? null : ToPresentationDto(presentation);
        }

        private static SessionPresentationDto ToPresentationDto(SessionPresentation presentation) => new()
        {
            Id = presentation.Id,
            ClassSessionId = presentation.ClassSessionId,
            OriginalFileName = presentation.OriginalFileName,
            CreatedAtUtc = presentation.CreatedAtUtc,
        };

        public async Task<SessionPresentationDownloadDto> GetPresentationForDownloadAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);
            if (!await IsSessionParticipantAsync(session, userId, cancellationToken))
            {
                throw new ForbiddenException("You do not have access to this session.");
            }

            var presentation = await _unitOfWork.Repository<SessionPresentation>().Query()
                .FirstOrDefaultAsync(p => p.ClassSessionId == sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(SessionPresentation), sessionId);
            return new SessionPresentationDownloadDto { StorageUrl = presentation.StorageUrl, OriginalFileName = presentation.OriginalFileName };
        }

        /// <summary>"server" (default, today's behaviour), "browser" or "smart" — see ClassroomSettingsDto.RecordingMode.</summary>
        public static string ReadRecordingMode(string? configJson)
        {
            var value = ReadConfigValue(configJson, "recordingMode")?.Trim().ToLowerInvariant();
            return value is "browser" or "smart" ? value : "server";
        }

        private static bool ReadConfigFlag(string? configJson, string key, bool fallback) =>
            bool.TryParse(ReadConfigValue(configJson, key), out var parsed) ? parsed : fallback;

        private static string? ReadConfigValue(string? configJson, string key)
        {
            if (string.IsNullOrWhiteSpace(configJson)) return null;
            try
            {
                var config = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(configJson);
                return config is not null && config.TryGetValue(key, out var value) ? value : null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        /// <summary>Defaults to on (today's unconditional behaviour) until an admin explicitly turns it off.</summary>
        private static bool ReadAutoRecordEnabled(string? configJson)
        {
            if (string.IsNullOrWhiteSpace(configJson))
            {
                return true;
            }

            try
            {
                var config = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(configJson);
                if (config is not null && config.TryGetValue("autoRecord", out var value) && bool.TryParse(value, out var parsed))
                {
                    return parsed;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // Malformed config — keep the safe default.
            }

            return true;
        }

        /// <summary>Defaults to on: a student joining before the teacher shouldn't land straight in an
        /// empty, unattended room by default — an admin can turn this off if a centre prefers the old
        /// always-open behaviour. See DefaultLobbyEnabled's own doc comment.</summary>
        private static bool ReadDefaultLobbyEnabled(string? configJson)
        {
            if (string.IsNullOrWhiteSpace(configJson))
            {
                return true;
            }

            try
            {
                var config = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(configJson);
                if (config is not null && config.TryGetValue("defaultLobby", out var value) && bool.TryParse(value, out var parsed))
                {
                    return parsed;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // Malformed config — keep the safe default.
            }

            return true;
        }

        public async Task<IReadOnlyList<EngagementSummaryDto>> GetEngagementSummaryAsync(
            Guid sessionId,
            CancellationToken cancellationToken = default)
        {
            var session = await _unitOfWork.Repository<ClassSession>().GetByIdAsync(sessionId, cancellationToken)
                ?? throw new NotFoundException(nameof(ClassSession), sessionId);

            // Per-child engagement scores are exactly the "how is this student doing" data
            // the posting side (RecordEngagementAsync) already gates on participation.
            await EnsureSessionParticipantAsync(session, cancellationToken);

            return await BuildEngagementSummaryAsync(sessionId, cancellationToken);
        }

        /// <summary>
        /// The engagement roll-up itself, with no caller check: CompleteCoreAsync also runs from
        /// AbandonedClassCompletionBackgroundService, where there is no signed-in user, and going
        /// through GetEngagementSummaryAsync there threw "Not signed in." on every abandoned class
        /// (7 Oct 2026: 76 classes stuck InProgress). Callers that serve the data to a user must
        /// go through GetEngagementSummaryAsync.
        /// </summary>
        private async Task<IReadOnlyList<EngagementSummaryDto>> BuildEngagementSummaryAsync(
            Guid sessionId,
            CancellationToken cancellationToken)
        {
            var events = await _unitOfWork.Repository<EngagementEvent>().Query()
                .Where(e => e.ClassSessionId == sessionId)
                .ToListAsync(cancellationToken);

            return events
                .GroupBy(e => new { e.ParticipantName, e.ChildId })
                .Select(group =>
                {
                    var quizAttempts = group.Where(e => e.Type is EngagementEventType.QuizAttempt or EngagementEventType.QuizCorrect).Sum(e => e.Value);
                    var quizCorrect = group.Where(e => e.Type == EngagementEventType.QuizCorrect).Sum(e => e.Value);
                    var activity = group.Where(e => e.Type is EngagementEventType.ActivityClick or EngagementEventType.ActivityCompleted).Sum(e => e.Value);
                    var whiteboard = group.Where(e => e.Type == EngagementEventType.WhiteboardInteraction).Sum(e => e.Value);
                    var attention = group.Where(e => e.Type == EngagementEventType.AttentionPing).Sum(e => e.Value);
                    var screenShare = group.Where(e => e.Type == EngagementEventType.ScreenShareSeconds).Sum(e => e.Value);

                    var score = EngagementScoring.Score(quizCorrect, quizAttempts, activity, whiteboard, attention);

                    return new EngagementSummaryDto
                    {
                        ParticipantName = group.Key.ParticipantName,
                        ChildId = group.Key.ChildId,
                        QuizAttempts = quizAttempts,
                        QuizCorrect = quizCorrect,
                        ActivityInteractions = activity,
                        WhiteboardInteractions = whiteboard,
                        AttentionPings = attention,
                        ScreenShareSeconds = screenShare,
                        EngagementScore = score,
                        LearningOutcome = score >= 60 ? "on-track" : score >= 30 ? "needs-encouragement" : "needs-attention",
                    };
                })
                .OrderByDescending(s => s.EngagementScore)
                .ToList();
        }

        /// <summary>Builds the auto-generated fallback used by CompleteAsync when the teacher left the summary blank.</summary>
        private static string BuildAutoSummary(IReadOnlyList<EngagementSummaryDto> engagement)
        {
            if (engagement.Count == 0)
            {
                return "Class completed. No interactive engagement was recorded for this session.";
            }

            var avgScore = (int)Math.Round(engagement.Average(e => e.EngagementScore));
            var onTrack = engagement.Count(e => e.LearningOutcome == "on-track");
            var needsEncouragement = engagement.Count(e => e.LearningOutcome == "needs-encouragement");
            var needsAttention = engagement.Count(e => e.LearningOutcome == "needs-attention");

            var outcomeParts = new List<string>();
            if (onTrack > 0) outcomeParts.Add($"{onTrack} on track");
            if (needsEncouragement > 0) outcomeParts.Add($"{needsEncouragement} could use encouragement");
            if (needsAttention > 0) outcomeParts.Add($"{needsAttention} need{(needsAttention == 1 ? "s" : "")} attention");

            var summary = $"Class completed with {engagement.Count} participant{(engagement.Count == 1 ? "" : "s")} — " +
                $"average engagement score {avgScore}/100 ({string.Join(", ", outcomeParts)}).";

            var quizAttempts = engagement.Sum(e => e.QuizAttempts);
            if (quizAttempts > 0)
            {
                summary += $" {engagement.Sum(e => e.QuizCorrect)}/{quizAttempts} quiz answers correct.";
            }

            // Durable "was the whiteboard actually captured" signal (see
            // EngagementEventType.ScreenShareSeconds) -- silent when zero rather than warning,
            // since most sessions predate this feature and haven't adopted it yet; a warning
            // on every one of those would be noise, not signal.
            var screenShareSeconds = engagement.Sum(e => e.ScreenShareSeconds);
            if (screenShareSeconds > 0)
            {
                var screenShareMinutes = Math.Max(1, screenShareSeconds / 60);
                summary += $" Screen-shared for ~{screenShareMinutes} min — the recording should include the whiteboard.";
            }

            return summary;
        }

        private async Task NotifyAdminsOfTeacherNoShowAsync(ClassSession session, CancellationToken cancellationToken)
        {
            var admins = await _unitOfWork.Repository<User>().Query()
                .Where(u => u.Role == UserRole.Admin && u.Status == UserStatus.Active)
                .ToListAsync(cancellationToken);

            foreach (var admin in admins)
            {
                await _notificationService.SendTemplatedEmailAsync(
                    admin.Id,
                    admin.Email,
                    NotificationType.NoShowAlert,
                    "teacher-noshow-alert",
                    new Dictionary<string, string> { ["StartAtLocal"] = DateTimeDisplay.ToLocal(session.ScheduledStartAtUtc, admin.TimeZoneId) },
                    cancellationToken);
            }
        }

        /// <summary>One-time alert once a no-show chain hits MaxAutoCarryForwards and stops
        /// auto-rescheduling itself — sent for either party, unlike the teacher-only alert
        /// above, since a chain this long is itself the problem worth a human's attention
        /// (an abandoned lead, a batch that should have been archived) regardless of which
        /// side each individual week's no-show was attributed to.</summary>
        private async Task NotifyAdminsOfStalledNoShowChainAsync(ClassSession session, CancellationToken cancellationToken)
        {
            var admins = await _unitOfWork.Repository<User>().Query()
                .Where(u => u.Role == UserRole.Admin && u.Status == UserStatus.Active)
                .ToListAsync(cancellationToken);

            foreach (var admin in admins)
            {
                await _notificationService.SendTemplatedEmailAsync(
                    admin.Id,
                    admin.Email,
                    NotificationType.NoShowAlert,
                    "noshow-chain-stalled-alert",
                    new Dictionary<string, string>
                    {
                        ["StartAtLocal"] = DateTimeDisplay.ToLocal(session.ScheduledStartAtUtc, admin.TimeZoneId),
                        ["CarryForwardCount"] = (session.CarryForwardCount + 1).ToString(),
                    },
                    cancellationToken);
            }
        }

        private SessionRecordingDto ToRecordingDto(SessionRecording recording)
        {
            return new SessionRecordingDto
            {
                Id = recording.Id,
                ClassSessionId = recording.ClassSessionId,
                StorageUrl = RecordingPlayback.Url(_directUploads, recording.StorageUrl),
                DurationSeconds = recording.DurationSeconds,
                FileSizeBytes = recording.FileSizeBytes,
                ExpiresAtUtc = recording.ExpiresAtUtc,
                CreatedAtUtc = recording.CreatedAtUtc,
            };
        }

        private IQueryable<ClassSession> BaseQuery()
        {
            return _unitOfWork.Repository<ClassSession>().Query()
                .Include(s => s.Batch)
                .Include(s => s.TeacherProfile).ThenInclude(t => t.User);
        }

        /// <summary>
        /// Shared by ScheduleAsync and RescheduleAsync — both put a class on the calendar at
        /// a specific instant, so neither has a legitimate reason to land in the past. (Batch
        /// schedule generation doesn't go through this — it always projects forward from a
        /// start date — so a genuine historical backfill, if one is ever needed, isn't blocked
        /// by this check; it just isn't reachable through either of these two actions.)
        /// </summary>
        private static void ValidateWindow(DateTime startUtc, DateTime endUtc)
        {
            if (endUtc <= startUtc)
            {
                throw new DomainValidationException("Session end time must be after the start time.");
            }

            // A small grace window, not an exact "> now": a request that was valid when the
            // admin clicked submit shouldn't fail on submission-lag alone.
            if (startUtc < DateTime.UtcNow.AddMinutes(-5))
            {
                throw new DomainValidationException("Session start time cannot be in the past.");
            }
        }

        /// <summary>Business rule: no class is ever scheduled — or rescheduled — onto a holiday.</summary>
        private async Task EnsureNotHolidayAsync(DateTime startUtc, CancellationToken cancellationToken)
        {
            // Holiday.Date is an org-wide calendar date meant in local (DefaultTimeZoneId,
            // Asia/Kolkata) terms, not UTC — DateOnly.FromDateTime(startUtc) truncated the raw
            // UTC instant instead, which is off by a full calendar day for any session starting
            // in the 00:00-05:29 IST window (18:30-23:59 UTC the PRIOR day): a session actually
            // on the holiday would compute the day before it and slip past this check entirely.
            // Mirrors StoreService.ListAvailableDemoSlotsAsync's own correct conversion.
            var zone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);
            var sessionDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(startUtc, zone));
            var holiday = await _unitOfWork.Repository<Holiday>()
                .FirstOrDefaultAsync(h => h.Date == sessionDate, cancellationToken);
            if (holiday is not null)
            {
                throw new DomainValidationException(
                    $"No class can be scheduled on {sessionDate:yyyy-MM-dd} — it's a holiday ({holiday.Name}). Pick a different date.");
            }
        }
    }
}
