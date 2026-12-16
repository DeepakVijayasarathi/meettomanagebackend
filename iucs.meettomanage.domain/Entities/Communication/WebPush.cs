using System.ComponentModel.DataAnnotations;
using iucs.meettomanage.domain.Entities.Common;
using iucs.meettomanage.domain.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.domain.Entities.Communication;

/// <summary>One browser or installed web app that asked for push notifications.</summary>
[Index(nameof(EndpointHash), IsUnique = true)]
[Index(nameof(UserId))]
public sealed class WebPushSubscription : BaseEntity
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    [MaxLength(1024)] public string Endpoint { get; set; } = null!;
    /// <summary>SHA-256 of the endpoint, so one browser maps to one row whoever is signed in.</summary>
    [MaxLength(64)] public string EndpointHash { get; set; } = null!;
    [MaxLength(128)] public string P256dh { get; set; } = null!;
    [MaxLength(64)] public string Auth { get; set; } = null!;
}

/// <summary>The VAPID key pair browsers subscribe against. A single row, generated on first use.</summary>
public sealed class WebPushKey : BaseEntity
{
    [MaxLength(128)] public string PublicKey { get; set; } = null!;
    [MaxLength(128)] public string PrivateKey { get; set; } = null!;
}
