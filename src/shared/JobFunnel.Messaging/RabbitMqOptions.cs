namespace JobFunnel.Messaging;

/// <summary>
/// Where the broker is and as whom a service connects to it: the <c>RabbitMq</c> section of the
/// configuration. Without a <see cref="Host"/>, the service publishes nothing and its events wait
/// in its outbox.
/// </summary>
public sealed class RabbitMqOptions
{
    public const string Section = "RabbitMq";

    public string Host { get; set; } = "";

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "/";

    public string UserName { get; set; } = "";

    public string Password { get; set; } = "";

    /// <summary>
    /// How long the publisher waits before it looks at the outbox again, once it found it empty.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long a consumer's failed message waits before each retry; empty for the consumer's own.
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; set; } = [];

    /// <summary>
    /// How often a consumer counts its dead letters, for the alert.
    /// </summary>
    public TimeSpan DeadLetterCountInterval { get; set; } = TimeSpan.FromSeconds(30);
}
