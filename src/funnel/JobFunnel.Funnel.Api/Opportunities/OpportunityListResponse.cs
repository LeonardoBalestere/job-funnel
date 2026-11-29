using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Api.Opportunities;

/// <summary>
/// The opportunities that match the request, and the count per status.
/// </summary>
internal sealed record OpportunityListResponse(IReadOnlyList<OpportunitySummary> Items, StatusCounts CountsByStatus)
{
    public static OpportunityListResponse From(OpportunityList list) =>
        new(list.Items, StatusCounts.From(list.CountsByStatus));
}

/// <summary>
/// How many opportunities are in each status.
/// </summary>
internal sealed record StatusCounts(int New, int ToApply, int Applied, int Interview, int Offer, int Accepted, int Discarded)
{
    public static StatusCounts From(IReadOnlyDictionary<OpportunityStatus, int> counts) => new(
        counts.GetValueOrDefault(OpportunityStatus.New),
        counts.GetValueOrDefault(OpportunityStatus.ToApply),
        counts.GetValueOrDefault(OpportunityStatus.Applied),
        counts.GetValueOrDefault(OpportunityStatus.Interview),
        counts.GetValueOrDefault(OpportunityStatus.Offer),
        counts.GetValueOrDefault(OpportunityStatus.Accepted),
        counts.GetValueOrDefault(OpportunityStatus.Discarded));
}
