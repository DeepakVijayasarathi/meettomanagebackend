using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using iucs.meettomanage.api.Tenancy;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Saas;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

public class CreateItTicketRequest
{
    [Required] public ItTicketType Type { get; set; }
    public ItTicketPriority Priority { get; set; } = ItTicketPriority.Medium;
    [Required, MaxLength(200)] public string Title { get; set; } = "";
    [Required, MaxLength(4000)] public string Description { get; set; } = "";
}

public sealed class UpdateItTicketRequest
{
    public ItTicketType? Type { get; set; }
    public ItTicketPriority? Priority { get; set; }
    public ItTicketStatus? Status { get; set; }
    [MaxLength(200)] public string? AssignedTo { get; set; }
    [MaxLength(4000)] public string? Resolution { get; set; }
}

/// <summary>One platform-logged ticket (customer feedback taken by phone/email, an internal bug, ...).</summary>
public sealed class PlatformCreateItTicketRequest : CreateItTicketRequest
{
    public Guid? TenantId { get; set; }
    [MaxLength(100)] public string? ApplicationName { get; set; }
    /// <summary>Ignored when a tenant is chosen: the tenant is the client.</summary>
    [MaxLength(200)] public string? ClientName { get; set; }
    [MaxLength(200)] public string? ContactName { get; set; }
    [MaxLength(320)] public string? ContactEmail { get; set; }
}

internal static class ItTicketMapper
{
    public static object ToDto(ItTicket t) => new
    {
        t.Id, reference = $"IT-{t.Number:D4}", t.Number,
        type = t.Type.ToString(), priority = t.Priority.ToString(), status = t.Status.ToString(), source = t.Source.ToString(),
        t.Title, t.Description, t.ApplicationName, t.ClientName, t.TenantId, t.TenantName, t.RaisedByName, t.RaisedByEmail,
        t.Resolution, t.AssignedTo, t.CreatedAtUtc, t.UpdatedAtUtc, t.ResolvedAtUtc,
    };

    public static void Apply(ItTicket t, UpdateItTicketRequest r)
    {
        if (r.Type is { } type) t.Type = type;
        if (r.Priority is { } priority) t.Priority = priority;
        if (r.AssignedTo is not null) t.AssignedTo = string.IsNullOrWhiteSpace(r.AssignedTo) ? null : r.AssignedTo.Trim();
        if (r.Resolution is not null) t.Resolution = string.IsNullOrWhiteSpace(r.Resolution) ? null : r.Resolution.Trim();
        if (r.Status is { } status && status != t.Status)
        {
            t.Status = status;
            t.ResolvedAtUtc = status is ItTicketStatus.Done or ItTicketStatus.Closed ? DateTime.UtcNow : null;
        }
        t.UpdatedAtUtc = DateTime.UtcNow;
    }
}

/// <summary>
/// Tenant side: "Raise Ticket to IT". An academy administrator reports a bug, requests a service or
/// sends feedback; it is saved to the master <c>it_ticket</c> table where the platform team's
/// "Todo Tickets" board picks it up. A tenant only ever sees its own tickets.
/// </summary>
[ApiController, Route("api/it-tickets"), Authorize(Roles = nameof(UserRole.Admin))]
public sealed class ItTicketsController(MasterDbContext master, TenantContext tenant, MeetToManageDbContext business) : ControllerBase
{
    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException("A tenant-bound session is required.");

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var tenantId = TenantId;
        var rows = await master.ItTickets.AsNoTracking().Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CreatedAtUtc).Take(200).ToListAsync(ct);
        return Ok(rows.Select(ItTicketMapper.ToDto));
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateItTicketRequest request, CancellationToken ct)
    {
        var tenantId = TenantId;
        var title = request.Title.Trim();
        var description = request.Description.Trim();
        if (title.Length == 0 || description.Length == 0) throw new DomainValidationException("A title and a description are required.");

        var userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
        var email = userId is { } uid ? await business.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => u.Email).FirstOrDefaultAsync(ct) : null;
        var tenantName = await master.Tenants.AsNoTracking().Where(x => x.Id == tenantId).Select(x => x.Name).FirstOrDefaultAsync(ct);

        var ticket = new ItTicket
        {
            Type = request.Type, Priority = request.Priority, Source = ItTicketSource.Tenant,
            Title = title, Description = description,
            TenantId = tenantId, TenantName = tenantName, ClientName = tenantName,
            RaisedByUserId = userId, RaisedByName = User.FindFirstValue(ClaimTypes.Name), RaisedByEmail = email,
        };
        master.ItTickets.Add(ticket);
        await master.SaveChangesAsync(ct);
        return Created($"api/it-tickets/{ticket.Id}", ItTicketMapper.ToDto(ticket));
    }
}

/// <summary>Platform console "Todo Tickets": every tenant's bugs, service requests and feedback in one board.</summary>
[ApiController, Route("api/platform/it-tickets"), Authorize(Policy = "PlatformAdmin")]
public sealed class PlatformItTicketsController(MasterDbContext master) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] ItTicketType? type, [FromQuery] ItTicketStatus? status,
        [FromQuery] Guid? tenantId, [FromQuery] string? search, CancellationToken ct)
    {
        var query = master.ItTickets.AsNoTracking().AsQueryable();
        if (type is { } t) query = query.Where(x => x.Type == t);
        if (status is { } s) query = query.Where(x => x.Status == s);
        if (tenantId is { } tid) query = query.Where(x => x.TenantId == tid);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(x => x.Title.ToLower().Contains(term) || x.Description.ToLower().Contains(term)
                || (x.TenantName != null && x.TenantName.ToLower().Contains(term)));
        }
        var rows = await query.OrderBy(x => x.Status == ItTicketStatus.Done || x.Status == ItTicketStatus.Closed)
            .ThenByDescending(x => x.Priority).ThenByDescending(x => x.CreatedAtUtc).Take(500).ToListAsync(ct);
        return Ok(rows.Select(ItTicketMapper.ToDto));
    }

    [HttpGet("counts")]
    public async Task<IActionResult> Counts(CancellationToken ct)
    {
        var rows = await master.ItTickets.AsNoTracking().GroupBy(x => new { x.Type, x.Status })
            .Select(g => new { g.Key.Type, g.Key.Status, Count = g.Count() }).ToListAsync(ct);
        int Open(ItTicketType? type) => rows.Where(r => (type is null || r.Type == type) && r.Status is ItTicketStatus.Todo or ItTicketStatus.InProgress).Sum(r => r.Count);
        return Ok(new
        {
            open = Open(null), bugs = Open(ItTicketType.Bug), serviceRequests = Open(ItTicketType.ServiceRequest), feedback = Open(ItTicketType.Feedback),
            todo = rows.Where(r => r.Status == ItTicketStatus.Todo).Sum(r => r.Count),
            inProgress = rows.Where(r => r.Status == ItTicketStatus.InProgress).Sum(r => r.Count),
            done = rows.Where(r => r.Status is ItTicketStatus.Done or ItTicketStatus.Closed).Sum(r => r.Count),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create(PlatformCreateItTicketRequest request, CancellationToken ct)
    {
        var title = request.Title.Trim();
        var description = request.Description.Trim();
        if (title.Length == 0 || description.Length == 0) throw new DomainValidationException("A title and a description are required.");
        string? tenantName = null;
        if (request.TenantId is { } tid)
            tenantName = await master.Tenants.AsNoTracking().Where(x => x.Id == tid).Select(x => x.Name).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException("Tenant", tid);

        var ticket = new ItTicket
        {
            Type = request.Type, Priority = request.Priority, Source = ItTicketSource.Platform,
            Title = title, Description = description, TenantId = request.TenantId, TenantName = tenantName,
            ApplicationName = string.IsNullOrWhiteSpace(request.ApplicationName) ? ItTicket.DefaultApplication : request.ApplicationName.Trim(),
            ClientName = tenantName ?? (string.IsNullOrWhiteSpace(request.ClientName) ? null : request.ClientName.Trim()),
            RaisedByName = request.ContactName?.Trim(), RaisedByEmail = request.ContactEmail?.Trim(),
        };
        master.ItTickets.Add(ticket);
        await master.SaveChangesAsync(ct);
        return Created($"api/platform/it-tickets/{ticket.Id}", ItTicketMapper.ToDto(ticket));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdateItTicketRequest request, CancellationToken ct)
    {
        var ticket = await master.ItTickets.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Ticket", id);
        ItTicketMapper.Apply(ticket, request);
        await master.SaveChangesAsync(ct);
        return Ok(ItTicketMapper.ToDto(ticket));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var ticket = await master.ItTickets.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Ticket", id);
        master.ItTickets.Remove(ticket);
        await master.SaveChangesAsync(ct);
        return NoContent();
    }
}
