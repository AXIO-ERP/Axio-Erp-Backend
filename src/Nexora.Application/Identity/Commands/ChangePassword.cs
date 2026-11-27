using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Identity.Abstractions;

namespace Nexora.Application.Identity.Commands;

[Auditable("User.PasswordChanged")]
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword) : ICommand;

public sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(128);
        RuleFor(x => x.NewPassword).NotEmpty().MaximumLength(128)
            .NotEqual(x => x.CurrentPassword).WithMessage("The new password must differ from the current one.");
        // Length and character classes are Identity's job (design 13.2): its messages come back through ValidationFailures.
    }
}

public sealed class ChangePasswordCommandHandler(
    ICurrentUserService currentUser, IUserRepository users, IRefreshTokenRepository refreshTokens,
    IIdentityUnitOfWork uow, IAuditScope audit, TimeProvider clock) : IRequestHandler<ChangePasswordCommand>
{
    public async Task Handle(ChangePasswordCommand command, CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new UnauthorizedException("UNAUTHORIZED", "Authentication is required.");

        var result = await users.ChangePasswordAsync(userId, command.CurrentPassword, command.NewPassword, ct);
        switch (result.Status)
        {
            case PasswordChangeStatus.WrongCurrentPassword:
                throw ValidationFailures.Single("CurrentPassword", "The current password is incorrect.");
            case PasswordChangeStatus.Rejected:
                throw ValidationFailures.From(result.Errors);
        }

        // The password changed (and was saved by UserManager). Every session started with the old one must end.
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var token in await refreshTokens.GetActiveForUserAsync(userId, now, ct))
            token.Revoke(now);

        audit.Record("User", userId.ToString());                    // the diff is empty on purpose: we never audit password hashes
        await uow.SaveChangesAsync(ct);
    }
}