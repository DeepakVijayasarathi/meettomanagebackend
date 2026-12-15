using System.ComponentModel.DataAnnotations;

namespace iucs.meettomanage.domain.Entities.Saas;

/// <summary>What an IT ticket is: a defect, a service request (SR), or customer feedback / a suggestion.</summary>
public enum ItTicketType { Bug, ServiceRequest, Feedback }

public enum ItTicketPriority { Low, Medium, High, Critical }

public enum ItTicketStatus { Todo, InProgress, Done, Closed }

/// <summary>Where the ticket came from: a tenant administrator, or the platform team logging it themselves.</summary>
public enum ItTicketSource { Tenant, Platform }

/// <summary>
/// One row of the platform team's "Todo Tickets" board. Tenant administrators raise them from
/// "Raise Ticket to IT"; the platform team can also log customer feedback by hand. Lives in the
/// master database (tenants have separate databases), so one board sees every tenant's tickets.
/// </summary>
public class ItTicket
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Human-friendly sequence number shown as IT-0001.</summary>
    public int Number { get; set; }
    public ItTicketType Type { get; set; }
    public ItTicketPriority Priority { get; set; } = ItTicketPriority.Medium;
    public ItTicketStatus Status { get; set; } = ItTicketStatus.Todo;
    public ItTicketSource Source { get; set; } = ItTicketSource.Tenant;
    [MaxLength(200)] public string Title { get; set; } = "";
    [MaxLength(4000)] public string Description { get; set; } = "";
    /// <summary>Null for tickets the platform team logged without a specific tenant.</summary>
    public Guid? TenantId { get; set; }
    [MaxLength(200)] public string? TenantName { get; set; }
    public Guid? RaisedByUserId { get; set; }
    [MaxLength(200)] public string? RaisedByName { get; set; }
    [MaxLength(320)] public string? RaisedByEmail { get; set; }
    /// <summary>The IT team's reply, shown back to the tenant.</summary>
    [MaxLength(4000)] public string? Resolution { get; set; }
    [MaxLength(200)] public string? AssignedTo { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAtUtc { get; set; }
}
