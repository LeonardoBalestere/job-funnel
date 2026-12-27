using System.Diagnostics.Metrics;
using JobFunnel.Catalog.Application.Ingestion;

namespace JobFunnel.Catalog.Api.Ingestion;

/// <summary>
/// What the search agent delivers, for the alert on a day without ingestion (ADR 0004,
/// deploy/README.md, Alerts): each accepted batch, and each of its postings by result.
/// </summary>
internal static class IngestionMetrics
{
    public const string MeterName = "JobFunnel.Catalog.Ingestion";

    public const string BatchesName = "job_funnel_ingestion_batches";

    public const string PostingsName = "job_funnel_ingested_postings";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Batches = Meter.CreateCounter<long>(
        BatchesName, unit: "{batch}", description: "Batches of postings the search agent submitted and Catalog accepted");

    private static readonly Counter<long> Postings = Meter.CreateCounter<long>(
        PostingsName, unit: "{posting}", description: "Postings the search agent submitted, by what became of them");

    public static void Record(IReadOnlyList<SubmissionOutcome> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        Batches.Add(1);
        foreach (var group in outcomes.GroupBy(outcome => outcome.Result))
        {
            Postings.Add(group.Count(), new KeyValuePair<string, object?>("result", group.Key.ToString()));
        }
    }
}
