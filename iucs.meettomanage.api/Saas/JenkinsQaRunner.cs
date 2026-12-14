using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace iucs.meettomanage.api.Saas;

public sealed record BrowserRunStatus(bool Configured, bool Queued, bool Running, string? LastResult, int? LastBuild, DateTime? LastStartedUtc);

/// <summary>
/// The Regression / UAT / full-browser-smoke buttons on the QA Monitor. Playwright needs a real browser, which cannot run
/// inside the API, so the buttons start a parameterised Jenkins job (Jenkinsfile.qa in the web repo) that runs the suite
/// and submits its own result back as a normal test run. Configuration (server side only):
///   QaRunner:JenkinsUrl  e.g. https://jenkins.example.com      QaRunner:Job  job name (default "meettomanageQA")
///   QaRunner:User        Jenkins user                           QaRunner:ApiToken  that user's API token (environment variable QaRunner__ApiToken)
/// Without them the buttons report that browser runs are not set up. The token is never logged or returned.
/// </summary>
public sealed class JenkinsQaRunner(IHttpClientFactory httpFactory, IConfiguration configuration)
{
    public const string ClientName = "QaJenkins";
    public static readonly string[] Levels = ["smoke", "regression", "uat"];

    private string Url => (configuration["QaRunner:JenkinsUrl"] ?? "").TrimEnd('/');
    private string Job => configuration["QaRunner:Job"] is { Length: > 0 } j ? j : "meettomanageQA";
    private string? User => configuration["QaRunner:User"];
    private string? Token => configuration["QaRunner:ApiToken"];

    public bool Configured => Url.Length > 0 && !string.IsNullOrEmpty(User) && !string.IsNullOrEmpty(Token);

    private HttpClient Client()
    {
        var http = httpFactory.CreateClient(ClientName);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Token}")));
        return http;
    }

    private string JobUrl => $"{Url}/job/{Uri.EscapeDataString(Job)}";

    /// <summary>Starts a run of one level. Returns false when Jenkins refuses it.</summary>
    public async Task<(bool Ok, string Message)> StartAsync(string level, CancellationToken ct)
    {
        if (!Levels.Contains(level)) return (false, "Unknown QA level.");
        if (!Configured) return (false, "Browser runs are not set up: configure QaRunner:JenkinsUrl, QaRunner:User and QaRunner:ApiToken.");
        try
        {
            // API-token basic auth is exempt from Jenkins' CSRF crumb, so a plain form POST is enough.
            using var response = await Client().PostAsync($"{JobUrl}/buildWithParameters", new FormUrlEncodedContent([new("LEVEL", level)]), ct);
            return response.IsSuccessStatusCode
                ? (true, $"Started a {level} run. It takes a few minutes; results appear here when it finishes.")
                : (false, response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? "Jenkins rejected the QA runner credentials."
                    : response.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? $"Jenkins has no job named '{Job}'."
                        : $"Jenkins refused the run ({(int)response.StatusCode}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (false, "Jenkins could not be reached.");
        }
    }

    public async Task<BrowserRunStatus> StatusAsync(CancellationToken ct)
    {
        if (!Configured) return new BrowserRunStatus(false, false, false, null, null, null);
        try
        {
            using var response = await Client().GetAsync($"{JobUrl}/api/json?tree=inQueue,lastBuild[number,building,result,timestamp]", ct);
            if (!response.IsSuccessStatusCode) return new BrowserRunStatus(true, false, false, null, null, null);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return ParseStatus(doc.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            return new BrowserRunStatus(true, false, false, null, null, null);
        }
    }

    public static BrowserRunStatus ParseStatus(JsonElement root)
    {
        var queued = root.TryGetProperty("inQueue", out var q) && q.ValueKind == JsonValueKind.True;
        if (!root.TryGetProperty("lastBuild", out var last) || last.ValueKind != JsonValueKind.Object) return new BrowserRunStatus(true, queued, false, null, null, null);
        var building = last.TryGetProperty("building", out var b) && b.ValueKind == JsonValueKind.True;
        var result = last.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        int? number = last.TryGetProperty("number", out var n) && n.TryGetInt32(out var num) ? num : null;
        DateTime? at = last.TryGetProperty("timestamp", out var t) && t.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null;
        return new BrowserRunStatus(true, queued, building, result, number, at);
    }
}
