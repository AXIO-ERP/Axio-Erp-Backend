namespace Nexora.Infrastructure.Messaging;

/// <summary>Names every part of the topology agrees on. Design 15.2: one topic exchange, one queue per consumer group.</summary>
public static class MessagingTopology
{
    /// <summary>Design 15.2: topic exchange <c>nexora.events</c>.</summary>
    public const string EventsExchange = "nexora.events";
}

/// <summary>
/// Bound from the "RabbitMq" section. Username and Password come from user-secrets or environment variables, NEVER from a file in Git
/// (the same rule as the SQL Server password and the JWT key).
/// </summary>
public sealed class RabbitMqOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string VirtualHost { get; set; } = "/";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>
    /// Design 15.3: retries after 5 s, 30 s, 2 min. NULL means "use the design's values". It is nullable because the .NET configuration
    /// binder APPENDS to an array that already has defaults, so an array default plus a config entry would silently become six items.
    /// </summary>
    public int[]? RetryIntervalsSeconds { get; set; }

    /// <summary>🟧 How long the dispatcher waits for the broker's confirmation before it calls the publish failed. A dead broker must be a failure, not a hang.</summary>
    public int PublishTimeoutSeconds { get; set; } = 10;

    public int[] EffectiveRetryIntervalsSeconds => RetryIntervalsSeconds is { Length: > 0 } ? RetryIntervalsSeconds : [5, 30, 120];

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
            throw new InvalidOperationException(
                "RabbitMq:Username and RabbitMq:Password are not configured. Run: dotnet user-secrets set \"RabbitMq:Username\" \"nexora\" " +
                "and dotnet user-secrets set \"RabbitMq:Password\" \"<the value from infrastructure/.env>\"");
        if (PublishTimeoutSeconds <= 0) throw new InvalidOperationException("RabbitMq:PublishTimeoutSeconds must be positive.");
        if (EffectiveRetryIntervalsSeconds.Any(s => s <= 0))
            throw new InvalidOperationException("RabbitMq:RetryIntervalsSeconds must contain positive numbers of seconds.");
    }
}
