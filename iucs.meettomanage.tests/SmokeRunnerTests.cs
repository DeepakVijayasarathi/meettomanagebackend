using System.Net;
using iucs.meettomanage.api.Saas;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class SmokeRunnerTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "smoke-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

        private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
        {
            public List<string> Calls { get; } = [];
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Calls.Add(request.Method + " " + request.RequestUri);
                return Task.FromResult(reply(request));
            }
        }

        private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
        }

        private static IConfiguration Config(string? api = "https://api.example.test", string? web = "https://web.example.test") =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Api:BaseUrl"] = api, ["Frontend:BaseUrl"] = web }).Build();

        private static HttpResponseMessage Healthy(HttpRequestMessage r)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/health") return new(HttpStatusCode.OK);
            if (path.StartsWith("/api/") || path.StartsWith("/t/")) return new(HttpStatusCode.Unauthorized);
            return new(HttpStatusCode.OK) { Content = new StringContent("<html><div id=\"root\"></div></html>") };
        }

        [Fact]
        public async Task Healthy_site_records_an_all_passing_smoke_run_that_the_monitor_can_read()
        {
            var store = new TestRunStore(_dir);
            var run = await new SmokeRunner(new Factory(new Stub(Healthy)), Config(), store).RunAsync(CancellationToken.None);

            Assert.Equal(0, run.Totals.Failed);
            Assert.Equal(SmokeRunner.ProtectedPaths.Length + 1 + SmokeRunner.PublicPaths.Length + 1, run.Totals.Total);
            Assert.All(run.Suites, s => { Assert.Equal("smoke", s.Level); Assert.Equal("e2e", s.Area); Assert.Equal(s.Total, s.Cases!.Count); });
            var summary = Assert.Single(store.List());
            Assert.Equal(run.Totals.Total, summary.Levels["smoke"].Total);
        }

        [Fact]
        public async Task A_broken_page_and_an_unprotected_endpoint_are_reported_as_failures_with_reasons()
        {
            var handler = new Stub(r => r.RequestUri!.AbsolutePath switch
            {
                "/pricing" => new(HttpStatusCode.InternalServerError),
                "/t/test/api/users" => new(HttpStatusCode.OK),
                "/store" => new(HttpStatusCode.OK) { Content = new StringContent("<html>blank</html>") },
                _ => Healthy(r),
            });
            var run = await new SmokeRunner(new Factory(handler), Config(), new TestRunStore(_dir)).RunAsync(CancellationToken.None);

            Assert.Equal(3, run.Totals.Failed);
            var failures = run.Suites.SelectMany(s => s.Failures).ToList();
            Assert.Contains(failures, f => f.Name.Contains("/pricing") && f.Message!.Contains("500"));
            Assert.Contains(failures, f => f.Name.Contains("/t/test/api/users") && f.Message!.Contains("returned 200"));
            Assert.Contains(failures, f => f.Name.Contains("/store") && f.Message!.Contains("missing"));
        }

        [Fact]
        public async Task An_unreachable_site_fails_the_check_instead_of_throwing()
        {
            var handler = new Stub(_ => throw new HttpRequestException("connection refused"));
            var run = await new SmokeRunner(new Factory(handler), Config(), new TestRunStore(_dir)).RunAsync(CancellationToken.None);

            Assert.Equal(run.Totals.Total, run.Totals.Failed);
            Assert.All(run.Suites.SelectMany(s => s.Failures), f => Assert.Contains("connection refused", f.Message));
        }

        [Fact]
        public async Task Only_get_requests_are_ever_sent_and_missing_base_urls_are_skipped()
        {
            var handler = new Stub(Healthy);
            var run = await new SmokeRunner(new Factory(handler), Config(api: "", web: ""), new TestRunStore(_dir)).RunAsync(CancellationToken.None);

            Assert.Empty(handler.Calls);
            Assert.Equal(2, run.Totals.Skipped);
            Assert.Equal(0, run.Totals.Failed);

            var live = new Stub(Healthy);
            await new SmokeRunner(new Factory(live), Config(), new TestRunStore(_dir)).RunAsync(CancellationToken.None);
            Assert.All(live.Calls, c => Assert.StartsWith("GET ", c));
        }
    }
}
