using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Communication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

[ApiController, Route("api/app/web-push"), Authorize]
public sealed class WebPushController(MeetToManageDbContext db, WebPushSender sender) : ControllerBase
{
    public sealed class SubscribeRequest
    {
        [Required, StringLength(1024)] public string Endpoint { get; set; } = null!;
        [Required, StringLength(128)] public string P256dh { get; set; } = null!;
        [Required, StringLength(64)] public string Auth { get; set; } = null!;
    }

    public sealed class UnsubscribeRequest
    {
        [Required, StringLength(1024)] public string Endpoint { get; set; } = null!;
    }

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("key")]
    public async Task<IActionResult> Key(CancellationToken ct) => Ok(new { publicKey = (await sender.GetKeyAsync(ct)).PublicKey });

    [HttpPost("subscriptions")]
    public async Task<IActionResult> Subscribe(SubscribeRequest request, CancellationToken ct)
    {
        if (!WebPushSender.IsAllowedEndpoint(request.Endpoint)) return BadRequest(new { error = "Unsupported push service." });
        var hash = WebPushSender.Hash(request.Endpoint);
        var row = await db.WebPushSubscriptions.FirstOrDefaultAsync(x => x.EndpointHash == hash, ct);
        if (row is null) db.WebPushSubscriptions.Add(row = new WebPushSubscription { EndpointHash = hash });
        // A shared phone follows whoever signed in last.
        row.UserId = UserId;
        row.Endpoint = request.Endpoint;
        row.P256dh = request.P256dh;
        row.Auth = request.Auth;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("subscriptions")]
    public async Task<IActionResult> Unsubscribe(UnsubscribeRequest request, CancellationToken ct)
    {
        var hash = WebPushSender.Hash(request.Endpoint);
        var userId = UserId;
        await db.WebPushSubscriptions.Where(x => x.EndpointHash == hash && x.UserId == userId).ExecuteDeleteAsync(ct);
        return NoContent();
    }
}
