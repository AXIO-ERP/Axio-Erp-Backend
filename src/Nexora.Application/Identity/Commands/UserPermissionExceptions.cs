using FluentValidation;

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

internal static class PermissionExceptionRules
{
    public static Guid Actor(ICurrentUserService currentUser) =>
        currentUser.UserId ?? throw new UnauthorizedException("UNAUTHORIZED", "Authentication is required.");

    public static void EnsureNotSelf(Guid actorUserId, Guid targetUserId)
    {
        if (actorUserId == targetUserId)
            throw new ForbiddenException("You cannot manage your own permission exceptions.");
    }

    public static async Task EnsureTargetExistsAsync(IUserRepository users, Guid userId, CancellationToken ct)
    {
        if (await users.GetActiveAccountAsync(userId, ct) is null)
            throw new NotFoundException("User", userId);
    }

    public static async Task<Permission> GetPermissionAsync(IPermissionRepository permissions, int permissionId, CancellationToken ct) =>
        await permissions.GetByIdAsync(permissionId, ct) ?? throw new NotFoundException("Permission", permissionId);

    public static void EnsureGrantAllowed(PermissionEffect effect, string permissionCode)
    {
        if (effect == PermissionEffect.Grant && Permissions.ProtectedFromGrant.Contains(permissionCode))
            throw new DomainException("PERMISSION_EXCEPTION_PROTECTED",
                "This security-administration permission cannot be granted through a user exception.");
    }

    /// <summary>JSON may bind a value without a Kind; the database and the resolver speak UTC only.</summary>
    public static DateTime? NormalizeUtc(DateTime? value)
    {
        if (value is null) return null;

        return value.Value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
        };
    }
}

internal static class PermissionExceptionValidation
{
    public static void Apply<T>(AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string>> effect,
        System.Linq.Expressions.Expression<Func<T, string>> reason)
    {
        validator.RuleFor(effect).NotEmpty().WithMessage("Effect must be 'Grant' or 'Deny'.")
            .Must(value => PermissionEffects.TryParse(value, out _)).WithMessage("Effect must be 'Grant' or 'Deny'.");
        validator.RuleFor(reason).NotEmpty().MaximumLength(UserPermissionException.ReasonMaxLength);
    }
}

// ─────────────────────────────────────────────── Create ──────────────────────────────────────────────────
[RequiresPermission(P.Identity.UserPermissionExceptionManage)]
[Auditable("UserPermissionException.Created")]
public sealed record CreateUserPermissionExceptionCommand(
    Guid UserId, int PermissionId, string Effect, string Reason, DateTime? ExpiresAtUtc) : ICommand<UserPermissionExceptionDto>;

public sealed class CreateUserPermissionExceptionCommandValidator : AbstractValidator<CreateUserPermissionExceptionCommand>
{
    public CreateUserPermissionExceptionCommandValidator()
    {
        PermissionExceptionValidation.Apply(this, x => x.Effect, x => x.Reason);
        RuleFor(x => x.PermissionId).GreaterThan(0);
    }
}

public sealed class CreateUserPermissionExceptionCommandHandler(
    ICurrentUserService currentUser,
    IUserRepository users,
    IPermissionRepository permissions,
    IUserPermissionExceptionRepository exceptions,
    IPermissionChecker checker,
    IIdentityUnitOfWork uow,
    TimeProvider clock)
    : IRequestHandler<CreateUserPermissionExceptionCommand, UserPermissionExceptionDto>
{
    public async Task<UserPermissionExceptionDto> Handle(CreateUserPermissionExceptionCommand command, CancellationToken ct)
    {
        var actorId = PermissionExceptionRules.Actor(currentUser);
        PermissionExceptionRules.EnsureNotSelf(actorId, command.UserId);
        await PermissionExceptionRules.EnsureTargetExistsAsync(users, command.UserId, ct);

        var permission = await PermissionExceptionRules.GetPermissionAsync(permissions, command.PermissionId, ct);

        if (await exceptions.GetForUserAsync(command.UserId, command.PermissionId, ct) is not null)
            throw new ConflictException("PERMISSION_EXCEPTION_EXISTS",
                "This user already has an exception for this permission. Update or delete it first.");

        var effect = PermissionEffects.Parse(command.Effect);
        PermissionExceptionRules.EnsureGrantAllowed(effect, permission.Code);

        var now = clock.GetUtcNow().UtcDateTime;
        var entity = UserPermissionException.Create(command.UserId, command.PermissionId, effect, command.Reason,
            PermissionExceptionRules.NormalizeUtc(command.ExpiresAtUtc), actorId, now);

        exceptions.Add(entity);
        await uow.SaveChangesAsync(ct);
        await checker.InvalidateUserAsync(command.UserId, ct);      // AFTER the commit: never cache the old truth again

        return UserPermissionExceptionDto.From(entity, permission.Code);
    }
}

// ─────────────────────────────────────────────── Update ──────────────────────────────────────────────────
[RequiresPermission(P.Identity.UserPermissionExceptionManage)]
[Auditable("UserPermissionException.Updated")]
public sealed record UpdateUserPermissionExceptionCommand(
    Guid UserId, Guid ExceptionId, string Effect, string Reason, DateTime? ExpiresAtUtc) : ICommand<UserPermissionExceptionDto>;

public sealed class UpdateUserPermissionExceptionCommandValidator : AbstractValidator<UpdateUserPermissionExceptionCommand>
{
    public UpdateUserPermissionExceptionCommandValidator()
    {
        PermissionExceptionValidation.Apply(this, x => x.Effect, x => x.Reason);
        RuleFor(x => x.ExceptionId).NotEmpty();
    }
}

public sealed class UpdateUserPermissionExceptionCommandHandler(
    ICurrentUserService currentUser,
    IUserRepository users,
    IPermissionRepository permissions,
    IUserPermissionExceptionRepository exceptions,
    IPermissionChecker checker,
    IIdentityUnitOfWork uow,
    TimeProvider clock)
    : IRequestHandler<UpdateUserPermissionExceptionCommand, UserPermissionExceptionDto>
{
    public async Task<UserPermissionExceptionDto> Handle(UpdateUserPermissionExceptionCommand command, CancellationToken ct)
    {
        var actorId = PermissionExceptionRules.Actor(currentUser);
        PermissionExceptionRules.EnsureNotSelf(actorId, command.UserId);
        await PermissionExceptionRules.EnsureTargetExistsAsync(users, command.UserId, ct);

        // The route's userId scopes the lookup: an exception id belonging to somebody else is simply not found.
        var entity = await exceptions.GetByIdAsync(command.ExceptionId, ct);
        if (entity is null || entity.UserId != command.UserId)
            throw new NotFoundException("UserPermissionException", command.ExceptionId);

        var permission = await PermissionExceptionRules.GetPermissionAsync(permissions, entity.PermissionId, ct);

        var effect = PermissionEffects.Parse(command.Effect);
        PermissionExceptionRules.EnsureGrantAllowed(effect, permission.Code);

        var now = clock.GetUtcNow().UtcDateTime;
        entity.Update(effect, command.Reason, PermissionExceptionRules.NormalizeUtc(command.ExpiresAtUtc), actorId, now);

        await uow.SaveChangesAsync(ct);
        await checker.InvalidateUserAsync(command.UserId, ct);

        return UserPermissionExceptionDto.From(entity, permission.Code);
    }
}

// ─────────────────────────────────────────────── Delete ──────────────────────────────────────────────────
[RequiresPermission(P.Identity.UserPermissionExceptionManage)]
[Auditable("UserPermissionException.Deleted")]
public sealed record DeleteUserPermissionExceptionCommand(Guid UserId, Guid ExceptionId) : ICommand;

public sealed class DeleteUserPermissionExceptionCommandHandler(
    ICurrentUserService currentUser,
    IUserPermissionExceptionRepository exceptions,
    IPermissionChecker checker,
    IIdentityUnitOfWork uow)
    : IRequestHandler<DeleteUserPermissionExceptionCommand>
{
    public async Task Handle(DeleteUserPermissionExceptionCommand command, CancellationToken ct)
    {
        var actorId = PermissionExceptionRules.Actor(currentUser);
        PermissionExceptionRules.EnsureNotSelf(actorId, command.UserId);

        var entity = await exceptions.GetByIdAsync(command.ExceptionId, ct);
        if (entity is null || entity.UserId != command.UserId)
            throw new NotFoundException("UserPermissionException", command.ExceptionId);

        exceptions.Remove(entity);
        await uow.SaveChangesAsync(ct);
        await checker.InvalidateUserAsync(command.UserId, ct);
    }
}