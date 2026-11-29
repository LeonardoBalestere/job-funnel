using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// Which of the tenant's opportunities to list, and in what order. Empty filters match everything.
/// </summary>
public sealed record OpportunityListQuery
{
    public IReadOnlyCollection<OpportunityStatus> Statuses { get; init; } = [];

    public IReadOnlyCollection<WorkMode> WorkModes { get; init; } = [];

    /// <summary>
    /// Matched against the title, company, location and terms, ignoring case.
    /// </summary>
    public string? Search { get; init; }

    public OpportunitySort Sort { get; init; } = OpportunitySort.Recent;
}

public enum OpportunitySort
{
    /// <summary>
    /// The most recent to enter the funnel first.
    /// </summary>
    Recent,

    /// <summary>
    /// The highest fit score first; opportunities without one last.
    /// </summary>
    Fit,
}
