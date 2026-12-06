using System.Net;
using System.Text;
using System.Text.Json;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.application.Common.Exceptions;
using iucs.meettomanage.application.Common.Options;
using iucs.meettomanage.application.Dto.Marketing;
using iucs.meettomanage.application.Services;
using iucs.meettomanage.domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace iucs.meettomanage.tests;

public class HetznerSalesAssistantTests
{
    private static readonly SalesChatTurn[] Conversation = [new() { Role = "user", Text = "Hi" }];
    private const string OkBody = """{"choices":[{"message":{"role":"assistant","content":"Hello from Hetzner AI."}}]}""";

    [Fact]
    public async Task Uses_hetzner_openai_endpoint_and_bearer_key()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, OkBody));
        var assistant = Create(handler, new() { Enabled = true, ApiKey = "test-key", Endpoint = "https://inference.hetzner.com/v1", Model = "primary" });
        Assert.Equal("Hello from Hetzner AI.", (await assistant.ReplyAsync(Conversation)).Reply);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://inference.hetzner.com/v1/chat/completions", sent.Url);
        Assert.Equal("test-key", sent.ApiKey);
        using var payload = JsonDocument.Parse(sent.Body);
        Assert.Equal("primary", payload.RootElement.GetProperty("model").GetString());
        Assert.Equal("system", payload.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task Missing_key_uses_rule_based_fallback_without_calling_provider()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, OkBody));
        var result = await Create(handler, new()).ReplyAsync([new() { Role = "user", Text = "How much do the plans cost?" }]);
        Assert.Contains("Pricing", result.Reply, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/pricing", result.Reply);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Keyless_marketing_provider_omits_authorization_header()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, OkBody));
        var assistant = Create(handler, new()
        {
            Enabled = true,
            ApiKeyRequired = false,
            Endpoint = "https://ollama.test/v1",
            Model = "qwen3.5:2b",
            Marketing = new() { ApiKeyRequired = false },
        });

        Assert.Equal("Hello from Hetzner AI.", (await assistant.ReplyAsync(Conversation)).Reply);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://ollama.test/v1/chat/completions", sent.Url);
        Assert.Null(sent.ApiKey);
        using var payload = JsonDocument.Parse(sent.Body);
        Assert.Equal("qwen3.5:2b", payload.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task Disabled_flag_uses_rule_based_fallback_even_with_key()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, OkBody));
        var options = new HetznerAiOptions { Enabled = false, ApiKey = "key", Endpoint = "https://ai.test/v1", Model = "primary" };
        var result = await Create(handler, options).ReplyAsync([new() { Role = "user", Text = "Can I book a demo?" }]);
        Assert.Contains("/get-started", result.Reply);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Provider_outage_uses_rule_based_fallback_after_all_models_fail()
    {
        var handler = new FakeHandler((HttpStatusCode.ServiceUnavailable, "{}"), (HttpStatusCode.ServiceUnavailable, "{}"));
        var result = await Create(handler, new() { Enabled = true, ApiKey = "key", Endpoint = "https://ai.test/v1", Model = "primary", FallbackModel = "fallback" })
            .ReplyAsync([new() { Role = "user", Text = "Do you support class recordings?" }]);

        Assert.Contains("recording", result.Reply, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Configured_endpoint_rewrite_is_applied()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, OkBody));
        var options = new HetznerAiOptions
        {
            Enabled = true, ApiKey = "key", Endpoint = "https://old.test/api/v1", Model = "primary",
            EndpointRewrite = new() { Enabled = true, From = "https://old.test/api/v1", To = "https://new.test/v1" },
        };
        await Create(handler, options).ReplyAsync(Conversation);
        Assert.Equal("https://new.test/v1/chat/completions", Assert.Single(handler.Requests).Url);
    }

    [Theory]
    [InlineData(false, "https://old.test/api/v1")]
    [InlineData(true, "https://new.test/v1")]
    public void Endpoint_rewrite_respects_enabled_flag(bool enabled, string expected)
    {
        var options = new HetznerAiOptions { EndpointRewrite = new() { Enabled = enabled, From = "https://old.test/api/v1", To = "https://new.test/v1" } };
        Assert.Equal(expected, options.ResolveEndpoint("https://old.test/api/v1"));
    }

    [Fact]
    public async Task Retryable_failure_uses_fallback_model()
    {
        var handler = new FakeHandler((HttpStatusCode.ServiceUnavailable, "{}"), (HttpStatusCode.OK, OkBody));
        await Create(handler, new() { Enabled = true, Endpoint = "https://ai.test/v1", ApiKey = "key", Model = "primary", FallbackModel = "fallback" }).ReplyAsync(Conversation);
        using var payload = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal("fallback", payload.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task Marketing_analysis_returns_structured_hetzner_recommendations()
    {
        const string body = """{"choices":[{"message":{"content":"{\"summary\":\"Traffic is growing.\",\"observations\":[\"Chat is strong.\"],\"nextActions\":[\"Improve the demo CTA.\"]}"}}]}""";
        var result = await Create(new FakeHandler((HttpStatusCode.OK, body)), new() { Enabled = true, Endpoint = "https://ai.test/v1", ApiKey = "key", Model = "primary" })
            .AnalyzeMarketingAsync(new MarketingDashboardDto { Days = 30, Totals = new() { Visitors = 32, DemoRequests = 3 } });

        Assert.True(result.AiPowered);
        Assert.Equal("Traffic is growing.", result.Summary);
        Assert.Contains("Improve the demo CTA.", result.NextActions);
    }

    [Fact]
    public async Task Marketing_analysis_has_measured_fallback_without_api_key()
    {
        var result = await Create(new FakeHandler((HttpStatusCode.OK, OkBody)), new())
            .AnalyzeMarketingAsync(new MarketingDashboardDto { Days = 7, Totals = new() { Visitors = 10, DemoRequests = 1, ConversionRate = 10 } });

        Assert.False(result.AiPowered);
        Assert.NotEmpty(result.NextActions);
    }

    [Fact]
    public async Task Lead_recommendation_uses_first_outreach_for_an_imported_new_lead()
    {
        var result = await Create(new FakeHandler((HttpStatusCode.OK, OkBody)), new()).RecommendLeadAsync(new PlatformDemoRequestDto
        {
            FullName = "Asha", AcademyName = "Asha Academy", Phone = "9000000000", Source = "bengaluru_education_leads", Status = StoreInquiryStatus.New,
        });

        Assert.Contains("reaching out", result.SuggestedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("thank you for your interest", result.SuggestedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("won’t follow up", result.SuggestedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("https://www.youtube.com/watch?v=wIadR73CVus", result.SuggestedMessage);
    }

    [Fact]
    public async Task Lead_recommendation_uses_outreach_follow_up_after_contact()
    {
        var result = await Create(new FakeHandler((HttpStatusCode.OK, OkBody)), new()).RecommendLeadAsync(new PlatformDemoRequestDto
        {
            FullName = "Asha", AcademyName = "Asha Academy", Phone = "9000000000", Source = "Import", Status = StoreInquiryStatus.Contacted, LastContactedAtUtc = DateTime.UtcNow.AddDays(-2),
        });

        Assert.Contains("earlier message", result.SuggestedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("thank you for your interest", result.SuggestedMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Lead_recommendation_keeps_attributed_website_enquiry_inbound()
    {
        var result = await Create(new FakeHandler((HttpStatusCode.OK, OkBody)), new()).RecommendLeadAsync(new PlatformDemoRequestDto
        {
            FullName = "Asha", AcademyName = "Asha Academy", Phone = "9000000000", LandingPath = "/pricing", Source = "Google", Status = StoreInquiryStatus.New,
        });

        Assert.Contains("thank you for your interest", result.SuggestedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("I’m reaching out", result.SuggestedMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Lead_recommendation_blocks_do_not_contact_leads_without_calling_ai()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, OkBody));
        var result = await Create(handler, new() { Enabled = true, ApiKey = "key", Endpoint = "https://ai.test/v1", Model = "primary" }).RecommendLeadAsync(new PlatformDemoRequestDto
        {
            FullName = "Asha", AcademyName = "Asha Academy", Stage = LeadStage.Lost, LostReason = "Do not contact",
        });

        Assert.Equal("None", result.SuggestedChannel);
        Assert.Empty(result.SuggestedMessage);
        Assert.Contains("Do not", result.NextAction, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Marketing_analysis_rejects_visitor_counts_above_authoritative_total()
    {
        const string body = """{"choices":[{"message":{"content":"{\"summary\":\"282 visitors arrived.\",\"observations\":[\"Traffic increased.\"],\"nextActions\":[\"Verify tracking.\"]}"}}]}""";
        var handler = new FakeHandler((HttpStatusCode.OK, body));
        var result = await Create(handler, new() { Enabled = true, Endpoint = "https://ai.test/v1", ApiKey = "key", Model = "primary" })
            .AnalyzeMarketingAsync(new MarketingDashboardDto { Days = 30, Totals = new() { Visitors = 110, PageViews = 282 } });

        Assert.False(result.AiPowered);
        Assert.Contains("110 visitors", result.Summary);
        Assert.Contains("dailyVisitorsAreUniqueWithinEachDayAndMustNeverBeSummed", handler.Requests[0].Body);
    }

    [Fact]
    public async Task Marketing_fallback_suggests_tracking_and_attribution_checks_before_experiments()
    {
        var result = await Create(new FakeHandler((HttpStatusCode.OK, OkBody)), new()).AnalyzeMarketingAsync(new MarketingDashboardDto
        {
            Days = 30,
            Totals = new() { Visitors = 110, PageViews = 700, DemoRequests = 0, ChatsStarted = 18, ChatStartRate = 16.4 },
            Sources = [new() { Name = "Direct", Count = 107 }, new() { Name = "Google", Count = 3 }],
            TopPages = [new() { Name = "/pricing", Count = 69 }, new() { Name = "/get-started", Count = 37 }],
        });

        Assert.Contains(result.NextActions, x => x.Contains("test booking", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.NextActions, x => x.Contains("UTM", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.NextActions, x => x.Contains("After tracking is verified", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.NextActions, x => x.Contains("A/B test", StringComparison.OrdinalIgnoreCase) && !x.Contains("before", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Marketing_fallback_distinguishes_submit_persistence_gap_from_no_conversion()
    {
        var result = await Create(new FakeHandler((HttpStatusCode.OK, OkBody)), new()).AnalyzeMarketingAsync(new MarketingDashboardDto
        {
            Days = 7,
            Totals = new() { Visitors = 17, FormStartedVisitors = 3, FormSubmittedVisitors = 2, DemoRequests = 0 },
            Sources = [new() { Name = "Direct", Count = 17 }],
        });

        Assert.Contains(result.NextActions, x => x.Contains("persistence", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Observations, x => x.Contains("2 form submitter", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.NextActions, x => x.Contains("UTM", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Marketing_fallback_does_not_recommend_legal_page_as_conversion_page()
    {
        var result = await Create(new FakeHandler((HttpStatusCode.OK, OkBody)), new()).AnalyzeMarketingAsync(new MarketingDashboardDto
        {
            Days = 7,
            Totals = new() { Visitors = 17 },
            TopPages = [new() { Name = "/privacy-policy", Count = 10 }, new() { Name = "/", Count = 7 }],
        });

        Assert.DoesNotContain(result.NextActions, x => x.Contains("privacy-policy", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.NextActions, x => x.Contains("highest-traffic conversion-eligible page", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Site_improvements_do_not_invent_causes_for_tiny_samples()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, OkBody));
        var result = await Create(handler, new() { Enabled = true, Endpoint = "https://ai.test/v1", ApiKey = "key", Model = "primary" })
            .SuggestSiteImprovementsAsync(new MarketingSiteBehaviourDto { Visitors = 2, Visits = 2, SinglePageVisits = 2 });

        Assert.False(result.AiPowered);
        Assert.Contains("not enough evidence", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.Behaviour, x => x.Contains("do not mean an immediate exit", StringComparison.OrdinalIgnoreCase));
        Assert.All(result.Improvements, x => Assert.Equal("Low", x.Impact));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Marketing_site_uses_its_own_key_and_is_metered_apart_from_academies()
    {
        const string withUsage = """{"choices":[{"message":{"role":"assistant","content":"Hi!"}}],"usage":{"prompt_tokens":120,"completion_tokens":30}}""";
        var handler = new FakeHandler((HttpStatusCode.OK, withUsage));
        using var master = new AiMasterDb();
        var meter = master.Meter(new Dictionary<Guid, long>());
        var options = new HetznerAiOptions
        {
            Enabled = true, ApiKey = "academy-key", Endpoint = "https://inference.hetzner.com/v1", Model = "primary",
            Marketing = new() { ApiKey = "marketing-key", Model = "marketing-model" },
        };
        var assistant = new HetznerSalesAssistant(new FakeHttpClientFactory(handler), new FakeDemoRequests(),
            Microsoft.Extensions.Options.Options.Create(options), NullLogger<HetznerSalesAssistant>.Instance, meter: meter);

        await assistant.ReplyAsync(Conversation);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("marketing-key", sent.ApiKey);
        Assert.Equal("https://inference.hetzner.com/v1/chat/completions", sent.Url); // blank marketing endpoint uses the main one
        using (var payload = JsonDocument.Parse(sent.Body)) Assert.Equal("marketing-model", payload.RootElement.GetProperty("model").GetString());
        var row = Assert.Single(await meter.MonthAsync(iucs.meettomanage.api.Saas.AiTokenMeter.MonthOf(DateTime.UtcNow)));
        Assert.Equal((domain.Entities.Saas.AiTokenUsage.MarketingTenantId, "site-chat", 120L, 30L), (row.TenantId, row.Feature, row.PromptTokens, row.CompletionTokens));
    }

    [Fact]
    public void Marketing_options_fall_back_to_the_main_settings_and_can_be_switched_off_alone()
    {
        var main = new HetznerAiOptions { Enabled = true, ApiKey = "k", Endpoint = "https://e/v1", Model = "m", FallbackModel = "f" };
        var marketing = main.ForMarketing();
        Assert.Equal(("k", "https://e/v1", "m", "f", true), (marketing.ApiKey, marketing.Endpoint, marketing.Model, marketing.FallbackModel, marketing.IsConfigured));
        main.Marketing.Enabled = false;
        Assert.False(main.ForMarketing().IsConfigured);
        Assert.True(main.IsConfigured); // academies keep AI
    }

    private static HetznerSalesAssistant Create(FakeHandler handler, HetznerAiOptions options) =>
        new(new FakeHttpClientFactory(handler), new FakeDemoRequests(), Microsoft.Extensions.Options.Options.Create(options), NullLogger<HetznerSalesAssistant>.Instance);

    private sealed class FakeDemoRequests : IPlatformDemoRequestService
    {
        public Task<PlatformDemoRequestDto> CreateAsync(CreatePlatformDemoRequestRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlatformDemoRequestDto>> ListAsync(StoreInquiryStatus? status, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PlatformDemoRequestDto> UpdateStatusAsync(Guid id, UpdatePlatformDemoRequestStatusRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PlatformDemoRequestDto> UpdateAsync(Guid id, UpdatePlatformDemoRequestRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<iucs.meettomanage.application.Dto.Common.PagedResult<PlatformDemoRequestDto>> ListPagedAsync(MarketingLeadQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MarketingLeadDetailDto> GetAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task BulkUpdateAsync(BulkMarketingLeadRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RestoreAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PlatformDemoRequestDto> SetStageAsync(Guid id, SetLeadStageRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MarketingLeadActivityDto> AddActivityAsync(Guid id, CreateMarketingLeadActivityRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeHandler(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        public List<(string Url, string? ApiKey, string Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.Parameter, body));
            var (status, responseBody) = responses[Math.Min(Requests.Count, responses.Length) - 1];
            return new(status) { Content = new StringContent(responseBody, Encoding.UTF8, "application/json") };
        }
    }
}
