namespace JobFunnel.Reminders;

/// <summary>
/// What the function is told by its environment, which Terraform sets (infra/base/reminders.tf).
/// </summary>
internal sealed record ReminderConfiguration
{
    /// <summary>Funnel's public API, such as https://api.example.com.</summary>
    public required Uri FunnelApi { get; init; }

    /// <summary>The user pool's token endpoint, https://&lt;domain&gt;/oauth2/token.</summary>
    public required Uri TokenEndpoint { get; init; }

    public required string ClientId { get; init; }

    /// <summary>The Parameter Store name of the client's secret, which is read at run time.</summary>
    public required string ClientSecretParameter { get; init; }

    public required string Scope { get; init; }

    public required string Sender { get; init; }

    public required string Recipient { get; init; }

    /// <summary>The board, which each Opportunity in the email links to.</summary>
    public required Uri Board { get; init; }

    /// <summary><c>en</c> or <c>pt</c>: the owner's language.</summary>
    public required string Language { get; init; }

    public static ReminderConfiguration FromEnvironment(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        string Required(string name) =>
            read(name) is { Length: > 0 } value ? value : throw new InvalidOperationException($"The environment variable {name} is not set.");

        return new ReminderConfiguration
        {
            FunnelApi = new Uri(Required("FUNNEL_API_URL")),
            TokenEndpoint = new Uri(Required("TOKEN_ENDPOINT")),
            ClientId = Required("CLIENT_ID"),
            ClientSecretParameter = Required("CLIENT_SECRET_PARAMETER"),
            Scope = Required("SCOPE"),
            Sender = Required("SENDER"),
            Recipient = Required("RECIPIENT"),
            Board = new Uri(Required("BOARD_URL")),
            Language = read("LANGUAGE") is "pt" ? "pt" : "en",
        };
    }
}
