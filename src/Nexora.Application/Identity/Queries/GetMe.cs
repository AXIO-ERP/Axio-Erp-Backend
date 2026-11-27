using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Identity.Abstractions;

namespace Nexora.Application.Identity.Queries;

public sealed record GetMeQuery : IQuery<ProfileDto>;

public sealed class GetMeQueryHandler(ICurrentUserService currentUser, IUserRepository users, IPermissionChecker permissions)
    : IRequestHandler<GetMeQuery, ProfileDto>
{
    public async Task<ProfileDto> Handle(GetMeQuery query, CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new UnauthorizedException("UNAUTHORIZED", "Authentication is required.");

        // A valid access token for a user that was deactivated meanwhile ends here.
        var account = await users.GetActiveAccountAsync(userId, ct)
            ?? throw new UnauthorizedException("UNAUTHORIZED", "Authentication is required.");

        return ProfileDto.From(account, await permissions.GetPermissionsAsync(userId, ct));
    }
}