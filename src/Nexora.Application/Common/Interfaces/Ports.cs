using MediatR;

using Nexora.Domain.Common;

namespace Nexora.Application.Common.Interfaces;

/// <summary>Commits everything a handler changed in one transaction.</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Raises a domain event to in-process handlers (before commit, so they join the same transaction).</summary>
public interface IDomainEventDispatcher
{
    Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken);
}

/// <summary>Bridge so Domain (which has no MediatR) can still use MediatR notifications.</summary>
public sealed record DomainEventNotification<TEvent>(TEvent DomainEvent) : INotification
    where TEvent : IDomainEvent;