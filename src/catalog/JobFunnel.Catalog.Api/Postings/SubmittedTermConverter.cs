using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using JobFunnel.Catalog.Domain.Taxonomy;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace JobFunnel.Catalog.Api.Postings;

/// <summary>
/// Reads a posting's term from the REST API either as <c>{ spelling, requirementLevel }</c> or, as
/// the web app sent it before the Taxonomy, as a bare string, which is <see cref="RequirementLevel.Mentioned"/>.
/// The OpenAPI document shows only the object form; the bare string is kept so a page already open,
/// or a front not yet updated, keeps registering postings.
/// </summary>
internal sealed class SubmittedTermConverter : JsonConverter<SubmittedTerm>
{
    public override SubmittedTerm? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new SubmittedTerm { Spelling = reader.GetString() ?? "" };
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("A term is an object with a spelling, or a string.");
        }

        var term = JsonNode.Parse(ref reader)!.AsObject();
        string? spelling = null;
        RequirementLevel? level = null;
        foreach (var (name, value) in term)
        {
            if (string.Equals(name, "spelling", StringComparison.OrdinalIgnoreCase))
            {
                spelling = value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : throw new JsonException("A term's spelling is a string.");
            }
            else if (string.Equals(name, "requirementLevel", StringComparison.OrdinalIgnoreCase) && value is not null)
            {
                level = value.GetValueKind() == JsonValueKind.String && Enum.TryParse<RequirementLevel>(value.GetValue<string>(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                    ? parsed
                    : throw new JsonException("A term's requirementLevel is Required, NiceToHave or Mentioned.");
            }
        }

        return new SubmittedTerm { Spelling = spelling ?? throw new JsonException("A term has a spelling."), RequirementLevel = level };
    }

    public override void Write(Utf8JsonWriter writer, SubmittedTerm value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStartObject();
        writer.WriteString("spelling", value.Spelling);
        if (value.RequirementLevel is { } level)
        {
            writer.WriteString("requirementLevel", level.ToString());
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Describes the request's terms, whose items the converter hides from the schema generator,
    /// in their object form.
    /// </summary>
    public static Task DescribeAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        if (context.JsonTypeInfo.Type != typeof(RegisterJobPostingRequest) || schema.Properties is null || !schema.Properties.TryGetValue("terms", out var found) || found is not OpenApiSchema terms)
        {
            return Task.CompletedTask;
        }

        terms.Items = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "A term as the posting states it.",
            Required = new HashSet<string> { "spelling" },
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["spelling"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "As written in the posting, such as \".NET Core\" or \"dotnet core\"." },
                ["requirementLevel"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String | JsonSchemaType.Null,
                    Description = "Required, NiceToHave or Mentioned; Mentioned when left out.",
                    Enum = [JsonValue.Create("Required"), JsonValue.Create("NiceToHave"), JsonValue.Create("Mentioned")],
                },
            },
        };
        return Task.CompletedTask;
    }
}
