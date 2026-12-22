using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public interface IAcademyEngagementService
    {
        Task<AcademyEngagementDto> GetAsync(string rangeKey, CancellationToken ct = default);
    }

    /// <summary>
    /// Student engagement for the signed-in academy only (tenant unit of work). Only first names leave this class.
    /// Leave data (LeaveRequest) models TEACHER leave, not student leave, so there is no student excused-absence signal:
    /// every missed class counts as an absence. Teacher leave cancels sessions, which are excluded anyway.
    /// </summary>
    public sealed class AcademyEngagementService(IUnitOfWork unitOfWork) : IAcademyEngagementService
    {
        private const int MaxSessions = 20000;
        private const int MaxMarks = 300000;

        public async Task<AcademyEngagementDto> GetAsync(string rangeKey, CancellationToken ct = default)
        {
            AcademyEngagementRules.TryParseRange(rangeKey, out var key, out var days);
            var now = DateTime.UtcNow;
            var since = now.AddDays(-2 * days);

            // Held = actually took place; excludes cancelled, rescheduled, carried-forward, teacher no-show and anything not yet started.
            var sessions = (await unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.BatchId != null && s.Type == SessionType.Regular && s.ScheduledStartAtUtc >= since && s.ScheduledStartAtUtc <= now
                    && (s.Status == SessionStatus.Completed || s.Status == SessionStatus.InProgress || s.Status == SessionStatus.StudentNoShow))
                .OrderByDescending(s => s.ScheduledStartAtUtc).Take(MaxSessions)
                .Select(s => new { s.Id, BatchId = s.BatchId!.Value, s.ScheduledStartAtUtc }).ToListAsync(ct))
                .Select(s => new EngSession(s.Id, s.BatchId, s.ScheduledStartAtUtc)).ToList();

            var batchIds = sessions.Select(s => s.BatchId).Distinct().ToList();
            var sessionIds = sessions.Select(s => s.Id).ToList();

            var batches = (await unitOfWork.Repository<Batch>().Query()
                .Where(b => batchIds.Contains(b.Id))
                .Select(b => new { b.Id, b.Name, Course = b.Course != null ? b.Course.Name : null }).ToListAsync(ct))
                .Select(b => new EngBatch(b.Id, b.Name, b.Course ?? b.Name)).ToList();

            var enrollments = (await unitOfWork.Repository<BatchEnrollment>().Query()
                .Where(e => e.Status == EnrollmentStatus.Active && e.Child.IsActive && batchIds.Contains(e.BatchId))
                .Select(e => new { e.BatchId, e.ChildId, e.Child.FirstName, e.CreatedAtUtc }).ToListAsync(ct))
                .Select(e => new EngEnrollment(e.BatchId, e.ChildId, e.FirstName, e.CreatedAtUtc)).ToList();

            var marks = new List<EngMark>();
            // Chunked so the IN list stays small for SQL Server/SQLite parameter limits.
            foreach (var chunk in sessionIds.Chunk(1000))
            {
                var ids = chunk.ToList();
                var rows = await unitOfWork.Repository<SessionAttendance>().Query()
                    .Where(a => a.ParticipantType == ParticipantType.Student && a.ChildId != null && ids.Contains(a.ClassSessionId))
                    .Select(a => new { a.ClassSessionId, ChildId = a.ChildId!.Value, a.Status }).ToListAsync(ct);
                marks.AddRange(rows.Select(a => new EngMark(a.ClassSessionId, a.ChildId, a.Status == AttendanceStatus.Absent, a.Status == AttendanceStatus.Late)));
                if (marks.Count >= MaxMarks) break;
            }

            return AcademyEngagementRules.Compute(key, days, now, batches, sessions, enrollments, marks);
        }
    }
}
