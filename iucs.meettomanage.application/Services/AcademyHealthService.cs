using System.Diagnostics;
using iucs.meettomanage.domain.Repository;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Communication;
using iucs.meettomanage.domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public sealed class HealthMetricDto { public string Label { get; set; } = ""; public string Value { get; set; } = ""; }

    /// <summary>One plain-language check. Status is ok | warn | bad | info.</summary>
    public sealed class HealthCheckDto
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string Status { get; set; } = "ok";
        public string Summary { get; set; } = "";
        public string? Hint { get; set; }
        public List<HealthMetricDto> Metrics { get; set; } = [];
    }

    public sealed class ConnectionDropDto
    {
        public Guid SessionId { get; set; }
        public string ClassName { get; set; } = "";
        public DateTime ScheduledStartAtUtc { get; set; }
        public string Participant { get; set; } = "";
        public string Role { get; set; } = "";
        public int Drops { get; set; }
        public DateTime LastDropAtUtc { get; set; }
    }

    public sealed class AcademyHealthDto
    {
        public DateTime GeneratedAtUtc { get; set; }
        /// <summary>healthy | attention | critical</summary>
        public string Overall { get; set; } = "healthy";
        public string Headline { get; set; } = "";
        public List<HealthCheckDto> Checks { get; set; } = [];
        public List<ConnectionDropDto> Drops { get; set; } = [];
        public string Range { get; set; } = "24h";
        public HealthCapacityDto Capacity { get; set; } = new();
        public HealthTrendsDto Trends { get; set; } = new();
        public List<TeacherHealthDto> Teachers { get; set; } = [];
        public List<StudentHealthDto> Students { get; set; } = [];
        public List<HealthIncidentDto> Incidents { get; set; } = [];
        public List<HealthClassDto> Classes { get; set; } = [];
    }

    /// <summary>Everything the rules need, gathered per academy. Plain numbers so the rules are testable without a database.</summary>
    public sealed record AcademyHealthInput(
        long DatabaseMs, bool DatabaseOk,
        int Scheduled, int Live, int Completed, int TeacherNoShow, int StudentNoShow, int Cancelled, int StillToStart,
        int RecordingsStarted, int RecordingsSucceeded, int RecordingsFailed,
        int DropsTeacher, int DropsStudent, int WorstDropsOneParticipant, int ClassesWithDrops);

    /// <summary>Turns an academy's own numbers into easy-to-read checks. No shared-infrastructure data is ever involved.</summary>
    public static class AcademyHealthRules
    {
        public const int DropsWarn = 3;
        public const int DropsBad = 6;

        public static AcademyHealthDto Evaluate(AcademyHealthInput i, DateTime nowUtc, string range = "24h", AcademyHealthExtras? x = null)
        {
            AcademyHealthAnalytics.TryParseRange(range, out var r);
            var checks = new List<HealthCheckDto>
            {
                new()
                {
                    Key = "app", Title = "Your academy app and data",
                    Status = !i.DatabaseOk ? "bad" : i.DatabaseMs > 1500 ? "warn" : "ok",
                    Summary = !i.DatabaseOk ? "Your academy's data could not be read just now." : i.DatabaseMs > 1500 ? "Responding, but slower than usual." : "Responding normally.",
                    Hint = i.DatabaseOk ? null : "Reload in a minute. If this stays red, contact support.",
                    Metrics = [new() { Label = "Data response", Value = i.DatabaseOk ? $"{i.DatabaseMs} ms" : "no response" }],
                },
                ClassesToday(i, r),
                Connections(i, r),
                Recordings(i, r),
            };
            if (x is not null)
            {
                checks.Add(AcademyHealthAnalytics.Punctuality(x, r.Label));
                checks.Add(AcademyHealthAnalytics.Capacity(x, r.Label));
                checks.Add(AcademyHealthAnalytics.Notifications(x, r.Label));
            }

            var worst = checks.Max(c => Rank(c.Status));
            var overall = worst >= 3 ? "critical" : worst == 2 ? "attention" : "healthy";
            var headline = overall switch
            {
                "critical" => "Something needs your attention now.",
                "attention" => "Mostly fine, with a few things to look at.",
                _ => "All clear: everything in your academy is running normally.",
            };
            return new AcademyHealthDto { GeneratedAtUtc = nowUtc, Overall = overall, Headline = headline, Checks = checks, Range = r.Key };
        }

        private static int Rank(string status) => status switch { "bad" => 3, "warn" => 2, _ => 1 };

        private static HealthCheckDto ClassesToday(AcademyHealthInput i, HealthRange r)
        {
            var noShows = i.TeacherNoShow + i.StudentNoShow;
            // A class that should have started and was a no-show is the one thing a school owner cannot miss.
            var status = i.TeacherNoShow > 0 ? "bad" : noShows > 0 ? "warn" : "ok";
            var summary = i.Scheduled == 0 ? (r.Key == "24h" ? "No classes are scheduled today." : $"No classes were scheduled in the {r.Label}.")
                : i.TeacherNoShow > 0 ? $"{i.TeacherNoShow} class{(i.TeacherNoShow == 1 ? "" : "es")} did not start because the teacher did not join."
                : i.StudentNoShow > 0 ? $"{i.StudentNoShow} class{(i.StudentNoShow == 1 ? "" : "es")} ended without the student joining."
                : i.Live > 0 ? $"{i.Live} class{(i.Live == 1 ? " is" : "es are")} running right now."
                : "Classes are running as scheduled.";
            return new HealthCheckDto
            {
                Key = "classes", Title = r.Key == "24h" ? "Today's classes" : $"Classes ({r.Label})", Status = status, Summary = summary,
                Hint = i.TeacherNoShow > 0 ? "Open Sessions to see which teachers missed a class, and contact them or reschedule." : null,
                Metrics =
                [
                    new() { Label = "Scheduled", Value = i.Scheduled.ToString() },
                    new() { Label = "Live now", Value = i.Live.ToString() },
                    new() { Label = "Completed", Value = i.Completed.ToString() },
                    new() { Label = "Still to start", Value = i.StillToStart.ToString() },
                    new() { Label = "Teacher no-show", Value = i.TeacherNoShow.ToString() },
                    new() { Label = "Student no-show", Value = i.StudentNoShow.ToString() },
                    new() { Label = "Cancelled", Value = i.Cancelled.ToString() },
                ],
            };
        }

        private static HealthCheckDto Connections(AcademyHealthInput i, HealthRange r)
        {
            var total = i.DropsTeacher + i.DropsStudent;
            var status = i.WorstDropsOneParticipant >= DropsBad ? "bad" : i.WorstDropsOneParticipant >= DropsWarn ? "warn" : "ok";
            var summary = total == 0 ? $"No dropped connections in the {r.Label}."
                : status == "ok" ? $"{total} brief drop{(total == 1 ? "" : "s")} in the {r.Label}; everyone reconnected."
                : $"Someone's connection dropped {i.WorstDropsOneParticipant} times in one class.";
            return new HealthCheckDto
            {
                Key = "connections", Title = $"Video connection quality ({r.Label})", Status = status, Summary = summary,
                Hint = status == "ok" ? null : "Repeated drops for one person usually mean their own network. Ask them to use Wi-Fi, keep the class tab in front, and close other video apps.",
                Metrics =
                [
                    new() { Label = "Student drops", Value = i.DropsStudent.ToString() },
                    new() { Label = "Teacher drops", Value = i.DropsTeacher.ToString() },
                    new() { Label = "Classes affected", Value = i.ClassesWithDrops.ToString() },
                    new() { Label = "Most drops, one person", Value = i.WorstDropsOneParticipant.ToString() },
                ],
            };
        }

        private static HealthCheckDto Recordings(AcademyHealthInput i, HealthRange r)
        {
            var status = i.RecordingsFailed > 0 ? "warn" : "ok";
            var summary = i.RecordingsStarted == 0 ? $"No recorded classes in the {r.Label}."
                : i.RecordingsFailed > 0 ? $"{i.RecordingsFailed} of {i.RecordingsStarted} finished classes have no recording."
                : $"{i.RecordingsSucceeded} of {i.RecordingsStarted} classes recorded.";
            return new HealthCheckDto
            {
                Key = "recordings", Title = $"Class recordings ({r.Label})", Status = status, Summary = summary,
                Hint = i.RecordingsFailed > 0 ? "Open Recordings to see which classes are missing one." : null,
                Metrics =
                [
                    new() { Label = "Classes held", Value = i.RecordingsStarted.ToString() },
                    new() { Label = "Recorded", Value = i.RecordingsSucceeded.ToString() },
                    new() { Label = "Missing", Value = i.RecordingsFailed.ToString() },
                ],
            };
        }
    }

    public interface IAcademyHealthService
    {
        Task<AcademyHealthDto> GetAsync(string range = "24h", CancellationToken ct = default);
        Task<SessionTimelineDto?> GetTimelineAsync(Guid sessionId, CancellationToken ct = default);
    }

    public sealed class AcademyHealthService(IUnitOfWork unitOfWork) : IAcademyHealthService
    {
        private const int MaxSessions = 20000;
        private const int MaxEvents = 60000;

        private sealed record SessionRow(Guid Id, Guid TeacherId, string Teacher, string ClassName, SessionStatus Status,
            DateTime SchedStart, DateTime SchedEnd, DateTime? ActualStart, DateTime? ActualEnd);

        private sealed record EventRow(Guid SessionId, ClassSessionEventType Type, string Name, DateTime At);

        public async Task<AcademyHealthDto> GetAsync(string range = "24h", CancellationToken ct = default)
        {
            if (!AcademyHealthAnalytics.TryParseRange(range, out var spec)) throw new ArgumentException("Range must be 24h, 7d or 30d.", nameof(range));
            var now = DateTime.UtcNow;
            // "Today" in IST, the same boundary the Sessions and Monitoring pages use.
            var istNow = now + AcademyHealthAnalytics.IstOffset;
            var dayStart = istNow.Date - AcademyHealthAnalytics.IstOffset;
            var dayEnd = dayStart.AddDays(1);
            var buckets = AcademyHealthAnalytics.BuildBuckets(spec, now);
            var since = buckets[0].StartUtc;

            var clock = Stopwatch.StartNew();
            bool dbOk = true;
            List<(Guid Id, SessionStatus Status, DateTime Start)> today = [];
            try
            {
                today = (await unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.ScheduledStartAtUtc >= dayStart && s.ScheduledStartAtUtc < dayEnd)
                    .Select(s => new { s.Id, s.Status, s.ScheduledStartAtUtc }).ToListAsync(ct))
                    .Select(s => (s.Id, s.Status, s.ScheduledStartAtUtc)).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { dbOk = false; }
            clock.Stop();

            var sessions = new List<SessionRow>();
            var events = new List<EventRow>();
            var recordedIds = new HashSet<Guid>();
            int notifSent = 0, notifFailed = 0;
            if (dbOk)
            {
                sessions = (await unitOfWork.Repository<ClassSession>().Query()
                    .Where(s => s.Type == SessionType.Regular && s.BatchId != null
                        && ((s.ScheduledStartAtUtc >= since && s.ScheduledStartAtUtc <= now) || (s.ActualStartAtUtc != null && s.ActualStartAtUtc >= since)))
                    .OrderByDescending(s => s.ScheduledStartAtUtc).Take(MaxSessions)
                    .Select(s => new
                    {
                        s.Id, s.TeacherProfileId, First = s.TeacherProfile.User.FirstName, Last = s.TeacherProfile.User.LastName,
                        Course = s.Batch != null && s.Batch.Course != null ? s.Batch.Course.Name : null, Batch = s.Batch != null ? s.Batch.Name : null,
                        s.Status, s.ScheduledStartAtUtc, s.ScheduledEndAtUtc, s.ActualStartAtUtc, s.ActualEndAtUtc,
                    }).ToListAsync(ct))
                    .Select(s => new SessionRow(s.Id, s.TeacherProfileId, $"{s.First} {s.Last}".Trim(), s.Course ?? s.Batch ?? "Class", s.Status,
                        s.ScheduledStartAtUtc, s.ScheduledEndAtUtc, s.ActualStartAtUtc, s.ActualEndAtUtc)).ToList();

                events = (await unitOfWork.Repository<ClassSessionEventLog>().Query()
                    .Where(e => e.OccurredAtUtc >= since && e.OccurredAtUtc <= now
                        && (e.EventType == ClassSessionEventType.StudentDisconnected || e.EventType == ClassSessionEventType.TeacherDisconnected
                            || e.EventType == ClassSessionEventType.StudentJoined || e.EventType == ClassSessionEventType.StudentRejoined))
                    .OrderByDescending(e => e.OccurredAtUtc).Take(MaxEvents)
                    .Select(e => new { e.ClassSessionId, e.EventType, e.ParticipantName, e.OccurredAtUtc }).ToListAsync(ct))
                    .Select(e => new EventRow(e.ClassSessionId, e.EventType, e.ParticipantName ?? "Unknown", e.OccurredAtUtc)).ToList();

                recordedIds = (await unitOfWork.Repository<SessionRecording>().Query()
                    .Where(r => (r.ClassSession.ScheduledStartAtUtc >= since && r.ClassSession.ScheduledStartAtUtc <= now) || (r.ClassSession.ActualStartAtUtc != null && r.ClassSession.ActualStartAtUtc >= since))
                    .Select(r => r.ClassSessionId).Distinct().ToListAsync(ct)).ToHashSet();

                var notif = await unitOfWork.Repository<Notification>().Query()
                    .Where(n => n.CreatedAtUtc >= since)
                    .GroupBy(n => n.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
                notifSent = notif.Where(n => n.Status == NotificationStatus.Sent || n.Status == NotificationStatus.Read).Sum(n => n.Count);
                notifFailed = notif.Where(n => n.Status == NotificationStatus.Failed).Sum(n => n.Count);
            }

            var sessionById = sessions.ToDictionary(s => s.Id);
            var isDrop = (EventRow e) => e.Type == ClassSessionEventType.StudentDisconnected || e.Type == ClassSessionEventType.TeacherDisconnected;
            var isJoin = (EventRow e) => e.Type == ClassSessionEventType.StudentJoined || e.Type == ClassSessionEventType.StudentRejoined;
            var dropEvents = events.Where(isDrop).ToList();
            var grouped = dropEvents.GroupBy(e => (e.SessionId, e.Name, Teacher: e.Type == ClassSessionEventType.TeacherDisconnected)).ToList();

            // ---- classes + recordings + the original four checks' numbers
            var started = sessions.Where(s => s.ActualStart != null).ToList();
            var finished = started.Where(s => s.Status != SessionStatus.InProgress).ToList();
            var dropsBySession = dropEvents.GroupBy(e => e.SessionId).ToDictionary(g => g.Key, g => g.Count());
            var joinsBySession = events.Where(isJoin).GroupBy(e => e.SessionId).ToDictionary(g => g.Key, g => g.Select(e => e.Name).Distinct().Count());

            int scheduledN, liveN, completedN, tNo, sNo, cancelledN, toStart;
            if (spec.Key == "24h")
            {
                scheduledN = today.Count; liveN = today.Count(s => s.Status == SessionStatus.InProgress); completedN = today.Count(s => s.Status == SessionStatus.Completed);
                tNo = today.Count(s => s.Status == SessionStatus.TeacherNoShow); sNo = today.Count(s => s.Status == SessionStatus.StudentNoShow);
                cancelledN = today.Count(s => s.Status == SessionStatus.Cancelled); toStart = today.Count(s => s.Status == SessionStatus.Scheduled && s.Start > now);
            }
            else
            {
                scheduledN = sessions.Count; liveN = sessions.Count(s => s.Status == SessionStatus.InProgress); completedN = sessions.Count(s => s.Status == SessionStatus.Completed);
                tNo = sessions.Count(s => s.Status == SessionStatus.TeacherNoShow); sNo = sessions.Count(s => s.Status == SessionStatus.StudentNoShow);
                cancelledN = sessions.Count(s => s.Status == SessionStatus.Cancelled); toStart = 0;
            }

            // ---- teachers
            // Teacher drops per class, counted once up front: counting inside the loop was sessions x events (up to 20k x 60k).
            var teacherDropsBySession = dropEvents.Where(e => e.Type == ClassSessionEventType.TeacherDisconnected)
                .GroupBy(e => e.SessionId).ToDictionary(g => g.Key, g => g.Count());
            var teachers = sessions.Where(s => s.Status != SessionStatus.Cancelled && s.Status != SessionStatus.Rescheduled)
                .GroupBy(s => (s.TeacherId, s.Teacher)).Select(g =>
                {
                    var lates = g.Where(s => AcademyHealthAnalytics.IsLateStart(s.SchedStart, s.ActualStart)).ToList();
                    var st = g.Count(s => s.ActualStart != null);
                    return new TeacherHealthDto
                    {
                        TeacherId = g.Key.TeacherId, Name = g.Key.Teacher, Scheduled = g.Count(), Started = st,
                        TeacherNoShows = g.Count(s => s.Status == SessionStatus.TeacherNoShow), LateStarts = lates.Count,
                        AvgLateMinutes = lates.Count == 0 ? 0 : Math.Round(lates.Average(s => AcademyHealthAnalytics.LateMinutes(s.SchedStart, s.ActualStart)), 1),
                        Drops = g.Sum(s => teacherDropsBySession.GetValueOrDefault(s.Id)),
                        ReliabilityPct = AcademyHealthAnalytics.ReliabilityPct(g.Count(), st, lates.Count),
                    };
                }).OrderBy(t => t.ReliabilityPct).ThenByDescending(t => t.Scheduled).ThenBy(t => t.Name).ToList();

            // ---- capacity
            DateTime EndOf(SessionRow s) => s.ActualEnd ?? (s.Status == SessionStatus.InProgress ? now : s.SchedEnd);
            var (peak, peakAt) = AcademyHealthAnalytics.PeakConcurrent(started.Select(s => (s.ActualStart!.Value, EndOf(s))));
            var heldMinutes = (int)Math.Round(started.Sum(s => Math.Max(0, (EndOf(s) - s.ActualStart!.Value).TotalMinutes)));

            var lateAll = started.Count(s => AcademyHealthAnalytics.IsLateStart(s.SchedStart, s.ActualStart));
            var extras = new AcademyHealthExtras(lateAll, teachers.Count == 0 ? 0 : teachers.Max(t => t.AvgLateMinutes), peak, started.Count, heldMinutes, notifSent, notifFailed);

            var input = new AcademyHealthInput(
                clock.ElapsedMilliseconds, dbOk, scheduledN, liveN, completedN, tNo, sNo, cancelledN, toStart,
                finished.Count, finished.Count(s => recordedIds.Contains(s.Id)), finished.Count(s => !recordedIds.Contains(s.Id)),
                dropEvents.Count(e => e.Type == ClassSessionEventType.TeacherDisconnected), dropEvents.Count(e => e.Type == ClassSessionEventType.StudentDisconnected),
                grouped.Count == 0 ? 0 : grouped.Max(g => g.Count()), grouped.Select(g => g.Key.SessionId).Distinct().Count());

            var result = AcademyHealthRules.Evaluate(input, now, spec.Key, extras);
            result.Capacity = new HealthCapacityDto { PeakConcurrentClasses = peak, PeakAtUtc = peakAt, ClassesHeld = started.Count, TotalHeldMinutes = heldMinutes };
            result.Teachers = teachers.Where(t => t.Scheduled > 0).ToList();

            // ---- trends
            foreach (var s in started) { var i = AcademyHealthAnalytics.BucketIndex(buckets, spec.Granularity, s.ActualStart!.Value); if (i >= 0) buckets[i].ClassesHeld++; }
            foreach (var s in sessions)
            {
                var i = AcademyHealthAnalytics.BucketIndex(buckets, spec.Granularity, s.SchedStart);
                if (i < 0) continue;
                if (s.Status == SessionStatus.TeacherNoShow) buckets[i].TeacherNoShows++;
                else if (s.Status == SessionStatus.StudentNoShow) buckets[i].StudentNoShows++;
            }
            foreach (var e in dropEvents) { var i = AcademyHealthAnalytics.BucketIndex(buckets, spec.Granularity, e.At); if (i >= 0) buckets[i].Drops++; }
            var uniq = new HashSet<(int, string)>();
            foreach (var e in events.Where(isJoin)) { var i = AcademyHealthAnalytics.BucketIndex(buckets, spec.Granularity, e.At); if (i >= 0 && uniq.Add((i, e.Name))) buckets[i].UniqueStudents++; }
            result.Trends = new HealthTrendsDto { Granularity = spec.Granularity, Buckets = buckets };

            // ---- students (top 15 by drops)
            result.Students = events.Where(e => e.Type is ClassSessionEventType.StudentDisconnected or ClassSessionEventType.StudentJoined or ClassSessionEventType.StudentRejoined)
                .GroupBy(e => e.Name).Select(g =>
                {
                    var worst = g.Where(e => e.Type == ClassSessionEventType.StudentDisconnected).GroupBy(e => e.SessionId).OrderByDescending(x => x.Count()).FirstOrDefault();
                    return new StudentHealthDto
                    {
                        Name = g.Key, ClassesJoined = g.Where(isJoin).Select(e => e.SessionId).Distinct().Count(),
                        Drops = g.Count(e => e.Type == ClassSessionEventType.StudentDisconnected), Rejoins = g.Count(e => e.Type == ClassSessionEventType.StudentRejoined),
                        WorstClass = worst is null ? "" : sessionById.TryGetValue(worst.Key, out var ws) ? ws.ClassName : "Class",
                    };
                }).Where(s => s.Drops > 0).OrderByDescending(s => s.Drops).ThenBy(s => s.Name).Take(15).ToList();

            // ---- drops (as before)
            var topDrops = grouped.OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(e => e.At)).Take(15).ToList();
            var missing = topDrops.Select(g => g.Key.SessionId).Where(id => !sessionById.ContainsKey(id)).Distinct().ToList();
            var extra = missing.Count == 0 ? [] : await unitOfWork.Repository<ClassSession>().Query().Where(s => missing.Contains(s.Id))
                .Select(s => new { s.Id, s.ScheduledStartAtUtc, Course = s.Batch != null && s.Batch.Course != null ? s.Batch.Course.Name : null, Batch = s.Batch != null ? s.Batch.Name : null })
                .ToListAsync(ct);
            result.Drops = topDrops.Select(g =>
            {
                string name = "Class"; DateTime sched = default;
                if (sessionById.TryGetValue(g.Key.SessionId, out var si)) { name = si.ClassName; sched = si.SchedStart; }
                else if (extra.FirstOrDefault(x => x.Id == g.Key.SessionId) is { } x) { name = x.Course ?? x.Batch ?? "Class"; sched = x.ScheduledStartAtUtc; }
                return new ConnectionDropDto
                {
                    SessionId = g.Key.SessionId, ClassName = name, ScheduledStartAtUtc = sched, Participant = g.Key.Name,
                    Role = g.Key.Teacher ? "Teacher" : "Student", Drops = g.Count(), LastDropAtUtc = g.Max(e => e.At),
                };
            }).ToList();

            // ---- classes
            result.Classes = sessions.OrderByDescending(s => s.SchedStart).Take(100).Select(s => new HealthClassDto
            {
                SessionId = s.Id, ClassName = s.ClassName, Teacher = s.Teacher, ScheduledStartUtc = s.SchedStart, Status = s.Status.ToString(),
                ActualStartUtc = s.ActualStart, ActualEndUtc = s.ActualEnd, ScheduledMinutes = (int)Math.Round((s.SchedEnd - s.SchedStart).TotalMinutes),
                HeldMinutes = s.ActualStart is null ? 0 : (int)Math.Round(Math.Max(0, (EndOf(s) - s.ActualStart.Value).TotalMinutes)),
                LateStartMinutes = (int)Math.Round(AcademyHealthAnalytics.LateMinutes(s.SchedStart, s.ActualStart)),
                StudentJoins = joinsBySession.GetValueOrDefault(s.Id), Drops = dropsBySession.GetValueOrDefault(s.Id), HasRecording = recordedIds.Contains(s.Id),
            }).ToList();

            // ---- incidents
            var inc = new List<HealthIncidentDto>();
            foreach (var s in sessions)
            {
                var when = $"{s.ClassName} with {s.Teacher}";
                if (s.Status == SessionStatus.TeacherNoShow)
                    inc.Add(new() { AtUtc = s.SchedStart, Severity = "bad", Type = "teacher_no_show", Title = "Teacher did not join", Detail = when, SessionId = s.Id });
                else if (s.Status == SessionStatus.StudentNoShow)
                    inc.Add(new() { AtUtc = s.SchedStart, Severity = "warn", Type = "student_no_show", Title = "Student did not join", Detail = when, SessionId = s.Id });
                if (s.ActualStart is not null)
                {
                    var late = AcademyHealthAnalytics.LateMinutes(s.SchedStart, s.ActualStart);
                    if (late > AcademyHealthAnalytics.LateGraceMinutes)
                        inc.Add(new() { AtUtc = s.ActualStart.Value, Severity = AcademyHealthAnalytics.LateSeverity(late), Type = "late_start", Title = $"Class started {Math.Round(late)} min late", Detail = when, SessionId = s.Id });
                    if (s.Status != SessionStatus.InProgress && !recordedIds.Contains(s.Id))
                        inc.Add(new() { AtUtc = s.ActualEnd ?? s.ActualStart.Value, Severity = "warn", Type = "missing_recording", Title = "No recording for this class", Detail = when, SessionId = s.Id });
                    if (s.Status == SessionStatus.Completed && s.ActualEnd is not null)
                    {
                        var held = (int)Math.Round((s.ActualEnd.Value - s.ActualStart.Value).TotalMinutes);
                        var planned = (int)Math.Round((s.SchedEnd - s.SchedStart).TotalMinutes);
                        if (AcademyHealthAnalytics.EndedEarly(held, planned))
                            inc.Add(new() { AtUtc = s.ActualEnd.Value, Severity = "info", Type = "class_ended_early", Title = $"Class ended early ({held} of {planned} min)", Detail = when, SessionId = s.Id });
                    }
                }
            }
            foreach (var g in grouped)
            {
                var n = g.Count();
                var cls = sessionById.TryGetValue(g.Key.SessionId, out var si) ? si.ClassName : "Class";
                inc.Add(new()
                {
                    AtUtc = g.Max(e => e.At), Severity = AcademyHealthAnalytics.DropSeverity(n), Type = "connection_drop",
                    Title = $"{g.Key.Name} dropped {n} time{(n == 1 ? "" : "s")}", Detail = $"{(g.Key.Teacher ? "Teacher" : "Student")} in {cls}", SessionId = g.Key.SessionId,
                });
            }
            result.Incidents = inc.OrderByDescending(i => i.AtUtc).Take(60).ToList();
            return result;
        }

        public async Task<SessionTimelineDto?> GetTimelineAsync(Guid sessionId, CancellationToken ct = default)
        {
            var s = await unitOfWork.Repository<ClassSession>().Query().Where(x => x.Id == sessionId)
                .Select(x => new
                {
                    x.Id, First = x.TeacherProfile.User.FirstName, Last = x.TeacherProfile.User.LastName,
                    Course = x.Batch != null && x.Batch.Course != null ? x.Batch.Course.Name : null, Batch = x.Batch != null ? x.Batch.Name : null,
                    x.Status, x.ScheduledStartAtUtc,
                }).FirstOrDefaultAsync(ct);
            if (s is null) return null;
            var ev = await unitOfWork.Repository<ClassSessionEventLog>().Query().Where(e => e.ClassSessionId == sessionId)
                .OrderBy(e => e.OccurredAtUtc).Take(500)
                .Select(e => new { e.OccurredAtUtc, e.EventType, e.ParticipantType, e.ParticipantName, e.Detail }).ToListAsync(ct);
            return new SessionTimelineDto
            {
                SessionId = s.Id, ClassName = s.Course ?? s.Batch ?? "Class", Teacher = $"{s.First} {s.Last}".Trim(), Status = s.Status.ToString(), ScheduledStartUtc = s.ScheduledStartAtUtc,
                Events = ev.Select(e => new TimelineEventDto
                {
                    AtUtc = e.OccurredAtUtc, Type = e.EventType.ToString(), Participant = e.ParticipantName ?? "",
                    Role = e.ParticipantType?.ToString() ?? "System", Detail = e.Detail ?? "",
                }).ToList(),
            };
        }
    }
}
