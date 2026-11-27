using MediatR;

namespace Nexora.Application.Common.Messaging;

/// <summary>A request that changes state. Pipeline behaviors such as Audit target only these.</summary>
public interface ICommand<out TResponse> : IRequest<TResponse> { }

/// <summary>A command with nothing to return (Week 2 addition). The handler implements IRequestHandler&lt;TCommand&gt;.</summary>
public interface ICommand : IRequest { }

/// <summary>A request that only reads.</summary>
public interface IQuery<out TResponse> : IRequest<TResponse> { }
