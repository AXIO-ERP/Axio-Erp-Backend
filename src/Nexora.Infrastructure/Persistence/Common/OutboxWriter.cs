using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging.Integration;
using Nexora.Domain.Common;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Common;

/// <summary>
/// Turns a domain event into an outbox row on the SAME context that is about to save the business change (design 15.4).
/// An event the catalog does not list is simply not published: it stays an in-process matter.
/// </summary>
public sealed class OutboxWriter(IntegrationEventCatalog catalog, IRequestContext request)
{
    /// <returns>true when a row was added (the event leaves the process), false when it stays in-process.</returns>
    internal bool TryEnqueue(DbContext context, IDomainEvent domainEvent)
    {
        var draft = catalog.TryCreateDraft(domainEvent);
        if (draft is null) return false;

        if (context.Model.FindEntityType(typeof(OutboxMessage)) is null)
            throw new InvalidOperationException(
                $"{context.GetType().Name} raised {domainEvent.GetType().Name}, which is published to the broker, but the context does not map OutboxMessage. " +
                "Call OutboxMessageMapping.Map(builder, ownsTable: false) in its OnModelCreating.");

        context.Set<OutboxMessage>().Add(OutboxMessage.From(draft, request.CorrelationId));
        return true;
    }
}
