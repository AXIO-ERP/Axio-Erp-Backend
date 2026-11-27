using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Identity.Abstractions;

namespace Nexora.Application.Identity.Commands;

/// <summary>Idempotent: an unknown, expired or already revoked token is not an error. The goal "this session is gone" is reached either way.</summary>
[Auditable("User.LoggedOut")]
public sealed record LogoutCommand(string? RefreshToken) : ICommand;

public sealed class LogoutCommandHandler(
    IRefreshTokenRepository refreshTokens, ITokenService tokens, IIdentityUnitOfWork uow, IAuditScope audit, TimeProvider clock)
    : IRequestHandler<LogoutCommand>
{
    public async Task Handle(LogoutCommand command, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken)) return;

        var stored = await refreshTokens.GetByHashAsync(tokens.HashRefreshSecret(command.RefreshToken), ct);
        if (stored is null || stored.RevokedAtUtc is not null) return;

        stored.Revoke(clock.GetUtcNow().UtcDateTime);
        audit.Record("User", stored.UserId.ToString(), actorId: stored.UserId);
        await uow.SaveChangesAsync(ct);
    }
}

/// <summary>"Sign out everywhere": revokes every active refresh token of the caller.</summary>
[Auditable("User.LoggedOutEverywhere")]
public sealed record LogoutAllCommand : ICommand;

public sealed class LogoutAllCommandHandler(
    ICurrentUserService currentUser, IRefreshTokenRepository refreshTokens, IIdentityUnitOfWork uow, IAuditScope audit, TimeProvider clock)
    : IRequestHandler<LogoutAllCommand>
{
    public async Task Handle(LogoutAllCommand command, CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new UnauthorizedException("UNAUTHORIZED", "Authentication is required.");
        var now = clock.GetUtcNow().UtcDateTime;

        foreach (var token in await refreshTokens.GetActiveForUserAsync(userId, now, ct))
            token.Revoke(now);

        audit.Record("User", userId.ToString());
        await uow.SaveChangesAsync(ct);
    }
}