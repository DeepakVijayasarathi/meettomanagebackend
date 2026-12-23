using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using iucs.meettomanage.application.Common.Exceptions;

namespace iucs.meettomanage.api.Saas;

public sealed class TestFailureInput
{
    [Required, MaxLength(300)] public string Name { get; set; } = "";
    [MaxLength(2000)] public string? Message { get; set; }
}

/// <summary>One individual test case (recorded for UI suites so the QA Monitor can list every case).</summary>
public sealed class TestCaseInput
{
    [Required, MaxLength(300)] public string Name { get; set; } = "";
    [Required, RegularExpression("^(passed|failed|skipped)$")] public string Status { get; set; } = "";
    [Range(0, long.MaxValue)] public long DurationMs { get; set; }
    [MaxLength(2000)] public string? Message { get; set; }
}

/// <summary>One module's results inside one test run (e.g. backend / "Staff Payout", web / "platform").</summary>
public sealed class TestSuiteInput
{
    /// <summary>Which codebase produced it: backend, web or mobile.</summary>
    [Required, RegularExpression("^(backend|web|mobile|e2e)$")] public string Area { get; set; } = "";
    [Required, MaxLength(120)] public string Module { get; set; } = "";
    /// <summary>QA level: smoke (is it alive), regression (did anything break) or uat (business scenarios). Defaults to regression.</summary>
    [RegularExpression("^(smoke|regression|uat)$")] public string? Level { get; set; }
    [Range(0, 1_000_000)] public int Total { get; set; }
    [Range(0, 1_000_000)] public int Passed { get; set; }
    [Range(0, 1_000_000)] public int Failed { get; set; }
    [Range(0, 1_000_000)] public int Skipped { get; set; }
    [Range(0, long.MaxValue)] public long DurationMs { get; set; }
    [MaxLength(50)] public List<TestFailureInput> Failures { get; set; } = [];
    /// <summary>Optional per-case results. When given, the case statuses must add up to the suite's counts.</summary>
    [MaxLength(500)] public List<TestCaseInput>? Cases { get; set; }
}

public sealed class TestRunInput
{
    [Required, MaxLength(60)] public string Source { get; set; } = "manual";
    [MaxLength(60)] public string? Environment { get; set; }
    [MaxLength(64)] public string? Commit { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    [Required, MinLength(1), MaxLength(500)] public List<TestSuiteInput> Suites { get; set; } = [];
}

public sealed record TestTotals(int Total, int Passed, int Failed, int Skipped, long DurationMs);

public sealed record TestRunSummary(Guid Id, DateTime CreatedAtUtc, DateTime? StartedAtUtc, string Source, string? Environment,
    string? Commit, TestTotals Totals, int Modules, int FailedModules, IReadOnlyDictionary<string, TestTotals> Levels);

public sealed record TestRunDetail(Guid Id, DateTime CreatedAtUtc, DateTime? StartedAtUtc, string Source, string? Environment,
    string? Commit, TestTotals Totals, IReadOnlyList<TestSuiteInput> Suites);

/// <summary>
/// Keeps automated test runs as JSON files so the Platform console can show every module's results without a
/// master-database migration. Runs are submitted by the QA runner script (scripts/qa-run.mjs).
/// </summary>
public sealed class TestRunStore
{
    private const int MaxRetained = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    private readonly string _directory;
    private readonly object _gate = new();

    public TestRunStore(IConfiguration configuration, IWebHostEnvironment environment)
        : this(ResolveDirectory(configuration, environment)) { }

    /// <summary>
    /// TestRuns:Directory wins; otherwise the persistent uploads volume (Storage:LocalPath) so runs survive a redeploy;
    /// otherwise a folder under the content root (development).
    /// </summary>
    private static string ResolveDirectory(IConfiguration configuration, IWebHostEnvironment environment)
    {
        if (configuration["TestRuns:Directory"] is { Length: > 0 } explicitDirectory) return explicitDirectory;
        if (configuration["Storage:LocalPath"] is { Length: > 0 } uploads)
            return Path.Combine(Path.IsPathRooted(uploads) ? uploads : Path.Combine(environment.ContentRootPath, uploads), "_qa", "test-runs");
        return Path.Combine(environment.ContentRootPath, "data", "test-runs");
    }

    public TestRunStore(string directory) => _directory = directory;

    private sealed record Stored(Guid Id, DateTime CreatedAtUtc, DateTime? StartedAtUtc, string Source, string? Environment, string? Commit, List<TestSuiteInput> Suites);

    public static TestTotals TotalsOf(IEnumerable<TestSuiteInput> suites)
    {
        int total = 0, passed = 0, failed = 0, skipped = 0; long ms = 0;
        foreach (var s in suites) { total += s.Total; passed += s.Passed; failed += s.Failed; skipped += s.Skipped; ms += s.DurationMs; }
        return new TestTotals(total, passed, failed, skipped, ms);
    }

    /// <summary>Totals per QA level; runs stored before levels existed count as regression.</summary>
    public static Dictionary<string, TestTotals> LevelTotals(IEnumerable<TestSuiteInput> suites) =>
        suites.GroupBy(x => x.Level ?? "regression").ToDictionary(g => g.Key, g => TotalsOf(g));

    public TestRunDetail Add(TestRunInput input, DateTime? now = null)
    {
        // JSON "null" binds past [Required] on list items; refuse it as a 400 instead of a NullReferenceException (500).
        if (input.Suites is null || input.Suites.Any(s => s is null))
            throw new DomainValidationException("Every suite must be an object.");
        foreach (var s in input.Suites)
        {
            s.Failures ??= [];
            if (s.Failures.Any(f => f is null) || s.Cases?.Any(c => c is null) == true)
                throw new DomainValidationException($"'{s.Module}': failures and cases must be objects.");
            if (s.Passed + s.Failed + s.Skipped != s.Total)
                throw new DomainValidationException($"'{s.Module}': passed + failed + skipped must equal total.");
            if (s.Failures.Count > s.Failed)
                throw new DomainValidationException($"'{s.Module}': more failure details than failed tests.");
            if (s.Cases is { Count: > 0 } cases && (cases.Count != s.Total || cases.Count(c => c.Status == "passed") != s.Passed
                    || cases.Count(c => c.Status == "failed") != s.Failed || cases.Count(c => c.Status == "skipped") != s.Skipped))
                throw new DomainValidationException($"'{s.Module}': the listed cases must match the passed / failed / skipped counts.");
        }

        var created = now ?? DateTime.UtcNow;
        var stored = new Stored(Guid.NewGuid(), created, input.StartedAtUtc, input.Source.Trim(), input.Environment?.Trim(), input.Commit?.Trim(),
            input.Suites.Select(s => { s.Module = s.Module.Trim(); s.Level ??= "regression"; return s; }).OrderBy(s => s.Area).ThenBy(s => s.Module, StringComparer.OrdinalIgnoreCase).ToList());

        lock (_gate)
        {
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, $"{created:yyyyMMddHHmmssfff}-{stored.Id:N}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(stored, Json));
            foreach (var old in Directory.GetFiles(_directory, "*.json").OrderByDescending(Path.GetFileName).Skip(MaxRetained))
                File.Delete(old);
        }
        return ToDetail(stored);
    }

    public IReadOnlyList<TestRunSummary> List(int take = 50)
    {
        if (!Directory.Exists(_directory)) return [];
        take = Math.Clamp(take, 1, MaxRetained);
        var result = new List<TestRunSummary>();
        foreach (var file in Directory.GetFiles(_directory, "*.json").OrderByDescending(Path.GetFileName).Take(take))
        {
            var run = Read(file);
            if (run is null) continue;
            var totals = TotalsOf(run.Suites);
            result.Add(new TestRunSummary(run.Id, run.CreatedAtUtc, run.StartedAtUtc, run.Source, run.Environment, run.Commit, totals,
                run.Suites.Select(s => s.Module).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                run.Suites.Where(s => s.Failed > 0).Select(s => s.Module).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                LevelTotals(run.Suites)));
        }
        return result;
    }

    public TestRunDetail? Get(string id)
    {
        // Only a canonical 32-hex id is ever turned into a file pattern, so no path or wildcard can get through.
        if (!Guid.TryParseExact(id, "N", out var guid) && !Guid.TryParse(id, out guid)) return null;
        if (!Directory.Exists(_directory)) return null;
        var file = Directory.GetFiles(_directory, $"*-{guid:N}.json").FirstOrDefault();
        var run = file is null ? null : Read(file);
        return run is null ? null : ToDetail(run);
    }

    private static Stored? Read(string file)
    {
        try { return JsonSerializer.Deserialize<Stored>(File.ReadAllText(file), Json); }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    private static TestRunDetail ToDetail(Stored s) =>
        new(s.Id, s.CreatedAtUtc, s.StartedAtUtc, s.Source, s.Environment, s.Commit, TotalsOf(s.Suites), s.Suites);
}
