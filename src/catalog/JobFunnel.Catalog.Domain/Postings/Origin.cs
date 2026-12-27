namespace JobFunnel.Catalog.Domain.Postings;

/// <summary>
/// The way a Job Posting entered the system.
/// </summary>
public enum Origin
{
    AutomatedSearch,
    EmailAlert,
    Manual,
}
