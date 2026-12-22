using System.Reflection;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Entities.Academics;
using iucs.meettomanage.domain.Entities.Sessions;
using iucs.meettomanage.domain.Entities.Users;
using iucs.meettomanage.domain.Enums;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class DiagnosticsRulesTests
{
    private static readonly Guid S = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);

    private static ParticipantDiagnosticsInput P(string name, string role, int[] dropSecs, params ClassTelemetryPayload[] tele)
        => new(S, "Phonics", Guid.NewGuid(), name, role, dropSecs.Select(s => T0.AddSeconds(s)).ToList(), tele);

    private static ClassTelemetryPayload Tel(string kind, string? eff = "4g", double? rtt = 40, string dc = "desktop", bool? relay = null)
        => new() { Kind = kind, EffectiveType = eff, RttMs = rtt, Browser = "Chrome 120", Os = "Windows", DeviceClass = dc, RelayUsed = relay };

    [Fact]
    public void One_person_dropping_repeatedly_while_others_stay_is_student_network()
    {
        var v = DiagnosticsRules.Classify([P("Hrida", "student", [0, 300, 600, 900, 1200]), P("Teacher", "teacher", [])]);
        var x = Assert.Single(v);
        Assert.Equal("student_network", x.Verdict);
        Assert.Contains("everyone else stayed connected", x.Reason);
    }

    [Fact]
    public void Several_participants_dropping_within_60s_is_likely_server()
    {
        var v = DiagnosticsRules.Classify([P("A", "student", [0]), P("B", "student", [40]), P("T", "teacher", [55])]);
        Assert.Equal(3, v.Count);
        Assert.All(v, x => Assert.Equal("likely_server", x.Verdict));
        Assert.Equal(1, DiagnosticsRules.Summarise(v).ServerSideIncidents);
    }

    [Fact]
    public void Drops_more_than_60s_apart_are_not_a_server_cluster()
    {
        var v = DiagnosticsRules.Classify([P("A", "student", [0, 200]), P("B", "student", [120, 400])]);
        Assert.All(v, x => Assert.Equal("student_network", x.Verdict));
    }

    [Fact]
    public void Frozen_video_on_a_good_network_is_device_overloaded()
    {
        var v = DiagnosticsRules.Classify([P("A", "student", [], Tel("frozen_recovered", dc: "mobile"), Tel("frozen_recovered", dc: "mobile")), P("B", "student", [])]);
        Assert.Equal("device_overloaded", Assert.Single(v).Verdict);
    }

    [Fact]
    public void Ice_failure_alone_is_student_network_and_a_single_drop_is_unknown()
    {
        Assert.Equal("student_network", Assert.Single(DiagnosticsRules.Classify([P("A", "student", [], Tel("ice_failed", relay: false))])).Verdict);
        Assert.Equal("unknown", Assert.Single(DiagnosticsRules.Classify([P("A", "student", [5])])).Verdict);
    }

    [Fact]
    public void Nobody_with_problems_yields_no_verdicts_and_a_calm_summary()
    {
        var v = DiagnosticsRules.Classify([P("A", "student", [])]);
        Assert.Empty(v);
        Assert.Equal(0, DiagnosticsRules.Summarise(v).ClientSideIncidents);
    }
}

public sealed class ClassTelemetryRulesTests
{
    private static ClassTelemetryRequest Ok() => new() { SessionId = Guid.NewGuid(), Kind = "ice_failed", Browser = "Chrome 120", Os = "Android", DeviceClass = "mobile", Network = new() { Type = "cellular", EffectiveType = "3g", RttMs = 400 } };

    [Fact]
    public void Valid_request_passes() => Assert.Null(ClassTelemetryRules.Validate(Ok()));

    [Theory]
    [InlineData("kind")] [InlineData("device")] [InlineData("browser")] [InlineData("os")] [InlineData("detail")] [InlineData("nettype")] [InlineData("rtt")] [InlineData("session")]
    public void Invalid_requests_are_rejected(string what)
    {
        var r = Ok();
        switch (what)
        {
            case "kind": r.Kind = "boom"; break;
            case "device": r.DeviceClass = "tv"; break;
            case "browser": r.Browser = new string('x', 81); break;
            case "os": r.Os = ""; break;
            case "detail": r.Detail = new string('x', 301); break;
            case "nettype": r.Network!.Type = "satellite"; break;
            case "rtt": r.Network!.RttMs = -1; break;
            case "session": r.SessionId = Guid.Empty; break;
        }
        Assert.NotNull(ClassTelemetryRules.Validate(r));
    }

    [Fact]
    public void Detail_json_always_fits_the_column_and_round_trips()
    {
        var r = Ok(); r.Browser = new string('b', 80); r.Os = new string('o', 60); r.Detail = new string('"', 300);
        var json = ClassTelemetryRules.ToDetailJson(r);
        Assert.True(json.Length <= ClassTelemetryRules.DetailColumnMax);
        Assert.Equal("ice_failed", ClassTelemetryRules.TryParse(json)!.Kind);
    }
}

public sealed class AcademyDiagnosticsServiceTests : IDisposable
{
    private readonly TestDatabase _db = new();
    public void Dispose() => _db.Dispose();

    public class Participant : DispatchProxy
    {
        public HashSet<Guid> Allowed { get; } = [];
        protected override object? Invoke(MethodInfo? m, object?[]? args)
            => m!.Name == "IsSessionParticipantAsync" ? Task.FromResult(Allowed.Contains((Guid)args![1]!)) : throw new NotSupportedException(m.Name);
    }

    private async Task<(ClassSession Session, User Student, User Teacher, Participant Gate)> SeedAsync()
    {
        var tu = await _db.SeedUserAsync($"t-{Guid.NewGuid():N}@test.com", "x", UserRole.Teacher);
        var su = await _db.SeedUserAsync($"p-{Guid.NewGuid():N}@test.com", "x", UserRole.Parent);
        var teacher = new TeacherProfile { UserId = tu.Id };
        var category = new CourseCategory { Name = $"Cat-{Guid.NewGuid():N}", DepartmentId = WellKnownDepartments.Phonics };
        var course = new Course { CourseCategory = category, Name = "Phonics", Type = CourseType.Group, DurationMinutes = 45, Price = 100, TotalSessions = 10, DepartmentId = WellKnownDepartments.Phonics };
        var batch = new Batch { Course = course, TeacherProfile = teacher, Name = "Batch A", Capacity = 5, Status = BatchStatus.Active };
        var now = DateTime.UtcNow;
        var session = new ClassSession { Batch = batch, TeacherProfile = teacher, Type = SessionType.Regular, Status = SessionStatus.Completed, ScheduledStartAtUtc = now.AddHours(-3), ScheduledEndAtUtc = now.AddHours(-2), ActualStartAtUtc = now.AddHours(-3), ActualEndAtUtc = now.AddHours(-2) };
        _db.Context.AddRange(teacher, category, course, batch, session);
        await _db.Context.SaveChangesAsync();
        var gate = DispatchProxy.Create<ISessionService, Participant>();
        var p = (Participant)(object)gate;
        p.Allowed.Add(su.Id); p.Allowed.Add(tu.Id);
        return (session, su, tu, p);
    }

    private ClassTelemetryService Svc(Participant gate) => new(_db.UnitOfWork, (ISessionService)(object)gate);

    private static ClassTelemetryRequest Req(Guid session, string kind = "ice_failed") => new()
    {
        SessionId = session, Kind = kind, Browser = "Chrome 120", Os = "Android", DeviceClass = "mobile",
        Network = new() { Type = "cellular", EffectiveType = "3g", RttMs = 450 },
    };

    [Fact]
    public async Task Records_telemetry_for_participants_only_and_caps_at_30()
    {
        var (s, student, _, gate) = await SeedAsync();
        var svc = Svc(gate);
        Assert.Null(await svc.RecordAsync(student.Id, Req(s.Id)));
        Assert.Equal(403, (await svc.RecordAsync(Guid.NewGuid(), Req(s.Id)))!.Value.Status);
        Assert.Equal(400, (await svc.RecordAsync(student.Id, Req(s.Id, "bogus")))!.Value.Status);
        for (var i = 0; i < 29; i++) Assert.Null(await svc.RecordAsync(student.Id, Req(s.Id)));
        Assert.Equal(429, (await svc.RecordAsync(student.Id, Req(s.Id)))!.Value.Status);
    }

    [Fact]
    public async Task Diagnostics_groups_devices_and_networks_and_blames_the_lone_dropper()
    {
        var (s, student, _, gate) = await SeedAsync();
        await Svc(gate).RecordAsync(student.Id, Req(s.Id));
        for (var i = 0; i < 3; i++)
            _db.Context.Add(new ClassSessionEventLog { ClassSessionId = s.Id, EventType = ClassSessionEventType.StudentDisconnected, ParticipantType = ParticipantType.Student, UserId = student.Id, ParticipantName = "Test User", OccurredAtUtc = DateTime.UtcNow.AddHours(-2).AddMinutes(-i * 10) });
        await _db.Context.SaveChangesAsync();

        var r = await new AcademyDiagnosticsService(_db.UnitOfWork).GetAsync();

        var d = Assert.Single(r.Devices);
        Assert.Equal(("mobile", "Chrome 120", "Android", 1, 3), (d.DeviceClass, d.Browser, d.Os, d.Sessions, d.Drops));
        Assert.Equal(300, d.DropRatePct);
        var n = Assert.Single(r.Networks);
        Assert.Equal(("cellular", "3g"), (n.Type, n.EffectiveType));
        var v = Assert.Single(r.Verdicts);
        Assert.Equal("student_network", v.Verdict);
        Assert.Equal("Phonics", v.ClassName);
        Assert.Equal(1, r.ServerVsClient.ClientSideIncidents);
    }

    [Fact]
    public async Task Telemetry_rows_do_not_count_as_drops_in_the_main_health_report()
    {
        var (s, student, _, gate) = await SeedAsync();
        await Svc(gate).RecordAsync(student.Id, Req(s.Id));
        var health = await new AcademyHealthService(_db.UnitOfWork).GetAsync();
        Assert.Empty(health.Drops);
    }
}
