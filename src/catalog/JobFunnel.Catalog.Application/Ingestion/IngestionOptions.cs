namespace JobFunnel.Catalog.Application.Ingestion;

/// <summary>
/// The limits on what the search agent submits, from the <c>Ingestion</c> section of the
/// configuration. The agent reads untrusted pages and e-mail, so what it can do is bounded
/// (ADR 0004).
/// </summary>
public sealed class IngestionOptions
{
    public const string Section = "Ingestion";

    /// <summary>
    /// The most postings one call of <c>submit_postings</c> carries.
    /// </summary>
    public int BatchLimit { get; set; } = 50;

    /// <summary>
    /// The most postings submitted in one UTC day, whether new or already known.
    /// </summary>
    public int DailyQuota { get; set; } = 500;
}
