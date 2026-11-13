using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace ComplaintManagement.Web.Services;

public interface IUserService
{
    Task<List<UserAccount>> ListAsync(CancellationToken ct = default);
    Task<List<UserAccount>> ListAssignableAsync(CancellationToken ct = default);
    Task<UserAccount?> GetAsync(int id, CancellationToken ct = default);
    Task<int> CreateAsync(string username, string email, string displayName, string password, int roleId, int? teamId, int actorUserId, CancellationToken ct = default);
    Task UpdateAsync(int id, string email, string displayName, int roleId, int? teamId, bool isActive, string? newPassword, int actorUserId, CancellationToken ct = default);
}

public sealed class UserService : IUserService
{
    private readonly IUserRepository _users;
    private readonly IPasswordHasher _hasher;
    public UserService(IUserRepository users, IPasswordHasher hasher) { _users = users; _hasher = hasher; }

    public Task<List<UserAccount>> ListAsync(CancellationToken ct = default) => _users.ListAsync(null, null, false, ct);
    public Task<List<UserAccount>> ListAssignableAsync(CancellationToken ct = default) => _users.ListAsync(null, null, true, ct);
    public Task<UserAccount?> GetAsync(int id, CancellationToken ct = default) => _users.GetByIdAsync(id, ct);

    public Task<int> CreateAsync(string username, string email, string displayName, string password, int roleId, int? teamId, int actorUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Trim().Length > 60 || username.Any(char.IsWhiteSpace))
            throw new BusinessRuleException("Username is required (max 60 characters, no spaces).");
        var problem = PasswordHasher.Validate(password);
        if (problem is not null) throw new BusinessRuleException(problem);
        return _users.CreateAsync(username.Trim(), email.Trim(), displayName.Trim(), _hasher.Hash(password), roleId, teamId, actorUserId, ct);
    }

    public Task UpdateAsync(int id, string email, string displayName, int roleId, int? teamId, bool isActive, string? newPassword, int actorUserId, CancellationToken ct = default)
    {
        string? hash = null;
        if (!string.IsNullOrEmpty(newPassword))
        {
            var problem = PasswordHasher.Validate(newPassword);
            if (problem is not null) throw new BusinessRuleException(problem);
            hash = _hasher.Hash(newPassword);
        }
        return _users.UpdateAsync(id, email.Trim(), displayName.Trim(), roleId, teamId, isActive, hash, actorUserId, ct);
    }
}

/// <summary>Cached lookups for dropdowns (categories, teams, roles change rarely).</summary>
public interface ILookupService
{
    Task<List<Category>> CategoriesAsync(bool includeInactive = false, CancellationToken ct = default);
    Task<List<Team>> TeamsAsync(CancellationToken ct = default);
    Task<List<Role>> RolesAsync(CancellationToken ct = default);
    Task<List<RoutingRule>> RoutingRulesAsync(CancellationToken ct = default);
    Task SaveCategoryAsync(int? id, string name, string? description, bool active, int actorUserId, CancellationToken ct = default);
    Task SaveRoutingRuleAsync(int? id, int? categoryId, ComplaintPriority minPriority, int teamId, int slaHours, bool active, int actorUserId, CancellationToken ct = default);
    Task DeleteRoutingRuleAsync(int id, int actorUserId, CancellationToken ct = default);
}

public sealed class LookupService : ILookupService
{
    private readonly ILookupRepository _repo;
    private readonly IMemoryCache _cache;
    public LookupService(ILookupRepository repo, IMemoryCache cache) { _repo = repo; _cache = cache; }

    public async Task<List<Category>> CategoriesAsync(bool includeInactive = false, CancellationToken ct = default)
        => (await _cache.GetOrCreateAsync($"categories-{includeInactive}", e => { e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2); return _repo.GetCategoriesAsync(includeInactive, ct); }))!;
    public async Task<List<Team>> TeamsAsync(CancellationToken ct = default)
        => (await _cache.GetOrCreateAsync("teams", e => { e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5); return _repo.GetTeamsAsync(ct); }))!;
    public async Task<List<Role>> RolesAsync(CancellationToken ct = default)
        => (await _cache.GetOrCreateAsync("roles", e => { e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30); return _repo.GetRolesAsync(ct); }))!;
    public Task<List<RoutingRule>> RoutingRulesAsync(CancellationToken ct = default) => _repo.GetRoutingRulesAsync(ct);

    public async Task SaveCategoryAsync(int? id, string name, string? description, bool active, int actorUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) throw new BusinessRuleException("Category name is required (max 80 characters).");
        await _repo.UpsertCategoryAsync(id, name.Trim(), description?.Trim(), active, actorUserId, ct);
        _cache.Remove("categories-True"); _cache.Remove("categories-False");
    }

    public Task SaveRoutingRuleAsync(int? id, int? categoryId, ComplaintPriority minPriority, int teamId, int slaHours, bool active, int actorUserId, CancellationToken ct = default)
    {
        if (slaHours is < 1 or > 2160) throw new BusinessRuleException("SLA must be between 1 and 2160 hours.");
        return _repo.UpsertRoutingRuleAsync(id, categoryId, (byte)minPriority, teamId, slaHours, active, actorUserId, ct);
    }

    public Task DeleteRoutingRuleAsync(int id, int actorUserId, CancellationToken ct = default) => _repo.DeleteRoutingRuleAsync(id, actorUserId, ct);
}

public interface IAiAdminService
{
    Task<PagedResult<AiSuggestion>> SearchSuggestionsAsync(SuggestionStatus? status, SuggestionType? type, int? complaintId, int page, int pageSize, CancellationToken ct = default);
    Task<List<AiSuggestion>> GetForComplaintAsync(int complaintId, CancellationToken ct = default);
    Task<AiSuggestion?> GetAsync(int id, CancellationToken ct = default);
    Task<PagedResult<AiLogEntry>> SearchLogAsync(string? operation, string? outcome, int? complaintId, int page, int pageSize, CancellationToken ct = default);
}

public sealed class AiAdminService : IAiAdminService
{
    private readonly IAiRepository _repo;
    public AiAdminService(IAiRepository repo) => _repo = repo;

    public Task<PagedResult<AiSuggestion>> SearchSuggestionsAsync(SuggestionStatus? status, SuggestionType? type, int? complaintId, int page, int pageSize, CancellationToken ct = default)
        => _repo.SearchSuggestionsAsync(status, type, complaintId, Math.Max(1, page), Math.Clamp(pageSize, 5, 100), ct);
    public async Task<List<AiSuggestion>> GetForComplaintAsync(int complaintId, CancellationToken ct = default)
        => (await _repo.SearchSuggestionsAsync(null, null, complaintId, 1, 50, ct)).Items.Where(s => s.Status != SuggestionStatus.Superseded).ToList();
    public Task<AiSuggestion?> GetAsync(int id, CancellationToken ct = default) => _repo.GetSuggestionAsync(id, ct);
    public Task<PagedResult<AiLogEntry>> SearchLogAsync(string? operation, string? outcome, int? complaintId, int page, int pageSize, CancellationToken ct = default)
        => _repo.SearchLogAsync(string.IsNullOrWhiteSpace(operation) ? null : operation, string.IsNullOrWhiteSpace(outcome) ? null : outcome, complaintId, null, null, Math.Max(1, page), Math.Clamp(pageSize, 10, 100), ct);
}

public interface IReportService
{
    Task<DashboardSummary> DashboardAsync(int? teamId, CancellationToken ct = default);
    Task<List<TrendPoint>> TrendAsync(int days, int? teamId, CancellationToken ct = default);
    Task<List<CategoryReportRow>> ByCategoryAsync(DateTime from, DateTime to, CancellationToken ct = default);
    Task<List<AgentReportRow>> AgentsAsync(DateTime from, DateTime to, CancellationToken ct = default);
    Task<AiEffectivenessReport> AiAsync(DateTime from, DateTime to, CancellationToken ct = default);
}

public sealed class ReportService : IReportService
{
    private readonly IReportRepository _repo;
    public ReportService(IReportRepository repo) => _repo = repo;

    public Task<DashboardSummary> DashboardAsync(int? teamId, CancellationToken ct = default) => _repo.GetDashboardAsync(teamId, ct);
    public Task<List<TrendPoint>> TrendAsync(int days, int? teamId, CancellationToken ct = default) => _repo.GetTrendAsync(Math.Clamp(days, 7, 90), teamId, ct);
    public Task<List<CategoryReportRow>> ByCategoryAsync(DateTime from, DateTime to, CancellationToken ct = default) => _repo.GetByCategoryAsync(from, to, ct);
    public Task<List<AgentReportRow>> AgentsAsync(DateTime from, DateTime to, CancellationToken ct = default) => _repo.GetAgentPerformanceAsync(from, to, ct);
    public Task<AiEffectivenessReport> AiAsync(DateTime from, DateTime to, CancellationToken ct = default) => _repo.GetAiEffectivenessAsync(from, to, ct);
}
