using System.Text.Json;
using System.Text.Json.Serialization;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using iucs.meettomanage.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.application.Services
{
    public sealed class ClassTelemetryNetwork
    {
        public string? Type { get; set; }
        public string? EffectiveType { get; set; }
        public double? DownlinkMbps { get; set; }
        public double? RttMs { get; set; }
        public bool? SaveData { get; set; }
    }

    public sealed class ClassTelemetryRequest
    {
        public Guid SessionId { get; set; }
        public string? Kind { get; set; }
        public ClassTelemetryNetwork? Network { get; set; }
        public string? Browser { get; set; }
        public string? Os { get; set; }
        public string? DeviceClass { get; set; }
        public bool? RelayUsed { get; set; }
        public string? Detail { get; set; }
    }

    /// <summary>The structured payload persisted (as compact JSON) in ClassSessionEventLog.Detail.</summary>
    public sealed class ClassTelemetryPayload
    {
        [JsonPropertyName("k")] public string Kind { get; set; } = "";
        [JsonPropertyName("nt")] public string? NetType { get; set; }
        [JsonPropertyName("et")] public string? EffectiveType { get; set; }
        [JsonPropertyName("dl")] public double? DownlinkMbps { get; set; }
        [JsonPropertyName("rtt")] public double? RttMs { get; set; }
        [JsonPropertyName("sd")] public bool? SaveData { get; set; }
        [JsonPropertyName("b")] public string Browser { get; set; } = "";
        [JsonPropertyName("o")] public string Os { get; set; } = "";
        [JsonPropertyName("dc")] public string DeviceClass { get; set; } = "";
        [JsonPropertyName("r")] public bool? RelayUsed { get; set; }
        [JsonPropertyName("d")] public string? Detail { get; set; }
    }

    /// <summary>Pure validation + serialisation for client telemetry (no I/O).</summary>
    public static class ClassTelemetryRules
    {
        public const int MaxPerUserPerSession = 30;
        public const int DetailColumnMax = 500;
        public static readonly string[] Kinds = ["ice_failed", "reconnecting", "reconnected", "connection_failed", "frozen_recovered", "device_info"];
        public static readonly string[] NetTypes = ["wifi", "cellular", "ethernet", "unknown"];
        public static readonly string[] EffectiveTypes = ["4g", "3g", "2g", "slow-2g"];
        public static readonly string[] DeviceClasses = ["mobile", "tablet", "desktop"];

        private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        /// <summary>Returns an error message, or null when the request is acceptable.</summary>
        public static string? Validate(ClassTelemetryRequest r)
        {
            if (r.SessionId == Guid.Empty) return "sessionId is required.";
            if (r.Kind is null || !Kinds.Contains(r.Kind)) return "Unsupported kind.";
            if (string.IsNullOrWhiteSpace(r.Browser) || r.Browser.Length > 80) return "browser is required (max 80 chars).";
            if (string.IsNullOrWhiteSpace(r.Os) || r.Os.Length > 60) return "os is required (max 60 chars).";
            if (r.DeviceClass is null || !DeviceClasses.Contains(r.DeviceClass)) return "Unsupported deviceClass.";
            if (r.Detail is { Length: > 300 }) return "detail is too long (max 300 chars).";
            var n = r.Network;
            if (n is not null)
            {
                if (n.Type is not null && !NetTypes.Contains(n.Type)) return "Unsupported network.type.";
                if (n.EffectiveType is not null && !EffectiveTypes.Contains(n.EffectiveType)) return "Unsupported network.effectiveType.";
                if (n.DownlinkMbps is { } d && (double.IsNaN(d) || d < 0 || d > 100000)) return "network.downlinkMbps out of range.";
                if (n.RttMs is { } t && (double.IsNaN(t) || t < 0 || t > 600000)) return "network.rttMs out of range.";
            }
            return null;
        }

        /// <summary>Compact JSON that always fits the 500-char Detail column (the free-text part is trimmed first).</summary>
        public static string ToDetailJson(ClassTelemetryRequest r)
        {
            var p = new ClassTelemetryPayload
            {
                Kind = r.Kind!, NetType = r.Network?.Type, EffectiveType = r.Network?.EffectiveType,
                DownlinkMbps = r.Network?.DownlinkMbps is { } d ? Math.Round(d, 2) : null,
                RttMs = r.Network?.RttMs is { } t ? Math.Round(t) : null,
                SaveData = r.Network?.SaveData, Browser = r.Browser!.Trim(), Os = r.Os!.Trim(), DeviceClass = r.DeviceClass!,
                RelayUsed = r.RelayUsed, Detail = string.IsNullOrWhiteSpace(r.Detail) ? null : r.Detail.Trim(),
            };
            var json = JsonSerializer.Serialize(p, Json);
            while (json.Length > DetailColumnMax && p.Detail is { Length: > 0 })
            {
                var cut = Math.Max(1, json.Length - DetailColumnMax);
                p.Detail = cut >= p.Detail.Length ? null : p.Detail[..(p.Detail.Length - cut)];
                json = JsonSerializer.Serialize(p, Json);
            }
            return json.Length > DetailColumnMax ? json[..DetailColumnMax] : json;
        }

        public static ClassTelemetryPayload? TryParse(string? detail)
        {
            if (string.IsNullOrWhiteSpace(detail) || detail[0] != '{') return null;
            try { return JsonSerializer.Deserialize<ClassTelemetryPayload>(detail); } catch (JsonException) { return null; }
        }
    }

    public interface IClassTelemetryService
    {
        /// <summary>Returns null on success, or a status/message pair: 400 invalid, 403 not a participant, 429 limit reached.</summary>
        Task<(int Status, string Message)?> RecordAsync(Guid userId, ClassTelemetryRequest request, CancellationToken ct = default);
    }

    public sealed class ClassTelemetryService(IUnitOfWork uow, ISessionService sessions) : IClassTelemetryService
    {
        public async Task<(int Status, string Message)?> RecordAsync(Guid userId, ClassTelemetryRequest request, CancellationToken ct = default)
        {
            if (ClassTelemetryRules.Validate(request) is { } error) return (400, error);
            if (!await sessions.IsSessionParticipantAsync(request.SessionId, userId, ct)) return (403, "Not a participant of this session.");

            var already = await uow.Repository<ClassSessionEventLog>().Query()
                .CountAsync(e => e.ClassSessionId == request.SessionId && e.UserId == userId && e.EventType == ClassSessionEventType.ClientTelemetry, ct);
            if (already >= ClassTelemetryRules.MaxPerUserPerSession) return (429, "Telemetry limit reached for this session.");

            var teacherUserId = await uow.Repository<ClassSession>().Query()
                .Where(s => s.Id == request.SessionId).Select(s => (Guid?)s.TeacherProfile.UserId).FirstOrDefaultAsync(ct);
            var user = await uow.Repository<User>().Query().Where(u => u.Id == userId)
                .Select(u => new { u.FirstName, u.LastName, u.Role }).FirstOrDefaultAsync(ct);
            var isTeacher = teacherUserId == userId;
            var name = user is null ? "Unknown" : $"{user.FirstName} {user.LastName}".Trim();

            await uow.Repository<ClassSessionEventLog>().AddAsync(new ClassSessionEventLog
            {
                ClassSessionId = request.SessionId,
                EventType = ClassSessionEventType.ClientTelemetry,
                ParticipantType = isTeacher ? ParticipantType.Teacher : user?.Role == UserRole.Parent ? ParticipantType.Student : null,
                UserId = userId,
                ParticipantName = name.Length > 200 ? name[..200] : name,
                OccurredAtUtc = DateTime.UtcNow,
                IsExpected = true,
                Detail = ClassTelemetryRules.ToDetailJson(request),
            }, ct);
            await uow.SaveChangesAsync(ct);
            return null;
        }
    }
}
