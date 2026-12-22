using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public sealed class DiagnosticsDeviceDto
    {
        public string DeviceClass { get; set; } = "";
        public string Browser { get; set; } = "";
        public string Os { get; set; } = "";
        public int Sessions { get; set; }
        public int Drops { get; set; }
        public double DropRatePct { get; set; }
    }

    public sealed class DiagnosticsNetworkDto
    {
        public string Type { get; set; } = "";
        public string EffectiveType { get; set; } = "";
        public int Sessions { get; set; }
        public int Drops { get; set; }
        public double DropRatePct { get; set; }
    }

    public sealed class DiagnosticsVerdictDto
    {
        public Guid SessionId { get; set; }
        public string ClassName { get; set; } = "";
        public string Participant { get; set; } = "";
        public string Role { get; set; } = "";
        /// <summary>student_network | device_overloaded | likely_server | unknown</summary>
        public string Verdict { get; set; } = "unknown";
        public string Reason { get; set; } = "";
        public string Evidence { get; set; } = "";
    }

    public sealed class DiagnosticsServerVsClientDto
    {
        public int ClientSideIncidents { get; set; }
        public int ServerSideIncidents { get; set; }
        public string Summary { get; set; } = "";
    }

    public sealed class AcademyDiagnosticsDto
    {
        public string Range { get; set; } = "24h";
        public List<DiagnosticsDeviceDto> Devices { get; set; } = [];
        public List<DiagnosticsNetworkDto> Networks { get; set; } = [];
        public List<DiagnosticsVerdictDto> Verdicts { get; set; } = [];
        public DiagnosticsServerVsClientDto ServerVsClient { get; set; } = new();
    }

    /// <summary>One participant in one class, with everything we know about their connection.</summary>
    public sealed record ParticipantDiagnosticsInput(
        Guid SessionId, string ClassName, Guid? UserId, string Name, string Role,
        IReadOnlyList<DateTime> DropTimesUtc, IReadOnlyList<ClassTelemetryPayload> Telemetry);

    /// <summary>Pure rules: decides whether a drop is the student's network, an overloaded device or the server.</summary>
    public static class DiagnosticsRules
    {
        public static readonly TimeSpan ClusterWindow = TimeSpan.FromSeconds(60);
        public const int MinParticipantsForServer = 2;
        public const int RepeatedDrops = 2;

        public static bool IsPoorNetwork(ClassTelemetryPayload t)
            => t.EffectiveType is "2g" or "slow-2g" or "3g" || t.RttMs > 300 || (t.DownlinkMbps is { } d && d < 1);

        /// <summary>Participants (by index into <paramref name="all"/>) who dropped within 60 s of a drop by someone else in the same class.</summary>
        public static HashSet<int> ServerCluster(IReadOnlyList<ParticipantDiagnosticsInput> all)
        {
            var result = new HashSet<int>();
            foreach (var group in all.Select((p, i) => (p, i)).GroupBy(x => x.p.SessionId))
            {
                var drops = group.SelectMany(x => x.p.DropTimesUtc.Select(t => (t, x.i))).OrderBy(x => x.t).ToList();
                for (var a = 0; a < drops.Count; a++)
                {
                    var window = drops.Skip(a).TakeWhile(x => x.t - drops[a].t <= ClusterWindow).Select(x => x.i).Distinct().ToList();
                    if (window.Count >= MinParticipantsForServer) foreach (var i in window) result.Add(i);
                }
            }
            return result;
        }

        public static List<DiagnosticsVerdictDto> Classify(IReadOnlyList<ParticipantDiagnosticsInput> all)
        {
            var cluster = ServerCluster(all);
            var list = new List<DiagnosticsVerdictDto>();
            for (var i = 0; i < all.Count; i++)
            {
                var p = all[i];
                var drops = p.DropTimesUtc.Count;
                var ice = p.Telemetry.Count(t => t.Kind is "ice_failed" or "connection_failed");
                var frozen = p.Telemetry.Count(t => t.Kind == "frozen_recovered");
                var reconnecting = p.Telemetry.Count(t => t.Kind == "reconnecting");
                if (drops == 0 && ice == 0 && frozen == 0 && reconnecting < RepeatedDrops) continue;
                var poor = p.Telemetry.Any(IsPoorNetwork);
                var mobile = p.Telemetry.Any(t => t.DeviceClass is "mobile" or "tablet");
                var evidence = $"{drops} drop(s), {ice} ICE/connection failure(s), {reconnecting} reconnect attempt(s), {frozen} frozen-video recovery(ies)"
                    + (poor ? "; weak network reported" : "") + (p.Telemetry.Any(t => t.RelayUsed == false && t.Kind == "ice_failed") ? "; direct media path (UDP) failed" : "");

                string verdict, reason;
                if (cluster.Contains(i))
                {
                    var others = all.Select((o, j) => (o, j)).Count(x => x.o.SessionId == p.SessionId && x.j != i && cluster.Contains(x.j));
                    verdict = "likely_server";
                    reason = $"{p.Name} dropped at the same moment as {others} other participant(s) in this class, which points at the video server rather than one person's network.";
                }
                else if (frozen >= RepeatedDrops && !poor)
                {
                    verdict = "device_overloaded";
                    reason = $"{p.Name}'s video froze {frozen} times although their network looked fine: the device is probably overloaded{(mobile ? " (phone/tablet)" : "")}. Suggest closing other apps and tabs, or using a laptop.";
                }
                else if (drops >= RepeatedDrops || ice >= 1 || poor && drops >= 1)
                {
                    var others = all.Count(o => o.SessionId == p.SessionId && !ReferenceEquals(o, p) && o.DropTimesUtc.Count == 0);
                    verdict = "student_network";
                    reason = $"{p.Name}'s connection dropped {Math.Max(drops, ice)} time(s){(others > 0 ? " while everyone else stayed connected" : "")}: most likely their own network. Suggest Wi-Fi instead of mobile data, sitting closer to the router, and closing other video apps.";
                }
                else
                {
                    verdict = "unknown";
                    reason = $"{p.Name} had a single short drop; there is not enough information to say why.";
                }
                list.Add(new DiagnosticsVerdictDto
                {
                    SessionId = p.SessionId, ClassName = p.ClassName, Participant = p.Name, Role = p.Role,
                    Verdict = verdict, Reason = reason, Evidence = evidence,
                });
            }
            return list.OrderBy(v => v.Verdict == "likely_server" ? 0 : v.Verdict == "unknown" ? 3 : 1).ToList();
        }

        public static DiagnosticsServerVsClientDto Summarise(IReadOnlyList<DiagnosticsVerdictDto> verdicts)
        {
            var client = verdicts.Count(v => v.Verdict is "student_network" or "device_overloaded");
            var server = verdicts.Where(v => v.Verdict == "likely_server").Select(v => v.SessionId).Distinct().Count();
            var summary = client + server == 0 ? "No connection incidents with a clear cause in this period."
                : server == 0 ? $"All {client} diagnosed incident(s) look client-side (the participant's network or device); nothing points at the server."
                : client == 0 ? $"{server} class(es) had several people drop together: investigate the video server."
                : $"{client} client-side incident(s) versus {server} class(es) with a likely server problem.";
            return new DiagnosticsServerVsClientDto { ClientSideIncidents = client, ServerSideIncidents = server, Summary = summary };
        }

        public static double Pct(int drops, int sessions) => sessions == 0 ? 0 : Math.Round(100.0 * drops / sessions, 1);
    }

    public interface IAcademyDiagnosticsService
    {
        Task<AcademyDiagnosticsDto> GetAsync(string range = "24h", CancellationToken ct = default);
    }

    public sealed class AcademyDiagnosticsService(IUnitOfWork uow) : IAcademyDiagnosticsService
    {
        private const int MaxEvents = 60000;

        public async Task<AcademyDiagnosticsDto> GetAsync(string range = "24h", CancellationToken ct = default)
        {
            AcademyHealthAnalytics.TryParseRange(range, out var spec);
            var now = DateTime.UtcNow;
            var since = now.AddHours(spec.Key == "24h" ? -24 : spec.Key == "7d" ? -24 * 7 : -24 * 30);

            var events = await uow.Repository<ClassSessionEventLog>().Query()
                .Where(e => e.OccurredAtUtc >= since && e.OccurredAtUtc <= now
                    && (e.EventType == ClassSessionEventType.ClientTelemetry || e.EventType == ClassSessionEventType.StudentDisconnected || e.EventType == ClassSessionEventType.TeacherDisconnected))
                .OrderByDescending(e => e.OccurredAtUtc).Take(MaxEvents)
                .Select(e => new { e.ClassSessionId, e.EventType, e.UserId, e.ParticipantName, e.OccurredAtUtc, e.Detail }).ToListAsync(ct);

            var ids = events.Select(e => e.ClassSessionId).Distinct().ToList();
            var names = ids.Count == 0 ? new Dictionary<Guid, string>()
                : (await uow.Repository<ClassSession>().Query().Where(s => ids.Contains(s.Id))
                    .Select(s => new { s.Id, Course = s.Batch != null && s.Batch.Course != null ? s.Batch.Course.Name : null, Batch = s.Batch != null ? s.Batch.Name : null })
                    .ToListAsync(ct)).ToDictionary(s => s.Id, s => s.Course ?? s.Batch ?? "Class");

            var participants = events.GroupBy(e => (e.ClassSessionId, Key: e.UserId?.ToString() ?? "n:" + (e.ParticipantName ?? "Unknown"))).Select(g =>
            {
                var drops = g.Where(e => e.EventType != ClassSessionEventType.ClientTelemetry).ToList();
                var tele = g.Where(e => e.EventType == ClassSessionEventType.ClientTelemetry)
                    .Select(e => ClassTelemetryRules.TryParse(e.Detail)).Where(t => t is not null).Select(t => t!).ToList();
                var name = g.Select(e => e.ParticipantName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "Unknown";
                var teacher = drops.Any(e => e.EventType == ClassSessionEventType.TeacherDisconnected);
                return new ParticipantDiagnosticsInput(g.Key.ClassSessionId, names.GetValueOrDefault(g.Key.ClassSessionId, "Class"), g.First().UserId,
                    name, teacher ? "teacher" : "student", drops.Select(e => e.OccurredAtUtc).ToList(), tele);
            }).ToList();

            var withTele = participants.Where(p => p.Telemetry.Count > 0).ToList();
            var devices = withTele.GroupBy(p => { var t = p.Telemetry[0]; return (t.DeviceClass, t.Browser, t.Os); })
                .Select(g => new DiagnosticsDeviceDto
                {
                    DeviceClass = g.Key.DeviceClass, Browser = g.Key.Browser, Os = g.Key.Os,
                    Sessions = g.Count(), Drops = g.Sum(p => p.DropTimesUtc.Count), DropRatePct = DiagnosticsRules.Pct(g.Sum(p => p.DropTimesUtc.Count), g.Count()),
                }).OrderByDescending(d => d.DropRatePct).ThenByDescending(d => d.Sessions).ToList();
            var networks = withTele.GroupBy(p =>
                {
                    var t = p.Telemetry.FirstOrDefault(x => x.NetType != null || x.EffectiveType != null) ?? p.Telemetry[0];
                    return (Type: t.NetType ?? "unknown", Eff: t.EffectiveType ?? "unknown");
                })
                .Select(g => new DiagnosticsNetworkDto
                {
                    Type = g.Key.Type, EffectiveType = g.Key.Eff,
                    Sessions = g.Count(), Drops = g.Sum(p => p.DropTimesUtc.Count), DropRatePct = DiagnosticsRules.Pct(g.Sum(p => p.DropTimesUtc.Count), g.Count()),
                }).OrderByDescending(d => d.DropRatePct).ThenByDescending(d => d.Sessions).ToList();

            var verdicts = DiagnosticsRules.Classify(participants);
            return new AcademyDiagnosticsDto { Range = spec.Key, Devices = devices, Networks = networks, Verdicts = verdicts, ServerVsClient = DiagnosticsRules.Summarise(verdicts) };
        }
    }
}
