using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

public sealed class ApproveTicketRequest
{
    [MaxLength(4000)] public string? Instructions { get; set; }
}

public sealed class MarkDeployedRequest
{
    /// <summary>The reply the tenant sees on their ticket.</summary>
    [Required, MaxLength(4000)] public string Resolution { get; set; } = "";
}

internal static class AgentJobs
{
    /// <summary>The runner's last poll. It is one row in the existing platform settings table.</summary>
    public const string HeartbeatKey = "agent-runner.heartbeat";

    /// <summary>States in which a ticket already has work in flight, so it cannot be approved again.</summary>
    public static readonly AgentJobStatus[] Open =
        [AgentJobStatus.Queued, AgentJobStatus.Working, AgentJobStatus.AwaitingRelease,
         AgentJobStatus.ReleaseQueued, AgentJobStatus.Releasing, AgentJobStatus.Released];

    public static object Summary(AgentJob j) => new
    {
        j.Id, j.TicketId, status = j.Status.ToString(), j.CancelRequested, j.ApprovedBy, j.ReleaseApprovedBy,
        j.CreatedAtUtc, j.UpdatedAtUtc, j.Error,
    };

    public static void Move(AgentJob job, AgentJobStatus status)
    {
        job.Status = status;
        job.UpdatedAtUtc = DateTime.UtcNow;
    }

    public static async Task SetTicketAsync(MasterDbContext master, Guid ticketId, ItTicketStatus status, string? resolution, CancellationToken ct)
    {
        if (await master.ItTickets.SingleOrDefaultAsync(x => x.Id == ticketId, ct) is { } ticket)
            ItTicketMapper.Apply(ticket, new UpdateItTicketRequest { Status = status, Resolution = resolution });
    }
}

/// <summary>
/// The platform admin's side of the automated fix pipeline. Nothing reaches the agent without
/// <see cref="Approve"/>, and nothing reaches main without <see cref="Release"/>.
/// </summary>
[ApiController, Route("api/platform/agent"), Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformAgentController(MasterDbContext master) : ControllerBase
{
    private string Admin => User.FindFirstValue(ClaimTypes.Name) ?? "platform-admin";

    [HttpGet("overview")]
    public async Task<IActionResult> Overview(CancellationToken ct)
    {
        var tickets = await master.ItTickets.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).Take(300).ToListAsync(ct);
        var ids = tickets.Select(x => x.Id).ToList();
        var jobs = await master.AgentJobs.AsNoTracking().Where(x => ids.Contains(x.TicketId))
            .Select(x => new AgentJob
            {
                Id = x.Id, TicketId = x.TicketId, Status = x.Status, CancelRequested = x.CancelRequested,
                ApprovedBy = x.ApprovedBy, ReleaseApprovedBy = x.ReleaseApprovedBy,
                CreatedAtUtc = x.CreatedAtUtc, UpdatedAtUtc = x.UpdatedAtUtc, Error = x.Error,
            }).ToListAsync(ct);
        var latest = jobs.GroupBy(x => x.TicketId).ToDictionary(g => g.Key, g => g.MaxBy(x => x.CreatedAtUtc)!);
        var seen = await master.PlatformSettings.AsNoTracking().Where(x => x.Key == AgentJobs.HeartbeatKey)
            .Select(x => (DateTime?)x.UpdatedAtUtc).SingleOrDefaultAsync(ct);
        return Ok(new
        {
            runner = new { online = seen > DateTime.UtcNow.AddSeconds(-90), lastSeenUtc = seen },
            tickets = tickets.Select(t => new
            {
                ticket = ItTicketMapper.ToDto(t),
                job = latest.TryGetValue(t.Id, out var job) ? AgentJobs.Summary(job) : null,
            }),
        });
    }

    [HttpPost("tickets/{ticketId:guid}/approve")]
    public async Task<IActionResult> Approve(Guid ticketId, ApproveTicketRequest request, CancellationToken ct)
    {
        if (!await master.ItTickets.AnyAsync(x => x.Id == ticketId, ct)) throw new NotFoundException("Ticket", ticketId);
        if (await master.AgentJobs.AnyAsync(x => x.TicketId == ticketId && AgentJobs.Open.Contains(x.Status), ct))
            throw new ConflictException("This ticket already has agent work in progress.");

        var job = new AgentJob { TicketId = ticketId, Instructions = request.Instructions?.Trim(), ApprovedBy = Admin };
        master.AgentJobs.Add(job);
        master.AgentJobEvents.Add(new AgentJobEvent { JobId = job.Id, Message = $"Approved by {Admin}." });
        await AgentJobs.SetTicketAsync(master, ticketId, ItTicketStatus.InProgress, null, ct);
        await master.SaveChangesAsync(ct);
        return Ok(AgentJobs.Summary(job));
    }

    [HttpGet("jobs/{jobId:guid}")]
    public async Task<IActionResult> Job(Guid jobId, [FromQuery] long afterEventId, CancellationToken ct)
    {
        var job = await master.AgentJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct)
            ?? throw new NotFoundException("Job", jobId);
        var events = await master.AgentJobEvents.AsNoTracking().Where(x => x.JobId == jobId && x.Id > afterEventId)
            .OrderBy(x => x.Id).Take(500).Select(x => new { x.Id, x.AtUtc, x.Kind, x.Message }).ToListAsync(ct);
        return Ok(new
        {
            job = AgentJobs.Summary(job), job.Instructions, job.Summary, job.Diff,
            result = job.ResultJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(job.ResultJson),
            events,
        });
    }

    [HttpPost("jobs/{jobId:guid}/release")]
    public async Task<IActionResult> Release(Guid jobId, CancellationToken ct)
    {
        var job = await FindAsync(jobId, ct);
        if (job.Status != AgentJobStatus.AwaitingRelease) throw new ConflictException("Only a fix that passed its checks can be released.");
        job.ReleaseApprovedBy = Admin;
        job.Error = null;
        AgentJobs.Move(job, AgentJobStatus.ReleaseQueued);
        master.AgentJobEvents.Add(new AgentJobEvent { JobId = job.Id, Message = $"Release approved by {Admin}." });
        await master.SaveChangesAsync(ct);
        return Ok(AgentJobs.Summary(job));
    }

    [HttpPost("jobs/{jobId:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid jobId, CancellationToken ct)
    {
        var job = await FindAsync(jobId, ct);
        switch (job.Status)
        {
            case AgentJobStatus.Queued or AgentJobStatus.AwaitingRelease or AgentJobStatus.ReleaseQueued:
                AgentJobs.Move(job, AgentJobStatus.Cancelled);
                await AgentJobs.SetTicketAsync(master, job.TicketId, ItTicketStatus.Todo, null, ct);
                break;
            case AgentJobStatus.Working:
                job.CancelRequested = true;
                job.UpdatedAtUtc = DateTime.UtcNow;
                break;
            default:
                throw new ConflictException($"A job that is {job.Status} cannot be cancelled.");
        }
        master.AgentJobEvents.Add(new AgentJobEvent { JobId = job.Id, Message = $"Cancel requested by {Admin}." });
        await master.SaveChangesAsync(ct);
        return Ok(AgentJobs.Summary(job));
    }

    [HttpPost("jobs/{jobId:guid}/deployed")]
    public async Task<IActionResult> Deployed(Guid jobId, MarkDeployedRequest request, CancellationToken ct)
    {
        var job = await FindAsync(jobId, ct);
        if (job.Status != AgentJobStatus.Released) throw new ConflictException("Release the fix before marking it deployed.");
        AgentJobs.Move(job, AgentJobStatus.Deployed);
        master.AgentJobEvents.Add(new AgentJobEvent { JobId = job.Id, Message = $"Marked deployed by {Admin}." });
        await AgentJobs.SetTicketAsync(master, job.TicketId, ItTicketStatus.Done, request.Resolution, ct);
        await master.SaveChangesAsync(ct);
        return Ok(AgentJobs.Summary(job));
    }

    private async Task<AgentJob> FindAsync(Guid id, CancellationToken ct) =>
        await master.AgentJobs.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Job", id);
}

/// <summary>Shared-secret check for the runner. Without a configured key of 32+ characters the runner API is off.</summary>
public sealed class AgentRunnerKeyAttribute : Attribute, IAuthorizationFilter
{
    public const string Header = "X-Agent-Runner-Key";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var key = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["AgentRunner:Key"];
        var sent = context.HttpContext.Request.Headers[Header].ToString();
        if (key is not { Length: >= 32 }
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(key)))
            context.Result = new UnauthorizedResult();
    }
}

public sealed class RunnerEvent
{
    public string Kind { get; set; } = "info";
    public string Message { get; set; } = "";
}

public sealed class RunnerResult
{
    public bool Succeeded { get; set; }
    public string? Summary { get; set; }
    public string? Error { get; set; }
    public string? Diff { get; set; }
    public JsonElement? Result { get; set; }
    /// <summary>A release that failed before anything was pushed leaves the fix ready to release again.</summary>
    public bool KeepForRetry { get; set; }
}

/// <summary>The runner on the developer machine. It only makes outbound calls here.</summary>
[ApiController, Route("api/platform/agent-runner"), AllowAnonymous, AgentRunnerKey]
public sealed class AgentRunnerController(MasterDbContext master) : ControllerBase
{
    /// <summary>
    /// Called once at runner start-up. There is a single runner, so anything still marked as in
    /// flight was interrupted by it stopping.
    /// </summary>
    [HttpPost("reset")]
    public async Task<IActionResult> Reset(CancellationToken ct)
    {
        var orphans = await master.AgentJobs
            .Where(x => x.Status == AgentJobStatus.Working || x.Status == AgentJobStatus.Releasing).ToListAsync(ct);
        foreach (var job in orphans)
        {
            job.Error = job.Status == AgentJobStatus.Releasing
                ? "The runner stopped during the release. Check the main branch on GitHub before approving this ticket again."
                : "The runner stopped while the agent was working.";
            AgentJobs.Move(job, AgentJobStatus.Failed);
            await AgentJobs.SetTicketAsync(master, job.TicketId, ItTicketStatus.Todo, null, ct);
        }
        await master.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("claim")]
    public async Task<IActionResult> Claim(CancellationToken ct)
    {
        await HeartbeatAsync(ct);
        var job = await master.AgentJobs
            .Where(x => x.Status == AgentJobStatus.ReleaseQueued || x.Status == AgentJobStatus.Queued)
            .OrderBy(x => x.Status == AgentJobStatus.Queued).ThenBy(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (job is null)
        {
            await master.SaveChangesAsync(ct);
            return NoContent();
        }

        var release = job.Status == AgentJobStatus.ReleaseQueued;
        AgentJobs.Move(job, release ? AgentJobStatus.Releasing : AgentJobStatus.Working);
        var ticket = await master.ItTickets.AsNoTracking().SingleAsync(x => x.Id == job.TicketId, ct);
        await master.SaveChangesAsync(ct);
        return Ok(new
        {
            jobId = job.Id, action = release ? "release" : "fix", job.Instructions,
            result = job.ResultJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(job.ResultJson),
            // No client or contact details: the agent does not need them to fix code.
            ticket = new { reference = $"IT-{ticket.Number:D4}", application = ticket.ApplicationName, type = ticket.Type.ToString(), ticket.Title, ticket.Description },
        });
    }

    [HttpPost("jobs/{jobId:guid}/events")]
    public async Task<IActionResult> Events(Guid jobId, List<RunnerEvent> events, CancellationToken ct)
    {
        var job = await master.AgentJobs.SingleOrDefaultAsync(x => x.Id == jobId, ct) ?? throw new NotFoundException("Job", jobId);
        foreach (var e in events.Take(200))
            master.AgentJobEvents.Add(new AgentJobEvent { JobId = jobId, Kind = Cap(e.Kind, 20), Message = Cap(e.Message, 2000) });
        await HeartbeatAsync(ct);
        await master.SaveChangesAsync(ct);
        return Ok(new { job.CancelRequested });
    }

    [HttpPost("jobs/{jobId:guid}/result")]
    public async Task<IActionResult> Result(Guid jobId, RunnerResult result, CancellationToken ct)
    {
        var job = await master.AgentJobs.SingleOrDefaultAsync(x => x.Id == jobId, ct) ?? throw new NotFoundException("Job", jobId);
        if (job.Status is not (AgentJobStatus.Working or AgentJobStatus.Releasing))
            throw new ConflictException($"A job that is {job.Status} does not accept a result.");

        var releasing = job.Status == AgentJobStatus.Releasing;
        var next = job.CancelRequested ? AgentJobStatus.Cancelled
            : result.Succeeded ? (releasing ? AgentJobStatus.Released : AgentJobStatus.AwaitingRelease)
            : releasing && result.KeepForRetry ? AgentJobStatus.AwaitingRelease
            : AgentJobStatus.Failed;

        job.Error = result.Succeeded ? null : result.Error;
        job.Summary = result.Summary ?? job.Summary;
        job.Diff = result.Diff ?? job.Diff;
        job.ResultJson = result.Result?.GetRawText() ?? job.ResultJson;
        job.CancelRequested = false;
        AgentJobs.Move(job, next);
        if (next is AgentJobStatus.Failed or AgentJobStatus.Cancelled)
            await AgentJobs.SetTicketAsync(master, job.TicketId, ItTicketStatus.Todo, null, ct);
        await master.SaveChangesAsync(ct);
        return NoContent();
    }

    private static string Cap(string value, int length) => value.Length <= length ? value : value[..length];

    private async Task HeartbeatAsync(CancellationToken ct)
    {
        var row = await master.PlatformSettings.SingleOrDefaultAsync(x => x.Key == AgentJobs.HeartbeatKey, ct);
        if (row is null) master.PlatformSettings.Add(row = new PlatformSetting { Key = AgentJobs.HeartbeatKey });
        row.UpdatedAtUtc = DateTime.UtcNow;
    }
}
