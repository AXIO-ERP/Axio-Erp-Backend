using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;

namespace Nexora.Application.UnitTests.Identity;

// Hand-written fakes instead of NSubstitute mocks. Mocks check HOW a handler talks to its collaborators;
// these scenarios (rotation, replay, chains) are about the OUTCOME in a stateful store, which a fake shows directly.

internal sealed class FakeClock(DateTime startUtc) : TimeProvider
{
    public DateTime Now { get; set; } = startUtc;
    public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
}

internal sealed class FakeUnitOfWork : IIdentityUnitOfWork
{
    public int SaveCount { get; private set; }
    public bool ConflictOnNextSave { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (ConflictOnNextSave)
        {
            ConflictOnNextSave = false;
            throw new ConcurrencyConflictException(new Exception("row version mismatch"));
        }

        SaveCount++;
        return Task.FromResult(1);
    }
}

internal sealed class InMemoryRefreshTokens : IRefreshTokenRepository
{
    public List<RefreshToken> Items { get; } = [];

    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(t => t.TokenHash == tokenHash));

    public Task<IReadOnlyList<RefreshToken>> GetChainCandidatesAsync(Guid userId, DateTime since, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RefreshToken>>(Items.Where(t => t.UserId == userId && t.CreatedAtUtc >= since).ToList());

    public Task<IReadOnlyList<RefreshToken>> GetActiveForUserAsync(Guid userId, DateTime nowUtc, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RefreshToken>>(Items.Where(t => t.UserId == userId && t.RevokedAtUtc == null && t.ExpiresAtUtc > nowUtc).ToList());

    public void Add(RefreshToken token) => Items.Add(token);
}

internal sealed class FakeTokenService(TimeProvider clock) : ITokenService
{
    private int _counter;

    public AccessTokenResult CreateAccessToken(AccessTokenRequest request) =>
        new($"access-for-{request.User.Id}", clock.GetUtcNow().UtcDateTime.AddMinutes(15));

    public RefreshSecret NewRefreshSecret()
    {
        var raw = $"raw-new-{++_counter}";
        return new RefreshSecret(raw, HashRefreshSecret(raw));
    }

    public string HashRefreshSecret(string raw) => "hash-" + raw;
}

internal sealed class FakeUsers : IUserRepository
{
    private readonly Dictionary<string, (UserAccount Account, string Password)> _byEmail = [];
    public HashSet<Guid> Inactive { get; } = [];
    public HashSet<Guid> Locked { get; } = [];
    public string? LastEmailChecked { get; private set; }
    public PasswordChangeResult NextPasswordChange { get; set; } = new(PasswordChangeStatus.Succeeded, []);

    public UserAccount Add(string email, string password, params string[] roles)
    {
        var account = new UserAccount(Guid.NewGuid(), email, "Test User", roles, []);
        _byEmail[email] = (account, password);
        return account;
    }

    public Task<CredentialCheckResult> CheckCredentialsAsync(string email, string password, CancellationToken ct)
    {
        LastEmailChecked = email;
        if (!_byEmail.TryGetValue(email, out var entry)) return Task.FromResult(new CredentialCheckResult(CredentialStatus.InvalidCredentials, null));
        if (Locked.Contains(entry.Account.Id)) return Task.FromResult(new CredentialCheckResult(CredentialStatus.LockedOut, null));
        if (entry.Password != password) return Task.FromResult(new CredentialCheckResult(CredentialStatus.InvalidCredentials, null));
        if (Inactive.Contains(entry.Account.Id)) return Task.FromResult(new CredentialCheckResult(CredentialStatus.Inactive, null));
        return Task.FromResult(new CredentialCheckResult(CredentialStatus.Success, entry.Account));
    }

    public Task<UserAccount?> GetActiveAccountAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult(Inactive.Contains(userId) ? null : _byEmail.Values.Select(v => v.Account).FirstOrDefault(a => a.Id == userId));

    public Task<bool> SetActiveAsync(Guid userId, bool isActive, CancellationToken ct)
    {
        var exists = _byEmail.Values.Any(v => v.Account.Id == userId);
        if (exists && isActive) Inactive.Remove(userId);
        else if (exists) Inactive.Add(userId);
        return Task.FromResult(exists);
    }

    public Task<PasswordChangeResult> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken ct) =>
        Task.FromResult(NextPasswordChange);

    public Task<bool> EmailExistsAsync(string email, CancellationToken ct) => throw new NotImplementedException();
    public Task<CreateUserResult> CreateAsync(NewUser user, CancellationToken ct) => throw new NotImplementedException();
    public Task<bool> SetRolesAsync(Guid userId, IReadOnlyCollection<int> roleIds, CancellationToken ct) => throw new NotImplementedException();
    public Task<bool> SetScopesAsync(Guid userId, IReadOnlyCollection<string> scopes, CancellationToken ct) => throw new NotImplementedException();
    public Task<bool> UpdateProfileAsync(Guid userId, string fullName, CancellationToken ct) => throw new NotImplementedException();
}

internal sealed class FakePermissionChecker : IPermissionChecker
{
    public HashSet<string> Granted { get; } = [];
    public List<Guid> InvalidatedUsers { get; } = [];

    public Task<IReadOnlySet<string>> GetPermissionsAsync(Guid userId, CancellationToken ct) => Task.FromResult<IReadOnlySet<string>>(Granted);
    public Task<EffectivePermissionSet> GetEffectivePermissionsAsync(Guid userId, CancellationToken ct) =>
        Task.FromResult(new EffectivePermissionSet(Granted, new HashSet<string>(), new HashSet<string>(), Granted));
    public Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken ct) => Task.FromResult(Granted.Contains(permission));
    public Task InvalidateUserAsync(Guid userId, CancellationToken ct) { InvalidatedUsers.Add(userId); return Task.CompletedTask; }
    public Task InvalidateRoleAsync(int roleId, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FakeEmployeeResolver : IEmployeeIdResolver
{
    public Task<Guid?> ResolveAsync(Guid userId, CancellationToken ct) => Task.FromResult<Guid?>(null);
}

internal sealed class FakeCurrentUser(Guid? userId) : ICurrentUserService
{
    public Guid? UserId { get; } = userId;
    public bool IsAuthenticated => UserId is not null;
    public Guid? EmployeeId => null;
}

internal sealed class FakeRequestContext : IRequestContext
{
    public string? IpAddress => "10.0.0.9";
    public string? UserAgent => "unit-test";
    public Guid? CorrelationId => null;
}