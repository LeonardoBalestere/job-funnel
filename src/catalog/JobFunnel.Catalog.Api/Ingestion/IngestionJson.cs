using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;

namespace JobFunnel.Catalog.Api.Ingestion;

/// <summary>
/// Where the MCP server answers, and how its tools read and write JSON: enums by name, as the API.
/// </summary>
internal static class IngestionJson
{
    public const string Path = "/mcp";

    public static JsonSerializerOptions Options { get; } = new(McpJsonUtilities.DefaultOptions)
    {
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.Strict,
    };
}
