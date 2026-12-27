namespace JobFunnel.Catalog.Domain.Tenancy;

/// <summary>
/// The owner of a set of data: the real owner, or the demonstration data set (ADR 0008).
/// </summary>
public readonly record struct TenantId(Guid Value)
{
    /// <summary>
    /// The read-only tenant with fictitious data that anonymous visitors see.
    /// </summary>
    public static TenantId Demonstration { get; } = new(Guid.Parse("d3e0f1a2-5b6c-4d7e-8f90-a1b2c3d4e5f6"));

    public override string ToString() => Value.ToString();
}
