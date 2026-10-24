using FluentValidation;
using MediatR;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;

namespace Nexora.Application.Identity.Commands;

/// <summary>The raw token comes from the httpOnly cookie, read by the controller. It is never logged (the logging behavior logs names only).</summary>
public sealed record RefreshCommand(string RefreshToken) : ICommand<AuthResult>;

public sealed class RefreshCommandValidator : AbstractValidator<RefreshCommand>
{
    public RefreshCommandValidator() => RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(200);
}

/// <summary>
/// Rotation with reuse detection (design 13.2). Every refresh token can be redeemed exactly once:
/// redeeming revokes it and issues its single successor. Presenting an already-rotated token means it leaked,
/// so the whole chain after it is revoked and the user must log in again.
/// </summary>
public sealed class RefreshCommandHandler(
    IRefreshTokenRepository refreshTokens,
    IUserRepository users,
    IPermissionChecker permissions,
    IEmployeeIdResolver employees,
    ITokenService tokens,
    IIdentityUnitOfWork uow,
    IRequestContext request,
    AuthSettings settings,
    TimeProvider clock) : IRequestHandler<RefreshCommand, AuthResult>
{
    private static UnauthorizedException Invalid() => new("REFRESH_TOKEN_INVALID", "The session is no longer valid. Please sign in again.");

    public async Task<AuthResult> Handle(RefreshCommand command, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        var stored = await refreshTokens.GetByHashAsync(tokens.HashRefreshSecret(command.RefreshToken), ct) ?? throw Invalid();

        switch (stored.Evaluate(now, settings.RefreshReuseGrace))
        {
            case RefreshTokenState.Active:
                break;

            case RefreshTokenState.ReuseDetected:
                // A rotated token came back after the grace window: assume theft. Kill everything issued after it.
                var candidates = await refreshTokens.GetChainCandidatesAsync(stored.UserId, stored.CreatedAtUtc, ct);
                RefreshTokenChain.RevokeDescendants(stored, id => candidates.FirstOrDefault(t => t.Id == id), now);
                await uow.SaveChangesAsync(ct);                     // commit the revocation BEFORE we answer 401
                throw new UnauthorizedException("REFRESH_TOKEN_REUSED", "The session is no longer valid. Please sign in again.");

            default:                                                // Expired, Revoked, RotatedWithinGrace: reject, change nothing
                throw Invalid();
        }

        var account = await users.GetActiveAccountAsync(stored.UserId, ct);
        if (account is null)                                        // user deactivated since the last refresh
        {
            stored.Revoke(now);
            await uow.SaveChangesAsync(ct);
            throw Invalid();
        }

        var secret = tokens.NewRefreshSecret();
        var next = stored.RotateTo(secret.Hash, now, settings.RefreshTokenLifetime, request.IpAddress);
        refreshTokens.Add(next);

        var access = tokens.CreateAccessToken(new AccessTokenRequest(account, await employees.ResolveAsync(account.Id, ct)));
        var granted = await permissions.GetPermissionsAsync(account.Id, ct);

        try
        {
            await uow.SaveChangesAsync(ct);                         // revoke old + insert new: ONE transaction
        }
        catch (ConcurrencyConflictException)
        {
            // RevokedAtUtc is a concurrency token: if two requests redeem the same token at the same instant, exactly one UPDATE
            // matches the row. The loser lands here. That is a *race*, not an attack, so it becomes a plain 401, not a 500 and not a chain revocation.
            throw Invalid();
        }

        return new AuthResult(access.Token, access.ExpiresAtUtc, secret.Raw, next.ExpiresAtUtc, ProfileDto.From(account, granted));
    }
}