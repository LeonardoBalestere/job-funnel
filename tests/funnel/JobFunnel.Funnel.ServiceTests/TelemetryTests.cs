using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.TestHost;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace JobFunnel.Funnel.ServiceTests;

public class TelemetryTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request_to_the_API_is_traced_with_its_SQL_Server_calls_as_child_spans()
    {
        var spans = new SpanRecorder();
        var trace = ActivityTraceId.CreateRandom();

        using var _ = await SendAsync(spans, "/v1/opportunities", trace);

        var request = await spans.WaitForAsync(s => s.TraceId == trace && s.Kind == ActivityKind.Server);
        request.GetTagItem("url.path").ShouldBe("/v1/opportunities");
        var queries = await spans.WaitForAsync(s => s.TraceId == trace && s.ParentSpanId == request.SpanId && s.Kind == ActivityKind.Client);
        queries.GetTagItem("db.system.name").ShouldBe("microsoft.sql_server");
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/ready")]
    [InlineData("/openapi/v1.json")]
    public async Task Health_checks_and_the_OpenAPI_document_are_not_traced(string path)
    {
        var spans = new SpanRecorder();
        var trace = ActivityTraceId.CreateRandom();
        var untraced = ActivityTraceId.CreateRandom();

        using (await SendAsync(spans, path, untraced))
        {
        }

        // A traced request after it, so the wait has something to end on.
        using (await SendAsync(spans, "/v1/opportunities", trace))
        {
        }

        await spans.WaitForAsync(s => s.TraceId == trace && s.Kind == ActivityKind.Server);
        spans.Recorded.ShouldNotContain(s => s.TraceId == untraced);
    }

    private async Task<HttpResponseMessage> SendAsync(SpanRecorder spans, string path, ActivityTraceId trace)
    {
#pragma warning disable CA2000 // A derived factory is disposed with the one it derives from.
        var client = service.Factory
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(spans))))
            .CreateClient();
#pragma warning restore CA2000
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        // A sampled parent the test chose, so the spans of this request are told apart from others'.
        request.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");
        var response = await client.SendAsync(request, Cancellation);
        response.EnsureSuccessStatusCode();
        return response;
    }

    // Spans are ended on the server's threads, possibly after the client has its response, and the
    // activity sources are shared with every test running at the same time.
    private sealed class SpanRecorder : BaseProcessor<Activity>
    {
        private readonly ConcurrentQueue<Activity> _recorded = new();

        public IReadOnlyCollection<Activity> Recorded => _recorded;

        public override void OnEnd(Activity data)
        {
            if (data.Recorded)
            {
                _recorded.Enqueue(data);
            }
        }

        public async Task<Activity> WaitForAsync(Func<Activity, bool> match)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (true)
            {
                var found = _recorded.FirstOrDefault(match);
                if (found is not null)
                {
                    return found;
                }

                await Task.Delay(50, timeout.Token);
            }
        }
    }
}
