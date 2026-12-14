using iucs.meettomanage.api.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers;

/// <summary>
/// Automated test runs (backend, web, mobile) broken down per module, for the Platform console's "Test runs" page.
/// Submitted by scripts/qa-run.mjs; stored as files, never in a tenant or master database.
/// </summary>
[ApiController, Route("api/platform/test-runs"), Authorize(Policy = "PlatformAdmin")]
public sealed class TestRunsController(TestRunStore store, SmokeRunner smoke, JenkinsQaRunner browser) : ControllerBase
{
    /// <summary>Whether the Jenkins browser job is set up, and whether a run is queued or running.</summary>
    [HttpGet("browser/status")]
    public async Task<IActionResult> BrowserStatus(CancellationToken ct) => Ok(await browser.StatusAsync(ct));

    /// <summary>Starts a real-browser (Playwright) run of one level in Jenkins; its result is submitted back as a test run.</summary>
    [HttpPost("browser/{level}")]
    public async Task<IActionResult> RunBrowser(string level, CancellationToken ct)
    {
        if (!JenkinsQaRunner.Levels.Contains(level)) return NotFound();
        var status = await browser.StatusAsync(ct);
        if (status.Queued || status.Running)
            return Conflict(new ProblemDetails { Title = "Run in progress", Detail = "A browser run is already queued or running. Wait for it to finish." });
        var (ok, message) = await browser.StartAsync(level, ct);
        return ok ? Accepted(new { message })
            : Conflict(new ProblemDetails { Title = "Browser run not started", Detail = message });
    }

    // One smoke run at a time, and not more than one every 10 seconds, so the button cannot be used to hammer the site.
    private static readonly SemaphoreSlim SmokeGate = new(1, 1);
    private static DateTime _lastSmokeUtc = DateTime.MinValue;

    /// <summary>The "Run smoke" button: checks the API and public pages from the server and stores the result as a run.</summary>
    [HttpPost("smoke")]
    public async Task<IActionResult> RunSmoke(CancellationToken ct)
    {
        if (!await SmokeGate.WaitAsync(0, ct)) return Conflict(new ProblemDetails { Title = "Smoke run in progress", Detail = "A smoke run is already in progress." });
        try
        {
            if (DateTime.UtcNow - _lastSmokeUtc < TimeSpan.FromSeconds(10))
                return StatusCode(StatusCodes.Status429TooManyRequests, new ProblemDetails { Title = "Too many runs", Detail = "Wait a few seconds before running smoke again." });
            try
            {
                var run = await smoke.RunAsync(ct);
                _lastSmokeUtc = DateTime.UtcNow;
                return Ok(run);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return CannotSave(ex); }
        }
        finally { SmokeGate.Release(); }
    }

    /// <summary>A readable answer (not a bare 500) when the results folder is not writable, which is a deployment problem.</summary>
    private ObjectResult CannotSave(Exception ex)
    {
        HttpContext?.RequestServices.GetService<ILogger<TestRunsController>>()?.LogError(ex, "Test run results could not be saved");
        return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
        {
            Title = "Test results cannot be saved",
            Detail = "The server cannot write to its test-run folder (the uploads volume must be owned by the app user, uid 1654). The checks themselves ran, but nothing was recorded.",
        });
    }

    [HttpGet]
    public IActionResult List([FromQuery] int take = 50) => Ok(store.List(take));

    [HttpGet("{id}")]
    public IActionResult Get(string id) => store.Get(id) is { } run ? Ok(run) : NotFound();

    [HttpPost, RequestSizeLimit(5 * 1024 * 1024)]
    public IActionResult Submit(TestRunInput input)
    {
        try
        {
            var run = store.Add(input);
            return CreatedAtAction(nameof(Get), new { id = run.Id }, run);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return CannotSave(ex); }
    }
}
