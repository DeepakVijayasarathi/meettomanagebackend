using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Sessions
{
    /// <summary>
    /// A scheduled class (regular or demo). Demo sessions have no batch.
    /// Reschedules and no-show carry-forwards link back to the originating session
    /// so the calendar and payout engine can trace history.
    /// </summary>
    [Index(nameof(ScheduledStartAtUtc))]
    [Index(nameof(Status))]
    [Index(nameof(TeacherProfileId), nameof(Status))]
    // Teacher calendar + EnsureTeacherIsFree conflict checks filter by teacher AND a time range.
    [Index(nameof(TeacherProfileId), nameof(ScheduledStartAtUtc))]
    // Background workers (no-show detection, reminders) poll "status X starting in window Y".
    [Index(nameof(Status), nameof(ScheduledStartAtUtc))]
    // Looked up on every classroom-hub connect / Jitsi join by room name.
    [Index(nameof(MeetingRoomId))]
    public class ClassSession : AuditEntity
    {
        public Guid? BatchId { get; set; }

        public Batch? Batch { get; set; }

        public Guid TeacherProfileId { get; set; }

        public TeacherProfile TeacherProfile { get; set; } = null!;

        public SessionType Type { get; set; } = SessionType.Regular;

        public SessionStatus Status { get; set; } = SessionStatus.Scheduled;

        public DateTime ScheduledStartAtUtc { get; set; }

        public DateTime ScheduledEndAtUtc { get; set; }

        public DateTime? ActualStartAtUtc { get; set; }

        /// <summary>When a student was first inside this class's call; the on-screen class timer counts from
        /// here (or from the scheduled start, if the student was early).</summary>
        public DateTime? FirstStudentJoinedAtUtc { get; set; }

        public DateTime? ActualEndAtUtc { get; set; }

        /// <summary>Video conference room identifier (no manual meeting links; one-click join).</summary>
        [MaxLength(128)]
        public string? MeetingRoomId { get; set; }

        public Guid? RescheduledFromSessionId { get; set; }

        public ClassSession? RescheduledFromSession { get; set; }

        public Guid? CarriedForwardFromSessionId { get; set; }

        public ClassSession? CarriedForwardFromSession { get; set; }

        /// <summary>How many times this same class has already auto-carried-forward from an
        /// unresolved no-show (0 for an original, never-carried session). Caps the chain —
        /// see SessionService.MarkNoShowCoreAsync's own comment — instead of an abandoned
        /// booking silently rescheduling itself one week later forever.</summary>
        public int CarryForwardCount { get; set; }

        [MaxLength(500)]
        public string? CancellationReason { get; set; }

        [MaxLength(2000)]
        public string? Summary { get; set; }

        /// <summary>Set once RecordingReconciliationBackgroundService has alerted admins that this
        /// completed session never got a recording — auto-record can succeed at *starting* with
        /// no error yet still fail later in the pipeline (Jibri crashing mid-capture, an upload
        /// failure, the finalize webhook never reaching this app), which nothing else catches;
        /// this both de-duplicates the alert and marks the gap as already investigated.</summary>
        public DateTime? RecordingMissingAlertSentAtUtc { get; set; }

        /// <summary>Set once NoShowDetectionBackgroundService has alerted admins that this Demo
        /// session has no DemoBooking linked to it at all (as opposed to one that exists but
        /// nobody joined) — nobody was ever going to attend, so it is left running rather than
        /// being auto-flagged a no-show. Same de-duplication role as
        /// <see cref="RecordingMissingAlertSentAtUtc"/>: without it, an unresolved orphaned slot
        /// would re-alert admins every 10-minute cycle forever instead of once.</summary>
        public DateTime? OrphanedDemoAlertSentAtUtc { get; set; }
    }
}
