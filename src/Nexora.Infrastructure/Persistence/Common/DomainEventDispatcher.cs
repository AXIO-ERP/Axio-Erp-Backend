using MediatR;

using Nexora.Application.Common.Interfaces;
using Nexora.Domain.Common;

namespace Nexora.Infrastructure.Persistence.Common;

internal sealed class DomainEventDispatcher(IPublisher publisher) : IDomainEventDispatcher
{
    public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        // Wrap in DomainEventNotification<TEvent> so MediatR handlers can subscribe to it.
        var notificationType = typeof(DomainEventNotification<>).MakeGenericType(domainEvent.GetType());
        var notification = Activator.CreateInstance(notificationType, domainEvent)!;
        return publisher.Publish(notification, cancellationToken);
    }
}