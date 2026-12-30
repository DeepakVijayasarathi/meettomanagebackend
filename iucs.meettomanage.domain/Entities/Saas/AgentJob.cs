using System.ComponentModel.DataAnnotations;

namespace iucs.meettomanage.domain.Entities.Saas;

public enum AgentJobStatus
{
    /// <summary>Approved by the platform admin, waiting for the runner.</summary>
    Queued,
    Working,
    /// <summary>Fixed and every check passed; nothing is pushed until the admin taps Release.</summary>
    AwaitingRelease,
    ReleaseQueued,
    Releasing,
    /// <summary>Pushed to main. Deployment is a separate, manual step.</summary>
    Released,
    Deployed,
    Failed,
    Cancelled,
}

/// <summary>One approved attempt by the coding agent to resolve an <see cref="ItTicket"/>.</summary>
public class AgentJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TicketId { get; set; }
    public AgentJobStatus Status { get; set; } = AgentJobStatus.Queued;
    /// <summary>Optional guidance from the approving admin.</summary>
    [MaxLength(4000)] public string? Instructions { get; set; }
    [MaxLength(320)] public string ApprovedBy { get; set; } = "";
    [MaxLength(320)] public string? ReleaseApprovedBy { get; set; }
    public bool CancelRequested { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? Summary { get; set; }
    public string? Error { get; set; }
    public string? Diff { get; set; }
    /// <summary>JSON written by the runner: changed files, check results and commits.</summary>
    public string? ResultJson { get; set; }
}

public class AgentJobEvent
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(20)] public string Kind { get; set; } = "info";
    [MaxLength(2000)] public string Message { get; set; } = "";
}
