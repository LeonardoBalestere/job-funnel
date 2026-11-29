namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// How a Job Posting entered the system.
/// </summary>
public enum Origin
{
    AutomatedSearch,
    EmailAlert,
    Manual,
}
