using iucs.meettomanage.api.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.meettomanage.api.Controllers;

/// <summary>
/// Automated test runs (backend, web, mobile) broken down per module, for the Platform console's "Test runs" page.
/// Submitted by scripts/qa-run.mjs; stored as files, never in a tenant or master database.
/// </summary>
[ApiController, Route("api/platform/test-runs"), Authorize(Policy = "PlatformAdmin")]
public sealed class TestRunsController(TestRunStore store) : ControllerBase
{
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
