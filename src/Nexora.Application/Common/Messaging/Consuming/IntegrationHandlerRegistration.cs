using System.Reflection;
using System.Text.RegularExpressions;

using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Messaging.Integration;

namespace Nexora.Application.Common.Messaging.Consuming;

/// <summary>The singleton list of subscriptions the Worker asks for at start-up ("which queues do I create and bind?").</summary>
public sealed class IntegrationSubscriptionRegistry
{
    private readonly List<IntegrationSubscription> _subscriptions = [];
    public IReadOnlyList<IntegrationSubscription> Subscriptions => _subscriptions;
    internal void Add(IntegrationSubscription subscription) => _subscriptions.Add(subscription);
}

public static class IntegrationHandlerRegistration
{
    private static readonly Regex NameShape = new("^[a-z][a-z0-9-]*$", RegexOptions.Compiled);
    private static readonly Regex PatternWord = new(@"^([a-z][a-z0-9]*|\*|#)$", RegexOptions.Compiled);

    /// <summary>Registers a handler under the name its attribute gives it, and remembers its subscription.</summary>
    public static IServiceCollection AddIntegrationEventHandler<THandler>(this IServiceCollection services)
        where THandler : class, IIntegrationEventHandler
    {
        var attribute = typeof(THandler).GetCustomAttribute<IntegrationConsumerAttribute>()
            ?? throw new InvalidOperationException($"{typeof(THandler).Name} needs an [IntegrationConsumer(\"name\", \"routing.key\")] attribute.");

        var registry = services.Select(d => d.ImplementationInstance).OfType<IntegrationSubscriptionRegistry>().FirstOrDefault();
        if (registry is null)
        {
            registry = new IntegrationSubscriptionRegistry();
            services.AddSingleton(registry);
        }

        registry.Add(new IntegrationSubscription(attribute.ConsumerName, attribute.RoutingKeys));
        services.AddKeyedScoped<IIntegrationEventHandler, THandler>(attribute.ConsumerName);
        return services;
    }

    /// <summary>
    /// Start-up check: a typo in a routing key must stop the Worker at boot, not be silently ignored for months.
    /// (A topic exchange drops a message nobody is bound for, without any error.)
    /// </summary>
    public static void Validate(IEnumerable<IntegrationSubscription> subscriptions, IntegrationEventCatalog catalog)
    {
        var list = subscriptions.ToList();

        var duplicate = list.GroupBy(s => s.ConsumerName).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"Consumer name '{duplicate.Key}' is used by two handlers. Each consumer group needs its own name (and queue).");

        foreach (var s in list)
        {
            if (!NameShape.IsMatch(s.ConsumerName))
                throw new InvalidOperationException($"Consumer name '{s.ConsumerName}' must be lower-case letters, digits and '-' (it becomes the queue name).");
            if (s.RoutingKeys.Count == 0)
                throw new InvalidOperationException($"Consumer '{s.ConsumerName}' subscribes to nothing.");

            foreach (var pattern in s.RoutingKeys)
            {
                if (!pattern.Split('.').All(w => PatternWord.IsMatch(w)))
                    throw new InvalidOperationException($"Consumer '{s.ConsumerName}': '{pattern}' is not a valid routing pattern.");
                if (!catalog.RoutingKeys.Any(k => TopicMatcher.IsMatch(pattern, k)))
                    throw new InvalidOperationException($"Consumer '{s.ConsumerName}': '{pattern}' matches no event in the catalog, so it would never receive anything.");
            }
        }
    }
}

/// <summary>RabbitMQ topic rules, so the start-up check agrees with the broker: <c>*</c> is exactly one word, <c>#</c> is zero or more.</summary>
public static class TopicMatcher
{
    public static bool IsMatch(string pattern, string routingKey) =>
        Match(pattern.Split('.'), 0, routingKey.Split('.'), 0);

    private static bool Match(string[] p, int pi, string[] k, int ki)
    {
        if (pi == p.Length) return ki == k.Length;
        if (p[pi] == "#")
        {
            for (var skip = ki; skip <= k.Length; skip++)
                if (Match(p, pi + 1, k, skip)) return true;
            return false;
        }
        if (ki == k.Length) return false;
        return (p[pi] == "*" || p[pi] == k[ki]) && Match(p, pi + 1, k, ki + 1);
    }
}