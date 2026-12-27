using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Import.UnitTests;

/// <summary>
/// Catalog's registration and Funnel's opportunities as far as the import uses them, in memory:
/// a registered posting gets its Opportunity, as its origin decides, on the next list.
/// </summary>
internal sealed class FakeJobFunnel : HttpMessageHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly List<(string PostingId, string Origin)> _cataloged = [];

    public Dictionary<string, Opportunity> Opportunities { get; } = new(StringComparer.Ordinal);

    public List<string> Writes { get; } = [];

    /// <summary>
    /// Whether Funnel creates the Opportunity of a registered posting; false stands for a broker
    /// that is down.
    /// </summary>
    public bool Consuming { get; set; } = true;

    /// <summary>
    /// The status every request is refused with, such as 401 for an expired token.
    /// </summary>
    public HttpStatusCode? Refusing { get; set; }

    internal sealed class Opportunity
    {
        public Guid Id { get; } = Guid.NewGuid();

        public required string Status { get; set; }

        public string? DiscardReason { get; set; }

        public int Version { get; set; } = 1;

        public string Notes { get; set; } = "";
    }

    public Opportunity Seed(string postingId, string status, string? discardReason = null, string notes = "") =>
        Opportunities[postingId] = new Opportunity { Status = status, DiscardReason = discardReason, Notes = notes };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Refusing is { } refusal)
        {
            return new HttpResponseMessage(refusal);
        }

        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? null : await request.Content.ReadFromJsonAsync<JsonObject>(Json, cancellationToken);
        if (request.Method == HttpMethod.Get && path == "/v1/opportunities")
        {
            foreach (var (postingId, origin) in _cataloged.Where(c => Consuming && !Opportunities.ContainsKey(c.PostingId)))
            {
                Seed(postingId, origin == "Manual" ? "ToApply" : "New");
            }

            return Reply(new
            {
                items = Opportunities.Select(o => new { id = o.Value.Id, postingId = o.Key, status = o.Value.Status, discardReason = o.Value.DiscardReason, version = o.Value.Version }),
            });
        }

        if (request.Method == HttpMethod.Post && path == "/v1/postings")
        {
            var postingId = JobFunnel.Catalog.Domain.Postings.NormalizedLink.Of(new Uri(body!["url"]!.GetValue<string>())).PostingId;
            _cataloged.Add((postingId, body["origin"]!.GetValue<string>()));
            Writes.Add($"register {postingId}");
            return Reply(new { postingId }, HttpStatusCode.Created);
        }

        var opportunity = Opportunities.Values.Single(o => path.StartsWith($"/v1/opportunities/{o.Id}/", StringComparison.Ordinal));
        if (request.Method == HttpMethod.Get && path.EndsWith("/notes", StringComparison.Ordinal))
        {
            return Reply(new { notes = opportunity.Notes });
        }

        if (request.Method == HttpMethod.Put && path.EndsWith("/notes", StringComparison.Ordinal))
        {
            opportunity.Notes = body!["notes"]!.GetValue<string>();
            Writes.Add("notes");
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (body!["version"]!.GetValue<int>() != opportunity.Version)
        {
            return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("changed meanwhile") };
        }

        opportunity.Status = body["status"]!.GetValue<string>();
        opportunity.DiscardReason = body["discardReason"]?.GetValue<string>();
        opportunity.Version++;
        Writes.Add($"status {opportunity.Status}");
        return Reply(new { });
    }

    private static HttpResponseMessage Reply(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(value, options: Json) };
}
