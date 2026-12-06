using iucs.meettomanage.api.Auth;
using iucs.meettomanage.application.Common.Interfaces;
using iucs.meettomanage.application.Dto.Marketing;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using iucs.meettomanage.application.Dto.Common;

namespace iucs.meettomanage.api.Controllers
{
    /// <summary>
    /// Public "request a platform demo" — a prospective ACADEMY asking to see the Meet to
    /// Manage software itself, evaluating whether to deploy it for their own business.
    /// Distinct from DemoBookingsController/StoreController's demo-bookings, which are a
    /// free trial CLASS an existing academy's own parent books for their child.
    /// </summary>
    [ApiController]
    [Route("api/marketing")]
    public class MarketingController : ControllerBase
    {
        private readonly IPlatformDemoRequestService _platformDemoRequestService;
        private readonly ISalesAssistant _salesAssistant;
        private readonly IMarketingAnalyticsService _analytics;
        private readonly IMarketingChatLogService _chatLog;
        private readonly ILogger<MarketingController> _logger;

        public MarketingController(
            IPlatformDemoRequestService platformDemoRequestService,
            ISalesAssistant salesAssistant,
            IMarketingAnalyticsService analytics,
            IMarketingChatLogService chatLog,
            ILogger<MarketingController> logger)
        {
            _platformDemoRequestService = platformDemoRequestService;
            _salesAssistant = salesAssistant;
            _analytics = analytics;
            _chatLog = chatLog;
            _logger = logger;
        }

        /// <summary>Anonymous analytics beacon from the public marketing pages (page views, chat starts).</summary>
        [HttpPost("track")]
        [EnableRateLimiting("marketing-track")]
        public async Task<IActionResult> Track(TrackMarketingEventRequest request, CancellationToken cancellationToken)
        {
            await _analytics.TrackAsync(request, Request.Headers.UserAgent.ToString(), cancellationToken);
            return NoContent();
        }

        /// <summary>The marketing console's analytics dashboard. Marketing role only.</summary>
        [HttpGet("analytics")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingDashboardDto>> Analytics(
            [FromQuery] int days = 30,
            [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null,
            [FromQuery] DateOnly? to = null,
            CancellationToken cancellationToken = default)
        {
            return Ok(await _analytics.GetDashboardAsync(days, tzOffsetMinutes, cancellationToken, from, to));
        }

        /// <summary>Marketing console → Visitors: each anonymous visitor's pages in order, and common paths.</summary>
        [HttpGet("analytics/visitors")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingVisitorJourneysDto>> Visitors(
            [FromQuery] int days = 30,
            [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null,
            [FromQuery] DateOnly? to = null,
            [FromQuery] string? country = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25,
            CancellationToken cancellationToken = default)
        {
            return Ok(await _analytics.GetVisitorJourneysAsync(days, tzOffsetMinutes, page, pageSize, country, cancellationToken, from, to));
        }

        /// <summary>Marketing console → Visitors: funnel to a booking and per-page exit rate / time on page.</summary>
        [HttpGet("analytics/behaviour")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingSiteBehaviourDto>> Behaviour(
            [FromQuery] int days = 30, [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string? country = null,
            CancellationToken cancellationToken = default) =>
            Ok(await _analytics.GetSiteBehaviourAsync(days, tzOffsetMinutes, country, cancellationToken, from, to));

        /// <summary>AI: how visitors behave and what to improve on the site, ranked by impact on demo bookings.</summary>
        [HttpPost("analytics/improvements")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingSiteImprovementsDto>> Improvements(
            [FromQuery] int days = 30, [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, [FromQuery] string? country = null,
            CancellationToken cancellationToken = default)
        {
            var behaviour = await _analytics.GetSiteBehaviourAsync(days, tzOffsetMinutes, country, cancellationToken, from, to);
            return Ok(await _salesAssistant.SuggestSiteImprovementsAsync(behaviour, cancellationToken));
        }

        /// <summary>Marketing console → Journeys → one visitor: every visit, page, chat and demo request.</summary>
        [HttpGet("analytics/visitors/{visitorId}")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingVisitorDetailDto>> VisitorDetail(string visitorId, CancellationToken cancellationToken)
        {
            if (visitorId.Length is < 4 or > 100) return NotFound();
            var detail = await _analytics.GetVisitorDetailAsync(visitorId, cancellationToken);
            return detail is null ? NotFound() : Ok(detail);
        }

        /// <summary>AI read of one visitor: interests, buying intent (Hot/Warm/Cold) and next marketing actions.</summary>
        [HttpPost("analytics/visitors/{visitorId}/insight")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingVisitorInsightDto>> VisitorInsight(string visitorId, CancellationToken cancellationToken)
        {
            if (visitorId.Length is < 4 or > 100) return NotFound();
            var detail = await _analytics.GetVisitorDetailAsync(visitorId, cancellationToken);
            return detail is null ? NotFound() : Ok(await _salesAssistant.AnalyzeVisitorAsync(detail, cancellationToken));
        }

        /// <summary>Marketing console → Blog Posts: which posts readers engage with and act on.</summary>
        [HttpGet("analytics/content")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingContentPerformanceDto>> Content(
            [FromQuery] int days = 30, [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null,
            CancellationToken cancellationToken = default) =>
            Ok(await _analytics.GetContentPerformanceAsync(days, tzOffsetMinutes, cancellationToken, from, to));

        [HttpPost("analytics/content-analysis")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingBlogAnalysisDto>> ContentAnalysis(
            [FromQuery] int days = 90, [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null,
            CancellationToken cancellationToken = default)
        {
            var performance = await _analytics.GetContentPerformanceAsync(days, tzOffsetMinutes, cancellationToken, from, to);
            return Ok(await _salesAssistant.AnalyzeBlogPerformanceAsync(performance, cancellationToken));
        }

        /// <summary>AI: five next blog post ideas from content performance and what visitors ask the chat.</summary>
        [HttpPost("analytics/blog-ideas")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingBlogIdeasDto>> BlogIdeas(
            [FromQuery] int days = 90, [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null,
            CancellationToken cancellationToken = default)
        {
            var evidence = await _analytics.GetBlogIdeaEvidenceAsync(days, tzOffsetMinutes, cancellationToken, from, to);
            return Ok(await _salesAssistant.SuggestBlogPostsAsync(evidence, cancellationToken));
        }

        /// <summary>AI: a full blog draft for one idea, in the style of the post readers act on most. Returned only — never saved or published.</summary>
        [HttpPost("analytics/blog-draft")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingBlogDraftDto>> BlogDraft(MarketingBlogDraftRequest idea, CancellationToken cancellationToken)
        {
            var style = await _analytics.GetStyleSampleAsync(cancellationToken);
            return Ok(await _salesAssistant.WriteBlogDraftAsync(idea, style, cancellationToken));
        }

        /// <summary>Server-side AI analysis of the same anonymous, aggregate marketing dashboard data.</summary>
        [HttpGet("analytics/insights")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingAiInsightsDto>> AnalyticsInsights(
            [FromQuery] int days = 30,
            [FromQuery] int tzOffsetMinutes = 0,
            [FromQuery] DateOnly? from = null,
            [FromQuery] DateOnly? to = null,
            CancellationToken cancellationToken = default)
        {
            var dashboard = await _analytics.GetDashboardAsync(days, tzOffsetMinutes, cancellationToken, from, to);
            return Ok(await _salesAssistant.AnalyzeMarketingAsync(dashboard, cancellationToken));
        }

        [HttpPost("demo-requests")]
        [EnableRateLimiting("store-inquiry")]
        public async Task<ActionResult<PlatformDemoRequestDto>> RequestDemo(
            CreatePlatformDemoRequestRequest request,
            CancellationToken cancellationToken)
        {
            var created = await _platformDemoRequestService.CreateAsync(request, cancellationToken);
            return CreatedAtAction(nameof(RequestDemo), new { id = created.Id }, created);
        }

        /// <summary>
        /// The marketing site's server-side AI assistant. It can also book a platform demo into the
        /// same queue as <see cref="RequestDemo"/>. Anonymous, so rate-limited per IP.
        /// </summary>
        [HttpPost("chat")]
        [EnableRateLimiting("marketing-chat")]
        public async Task<ActionResult<SalesChatResponse>> Chat(SalesChatRequest request, CancellationToken cancellationToken)
        {
            SalesChatResponse? response = null;
            try
            {
                response = await _salesAssistant.ReplyAsync(request.Messages, cancellationToken, request.Attribution);
                return Ok(response);
            }
            finally
            {
                // Saved for the marketing console's Chats page, even when the assistant failed
                // (the visitor's question is still worth seeing). Never breaks the chat itself.
                if (request.ConversationId is { } conversationId)
                {
                    try
                    {
                        await _chatLog.RecordTurnAsync(conversationId, request.Messages, response?.Reply, response?.BookedName, request.Attribution, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Couldn't save website chat turn");
                    }
                }
            }
        }

        [HttpPost("translate")]
        [EnableRateLimiting("marketing-chat")]
        public async Task<ActionResult<MarketingTranslationResponse>> Translate(MarketingTranslationRequest request, CancellationToken cancellationToken)
        {
            var translations = await _salesAssistant.TranslateAsync(request.Texts, request.TargetLanguage, cancellationToken);
            return Ok(new MarketingTranslationResponse { Translations = translations });
        }
    }

    /// <summary>Admin follow-up queue for public platform-demo requests.</summary>
    [ApiController]
    [Route("api/marketing/demo-requests")]
    [ServiceFilter(typeof(iucs.meettomanage.api.Marketing.CrmLeadAccessFilter))]
    public class PlatformDemoRequestsAdminController : ControllerBase
    {
        private readonly IPlatformDemoRequestService _platformDemoRequestService;
        private readonly IMarketingOperationsService _marketingOperations;
        private readonly ISalesAssistant _salesAssistant;

        public PlatformDemoRequestsAdminController(IPlatformDemoRequestService platformDemoRequestService, IMarketingOperationsService marketingOperations, ISalesAssistant salesAssistant)
        {
            _platformDemoRequestService = platformDemoRequestService;
            _marketingOperations = marketingOperations;
            _salesAssistant = salesAssistant;
        }

        [HttpGet]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<IReadOnlyList<PlatformDemoRequestDto>>> List(
            [FromQuery] StoreInquiryStatus? status,
            CancellationToken cancellationToken)
        {
            return Ok(await _platformDemoRequestService.ListAsync(status, cancellationToken));
        }

        [HttpGet("paged")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<PagedResult<PlatformDemoRequestDto>>> ListPaged([FromQuery] MarketingLeadQuery query, CancellationToken cancellationToken) =>
            Ok(await _platformDemoRequestService.ListPagedAsync(query, cancellationToken));

        [HttpGet("{id:guid}")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingLeadDetailDto>> Get(Guid id, CancellationToken cancellationToken) =>
            Ok(await _platformDemoRequestService.GetAsync(id, cancellationToken));

        [HttpGet("{id:guid}/recommendation")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingLeadRecommendationDto>> Recommendation(Guid id, CancellationToken cancellationToken)
        {
            var detail = await _platformDemoRequestService.GetAsync(id, cancellationToken);
            return Ok(await _salesAssistant.RecommendLeadAsync(detail.Lead, cancellationToken));
        }

        [HttpPut("{id:guid}/status")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<PlatformDemoRequestDto>> UpdateStatus(
            Guid id,
            UpdatePlatformDemoRequestStatusRequest request,
            CancellationToken cancellationToken)
        {
            return Ok(await _platformDemoRequestService.UpdateStatusAsync(id, request, cancellationToken));
        }

        /// <summary>Moves the lead through the lifecycle (book a demo, mark it done, lost, ...) and sends that stage's e-mail.</summary>
        [HttpPut("{id:guid}/stage")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<PlatformDemoRequestDto>> SetStage(Guid id, SetLeadStageRequest request, CancellationToken cancellationToken) =>
            Ok(await _platformDemoRequestService.SetStageAsync(id, request, cancellationToken));

        [HttpDelete("{id:guid}")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        {
            await _platformDemoRequestService.DeleteAsync(id, cancellationToken);
            return NoContent();
        }

        [HttpPut("{id:guid}")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<PlatformDemoRequestDto>> Update(Guid id, UpdatePlatformDemoRequestRequest request, CancellationToken cancellationToken) =>
            Ok(await _platformDemoRequestService.UpdateAsync(id, request, cancellationToken));

        [HttpPost("bulk")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<IActionResult> Bulk(BulkMarketingLeadRequest request, CancellationToken cancellationToken)
        {
            await _platformDemoRequestService.BulkUpdateAsync(request, cancellationToken);
            return NoContent();
        }

        [HttpPost("{id:guid}/restore")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<IActionResult> Restore(Guid id, CancellationToken cancellationToken)
        {
            await _platformDemoRequestService.RestoreAsync(id, cancellationToken);
            return NoContent();
        }

        [HttpPost("{id:guid}/activity")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingLeadActivityDto>> AddActivity(Guid id, CreateMarketingLeadActivityRequest request, CancellationToken cancellationToken) =>
            Ok(await _platformDemoRequestService.AddActivityAsync(id, request, cancellationToken));

        [HttpGet("team")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<IReadOnlyList<MarketingTeamMemberDto>>> Team(CancellationToken cancellationToken) => Ok(await _marketingOperations.TeamAsync(cancellationToken));

        [HttpGet("campaigns")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<IReadOnlyList<MarketingCampaignBudgetDto>>> Campaigns(CancellationToken cancellationToken) => Ok(await _marketingOperations.ListCampaignsAsync(cancellationToken));

        [HttpPut("campaigns")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingCampaignBudgetDto>> SaveCampaign(MarketingCampaignBudgetDto request, CancellationToken cancellationToken) => Ok(await _marketingOperations.SaveCampaignAsync(request, cancellationToken));

        [HttpDelete("campaigns/{id:guid}")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<IActionResult> DeleteCampaign(Guid id, CancellationToken cancellationToken) { await _marketingOperations.DeleteCampaignAsync(id, cancellationToken); return NoContent(); }

        [HttpGet("settings")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingReportSettingDto>> Settings(CancellationToken cancellationToken) => Ok(await _marketingOperations.GetSettingsAsync(cancellationToken));

        [HttpPut("settings")]
        [Authorize(Roles = nameof(UserRole.Marketing))]
        public async Task<ActionResult<MarketingReportSettingDto>> SaveSettings(MarketingReportSettingDto request, CancellationToken cancellationToken) => Ok(await _marketingOperations.SaveSettingsAsync(request, cancellationToken));
    }
}
