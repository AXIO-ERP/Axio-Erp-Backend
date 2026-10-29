using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Nexora.Application.Identity.Abstractions;
using Nexora.Infrastructure.Persistence.Identity;

namespace Nexora.Infrastructure.Identity;

internal sealed class UserRepository(UserManager<ApplicationUser> userManager, AppIdentityDbContext db, TimeProvider clock) : IUserRepository
{
    // Timing equalisation: for an unknown e-mail we still verify a password against a dummy hash, so the response
    // time does not reveal which e-mails exist (user enumeration).
    private static readonly ApplicationUser DummyUser = new();
    private static readonly PasswordHasher<ApplicationUser> Hasher = new();
    private static readonly string DummyHash = Hasher.HashPassword(DummyUser, "Dummy-Password-For-Timing-1!");

    public async Task<CredentialCheckResult> CheckCredentialsAsync(string email, string password, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            Hasher.VerifyHashedPassword(DummyUser, DummyHash, password);
            return new CredentialCheckResult(CredentialStatus.InvalidCredentials, null);
        }

        if (await userManager.IsLockedOutAsync(user))
            return new CredentialCheckResult(CredentialStatus.LockedOut, null);

        if (!await userManager.CheckPasswordAsync(user, password))
        {
            await userManager.AccessFailedAsync(user);            // counts the failure; locks the account at the limit (design 31.1)
            var locked = await userManager.IsLockedOutAsync(user);
            return new CredentialCheckResult(locked ? CredentialStatus.LockedOut : CredentialStatus.InvalidCredentials, null);
        }

        await userManager.ResetAccessFailedCountAsync(user);

        // Checked AFTER the password, so a deactivated account looks like a wrong password to anyone guessing.
        if (!user.IsActive)
            return new CredentialCheckResult(CredentialStatus.Inactive, null);

        return new CredentialCheckResult(CredentialStatus.Success, await BuildAccountAsync(user, ct));
    }

    public async Task<UserAccount?> GetActiveAccountAsync(Guid userId, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        return user is { IsActive: true } ? await BuildAccountAsync(user, ct) : null;
    }

    public async Task<bool> EmailExistsAsync(string email, CancellationToken ct) =>
        await userManager.FindByEmailAsync(email) is not null;

    public async Task<CreateUserResult> CreateAsync(NewUser newUser, CancellationToken ct)
    {
        var user = ApplicationUser.Create(newUser.Email, newUser.FullName, newUser.RoleIds, newUser.Scopes, clock.GetUtcNow().UtcDateTime);

        // Validates the password policy, hashes it, and SAVES the user together with its UserRoles and UserScopes.
        var result = await userManager.CreateAsync(user, newUser.Password);

        return result.Succeeded
            ? new CreateUserResult(true, user.Id, [])
            : new CreateUserResult(false, null, Map(result));
    }

    public async Task<PasswordChangeResult> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null) return new PasswordChangeResult(PasswordChangeStatus.Rejected, [new FieldError("", "User not found.")]);

        var result = await userManager.ChangePasswordAsync(user, currentPassword, newPassword);   // verifies the current one, applies the policy, SAVES
        if (result.Succeeded) return new PasswordChangeResult(PasswordChangeStatus.Succeeded, []);

        return result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch))
            ? new PasswordChangeResult(PasswordChangeStatus.WrongCurrentPassword, [])
            : new PasswordChangeResult(PasswordChangeStatus.Rejected, Map(result));
    }

    /// <summary>Identity reports codes such as PasswordTooShort or DuplicateEmail; the API wants field names.</summary>
    private static IReadOnlyList<FieldError> Map(IdentityResult result) => result.Errors
        .Select(e => new FieldError(
            e.Code.StartsWith("Password", StringComparison.Ordinal) ? "Password"
            : e.Code is "DuplicateEmail" or "DuplicateUserName" or "InvalidEmail" or "InvalidUserName" ? "Email"
            : "", e.Description))
        .ToList();

    public async Task<bool> SetRolesAsync(Guid userId, IReadOnlyCollection<int> roleIds, CancellationToken ct)
    {
        var user = await LoadWithAccessAsync(userId, ct);
        user?.SetRoles(roleIds, clock.GetUtcNow().UtcDateTime);
        return user is not null;
    }

    public async Task<bool> SetScopesAsync(Guid userId, IReadOnlyCollection<string> scopes, CancellationToken ct)
    {
        var user = await LoadWithAccessAsync(userId, ct);
        user?.SetScopes(scopes, clock.GetUtcNow().UtcDateTime);
        return user is not null;
    }

    public async Task<bool> SetActiveAsync(Guid userId, bool isActive, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        user?.SetActive(isActive, clock.GetUtcNow().UtcDateTime);
        return user is not null;
    }

    public async Task<bool> UpdateProfileAsync(Guid userId, string fullName, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        user?.Rename(fullName, clock.GetUtcNow().UtcDateTime);
        return user is not null;
    }

    private Task<ApplicationUser?> LoadWithAccessAsync(Guid userId, CancellationToken ct) =>
        db.Users.Include(u => u.UserRoles).Include(u => u.UserScopes).FirstOrDefaultAsync(u => u.Id == userId, ct);

    private async Task<UserAccount> BuildAccountAsync(ApplicationUser user, CancellationToken ct)
    {
        var roles = await (from ur in db.UserRoles.AsNoTracking()
                           where ur.UserId == user.Id
                           join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                           select r.Name).ToListAsync(ct);

        var scopes = await db.UserScopes.AsNoTracking().Where(s => s.UserId == user.Id).Select(s => s.ScopeCode).ToListAsync(ct);

        return new UserAccount(user.Id, user.Email!, user.FullName,
            roles.Order(StringComparer.Ordinal).ToList(), scopes.Order(StringComparer.Ordinal).ToList());
    }
}

