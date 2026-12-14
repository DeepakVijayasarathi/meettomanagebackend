using System.Diagnostics;

namespace iucs.meettomanage.api.Saas;

/// <summary>
/// The "Run smoke" button on the Platform console's QA Monitor. It performs the read-only, anonymous half of the
/// post-deploy smoke test from the server itself (no browser, no credentials): the API answers, protected endpoints
/// refuse anonymous callers, and the public web pages load. The result is stored as a normal test run.
/// The signed-in checks (admin dashboard) need a browser and stay in the Playwright suite (scripts/qa-run.mjs).
/// </summary>
public sealed class SmokeRunner(IHttpClientFactory httpFactory, IConfiguration configuration, TestRunStore store)
{
    public const string ClientName = "QaSmoke";

    /// <summary>Public pages that must always load.</summary>
    public static readonly string[] PublicPaths =
        ["/", "/login", "/pricing", "/store", "/signup", "/privacy", "/terms", "/status", "/forgot-pin"];

    /// <summary>Endpoints that must refuse an anonymous caller (401 or 403).</summary>
    public static readonly string[] ProtectedPaths =
        ["/api/platform/test-runs", "/t/{tenant}/api/users", "/t/{tenant}/api/batches", "/t/{tenant}/api/parent-portal/invoices"];

    public async Task<TestRunDetail> RunAsync(CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var api = (configuration["Api:BaseUrl"] ?? "").TrimEnd('/');
        var web = (configuration["Frontend:BaseUrl"] ?? "").TrimEnd('/');
        var tenant = configuration["QaSmoke:Tenant"] is { Length: > 0 } t ? t : "test";
        var http = httpFactory.CreateClient(ClientName);

        var apiCases = new List<TestCaseInput>();
        var webCases = new List<TestCaseInput>();

        if (api.Length == 0) apiCases.Add(Skipped("API base URL is not configured (Api:BaseUrl)"));
        else
        {
            apiCases.Add(await Check(http, $"API health answers 200", api + "/health", s => s == 200, ct));
            foreach (var p in ProtectedPaths)
            {
                var path = p.Replace("{tenant}", tenant);
                apiCases.Add(await Check(http, $"{path} refuses anonymous callers", api + path, s => s is 401 or 403, ct));
            }
        }

        if (web.Length == 0) webCases.Add(Skipped("Web base URL is not configured (Frontend:BaseUrl)"));
        else
        {
            foreach (var p in PublicPaths)
                webCases.Add(await Check(http, $"Public page {p} loads", web + p, s => s == 200, ct, mustContain: "<div id=\"root\""));
            webCases.Add(await Check(http, "Release marker /release.json is served", web + "/release.json", s => s == 200, ct));
        }

        var suites = new List<TestSuiteInput> { Suite("Smoke API", apiCases), Suite("Smoke public pages", webCases) };
        return store.Add(new TestRunInput
        {
            Source = "platform-ui",
            Environment = "production",
            StartedAtUtc = started,
            Suites = suites,
        });
    }

    private static TestSuiteInput Suite(string module, List<TestCaseInput> cases)
    {
        var failed = cases.Where(c => c.Status == "failed").ToList();
        return new TestSuiteInput
        {
            Area = "e2e",
            Module = module,
            Level = "smoke",
            Total = cases.Count,
            Passed = cases.Count(c => c.Status == "passed"),
            Failed = failed.Count,
            Skipped = cases.Count(c => c.Status == "skipped"),
            DurationMs = cases.Sum(c => c.DurationMs),
            Failures = failed.Take(50).Select(c => new TestFailureInput { Name = c.Name, Message = c.Message }).ToList(),
            Cases = cases,
        };
    }

    private static TestCaseInput Skipped(string why) => new() { Name = why, Status = "skipped" };

    private static async Task<TestCaseInput> Check(HttpClient http, string name, string url, Func<int, bool> ok, CancellationToken ct, string? mustContain = null)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            using var response = await http.GetAsync(url, ct);
            var status = (int)response.StatusCode;
            string? problem = null;
            if (!ok(status)) problem = $"GET {Path(url)} returned {status}.";
            else if (mustContain is not null)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                if (!body.Contains(mustContain, StringComparison.OrdinalIgnoreCase)) problem = $"GET {Path(url)} returned {status} but the page body is missing '{mustContain}'.";
            }
            return new TestCaseInput { Name = name, Status = problem is null ? "passed" : "failed", DurationMs = clock.ElapsedMilliseconds, Message = problem };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new TestCaseInput { Name = name, Status = "failed", DurationMs = clock.ElapsedMilliseconds, Message = $"GET {Path(url)} failed: {ex.Message}" };
        }
    }

    private static string Path(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.PathAndQuery : url;
}
