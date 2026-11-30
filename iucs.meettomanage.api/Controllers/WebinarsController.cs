using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.api.Marketing;
using iucs.meettomanage.application.Common;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Marketing;
using iucs.meettomanage.application.Helper;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Data;
using iucs.meettomanage.domain.Entities.Marketing;
using iucs.meettomanage.domain.Entities.Integrations;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace iucs.meettomanage.api.Controllers;

[ApiController]
[Route("api/marketing/webinars")]
public sealed class WebinarsController(
    MeetToManageDbContext db, IBlogService publishing, IJitsiTokenService jitsi, IShortLinkService shortLinks,
    IEmailSender? email = null, CrmAccess? crmAccess = null) : ControllerBase
{
    private const string Prefix = BlogService.WebinarSlugPrefix;
    private const string AcademyWebinarSlug = "m2m-webinar-882af77ca6cf4ffcb9bd2dc5aa2f4712";
    private const string Marketing = nameof(UserRole.Marketing);
    private const int MaxBannerBytes = 500_000;
    private const int MaxBannerDataLength = ((MaxBannerBytes + 2) / 3) * 4 + 32;
    private const int MaxHostPhotoBytes = 200_000;
    private const int MaxHostPhotoDataLength = ((MaxHostPhotoBytes + 2) / 3) * 4 + 32;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record WebinarInput(
        [Required, MaxLength(150)] string Title,
        [Required, MaxLength(240)] string Excerpt,
        [Required, MaxLength(3000)] string Description,
        [MaxLength(2000)] string? Benefits,
        [MaxLength(2000)] string? Offers,
        DateTimeOffset Start, DateTimeOffset End, bool IsPublished,
        [MaxLength(MaxBannerDataLength)] string? BannerImage = null,
        [MaxLength(100)] string? HostName = null,
        [MaxLength(100)] string? HostRole = null,
        [MaxLength(120)] string? TeamName = null,
        [MaxLength(MaxHostPhotoDataLength)] string? HostPhoto = null,
        [MaxLength(500)] string? RecordingUrl = null,
        bool ReplayPublished = false,
        bool ConfirmationEmailEnabled = true,
        bool DayReminderEnabled = true,
        bool HourReminderEnabled = true,
        bool FollowUpEmailEnabled = true,
        [Range(2, 168)] int DayReminderHours = 24,
        [Range(10, 180)] int FinalReminderMinutes = 60,
        [Range(0, 168)] int FollowUpDelayHours = 2,
        [MaxLength(180)] string? ConfirmationSubject = null, [MaxLength(8000)] string? ConfirmationBody = null,
        [MaxLength(180)] string? AdvanceReminderSubject = null, [MaxLength(8000)] string? AdvanceReminderBody = null,
        [MaxLength(180)] string? FinalReminderSubject = null, [MaxLength(8000)] string? FinalReminderBody = null,
        [MaxLength(180)] string? FollowUpSubject = null, [MaxLength(8000)] string? FollowUpBody = null);

    public sealed record WebinarDetails(string Description, string Benefits, string Offers, DateTimeOffset Start,
        DateTimeOffset End, string? BannerImage = null, string? HostName = null, string? HostRole = null,
        string? TeamName = null, string? HostPhoto = null, string? RecordingUrl = null, bool ReplayPublished = false,
        bool ConfirmationEmailEnabled = true, bool DayReminderEnabled = true, bool HourReminderEnabled = true,
        bool FollowUpEmailEnabled = true, int DayReminderHours = 24, int FinalReminderMinutes = 60,
        int FollowUpDelayHours = 2, string? ConfirmationSubject = null, string? ConfirmationBody = null,
        string? AdvanceReminderSubject = null, string? AdvanceReminderBody = null,
        string? FinalReminderSubject = null, string? FinalReminderBody = null,
        string? FollowUpSubject = null, string? FollowUpBody = null);
    public sealed record Webinar(
        Guid Id, string Slug, string Title, string Excerpt, bool IsPublished, WebinarDetails Details);

    public sealed record WebinarQuestion([Required, MaxLength(600)] string Question);
    public sealed record WebinarSmtpInput(bool IsEnabled, [MaxLength(255)] string? Host, [Range(1, 65535)] int Port,
        [MaxLength(255)] string? Username, [MaxLength(255)] string? Password, [EmailAddress, MaxLength(255)] string? FromAddress, bool UseTls = true);
    public sealed record WebinarSmtpSettings(bool IsEnabled, string Host, int Port, string Username, string FromAddress, bool UseTls, bool PasswordConfigured);

    private IQueryable<BlogPost> Events => db.BlogPosts.AsNoTracking().Where(post => post.Slug.StartsWith(Prefix));
    private IQueryable<BlogPost> Published(DateTime now) =>
        Events.Where(post => post.IsPublished && post.PublishedAtUtc <= now);

    [Authorize(Roles = Marketing)]
    [HttpGet("manage/smtp")]
    public async Task<ActionResult<WebinarSmtpSettings>> GetSmtp(CancellationToken cancellationToken)
    {
        var row = await db.Integrations.AsNoTracking().SingleOrDefaultAsync(x => x.Key == "email", cancellationToken);
        var config = DecodeConfig(row?.ConfigJson);
        return Ok(new WebinarSmtpSettings(row?.IsEnabled == true, Config(config, "smtpHost") ?? "", int.TryParse(Config(config, "smtpPort"), out var port) ? port : 587,
            Config(config, "username") ?? "", Config(config, "fromAddress") ?? "", !string.Equals(Config(config, "use_tls"), "false", StringComparison.OrdinalIgnoreCase),
            !string.IsNullOrWhiteSpace(Config(config, "password"))));
    }

    [Authorize(Roles = Marketing)]
    [HttpPut("manage/smtp")]
    public async Task<IActionResult> SaveSmtp(WebinarSmtpInput input, CancellationToken cancellationToken)
    {
        if (crmAccess is not null) await crmAccess.RequireManagerAsync(cancellationToken);
        if (input.IsEnabled && (string.IsNullOrWhiteSpace(input.Host) || string.IsNullOrWhiteSpace(input.FromAddress)))
            return ValidationProblem("SMTP host and From address are required when webinar email is enabled.");
        var row = await db.Integrations.SingleOrDefaultAsync(x => x.Key == "email", cancellationToken);
        if (row is null)
        {
            row = new Integration { Key = "email", Name = "Email", Category = IntegrationCategory.Email, IsSystem = true };
            db.Integrations.Add(row);
        }
        var existing = DecodeConfig(row.ConfigJson);
        var password = string.IsNullOrEmpty(input.Password) ? Config(existing, "password") : input.Password;
        row.IsEnabled = input.IsEnabled;
        row.ConfigJson = JsonSerializer.Serialize(new Dictionary<string, string?> { ["smtpHost"] = Clean(input.Host), ["smtpPort"] = input.Port.ToString(),
            ["username"] = Clean(input.Username), ["password"] = password, ["fromAddress"] = Clean(input.FromAddress), ["use_tls"] = input.UseTls ? "true" : "false" });
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [Authorize(Roles = Marketing)]
    [HttpPost("manage/smtp/test")]
    public async Task<ActionResult<object>> TestSmtp([FromBody] IntegrationsController.TestEmailRequest input, CancellationToken cancellationToken)
    {
        if (crmAccess is not null) await crmAccess.RequireManagerAsync(cancellationToken);
        if (email is not SmtpEmailSender smtp) return StatusCode(503, new { ok = false, message = "SMTP sender is unavailable." });
        var problem = await smtp.SendTestAsync(input.To.Trim(), cancellationToken);
        return Ok(new { ok = problem is null, message = problem ?? $"Test email sent to {input.To.Trim()}." });
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var records = await Published(now.UtcDateTime).ToListAsync(cancellationToken);
        var upcoming = records.Select(Map).OfType<Webinar>()
            .Where(webinar => webinar.Details.End > now)
            .OrderBy(webinar => webinar.Details.Start)
            .Select(webinar => new { webinar.Id, webinar.Slug, webinar.Title, webinar.Excerpt, webinar.Details.Start, webinar.Details.End });
        return Ok(upcoming);
    }

    [AllowAnonymous]
    [HttpGet("{slug}")]
    public async Task<IActionResult> Get(string slug, CancellationToken cancellationToken)
    {
        var post = await Published(DateTime.UtcNow).FirstOrDefaultAsync(row => row.Slug == slug, cancellationToken);
        if (Map(post) is not { } webinar) return NotFound();
        var details = webinar.Details;
        // Public attendees need event content and replay details only. SMTP, automation switches and custom
        // e-mail copy are internal marketing configuration and must never be serialized by this endpoint.
        return Ok(new { webinar.Id, webinar.Slug, webinar.Title, webinar.Excerpt, webinar.IsPublished, Details = new
        {
            details.Description, details.Benefits, details.Offers, details.Start, details.End, details.BannerImage,
            details.HostName, details.HostRole, details.TeamName, details.HostPhoto, details.RecordingUrl, details.ReplayPublished
        }});
    }

    [AllowAnonymous]
    [EnableRateLimiting("marketing-chat")]
    [HttpPost("{slug}/questions")]
    public async Task<IActionResult> Ask(string slug, WebinarQuestion input,
        [FromServices] ISalesAssistant assistant, CancellationToken cancellationToken)
    {
        var webinar = Map(await Published(DateTime.UtcNow).FirstOrDefaultAsync(row => row.Slug == slug, cancellationToken));
        if (webinar is null) return NotFound();
        var academyWebinar = webinar.Slug == AcademyWebinarSlug;
        var facts = JsonSerializer.Serialize(new
        {
            webinar.Title, webinar.Excerpt, webinar.Details.Description, webinar.Details.Benefits, webinar.Details.Offers,
            HostName = webinar.Details.HostName ?? (academyWebinar ? "Prithivi S" : null),
            HostRole = webinar.Details.HostRole ?? (academyWebinar ? "Co-founder & Chief of Marketing" : null),
            webinar.Details.TeamName,
            AdditionalTopics = academyWebinar ? "Student admissions and live class management." : null,
            StartIst = webinar.Details.Start.ToOffset(TimeSpan.FromMinutes(330)),
            EndIst = webinar.Details.End.ToOffset(TimeSpan.FromMinutes(330)),
            RegistrationOpen = webinar.Details.End > DateTimeOffset.UtcNow,
            Format = "A free online webinar. The RSVP form collects registration details. The confirmation shows the joining link when available, and the team also shares joining instructions separately.",
        }, Json);
        return Ok(new { reply = await assistant.AnswerWebinarQuestionAsync(facts, input.Question.Trim(), cancellationToken) });
    }

    [AllowAnonymous]
    [EnableRateLimiting("store-inquiry")]
    [HttpPost("{slug}/register")]
    public async Task<IActionResult> Register(string slug, CreatePlatformDemoRequestRequest input,
        [FromServices] IPlatformDemoRequestService leads, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var webinar = Map(await Published(now.UtcDateTime).FirstOrDefaultAsync(row => row.Slug == slug, cancellationToken));
        if (webinar is null) return NotFound();
        if (webinar.Details.End <= now) return Conflict("Registration for this webinar has closed.");
        await leads.CreateAsync(new CreatePlatformDemoRequestRequest
        {
            FullName = input.FullName,
            WorkEmail = input.WorkEmail,
            Phone = input.Phone,
            AcademyName = input.AcademyName,
            VisitorId = input.VisitorId,
            Source = "webinar",
            Medium = string.IsNullOrWhiteSpace(input.Source) ? input.Medium : input.Source,
            Campaign = webinar.Slug,
            LandingPath = $"/webinars/{webinar.Slug}",
            Message = $"Webinar registration for {webinar.Title} (starts {webinar.Details.Start:O})"
        }, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        var joinUrl = await JoinUrl(webinar.Id, moderator: false, expiresAtUtc: webinar.Details.End.UtcDateTime,
            cancellationToken: cancellationToken, requireSigned: true);
        if (webinar.Details.ConfirmationEmailEnabled && email is not null && PlatformDemoRequestService.LooksLikeEmail(input.WorkEmail))
        {
            try
            {
                var safeTitle = WebUtility.HtmlEncode(webinar.Title);
                var safeName = WebUtility.HtmlEncode(input.FullName.Trim());
                var safeWhen = WebUtility.HtmlEncode(webinar.Details.Start.ToOffset(TimeSpan.FromMinutes(330)).ToString("dddd, d MMMM yyyy 'at' h:mm tt 'IST'"));
                var join = joinUrl is null ? "<p>The webinar team will share joining instructions before the session.</p>" : $"<p><a href=\"{WebUtility.HtmlEncode(joinUrl)}\" style=\"display:inline-block;padding:12px 18px;background:#b53b0c;color:#fff;text-decoration:none;border-radius:8px;font-weight:700\">Join the webinar</a></p>";
                var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["name"] = safeName, ["title"] = safeTitle, ["start"] = safeWhen,
                    ["joinUrl"] = WebUtility.HtmlEncode(joinUrl ?? ""), ["webinarUrl"] = WebUtility.HtmlEncode($"https://meettomanage.cloud/webinars/{webinar.Slug}"),
                    ["replayUrl"] = ""
                };
                var subject = RenderTemplate(webinar.Details.ConfirmationSubject, tokens, $"You're registered: {webinar.Title}");
                var defaultBody = $"<p>Hi {safeName},</p><p>Your place is confirmed for <strong>{safeTitle}</strong>.</p><p>{safeWhen}</p>{join}<p>Keep this email for the session.</p>";
                await email.SendAsync(input.WorkEmail!, subject, RenderTemplate(webinar.Details.ConfirmationBody, tokens, defaultBody), cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The registration and lead are already safely stored; SMTP must never make RSVP fail.
            }
        }
        return joinUrl is null ? NoContent() : Ok(new { joinUrl });
    }

    [Authorize(Roles = Marketing)]
    [HttpGet("manage")]
    public async Task<IActionResult> Manage(CancellationToken cancellationToken)
    {
        var records = await Events.OrderByDescending(post => post.CreatedAtUtc).ToListAsync(cancellationToken);
        return Ok(records.Select(Map).OfType<Webinar>());
    }

    [Authorize(Roles = Marketing)]
    [HttpGet("manage/{id:guid}/registrations")]
    public async Task<IActionResult> Registrations(Guid id, [FromServices] CrmAccess crm,
        CancellationToken cancellationToken, [FromQuery, Range(1, 1_000_000)] int page = 1)
    {
        var slug = await Events.Where(post => post.Id == id).Select(post => post.Slug).FirstOrDefaultAsync(cancellationToken);
        if (slug is null) return NotFound();

        const int pageSize = 25;
        var registrations = db.PlatformDemoRequests.AsNoTracking()
            .Where(lead => lead.Source == "webinar" && lead.Campaign == slug && lead.ArchivedAtUtc == null);
        if (await crm.VisibleToAsync(cancellationToken) is { } userId)
            registrations = registrations.Where(lead => lead.AssignedToUserId == null || lead.AssignedToUserId == userId);

        var totalCount = await registrations.CountAsync(cancellationToken);
        var items = await registrations.OrderByDescending(lead => lead.CreatedAtUtc).ThenByDescending(lead => lead.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(lead => new { lead.Id, lead.FullName, lead.WorkEmail, lead.Phone, lead.AcademyName, lead.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return Ok(new { items, totalCount, page, pageSize });
    }

    [Authorize(Roles = Marketing)]
    [HttpGet("manage/{id:guid}/analytics")]
    public async Task<IActionResult> Analytics(Guid id, [FromServices] CrmAccess crm, CancellationToken cancellationToken)
    {
        var slug = await Events.Where(post => post.Id == id).Select(post => post.Slug).FirstOrDefaultAsync(cancellationToken);
        if (slug is null) return NotFound();

        var publicSlug = slug == AcademyWebinarSlug ? "academy-management-webinar-december-2026" : slug;
        var path = $"/webinars/{publicSlug}";
        var legacyPath = $"/webinars/{slug}";
        var events = db.MarketingEvents.AsNoTracking().Where(entry => entry.Path == path || entry.Path == legacyPath);
        var pageViews = events.Where(entry => entry.Type == MarketingEvent.PageView);
        var variant = $"webinar:{id:N}";
        var joinVariant = $"join:{id:N}";

        var registrations = db.PlatformDemoRequests.AsNoTracking()
            .Where(lead => lead.Source == "webinar" && lead.Campaign == slug && lead.ArchivedAtUtc == null);
        if (await crm.VisibleToAsync(cancellationToken) is { } userId)
            registrations = registrations.Where(lead => lead.AssignedToUserId == null || lead.AssignedToUserId == userId);

        var sources = await pageViews
            .GroupBy(entry => entry.Source ?? "Direct")
            .Select(group => new { name = group.Key, count = group.Select(entry => entry.VisitorId).Distinct().Count() })
            .OrderByDescending(item => item.count)
            .Take(8)
            .ToListAsync(cancellationToken);
        var dailyRegistrations = await registrations
            .GroupBy(lead => lead.CreatedAtUtc.Date)
            .Select(group => new { date = group.Key, count = group.Count() })
            .OrderBy(item => item.date)
            .ToListAsync(cancellationToken);

        var result = new
        {
            pageViews = await pageViews.CountAsync(cancellationToken),
            visitors = await pageViews.Select(entry => entry.VisitorId).Distinct().CountAsync(cancellationToken),
            formViews = await events.Where(entry => entry.Type == MarketingEvent.FormVisible && entry.Variant == variant).Select(entry => entry.VisitorId).Distinct().CountAsync(cancellationToken),
            formStarts = await events.Where(entry => entry.Type == MarketingEvent.FormStarted && entry.Variant == variant).Select(entry => entry.VisitorId).Distinct().CountAsync(cancellationToken),
            submitAttempts = await events.Where(entry => entry.Type == MarketingEvent.FormSubmitAttempted && entry.Variant == variant).Select(entry => entry.VisitorId).Distinct().CountAsync(cancellationToken),
            trackedSubmissions = await events.Where(entry => entry.Type == MarketingEvent.FormSubmitted && entry.Variant == variant).Select(entry => entry.VisitorId).Distinct().CountAsync(cancellationToken),
            registrations = await registrations.CountAsync(cancellationToken),
            joinClicks = await events.Where(entry => entry.Type == MarketingEvent.ContentCtaClicked && entry.Variant == joinVariant).Select(entry => entry.VisitorId).Distinct().CountAsync(cancellationToken),
            demoClicks = await events.Where(entry => entry.Type == MarketingEvent.SalesCtaClicked && entry.Variant == "webinar-demo").Select(entry => entry.VisitorId).Distinct().CountAsync(cancellationToken),
            converted = await registrations.CountAsync(lead => lead.Status == StoreInquiryStatus.Converted || lead.TenantId != null, cancellationToken),
            sources,
            dailyRegistrations,
        };
        Response.Headers.CacheControl = "no-store";
        return Ok(result);
    }

    [Authorize(Roles = Marketing)]
    [HttpGet("manage/{id:guid}/registrations.csv")]
    public async Task<IActionResult> ExportRegistrations(Guid id, [FromServices] CrmAccess crm, CancellationToken cancellationToken)
    {
        var webinar = Map(await Events.FirstOrDefaultAsync(post => post.Id == id, cancellationToken));
        if (webinar is null) return NotFound();
        var registrations = db.PlatformDemoRequests.AsNoTracking()
            .Where(lead => lead.Source == "webinar" && lead.Campaign == webinar.Slug && lead.ArchivedAtUtc == null);
        if (await crm.VisibleToAsync(cancellationToken) is { } userId)
            registrations = registrations.Where(lead => lead.AssignedToUserId == null || lead.AssignedToUserId == userId);
        var rows = await registrations.OrderByDescending(lead => lead.CreatedAtUtc).Select(lead => new
        {
            lead.FullName, lead.AcademyName, lead.WorkEmail, lead.Phone, lead.CreatedAtUtc,
            lead.Medium, lead.Status, lead.Stage, lead.AssignedTo, lead.TenantCode,
        }).ToListAsync(cancellationToken);
        static string Csv(object? value)
        {
            var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            return $"\"{text.Replace("\"", "\"\"")}\"";
        }
        var csv = new StringBuilder("Name,Academy,Email,Phone,Registered UTC,Acquisition source,Status,CRM stage,Owner,Tenant code\r\n");
        foreach (var row in rows)
            csv.AppendLine(string.Join(',', Csv(row.FullName), Csv(row.AcademyName), Csv(row.WorkEmail), Csv(row.Phone), Csv(row.CreatedAtUtc.ToString("O")), Csv(row.Medium ?? "Direct"), Csv(row.Status), Csv(row.Stage), Csv(row.AssignedTo), Csv(row.TenantCode)));
        var safeName = new string(webinar.Slug.Where(ch => char.IsLetterOrDigit(ch) || ch == '-').ToArray());
        return File(new UTF8Encoding(true).GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"{safeName}-registrations.csv");
    }

    [Authorize(Roles = Marketing)]
    [HttpPost("manage")]
    public async Task<IActionResult> Create(WebinarInput input, CancellationToken cancellationToken)
    {
        if (!ValidSchedule(input)) return BadRequest("Enter a valid webinar start and end time.");
        if (!ValidImage(input.BannerImage, MaxBannerBytes, MaxBannerDataLength)) return BadRequest("Upload a PNG, JPG or WebP banner up to 500 KB.");
        if (!ValidImage(input.HostPhoto, MaxHostPhotoBytes, MaxHostPhotoDataLength)) return BadRequest("Upload a PNG, JPG or WebP host photo up to 200 KB.");
        if (!ValidReplay(input)) return BadRequest("Enter a valid HTTPS recording URL before publishing the replay.");
        var created = await publishing.CreateAsync(new CreateBlogPostRequest
        {
            Slug = $"{Prefix}{Guid.NewGuid():N}",
            Title = input.Title,
            Excerpt = input.Excerpt,
            Content = SerializeDetails(input),
            IsPublished = input.IsPublished
        }, cancellationToken);
        return Ok(new { created.Id, created.Slug });
    }

    [Authorize(Roles = Marketing)]
    [HttpPut("manage/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, WebinarInput input, CancellationToken cancellationToken)
    {
        if (!ValidSchedule(input)) return BadRequest("Enter a valid webinar start and end time.");
        if (!ValidImage(input.BannerImage, MaxBannerBytes, MaxBannerDataLength)) return BadRequest("Upload a PNG, JPG or WebP banner up to 500 KB.");
        if (!ValidImage(input.HostPhoto, MaxHostPhotoBytes, MaxHostPhotoDataLength)) return BadRequest("Upload a PNG, JPG or WebP host photo up to 200 KB.");
        if (!ValidReplay(input)) return BadRequest("Enter a valid HTTPS recording URL before publishing the replay.");
        var post = await Events.FirstOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (post is null) return NotFound();
        var previous = Map(post)?.Details;
        await publishing.UpdateAsync(id, new UpdateBlogPostRequest
        {
            Slug = post.Slug,
            Title = input.Title,
            Excerpt = input.Excerpt,
            Content = SerializeDetails(input with
            {
                BannerImage = input.BannerImage ?? previous?.BannerImage,
                HostName = input.HostName ?? previous?.HostName,
                HostRole = input.HostRole ?? previous?.HostRole,
                TeamName = input.TeamName ?? previous?.TeamName,
                HostPhoto = input.HostPhoto ?? previous?.HostPhoto,
                RecordingUrl = input.RecordingUrl ?? previous?.RecordingUrl,
            }),
            IsPublished = input.IsPublished
        }, cancellationToken);
        return NoContent();
    }

    [Authorize(Roles = Marketing)]
    [HttpPost("manage/{id:guid}/host")]
    public async Task<IActionResult> Host(Guid id, CancellationToken cancellationToken)
    {
        var webinar = Map(await Events.FirstOrDefaultAsync(post => post.Id == id, cancellationToken));
        if (webinar is null) return NotFound();
        if (webinar.Details.End <= DateTimeOffset.UtcNow) return Conflict("This webinar has ended.");
        var meetingUrl = await JoinUrl(id, moderator: true, expiresAtUtc: DateTime.UtcNow.AddHours(6), cancellationToken);
        return Ok(new { url = meetingUrl });
    }

    [Authorize(Roles = Marketing)]
    [HttpPost("manage/{id:guid}/attendee-link")]
    public async Task<IActionResult> AttendeeLink(Guid id, CancellationToken cancellationToken)
    {
        var webinar = Map(await Published(DateTime.UtcNow).FirstOrDefaultAsync(post => post.Id == id, cancellationToken));
        if (webinar is null) return NotFound();
        var expiresAtUtc = webinar.Details.End.UtcDateTime;
        if (expiresAtUtc <= DateTime.UtcNow) return Conflict("This webinar has ended.");
        var meetingUrl = await JoinUrl(id, moderator: false, expiresAtUtc, cancellationToken);
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var slug = await shortLinks.CreateAsync(meetingUrl!, expiresAtUtc, userId, cancellationToken);
        var apiBase = TenantExecution.Url($"{Request.Scheme}://{Request.Host}");
        return Ok(new { url = $"{apiBase}/m/{slug}", expiresAtUtc });
    }

    private async Task<string?> JoinUrl(Guid id, bool moderator, DateTime expiresAtUtc, CancellationToken cancellationToken, bool requireSigned = false)
    {
        var config = await db.Integrations.Where(row => row.Key == "jitsi").Select(row => row.ConfigJson)
            .FirstOrDefaultAsync(cancellationToken);
        var room = $"m2m-webinar-{id:N}";
        var name = moderator ? User.Identity?.Name ?? "Webinar host" : "Guest";
        var token = jitsi.CreateToken(JitsiLinkBuilder.ResolveDomain(config), config, room, name, null, moderator, expiresAtUtc);
        if (requireSigned && string.IsNullOrWhiteSpace(token)) return null;
        // The shared Jitsi deployment currently permits unsigned rooms, just like normal
        // classrooms. Add JWT when configured, but do not make webinar hosting unavailable on
        // an unsigned deployment: BuildJoinUrl deliberately supports both modes.
        return JitsiLinkBuilder.BuildJoinUrl(room, config, token)!;
    }

    private static bool ValidSchedule(WebinarInput input) =>
        input.Start != default && input.End > input.Start && (!input.IsPublished || input.End > DateTimeOffset.UtcNow);

    private static string SerializeDetails(WebinarInput input) =>
        JsonSerializer.Serialize(new WebinarDetails(
            input.Description.Trim(), input.Benefits?.Trim() ?? "", input.Offers?.Trim() ?? "", input.Start, input.End,
            string.IsNullOrEmpty(input.BannerImage) ? null : input.BannerImage,
            input.HostName?.Trim(), input.HostRole?.Trim(), input.TeamName?.Trim(),
            string.IsNullOrEmpty(input.HostPhoto) ? null : input.HostPhoto,
            string.IsNullOrWhiteSpace(input.RecordingUrl) ? null : input.RecordingUrl.Trim(), input.ReplayPublished,
            input.ConfirmationEmailEnabled, input.DayReminderEnabled, input.HourReminderEnabled,
            input.FollowUpEmailEnabled, input.DayReminderHours, input.FinalReminderMinutes, input.FollowUpDelayHours,
            Clean(input.ConfirmationSubject), Clean(input.ConfirmationBody), Clean(input.AdvanceReminderSubject), Clean(input.AdvanceReminderBody),
            Clean(input.FinalReminderSubject), Clean(input.FinalReminderBody), Clean(input.FollowUpSubject), Clean(input.FollowUpBody)), Json);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static Dictionary<string, string?> DecodeConfig(string? json) => string.IsNullOrWhiteSpace(json)
        ? [] : JsonSerializer.Deserialize<Dictionary<string, string?>>(json) ?? [];
    private static string? Config(Dictionary<string, string?> config, string key) =>
        config.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private static string RenderTemplate(string? template, IReadOnlyDictionary<string, string> tokens, string fallback)
    {
        var rendered = string.IsNullOrWhiteSpace(template) ? fallback : template;
        foreach (var token in tokens) rendered = rendered.Replace("{{" + token.Key + "}}", token.Value, StringComparison.OrdinalIgnoreCase);
        return rendered;
    }

    private static bool ValidReplay(WebinarInput input) =>
        !input.ReplayPublished || Uri.TryCreate(input.RecordingUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static bool ValidImage(string? image, int maxBytes, int maxDataLength)
    {
        if (string.IsNullOrEmpty(image)) return true;
        if (image.Length > maxDataLength) return false;
        var separator = image.IndexOf(',');
        if (separator < 0) return false;
        var extension = image[..separator] switch
        {
            "data:image/png;base64" => ".png",
            "data:image/jpeg;base64" => ".jpg",
            "data:image/webp;base64" => ".webp",
            _ => null,
        };
        if (extension is null) return false;
        try
        {
            var bytes = Convert.FromBase64String(image[(separator + 1)..]);
            var type = BrandLogo.Detect(bytes, $"banner{extension}");
            return bytes.Length <= maxBytes && type is not null && image.StartsWith($"data:{type};", StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static Webinar? Map(BlogPost? post)
    {
        if (post is null) return null;
        try
        {
            using var document = JsonDocument.Parse(post.Content);
            var root = document.RootElement;
            var details = root.Deserialize<WebinarDetails>(Json);
            if (details is not null)
            {
                details = details with
                {
                    ConfirmationEmailEnabled = !root.TryGetProperty("confirmationEmailEnabled", out _) || details.ConfirmationEmailEnabled,
                    DayReminderEnabled = !root.TryGetProperty("dayReminderEnabled", out _) || details.DayReminderEnabled,
                    HourReminderEnabled = !root.TryGetProperty("hourReminderEnabled", out _) || details.HourReminderEnabled,
                    FollowUpEmailEnabled = !root.TryGetProperty("followUpEmailEnabled", out _) || details.FollowUpEmailEnabled,
                    DayReminderHours = root.TryGetProperty("dayReminderHours", out _) ? details.DayReminderHours : 24,
                    FinalReminderMinutes = root.TryGetProperty("finalReminderMinutes", out _) ? details.FinalReminderMinutes : 60,
                    FollowUpDelayHours = root.TryGetProperty("followUpDelayHours", out _) ? details.FollowUpDelayHours : 2
                };
            }
            return details is null ? null : new Webinar(post.Id, post.Slug, post.Title, post.Excerpt, post.IsPublished, details);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
