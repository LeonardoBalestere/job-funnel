namespace JobFunnel.Catalog.Infrastructure.Messaging;

/// <summary>
/// Where the broker is and as whom Funnel connects to it: the <c>RabbitMq</c> section of the
/// configuration. Without a <see cref="Host"/>, Catalog publishes nothing and its events wait in
/// the outbox.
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
}
