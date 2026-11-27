using System.Reflection;

using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Security;
using Nexora.Application.Identity.Abstractions;

namespace Nexora.Application.Common.Behaviors;

public sealed class AuthorizationBehavior<TRequest, TResponse>(ICurrentUserService currentUser, IPermissionChecker permissions)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    private static readonly string? Required = typeof(TRequest).GetCustomAttribute<RequiresPermissionAttribute>()?.Permission;

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (Required is null) return await next();

        var userId = currentUser.UserId ?? throw new UnauthorizedException("UNAUTHORIZED", "Authentication is required.");

        if (!await permissions.HasPermissionAsync(userId, Required, ct))
            throw new ForbiddenException($"Missing permission '{Required}'.");

        return await next();
    }
}