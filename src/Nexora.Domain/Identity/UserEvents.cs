using Nexora.Domain.Common;

namespace Nexora.Domain.Identity.Events;

/// <summary>Design 5.1: UserCreated is an integration event candidate (consumed by HR from Week 8).</summary>
public sealed record UserCreated(Guid UserId, string Email) : DomainEvent;

/// <summary>Design 5.1: internal domain event.</summary>
public sealed record UserRoleChanged(Guid UserId, IReadOnlyCollection<int> RoleIds) : DomainEvent;