namespace JobFunnel.Messaging;

/// <summary>
/// A message that can never be processed, such as one that cannot be read or that breaks a domain
/// rule: a <see cref="RetryingConsumer"/> dead-letters it at once instead of retrying it.
/// </summary>
public sealed class UndeliverableMessageException : Exception
{
    public UndeliverableMessageException()
    {
    }

    public UndeliverableMessageException(string message)
        : base(message)
    {
    }

    public UndeliverableMessageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
