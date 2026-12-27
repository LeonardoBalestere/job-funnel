using System.Net;
using System.Text;

namespace JobFunnel.Reminders.UnitTests;

/// <summary>
/// The user pool's token endpoint and Funnel's two calls, as the function sees them.
/// </summary>
internal static class StandIns
{
    internal sealed record Recorded(HttpMethod Method, Uri Uri, string? Authorization, string? Body, string? TraceParent);

    /// <summary>The user pool's token endpoint and Funnel's two calls.</summary>
    internal sealed class StandIn : HttpMessageHandler
    {
        public List<Recorded> Requests { get; } = [];

        public IReadOnlyList<string> Items { get; set; } = [];

        public int Discarded { get; set; }

        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

        public HttpStatusCode FunnelStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Recorded(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization?.ToString(),
                body,
                request.Headers.TryGetValues("traceparent", out var values) ? values.Single() : null));
            var (status, json) = request.RequestUri!.AbsolutePath switch
            {
                "/oauth2/token" => (TokenStatus, """{"access_token":"the-token","token_type":"Bearer","expires_in":3600}"""),
                "/v1/deadlines" => (FunnelStatus, $$"""{"discarded":{{Discarded}}}"""),
                "/v1/opportunities" => (FunnelStatus, "{\"items\":[" + string.Join(',', Items) + "],\"countsByStatus\":{}}"),
                _ => (HttpStatusCode.NotFound, "{}"),
            };
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

}
