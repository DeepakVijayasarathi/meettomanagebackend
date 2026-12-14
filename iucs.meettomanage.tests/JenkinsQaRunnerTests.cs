using System.Net;
using System.Text.Json;
using iucs.meettomanage.api.Saas;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class JenkinsQaRunnerTests
    {
        private sealed class Stub(Func<HttpRequestMessage, string, HttpResponseMessage> reply) : HttpMessageHandler
        {
            public List<(string Method, string Url, string Auth, string Body)> Calls { get; } = [];
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
                Calls.Add((request.Method.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.Scheme ?? "", body));
                return reply(request, body);
            }
        }

        private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
        }

        private static IConfiguration Config(bool configured = true, string? job = null) =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["QaRunner:JenkinsUrl"] = configured ? "https://ci.example.test/" : null,
                ["QaRunner:User"] = configured ? "qa-bot" : null,
                ["QaRunner:ApiToken"] = configured ? "fake-token-for-test" : null,
                ["QaRunner:Job"] = job,
            }).Build();

        private static JenkinsQaRunner Runner(Stub stub, bool configured = true, string? job = null) => new(new Factory(stub), Config(configured, job));

        [Fact]
        public async Task Without_configuration_nothing_is_sent_and_the_reason_is_explained()
        {
            var stub = new Stub((_, _) => new(HttpStatusCode.OK));
            var runner = Runner(stub, configured: false);

            var (ok, message) = await runner.StartAsync("regression", CancellationToken.None);
            var status = await runner.StatusAsync(CancellationToken.None);

            Assert.False(ok);
            Assert.Contains("not set up", message);
            Assert.False(status.Configured);
            Assert.Empty(stub.Calls);
        }

        [Fact]
        public async Task Starting_a_level_posts_the_level_to_the_named_job_with_basic_auth()
        {
            var stub = new Stub((_, _) => new(HttpStatusCode.Created));
            var (ok, _) = await Runner(stub, job: "my qa job").StartAsync("uat", CancellationToken.None);

            Assert.True(ok);
            var call = Assert.Single(stub.Calls);
            Assert.Equal("POST", call.Method);
            Assert.Equal("https://ci.example.test/job/my%20qa%20job/buildWithParameters", call.Url);
            Assert.Equal("LEVEL=uat", call.Body);
            Assert.Equal("Basic", call.Auth);
        }

        [Theory]
        [InlineData("all")]
        [InlineData("smoke; rm -rf /")]
        [InlineData("")]
        public async Task Only_the_three_known_levels_can_be_started(string level)
        {
            var stub = new Stub((_, _) => new(HttpStatusCode.Created));
            var (ok, _) = await Runner(stub).StartAsync(level, CancellationToken.None);
            Assert.False(ok);
            Assert.Empty(stub.Calls);
        }

        [Theory]
        [InlineData(HttpStatusCode.Unauthorized, "credentials")]
        [InlineData(HttpStatusCode.NotFound, "no job named")]
        [InlineData(HttpStatusCode.BadGateway, "502")]
        public async Task Jenkins_errors_become_readable_messages_that_never_contain_the_token(HttpStatusCode code, string expected)
        {
            var (ok, message) = await Runner(new Stub((_, _) => new(code))).StartAsync("smoke", CancellationToken.None);
            Assert.False(ok);
            Assert.Contains(expected, message);
            Assert.DoesNotContain("fake-token-for-test", message);
        }

        [Fact]
        public async Task An_unreachable_Jenkins_is_reported_not_thrown()
        {
            var (ok, message) = await Runner(new Stub((_, _) => throw new HttpRequestException("down"))).StartAsync("smoke", CancellationToken.None);
            Assert.False(ok);
            Assert.Equal("Jenkins could not be reached.", message);
        }

        [Fact]
        public void Status_reads_queue_and_last_build_state()
        {
            static BrowserRunStatus Parse(string json) { using var d = JsonDocument.Parse(json); return JenkinsQaRunner.ParseStatus(d.RootElement); }

            var running = Parse("""{"inQueue":false,"lastBuild":{"number":7,"building":true,"result":null,"timestamp":1765600000000}}""");
            Assert.True(running.Running); Assert.Null(running.LastResult); Assert.Equal(7, running.LastBuild);

            var done = Parse("""{"inQueue":false,"lastBuild":{"number":7,"building":false,"result":"UNSTABLE","timestamp":1765600000000}}""");
            Assert.False(done.Running); Assert.Equal("UNSTABLE", done.LastResult);

            Assert.True(Parse("""{"inQueue":true,"lastBuild":null}""").Queued);
            Assert.Null(Parse("{}").LastBuild);
        }

        [Fact]
        public async Task Status_asks_Jenkins_and_survives_a_failing_response()
        {
            var good = new Stub((_, _) => new(HttpStatusCode.OK) { Content = new StringContent("""{"inQueue":false,"lastBuild":{"number":3,"building":false,"result":"SUCCESS","timestamp":1}}""") });
            var status = await Runner(good).StatusAsync(CancellationToken.None);
            Assert.True(status.Configured); Assert.Equal("SUCCESS", status.LastResult);
            Assert.StartsWith("https://ci.example.test/job/meettomanageQA/api/json", good.Calls[0].Url);

            var bad = await Runner(new Stub((_, _) => new(HttpStatusCode.InternalServerError))).StatusAsync(CancellationToken.None);
            Assert.True(bad.Configured); Assert.False(bad.Running);
        }
    }
}
