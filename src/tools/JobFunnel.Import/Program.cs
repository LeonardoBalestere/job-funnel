using System.Net.Http.Headers;
using System.Text.Json;
using JobFunnel.Import;

// dotnet run --project src/tools/JobFunnel.Import -- <file.json> https://<api host> [--dry-run]
// The owner's access token comes from JOB_FUNNEL_TOKEN, never from the command line.
if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--dry-run")
    || !Uri.TryCreate(args[1], UriKind.Absolute, out var api) || api.Scheme != Uri.UriSchemeHttps)
{
    await Console.Error.WriteLineAsync("Usage: JobFunnel.Import <file.json> https://<api host> [--dry-run], with the owner's access token in JOB_FUNNEL_TOKEN.");
    return 2;
}

var token = Environment.GetEnvironmentVariable("JOB_FUNNEL_TOKEN");
if (string.IsNullOrWhiteSpace(token))
{
    await Console.Error.WriteLineAsync("JOB_FUNNEL_TOKEN is not set: read it with `read -rs JOB_FUNNEL_TOKEN && export JOB_FUNNEL_TOKEN`.");
    return 2;
}

var dryRun = args.Length == 3;
IReadOnlyList<ImportedPosting> postings;
try
{
    await using var file = File.OpenRead(args[0]);
    postings = await JsonSerializer.DeserializeAsync<List<ImportedPosting>>(file, ImportedPosting.JsonOptions) ?? [];
}
catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
{
    await Console.Error.WriteLineAsync($"Cannot read {args[0]}: {exception.Message}");
    return 2;
}

using var http = new HttpClient { BaseAddress = api, Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
var outcomes = await new Importer(new JobFunnelApi(http), TimeProvider.System).RunAsync(postings, dryRun, CancellationToken.None);

foreach (var outcome in outcomes)
{
    var what = outcome.Problem is { } problem ? $"skipped: {problem}" : outcome.Done.Count == 0 ? "nothing to change" : string.Join("; ", outcome.Done);
    Console.WriteLine($"{outcome.Line,4} {outcome.PostingId ?? "-",-16} {outcome.Title}: {what}");
}

var skipped = outcomes.Count(o => o.Problem is not null);
Console.WriteLine($"{(dryRun ? "Dry run: " : "")}{outcomes.Count} postings, {skipped} skipped, {outcomes.Count(o => o.Problem is null && o.Done.Count == 0)} unchanged.");
return skipped == 0 ? 0 : 1;
