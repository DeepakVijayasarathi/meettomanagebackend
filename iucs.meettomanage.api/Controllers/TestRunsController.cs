using iucs.meettomanage.api.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers;

/// <summary>
/// Automated test runs (backend, web, mobile) broken down per module, for the Platform console's "Test runs" page.
/// Submitted by scripts/qa-run.mjs; stored as files, never in a tenant or master database.
/// </summary>
[ApiController, Route("api/platform/test-runs"), Authorize(Policy = "PlatformAdmin")]
public sealed class TestRunsController(TestRunStore store, SmokeRunner smoke) : ControllerBase
{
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
            var run = await smoke.RunAsync(ct);
            _lastSmokeUtc = DateTime.UtcNow;
            return Ok(run);
        }
        finally { SmokeGate.Release(); }
    }

    [HttpGet]
    public IActionResult List([FromQuery] int take = 50) => Ok(store.List(take));

    [HttpGet("{id}")]
    public IActionResult Get(string id) => store.Get(id) is { } run ? Ok(run) : NotFound();

    [HttpPost, RequestSizeLimit(5 * 1024 * 1024)]
    public IActionResult Submit(TestRunInput input)
    {
        var run = store.Add(input);
        return CreatedAtAction(nameof(Get), new { id = run.Id }, run);
    }
}
