using System.Globalization;

namespace iucs.meettomanage.application.Services
{
    public sealed class EngagementOverallDto
    {
        public double AttendanceRatePct { get; set; }
        public int ClassesHeld { get; set; }
        public int StudentSlots { get; set; }
        public int Present { get; set; }
        public int Absent { get; set; }
        public int Late { get; set; }
    }

    public sealed class EngagementStudentDto { public string ChildFirstName { get; set; } = ""; public double RatePct { get; set; } }

    public sealed class EngagementBatchDto
    {
        public Guid BatchId { get; set; }
        public string Name { get; set; } = "";
        public string Course { get; set; } = "";
        public int Enrolled { get; set; }
        public double AttendanceRatePct { get; set; }
        /// <summary>Percentage points versus the previous period of equal length (0 when there is no earlier data).</summary>
        public double TrendVsPrevious { get; set; }
        public List<EngagementStudentDto> LowestStudents { get; set; } = [];
    }

    public sealed class EngagementAtRiskDto
    {
        public Guid ChildId { get; set; }
        /// <summary>First name only: children are minors.</summary>
        public string FirstName { get; set; } = "";
        public string Batch { get; set; } = "";
        public int ConsecutiveAbsences { get; set; }
        public double RatePct { get; set; }
        public DateTime? LastAttendedUtc { get; set; }
        public string Risk { get; set; } = "medium";
        public string Reason { get; set; } = "";
    }

    public sealed class EngagementBucketDto
    {
        public string Label { get; set; } = "";
        public DateTime StartUtc { get; set; }
        public double AttendanceRatePct { get; set; }
        public int ClassesHeld { get; set; }
    }

    public sealed class EngagementTrendDto { public string Granularity { get; set; } = "day"; public List<EngagementBucketDto> Buckets { get; set; } = []; }

    public sealed class AcademyEngagementDto
    {
        public string Range { get; set; } = "30d";
        public EngagementOverallDto Overall { get; set; } = new();
        public List<EngagementBatchDto> Batches { get; set; } = [];
        public List<EngagementAtRiskDto> AtRisk { get; set; } = [];
        public EngagementTrendDto Trend { get; set; } = new();
    }

    /// <summary>One class that was actually held, for one batch.</summary>
    public sealed record EngSession(Guid Id, Guid BatchId, DateTime StartUtc);
    public sealed record EngBatch(Guid Id, string Name, string Course);
    /// <summary>A student currently on a batch roll. SinceUtc is when they were enrolled.</summary>
    public sealed record EngEnrollment(Guid BatchId, Guid ChildId, string FirstName, DateTime SinceUtc);
    /// <summary>Recorded outcome for a student in a session. Late counts as present.</summary>
    public sealed record EngMark(Guid SessionId, Guid ChildId, bool Absent, bool Late);

    /// <summary>
    /// Pure engagement rules. A student "slot" is one enrolled student in one held class. A student with no recorded mark for a
    /// held class that had attendance recorded counts absent. Classes with no student marks at all are treated as not recorded and
    /// skipped (see <see cref="IsRecorded"/>), as are classes before the student's enrolment (unless a mark exists).
    /// </summary>
    public static class AcademyEngagementRules
    {
        public static bool TryParseRange(string? raw, out string key, out int days)
        {
            key = "30d"; days = 30;
            if (string.IsNullOrWhiteSpace(raw)) return true;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "7d": key = "7d"; days = 7; return true;
                case "30d": return true;
                case "90d": key = "90d"; days = 90; return true;
                default: return false;
            }
        }

        public static double Pct(int num, int den) => den == 0 ? 0 : Math.Round(100.0 * num / den, 1);

        private sealed record Slot(Guid SessionId, Guid BatchId, Guid ChildId, DateTime StartUtc, bool Absent, bool Late);

        private static List<Slot> BuildSlots(IEnumerable<EngSession> sessions, IEnumerable<EngEnrollment> enrollments, IEnumerable<EngMark> marks)
        {
            var markBy = marks.GroupBy(m => (m.SessionId, m.ChildId)).ToDictionary(g => g.Key, g => g.First());
            var recorded = marks.Select(m => m.SessionId).ToHashSet();
            var byBatch = enrollments.GroupBy(e => e.BatchId).ToDictionary(g => g.Key, g => g.ToList());
            var slots = new List<Slot>();
            foreach (var s in sessions)
            {
                if (!recorded.Contains(s.Id) || !byBatch.TryGetValue(s.BatchId, out var roll)) continue;
                foreach (var e in roll)
                {
                    var has = markBy.TryGetValue((s.Id, e.ChildId), out var m);
                    if (!has && e.SinceUtc > s.StartUtc) continue;
                    slots.Add(new Slot(s.Id, s.BatchId, e.ChildId, s.StartUtc, !has || m!.Absent, has && !m!.Absent && m.Late));
                }
            }
            return slots;
        }

        public static bool IsRecorded(Guid sessionId, IEnumerable<EngMark> marks) => marks.Any(m => m.SessionId == sessionId);

        /// <summary>Longest-first risk assessment for a student: returns null when not at risk.</summary>
        public static (string Risk, string Reason)? Assess(int consecutiveAbsences, int classes, double ratePct)
        {
            if (consecutiveAbsences >= 3)
                return ("high", $"Missed the last {consecutiveAbsences} classes in a row.");
            if (classes >= 4 && ratePct < 50)
                return ("high", $"Attended only {ratePct.ToString("0", CultureInfo.InvariantCulture)}% of {classes} classes.");
            if (consecutiveAbsences >= 2)
                return ("medium", "Missed the last 2 classes in a row.");
            if (classes >= 2 && ratePct < 70)
                return ("medium", $"Attendance is {ratePct.ToString("0", CultureInfo.InvariantCulture)}% across {classes} classes.");
            return null;
        }

        public static AcademyEngagementDto Compute(string rangeKey, int days, DateTime nowUtc,
            IReadOnlyList<EngBatch> batches, IReadOnlyList<EngSession> sessions, IReadOnlyList<EngEnrollment> enrollments, IReadOnlyList<EngMark> marks)
        {
            var from = nowUtc.AddDays(-days);
            var prevFrom = from.AddDays(-days);
            var all = BuildSlots(sessions.Where(s => s.StartUtc <= nowUtc && s.StartUtc >= prevFrom), enrollments, marks);
            var cur = all.Where(s => s.StartUtc >= from).ToList();
            var prev = all.Where(s => s.StartUtc < from).ToList();

            var dto = new AcademyEngagementDto { Range = rangeKey };
            var present = cur.Count(s => !s.Absent);
            dto.Overall = new EngagementOverallDto
            {
                AttendanceRatePct = Pct(present, cur.Count),
                ClassesHeld = cur.Select(s => s.SessionId).Distinct().Count(),
                StudentSlots = cur.Count,
                Present = present,
                Absent = cur.Count - present,
                Late = cur.Count(s => s.Late),
            };

            var batchInfo = batches.ToDictionary(b => b.Id);
            var children = enrollments.GroupBy(e => e.ChildId).ToDictionary(g => g.Key, g => g.First().FirstName);
            foreach (var g in cur.GroupBy(s => s.BatchId))
            {
                if (!batchInfo.TryGetValue(g.Key, out var b)) continue;
                var rate = Pct(g.Count(s => !s.Absent), g.Count());
                var p = prev.Where(s => s.BatchId == g.Key).ToList();
                var trend = p.Count == 0 ? 0 : Math.Round(rate - Pct(p.Count(s => !s.Absent), p.Count), 1);
                dto.Batches.Add(new EngagementBatchDto
                {
                    BatchId = b.Id, Name = b.Name, Course = b.Course,
                    Enrolled = enrollments.Count(e => e.BatchId == g.Key),
                    AttendanceRatePct = rate, TrendVsPrevious = trend,
                    LowestStudents = g.GroupBy(s => s.ChildId)
                        .Select(c => new EngagementStudentDto { ChildFirstName = children.GetValueOrDefault(c.Key, "Student"), RatePct = Pct(c.Count(s => !s.Absent), c.Count()) })
                        .OrderBy(s => s.RatePct).ThenBy(s => s.ChildFirstName).Take(3).ToList(),
                });
            }
            dto.Batches = dto.Batches.OrderBy(b => b.AttendanceRatePct).ThenBy(b => b.Name).Take(30).ToList();

            foreach (var g in cur.GroupBy(s => (s.ChildId, s.BatchId)))
            {
                var ordered = g.OrderByDescending(s => s.StartUtc).ToList();
                var streak = ordered.TakeWhile(s => s.Absent).Count();
                var rate = Pct(ordered.Count(s => !s.Absent), ordered.Count);
                if (Assess(streak, ordered.Count, rate) is not { } a) continue;
                var last = ordered.FirstOrDefault(s => !s.Absent)?.StartUtc;
                dto.AtRisk.Add(new EngagementAtRiskDto
                {
                    ChildId = g.Key.ChildId, FirstName = children.GetValueOrDefault(g.Key.ChildId, "Student"),
                    Batch = batchInfo.TryGetValue(g.Key.BatchId, out var bi) ? bi.Name : "Class",
                    ConsecutiveAbsences = streak, RatePct = rate, LastAttendedUtc = last, Risk = a.Risk, Reason = a.Reason,
                });
            }
            dto.AtRisk = dto.AtRisk.OrderBy(r => r.Risk == "high" ? 0 : 1).ThenByDescending(r => r.ConsecutiveAbsences).ThenBy(r => r.RatePct).ThenBy(r => r.FirstName).Take(50).ToList();

            var weekly = days > 30;
            var step = weekly ? 7 : 1;
            var start = from.Date;
            dto.Trend.Granularity = weekly ? "week" : "day";
            for (var t = start; t <= nowUtc; t = t.AddDays(step))
            {
                var end = t.AddDays(step);
                var inB = cur.Where(s => s.StartUtc >= t && s.StartUtc < end).ToList();
                dto.Trend.Buckets.Add(new EngagementBucketDto
                {
                    StartUtc = DateTime.SpecifyKind(t, DateTimeKind.Utc),
                    Label = t.ToString(weekly ? "'Wk of' d MMM" : "d MMM", CultureInfo.InvariantCulture),
                    AttendanceRatePct = Pct(inB.Count(s => !s.Absent), inB.Count),
                    ClassesHeld = inB.Select(s => s.SessionId).Distinct().Count(),
                });
            }
            return dto;
        }
    }
}
