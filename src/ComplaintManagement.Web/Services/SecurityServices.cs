using System.Security.Claims;
using System.Security.Cryptography;
using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Repositories;

namespace ComplaintManagement.Web.Services;

/// <summary>PBKDF2-SHA256 with a per-password random salt. Stored as "v1.&lt;iterations&gt;.&lt;saltB64&gt;.&lt;hashB64&gt;".</summary>
public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string stored);
}

public sealed class PasswordHasher : IPasswordHasher
{
    private const int Iterations = 210_000;   // OWASP 2023 guidance for PBKDF2-HMAC-SHA256
    private const int SaltSize = 16, HashSize = 32;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return $"v1.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string stored)
    {
        var parts = stored.Split('.');
        if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out var iterations) || iterations < 1000) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);   // constant-time compare
        }
        catch (FormatException) { return false; }
    }

    /// <summary>Minimum policy for staff passwords: 10+ chars with upper, lower and a digit.</summary>
    public static string? Validate(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 10) return "Password must be at least 10 characters.";
        if (!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit))
            return "Password must contain an uppercase letter, a lowercase letter and a digit.";
        return null;
    }
}

public sealed record LoginResult(bool Success, string? Error, UserAccount? User);

public interface IAuthService
{
    Task<LoginResult> LoginAsync(string username, string password, string? ipAddress, CancellationToken ct = default);
}

public sealed class AuthService : IAuthService
{
    private const string Generic = "Invalid username or password.";
    private readonly IUserRepository _users;
    private readonly IAuditRepository _audit;
    private readonly IPasswordHasher _hasher;
    // Verified against when the username is unknown, so response time does not reveal which usernames exist.
    private readonly string _dummyHash;

    public AuthService(IUserRepository users, IAuditRepository audit, IPasswordHasher hasher)
    {
        _users = users; _audit = audit; _hasher = hasher; _dummyHash = hasher.Hash(Guid.NewGuid().ToString());
    }

    public async Task<LoginResult> LoginAsync(string username, string password, string? ipAddress, CancellationToken ct = default)
    {
        username = (username ?? "").Trim();
        var user = username.Length is > 0 and <= 60 ? await _users.GetForLoginAsync(username, ct) : null;

        if (user is null || string.IsNullOrEmpty(user.PasswordHash))
        {
            _hasher.Verify(password ?? "", _dummyHash);
            await _audit.LogAsync(null, "LoginFailedUnknownUser", "User", null, username.Length > 60 ? username[..60] : username, ipAddress, ct);
            return new LoginResult(false, Generic, null);
        }
        if (user.LockoutUntil is { } until && until > DateTime.UtcNow)
            return new LoginResult(false, "This account is temporarily locked. Try again in a few minutes.", null);

        var ok = _hasher.Verify(password ?? "", user.PasswordHash) && user.IsActive;
        await _users.RecordLoginAsync(user.UserId, ok, ipAddress, ct);
        return ok ? new LoginResult(true, null, user) : new LoginResult(false, Generic, null);
    }
}

public interface IAuditService
{
    Task LogAsync(int? userId, string action, string? entityType = null, string? entityId = null, string? details = null, string? ip = null, CancellationToken ct = default);
    Task<PagedResult<AuditEntry>> SearchAsync(string? action, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default);
}

public sealed class AuditService : IAuditService
{
    private readonly IAuditRepository _repo;
    public AuditService(IAuditRepository repo) => _repo = repo;
    public Task LogAsync(int? userId, string action, string? entityType = null, string? entityId = null, string? details = null, string? ip = null, CancellationToken ct = default)
        => _repo.LogAsync(userId, action, entityType, entityId, details, ip, ct);
    public Task<PagedResult<AuditEntry>> SearchAsync(string? action, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default)
        => _repo.SearchAsync(string.IsNullOrWhiteSpace(action) ? null : action, null, from, to, Math.Max(1, page), Math.Clamp(pageSize, 10, 200), ct);
}

public static class ClaimsExtensions
{
    public static int GetUserId(this ClaimsPrincipal user) => int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static int? GetTeamId(this ClaimsPrincipal user) => int.TryParse(user.FindFirstValue("team"), out var t) ? t : null;
    public static string GetRole(this ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Role) ?? RoleNames.Agent;
    public static Actor ToActor(this ClaimsPrincipal user) => new(user.GetUserId(), user.GetRole(), user.GetTeamId());
}
