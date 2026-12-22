using System.Diagnostics;
using iucs.meettomanage.domain.Repository;
using iucs.meettomanage.domain.Entities.Sessions;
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

        public static AcademyHealthDto Evaluate(AcademyHealthInput i, DateTime nowUtc)
        {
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
                ClassesToday(i),
                Connections(i),
                Recordings(i),
            };

            var worst = checks.Max(c => Rank(c.Status));
            var overall = worst >= 3 ? "critical" : worst == 2 ? "attention" : "healthy";
            var headline = overall switch
            {
                "critical" => "Something needs your attention now.",
                "attention" => "Mostly fine, with a few things to look at.",
                _ => "All clear: everything in your academy is running normally.",
            };
            return new AcademyHealthDto { GeneratedAtUtc = nowUtc, Overall = overall, Headline = headline, Checks = checks };
        }

        private static int Rank(string status) => status switch { "bad" => 3, "warn" => 2, _ => 1 };

        private static HealthCheckDto ClassesToday(AcademyHealthInput i)
        {
            var noShows = i.TeacherNoShow + i.StudentNoShow;
            // A class that should have started and was a no-show is the one thing a school owner cannot miss.
            var status = i.TeacherNoShow > 0 ? "bad" : noShows > 0 ? "warn" : "ok";
            var summary = i.Scheduled == 0 ? "No classes are scheduled today."
                : i.TeacherNoShow > 0 ? $"{i.TeacherNoShow} class{(i.TeacherNoShow == 1 ? "" : "es")} did not start because the teacher did not join."
                : i.StudentNoShow > 0 ? $"{i.StudentNoShow} class{(i.StudentNoShow == 1 ? "" : "es")} ended without the student joining."
                : i.Live > 0 ? $"{i.Live} class{(i.Live == 1 ? " is" : "es are")} running right now."
                : "Classes are running as scheduled.";
            return new HealthCheckDto
            {
                Key = "classes", Title = "Today's classes", Status = status, Summary = summary,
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

        private static HealthCheckDto Connections(AcademyHealthInput i)
        {
            var total = i.DropsTeacher + i.DropsStudent;
            var status = i.WorstDropsOneParticipant >= DropsBad ? "bad" : i.WorstDropsOneParticipant >= DropsWarn ? "warn" : "ok";
            var summary = total == 0 ? "No dropped connections in the last 24 hours."
                : status == "ok" ? $"{total} brief drop{(total == 1 ? "" : "s")} in the last 24 hours; everyone reconnected."
                : $"Someone's connection dropped {i.WorstDropsOneParticipant} times in one class.";
            return new HealthCheckDto
            {
                Key = "connections", Title = "Video connection quality (last 24 hours)", Status = status, Summary = summary,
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

        private static HealthCheckDto Recordings(AcademyHealthInput i)
        {
            var status = i.RecordingsFailed > 0 ? "warn" : "ok";
            var summary = i.RecordingsStarted == 0 ? "No recorded classes in the last 24 hours."
                : i.RecordingsFailed > 0 ? $"{i.RecordingsFailed} of {i.RecordingsStarted} finished classes have no recording."
                : $"{i.RecordingsSucceeded} of {i.RecordingsStarted} classes recorded.";
            return new HealthCheckDto
            {
                Key = "recordings", Title = "Class recordings (last 24 hours)", Status = status, Summary = summary,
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

    public interface IAcademyHealthService { Task<AcademyHealthDto> GetAsync(CancellationToken ct = default); }

    public sealed class AcademyHealthService(IUnitOfWork unitOfWork) : IAcademyHealthService
    {
        public async Task<AcademyHealthDto> GetAsync(CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            // "Today" in IST, the same boundary the Sessions and Monitoring pages use.
            var istNow = now.AddHours(5).AddMinutes(30);
            var dayStart = istNow.Date.AddHours(-5).AddMinutes(-30);
            var dayEnd = dayStart.AddDays(1);
            var since = now.AddHours(-24);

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

            var recent = dbOk ? await unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.Type == SessionType.Regular && s.BatchId != null && s.ActualStartAtUtc != null && s.ActualStartAtUtc >= since)
                .Select(s => new { s.Id, s.Status }).ToListAsync(ct) : [];
            var recentIds = recent.Select(x => x.Id).ToList();
            var recordedIds = recentIds.Count == 0 ? [] : (await unitOfWork.Repository<SessionRecording>().Query()
                .Where(r => recentIds.Contains(r.ClassSessionId)).Select(r => r.ClassSessionId).Distinct().ToListAsync(ct)).ToHashSet();
            var finished = recent.Where(s => s.Status != SessionStatus.InProgress).ToList();

            var dropEvents = dbOk ? await unitOfWork.Repository<ClassSessionEventLog>().Query()
                .Where(e => e.OccurredAtUtc >= since && (e.EventType == ClassSessionEventType.StudentDisconnected || e.EventType == ClassSessionEventType.TeacherDisconnected))
                .Select(e => new { e.ClassSessionId, e.EventType, e.ParticipantName, e.OccurredAtUtc }).ToListAsync(ct) : [];
            var grouped = dropEvents.GroupBy(e => (e.ClassSessionId, Name: e.ParticipantName ?? "Unknown", Teacher: e.EventType == ClassSessionEventType.TeacherDisconnected)).ToList();

            var sessionIds = grouped.Select(g => g.Key.ClassSessionId).Distinct().ToList();
            var sessionInfo = sessionIds.Count == 0 ? [] : await unitOfWork.Repository<ClassSession>().Query()
                .Where(s => sessionIds.Contains(s.Id))
                .Select(s => new { s.Id, s.ScheduledStartAtUtc, Course = s.Batch != null && s.Batch.Course != null ? s.Batch.Course.Name : null, Batch = s.Batch != null ? s.Batch.Name : null })
                .ToListAsync(ct);

            var input = new AcademyHealthInput(
                clock.ElapsedMilliseconds, dbOk,
                today.Count, today.Count(s => s.Status == SessionStatus.InProgress), today.Count(s => s.Status == SessionStatus.Completed),
                today.Count(s => s.Status == SessionStatus.TeacherNoShow), today.Count(s => s.Status == SessionStatus.StudentNoShow), today.Count(s => s.Status == SessionStatus.Cancelled),
                today.Count(s => s.Status == SessionStatus.Scheduled && s.Start > now),
                finished.Count, finished.Count(s => recordedIds.Contains(s.Id)), finished.Count(s => !recordedIds.Contains(s.Id)),
                dropEvents.Count(e => e.EventType == ClassSessionEventType.TeacherDisconnected), dropEvents.Count(e => e.EventType == ClassSessionEventType.StudentDisconnected),
                grouped.Count == 0 ? 0 : grouped.Max(g => g.Count()), sessionIds.Count);

            var result = AcademyHealthRules.Evaluate(input, now);
            result.Drops = grouped.OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(e => e.OccurredAtUtc)).Take(15).Select(g =>
            {
                var info = sessionInfo.FirstOrDefault(s => s.Id == g.Key.ClassSessionId);
                return new ConnectionDropDto
                {
                    SessionId = g.Key.ClassSessionId, ClassName = info?.Course ?? info?.Batch ?? "Class", ScheduledStartAtUtc = info?.ScheduledStartAtUtc ?? default,
                    Participant = g.Key.Name, Role = g.Key.Teacher ? "Teacher" : "Student", Drops = g.Count(), LastDropAtUtc = g.Max(e => e.OccurredAtUtc),
                };
            }).ToList();
            return result;
        }
    }
}
