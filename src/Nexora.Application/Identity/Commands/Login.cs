using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;

namespace Nexora.Application.Identity.Commands;

[Auditable("User.LoggedIn")]
public sealed record LoginCommand(string Email, string Password) : ICommand<AuthResult>;

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(256).EmailAddress();
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);   // upper bound stops giant-payload hashing abuse
    }
}

public sealed class LoginCommandHandler(
    IUserRepository users,
    IPermissionChecker permissions,
    IEmployeeIdResolver employees,
    ITokenService tokens,
    IRefreshTokenRepository refreshTokens,
    IIdentityUnitOfWork uow,
    IAuditScope audit,
    IRequestContext request,
    AuthSettings settings,
    TimeProvider clock) : IRequestHandler<LoginCommand, AuthResult>
{
    public async Task<AuthResult> Handle(LoginCommand command, CancellationToken ct)
    {
        var check = await users.CheckCredentialsAsync(command.Email.Trim().ToLowerInvariant(), command.Password, ct);

        // One message for "no such user", "wrong password" and "deactivated": never tell an attacker which.
        if (check.Status == CredentialStatus.LockedOut)
            throw new UnauthorizedException("ACCOUNT_LOCKED", "Too many failed attempts. Try again later.");
        if (check.Status != CredentialStatus.Success)
            throw new UnauthorizedException("INVALID_CREDENTIALS", "Invalid email or password.");

        var account = check.Account!;
        var now = clock.GetUtcNow().UtcDateTime;

        var grantedPermissions = await permissions.GetPermissionsAsync(account.Id, ct);
        var employeeId = await employees.ResolveAsync(account.Id, ct);

        var access = tokens.CreateAccessToken(new AccessTokenRequest(account, employeeId));
        var secret = tokens.NewRefreshSecret();
        var refresh = RefreshToken.Issue(account.Id, secret.Hash, now, settings.RefreshTokenLifetime, request.IpAddress);

        refreshTokens.Add(refresh);
        audit.Record("User", account.Id.ToString(), actorId: account.Id);   // design 24.1: IP and user agent are stamped on every row
        await uow.SaveChangesAsync(ct);                                     // ONE commit: refresh token + audit row

        return new AuthResult(access.Token, access.ExpiresAtUtc, secret.Raw, refresh.ExpiresAtUtc,
            ProfileDto.From(account, grantedPermissions));
    }
}