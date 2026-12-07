using System.Text.Json;
using System.Text.RegularExpressions;
using Nexora.Domain.Common;

namespace Nexora.Application.Common.Messaging.Integration;

/// <summary>
/// The ONE shape every integration event travels in (design 22.2 envelope). 🟧 one wire type, not one class per event:
/// the broker, the outbox and the consumers never need to change when a new event is added.
/// <c>EventId</c> is the outbox row id, so a redelivered message keeps the same id (that is the idempotency key).
/// <c>RoutingKey</c> doubles as the design's "eventType" (🟧): <c>purchasing.pr.approved</c>.
/// </summary>
public sealed record IntegrationEventMessage(
    Guid EventId,
    string RoutingKey,
    DateTime OccurredAtUtc,
    Guid? CorrelationId,
    string PayloadJson);

/// <summary>"This domain event becomes that integration event." One line per published event, in <see cref="IntegrationEventDefinitions"/>.</summary>
public sealed record IntegrationEventDefinition(string RoutingKey, Type DomainEventType, Func<IDomainEvent, object> ToPayload)
{
    public static IntegrationEventDefinition Of<TDomainEvent, TPayload>(string routingKey, Func<TDomainEvent, TPayload> toPayload)
        where TDomainEvent : IDomainEvent where TPayload : notnull =>
        new(routingKey, typeof(TDomainEvent), e => toPayload((TDomainEvent)e));
}

/// <summary>What the pipeline gets back for a domain event that must reach the broker.</summary>
public sealed record OutboxDraft(Guid EventId, string RoutingKey, DateTime OccurredAtUtc, string PayloadJson);

/// <summary>
/// The list of domain events that leave the process, and how they are named on the wire (design 15.1: <c>module.aggregate.fact</c>).
/// A domain event that is NOT in the catalog stays in-process, which is the safe default: nothing reaches the broker by accident.
/// </summary>
public sealed class IntegrationEventCatalog
{
    // module.aggregate.fact, lower-case letters and digits. Two segments are allowed for module-level facts (system.ping style).
    private static readonly Regex KeyShape = new(@"^[a-z][a-z0-9]*(\.[a-z][a-z0-9]*){1,2}$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<Type, IntegrationEventDefinition> _byDomainType;
    private readonly Dictionary<string, IntegrationEventDefinition> _byKey;

    public IntegrationEventCatalog(IEnumerable<IntegrationEventDefinition> definitions)
    {
        var list = definitions.ToList();
        foreach (var d in list)
            if (!KeyShape.IsMatch(d.RoutingKey))
                throw new ArgumentException($"Routing key '{d.RoutingKey}' must look like 'module.aggregate.fact' (lower case).", nameof(definitions));

        var duplicateKey = list.GroupBy(d => d.RoutingKey).FirstOrDefault(g => g.Count() > 1);
        if (duplicateKey is not null) throw new ArgumentException($"Routing key '{duplicateKey.Key}' is defined twice.", nameof(definitions));

        var duplicateType = list.GroupBy(d => d.DomainEventType).FirstOrDefault(g => g.Count() > 1);
        if (duplicateType is not null) throw new ArgumentException($"Domain event '{duplicateType.Key.Name}' is mapped twice.", nameof(definitions));

        _byDomainType = list.ToDictionary(d => d.DomainEventType);
        _byKey = list.ToDictionary(d => d.RoutingKey);
    }

    public IReadOnlyCollection<string> RoutingKeys => _byKey.Keys;
    public bool IsKnown(string routingKey) => _byKey.ContainsKey(routingKey);

    /// <summary>Returns the outbox draft for a domain event, or null when the event is in-process only.</summary>
    public OutboxDraft? TryCreateDraft(IDomainEvent domainEvent)
    {
        if (!_byDomainType.TryGetValue(domainEvent.GetType(), out var def)) return null;
        // The domain event's own EventId becomes the outbox row id: one fact, one id, from creation to consumer.
        return new OutboxDraft(domainEvent.EventId, def.RoutingKey, domainEvent.OccurredAtUtc, JsonSerializer.Serialize(def.ToPayload(domainEvent), Json));
    }
}
