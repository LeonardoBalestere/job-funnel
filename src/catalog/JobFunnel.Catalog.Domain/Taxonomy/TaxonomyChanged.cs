using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Domain.Taxonomy;

/// <summary>
/// A Term was created, given a Spelling, merged or given a Coverage: the Term as it now stands,
/// so Dashboard keeps its Term Coverage without asking Catalog. A Term merged into another is
/// announced once more, with <paramref name="MergedIntoTermId"/>, and then no longer exists.
/// </summary>
public sealed record TaxonomyChanged(
    Guid Id,
    TenantId TenantId,
    DateTimeOffset OccurredAt,
    string TermId,
    int TermVersion,
    string Name,
    string Category,
    Coverage Coverage,
    string? MergedIntoTermId = null);
