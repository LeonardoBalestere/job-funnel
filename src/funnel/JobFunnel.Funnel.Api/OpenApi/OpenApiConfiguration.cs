namespace JobFunnel.Funnel.Api.OpenApi;

/// <summary>
/// The OpenAPI document of <c>/v1</c>: the contract the web app generates its types from
/// (ADR 0011). Served at <see cref="DocumentPath"/>, and published by the pipeline.
/// </summary>
internal static class OpenApiConfiguration
{
    public const string DocumentName = "v1";
    public const string DocumentPath = "/openapi/v1.json";

    public static IServiceCollection AddFunnelOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(DocumentName, options => options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "Job Funnel: Funnel API";
            document.Info.Version = DocumentName;
            document.Info.Description = "The owner's process for each job posting. An anonymous request reads the demonstration tenant.";
            return Task.CompletedTask;
        }));
}
