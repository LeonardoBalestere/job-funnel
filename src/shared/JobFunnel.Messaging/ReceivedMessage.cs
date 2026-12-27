using System.Text;
using RabbitMQ.Client;

namespace JobFunnel.Messaging;

/// <summary>
/// A message a <see cref="RetryingConsumer"/> hands to its service, with how many times it was
/// tried before.
/// </summary>
public sealed class ReceivedMessage(IReadOnlyBasicProperties properties, ReadOnlyMemory<byte> body, int previousAttempts)
{
    public IReadOnlyBasicProperties Properties { get; } = properties;

    public ReadOnlyMemory<byte> Body { get; } = body;

    /// <summary>
    /// How many times the message failed before this delivery: 0 on its first.
    /// </summary>
    public int PreviousAttempts { get; } = previousAttempts;

    public string? MessageId => Properties.MessageId;

    /// <summary>
    /// A header written as text, as the publishers write theirs.
    /// </summary>
    public string? Header(string name) =>
        Properties.Headers?.TryGetValue(name, out var value) == true && value is byte[] bytes
            ? Encoding.UTF8.GetString(bytes)
            : null;
}
