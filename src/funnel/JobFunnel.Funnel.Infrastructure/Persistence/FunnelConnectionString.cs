namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// The connection string of Funnel's database, from the <c>ConnectionStrings:Funnel</c> setting.
/// </summary>
public sealed record FunnelConnectionString(string Value);
