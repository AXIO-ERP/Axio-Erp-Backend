using FluentValidation;
using FluentValidation.Results;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Common;
using Nexora.Domain.Identity;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Identity.Commands;

// ─────────────────────────────────────────────── Create ──────────────────────────────────────────────────
[RequiresPermission(P.Identity.UserCreate)]
[Auditable("User.Created")]
public sealed record CreateUserCommand(string Email, string FullName, string Password, IReadOnlyList<int> RoleIds, IReadOnlyList<string>? Scopes)
    : ICommand<UserDto>;

public sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(256).EmailAddress();
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);       // the policy itself belongs to Identity
        RuleFor(x => x.RoleIds).NotEmpty().WithMessage("A user must have at least one role.");
    }
}

public sealed class CreateUserCommandHandler(IUserRepository users, IRoleRepository roles, IIdentityQueries queries)
    : IRequestHandler<CreateUserCommand, UserDto>
{
    public async Task<UserDto> Handle(CreateUserCommand command, CancellationToken ct)
    {
        var email = command.Email.Trim().ToLowerInvariant();

        if (await users.EmailExistsAsync(email, ct))
            throw new ConflictException("USER_EMAIL_EXISTS", $"A user with e-mail '{email}' already exists.");

        await RoleChecks.EnsureAllExistAsync(roles, command.RoleIds, ct);

        // Domain rules (>= 1 role, valid scopes) run inside ApplicationUser.Create. Identity then validates the password policy
        // and SAVES the user with its roles and scopes: that save also writes the audit rows (same transaction).
        var result = await users.CreateAsync(new NewUser(email, command.FullName, command.Password, command.RoleIds, command.Scopes ?? []), ct);
        if (!result.Succeeded) throw ValidationFailures.From(result.Errors);

        return (await queries.GetUserAsync(result.UserId!.Value, ct))!;
    }
}

// ─────────────────────────────────────────────── Update profile ──────────────────────────────────────────
[RequiresPermission(P.Identity.UserUpdate)]
[Auditable("User.Updated")]
public sealed record UpdateUserCommand(Guid UserId, string FullName) : ICommand<UserDto>;

public sealed class UpdateUserCommandValidator : AbstractValidator<UpdateUserCommand>
{
    public UpdateUserCommandValidator() => RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
}

public sealed class UpdateUserCommandHandler(IUserRepository users, IIdentityUnitOfWork uow, IIdentityQueries queries)
    : IRequestHandler<UpdateUserCommand, UserDto>
{
    public async Task<UserDto> Handle(UpdateUserCommand command, CancellationToken ct)
    {
        if (!await users.UpdateProfileAsync(command.UserId, command.FullName, ct))
            throw new NotFoundException("User", command.UserId);

        await uow.SaveChangesAsync(ct);
        return (await queries.GetUserAsync(command.UserId, ct))!;
    }
}

// ─────────────────────────────────────────────── Assign roles ────────────────────────────────────────────
[RequiresPermission(P.Identity.UserAssignRole)]
[Auditable("User.RolesChanged")]
public sealed record SetUserRolesCommand(Guid UserId, IReadOnlyList<int> RoleIds) : ICommand<UserDto>;

public sealed class SetUserRolesCommandValidator : AbstractValidator<SetUserRolesCommand>
{
    public SetUserRolesCommandValidator() => RuleFor(x => x.RoleIds).NotEmpty().WithMessage("A user must have at least one role.");
}

public sealed class SetUserRolesCommandHandler(
    IUserRepository users, IRoleRepository roles, IPermissionChecker permissions, IIdentityUnitOfWork uow, IIdentityQueries queries)
    : IRequestHandler<SetUserRolesCommand, UserDto>
{
    public async Task<UserDto> Handle(SetUserRolesCommand command, CancellationToken ct)
    {
        await RoleChecks.EnsureAllExistAsync(roles, command.RoleIds, ct);

        if (!await users.SetRolesAsync(command.UserId, command.RoleIds, ct))
            throw new NotFoundException("User", command.UserId);

        await uow.SaveChangesAsync(ct);
        await permissions.InvalidateUserAsync(command.UserId, ct);      // AFTER the commit: never cache the old truth again
        return (await queries.GetUserAsync(command.UserId, ct))!;
    }
}

// ─────────────────────────────────────────────── Department scopes ───────────────────────────────────────
[RequiresPermission(P.Identity.UserAssignRole)]
[Auditable("User.ScopesChanged")]
public sealed record SetUserScopesCommand(Guid UserId, IReadOnlyList<string> Scopes) : ICommand<UserDto>;

public sealed class SetUserScopesCommandHandler(IUserRepository users, IPermissionChecker permissions, IIdentityUnitOfWork uow, IIdentityQueries queries)
    : IRequestHandler<SetUserScopesCommand, UserDto>
{
    public async Task<UserDto> Handle(SetUserScopesCommand command, CancellationToken ct)
    {
        if (!await users.SetScopesAsync(command.UserId, command.Scopes, ct))      // domain rule: only known scopes (422)
            throw new NotFoundException("User", command.UserId);

        await uow.SaveChangesAsync(ct);
        await permissions.InvalidateUserAsync(command.UserId, ct);
        return (await queries.GetUserAsync(command.UserId, ct))!;
    }
}

// ─────────────────────────────────────────────── Activate / deactivate ───────────────────────────────────
[RequiresPermission(P.Identity.UserUpdate)]
[Auditable("User.ActiveChanged")]
public sealed record SetUserActiveCommand(Guid UserId, bool IsActive) : ICommand<UserDto>;

public sealed class SetUserActiveCommandHandler(
    ICurrentUserService currentUser, IUserRepository users, IRefreshTokenRepository refreshTokens,
    IPermissionChecker permissions, IIdentityUnitOfWork uow, IIdentityQueries queries, TimeProvider clock)
    : IRequestHandler<SetUserActiveCommand, UserDto>
{
    public async Task<UserDto> Handle(SetUserActiveCommand command, CancellationToken ct)
    {
        // Recommended safety rule (not in the PRD): an admin cannot lock themselves out.
        if (!command.IsActive && command.UserId == currentUser.UserId)
            throw new DomainException("CANNOT_DEACTIVATE_SELF", "You cannot deactivate your own account.");

        if (!await users.SetActiveAsync(command.UserId, command.IsActive, ct))
            throw new NotFoundException("User", command.UserId);

        if (!command.IsActive)
        {
            // A deactivated user must lose every session in the SAME commit as the deactivation.
            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var token in await refreshTokens.GetActiveForUserAsync(command.UserId, now, ct))
                token.Revoke(now);
        }

        await uow.SaveChangesAsync(ct);
        await permissions.InvalidateUserAsync(command.UserId, ct);
        return (await queries.GetUserAsync(command.UserId, ct))!;
    }
}

internal static class RoleChecks
{
    /// <summary>Unknown role ids are a client mistake in the request body: 400 with the offending ids, not a 404.</summary>
    public static async Task EnsureAllExistAsync(IRoleRepository roles, IReadOnlyCollection<int> roleIds, CancellationToken ct)
    {
        var existing = await roles.GetExistingIdsAsync(roleIds, ct);
        var unknown = roleIds.Except(existing).ToList();
        if (unknown.Count > 0)
            throw new ValidationException([new ValidationFailure("RoleIds", $"Unknown role id(s): {string.Join(", ", unknown)}.")]);
    }
}