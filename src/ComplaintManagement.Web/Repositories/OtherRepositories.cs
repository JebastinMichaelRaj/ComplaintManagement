using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;

namespace ComplaintManagement.Web.Repositories;

// ============================ Lookups ============================
public interface ILookupRepository
{
    Task<List<Category>> GetCategoriesAsync(bool includeInactive = false, CancellationToken ct = default);
    Task<List<Team>> GetTeamsAsync(CancellationToken ct = default);
    Task<List<Role>> GetRolesAsync(CancellationToken ct = default);
    Task<List<RoutingRule>> GetRoutingRulesAsync(CancellationToken ct = default);
    Task<List<WorkflowTransition>> GetTransitionsAsync(CancellationToken ct = default);
    Task UpsertCategoryAsync(int? categoryId, string name, string? description, bool isActive, int? actorUserId, CancellationToken ct = default);
    Task UpsertRoutingRuleAsync(int? ruleId, int? categoryId, byte minPriority, int teamId, int slaHours, bool isActive, int? actorUserId, CancellationToken ct = default);
    Task DeleteRoutingRuleAsync(int ruleId, int? actorUserId, CancellationToken ct = default);
}

public sealed class LookupRepository : ILookupRepository
{
    private readonly IStoredProcedureExecutor _db;
    public LookupRepository(IStoredProcedureExecutor db) => _db = db;

    public Task<List<Category>> GetCategoriesAsync(bool includeInactive = false, CancellationToken ct = default)
        => _db.QueryAsync<Category>("dbo.usp_Category_List", new { IncludeInactive = includeInactive }, ct);
    public Task<List<Team>> GetTeamsAsync(CancellationToken ct = default) => _db.QueryAsync<Team>("dbo.usp_Team_List", null, ct);
    public Task<List<Role>> GetRolesAsync(CancellationToken ct = default) => _db.QueryAsync<Role>("dbo.usp_Role_List", null, ct);
    public Task<List<RoutingRule>> GetRoutingRulesAsync(CancellationToken ct = default) => _db.QueryAsync<RoutingRule>("dbo.usp_RoutingRule_List", null, ct);
    public Task<List<WorkflowTransition>> GetTransitionsAsync(CancellationToken ct = default) => _db.QueryAsync<WorkflowTransition>("dbo.usp_Workflow_GetTransitions", null, ct);

    public Task UpsertCategoryAsync(int? categoryId, string name, string? description, bool isActive, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Category_Upsert", new { CategoryId = categoryId, Name = name, Description = description, IsActive = isActive, ActorUserId = actorUserId }, ct);

    public Task UpsertRoutingRuleAsync(int? ruleId, int? categoryId, byte minPriority, int teamId, int slaHours, bool isActive, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_RoutingRule_Upsert", new { RuleId = ruleId, CategoryId = categoryId, MinPriority = minPriority, TeamId = teamId, SlaHours = slaHours, IsActive = isActive, ActorUserId = actorUserId }, ct);

    public Task DeleteRoutingRuleAsync(int ruleId, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_RoutingRule_Delete", new { RuleId = ruleId, ActorUserId = actorUserId }, ct);
}

// ============================ Users ============================
public interface IUserRepository
{
    Task<UserAccount?> GetForLoginAsync(string username, CancellationToken ct = default);
    Task RecordLoginAsync(int userId, bool success, string? ipAddress, CancellationToken ct = default);
    Task<List<UserAccount>> ListAsync(string? search = null, int? teamId = null, bool onlyActive = false, CancellationToken ct = default);
    Task<UserAccount?> GetByIdAsync(int userId, CancellationToken ct = default);
    Task<int> CreateAsync(string username, string email, string displayName, string passwordHash, int roleId, int? teamId, int? actorUserId, CancellationToken ct = default);
    Task UpdateAsync(int userId, string email, string displayName, int roleId, int? teamId, bool isActive, string? newPasswordHash, int? actorUserId, CancellationToken ct = default);
}

public sealed class UserRepository : IUserRepository
{
    private readonly IStoredProcedureExecutor _db;
    public UserRepository(IStoredProcedureExecutor db) => _db = db;

    public Task<UserAccount?> GetForLoginAsync(string username, CancellationToken ct = default)
        => _db.QueryFirstOrDefaultAsync<UserAccount>("dbo.usp_User_GetForLogin", new { Username = username }, ct);
    public Task RecordLoginAsync(int userId, bool success, string? ipAddress, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_User_RecordLogin", new { UserId = userId, Success = success, IpAddress = ipAddress }, ct);
    public Task<List<UserAccount>> ListAsync(string? search = null, int? teamId = null, bool onlyActive = false, CancellationToken ct = default)
        => _db.QueryAsync<UserAccount>("dbo.usp_User_List", new { Search = search, TeamId = teamId, OnlyActive = onlyActive }, ct);
    public Task<UserAccount?> GetByIdAsync(int userId, CancellationToken ct = default)
        => _db.QueryFirstOrDefaultAsync<UserAccount>("dbo.usp_User_GetById", new { UserId = userId }, ct);
    public async Task<int> CreateAsync(string username, string email, string displayName, string passwordHash, int roleId, int? teamId, int? actorUserId, CancellationToken ct = default)
        => await _db.ExecuteScalarAsync<int>("dbo.usp_User_Create", new { Username = username, Email = email, DisplayName = displayName, PasswordHash = passwordHash, RoleId = roleId, TeamId = teamId, ActorUserId = actorUserId }, ct);
    public Task UpdateAsync(int userId, string email, string displayName, int roleId, int? teamId, bool isActive, string? newPasswordHash, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_User_Update", new { UserId = userId, Email = email, DisplayName = displayName, RoleId = roleId, TeamId = teamId, IsActive = isActive, PasswordHash = newPasswordHash, ActorUserId = actorUserId }, ct);
}

// ============================ AI ============================
public interface IAiRepository
{
    Task<long> InsertLogAsync(AiLogRecord record, CancellationToken ct = default);
    Task<PagedResult<AiLogEntry>> SearchLogAsync(string? operation, string? outcome, int? complaintId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default);
    Task<int> CreateSuggestionAsync(int complaintId, SuggestionType type, string content, decimal? confidence, string promptVersion, long? aiLogId, CancellationToken ct = default);
    Task<AiSuggestion?> GetSuggestionAsync(int suggestionId, CancellationToken ct = default);
    Task<PagedResult<AiSuggestion>> SearchSuggestionsAsync(SuggestionStatus? status, SuggestionType? type, int? complaintId, int page, int pageSize, CancellationToken ct = default);
    Task ReviewSuggestionAsync(int suggestionId, SuggestionStatus decision, string? editedContent, int reviewerUserId, string? note, CancellationToken ct = default);
    Task<List<FeedbackExample>> GetFeedbackExamplesAsync(int categoryId, SuggestionType type, int top, CancellationToken ct = default);
}

public sealed class AiRepository : IAiRepository
{
    private readonly IStoredProcedureExecutor _db;
    public AiRepository(IStoredProcedureExecutor db) => _db = db;

    public async Task<long> InsertLogAsync(AiLogRecord r, CancellationToken ct = default)
        => await _db.ExecuteScalarAsync<long>("dbo.usp_AiLog_Insert", new
        {
            r.ComplaintId, r.UserId, r.Operation, r.Model, r.PromptVersion, r.RequestPayload, r.ResponsePayload,
            r.Outcome, r.ErrorMessage, r.DurationMs, r.PromptTokens, r.CompletionTokens
        }, ct);

    public async Task<PagedResult<AiLogEntry>> SearchLogAsync(string? operation, string? outcome, int? complaintId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default)
    {
        var rows = await _db.QueryAsync<AiLogEntry>("dbo.usp_AiLog_Search",
            new { Operation = operation, Outcome = outcome, ComplaintId = complaintId, FromDate = from, ToDate = to, Page = page, PageSize = pageSize }, ct);
        return new PagedResult<AiLogEntry> { Items = rows, Total = rows.Count == 0 ? 0 : rows[0].TotalCount, Page = page, PageSize = pageSize };
    }

    public async Task<int> CreateSuggestionAsync(int complaintId, SuggestionType type, string content, decimal? confidence, string promptVersion, long? aiLogId, CancellationToken ct = default)
        => await _db.ExecuteScalarAsync<int>("dbo.usp_AiSuggestion_Create",
            new { ComplaintId = complaintId, Type = type, Content = content, Confidence = confidence, PromptVersion = promptVersion, AiLogId = aiLogId }, ct);

    public Task<AiSuggestion?> GetSuggestionAsync(int suggestionId, CancellationToken ct = default)
        => _db.QueryFirstOrDefaultAsync<AiSuggestion>("dbo.usp_AiSuggestion_GetById", new { SuggestionId = suggestionId }, ct);

    public async Task<PagedResult<AiSuggestion>> SearchSuggestionsAsync(SuggestionStatus? status, SuggestionType? type, int? complaintId, int page, int pageSize, CancellationToken ct = default)
    {
        var rows = await _db.QueryAsync<AiSuggestion>("dbo.usp_AiSuggestion_Search",
            new { Status = status, Type = type, ComplaintId = complaintId, Page = page, PageSize = pageSize }, ct);
        return new PagedResult<AiSuggestion> { Items = rows, Total = rows.Count == 0 ? 0 : rows[0].TotalCount, Page = page, PageSize = pageSize };
    }

    public Task ReviewSuggestionAsync(int suggestionId, SuggestionStatus decision, string? editedContent, int reviewerUserId, string? note, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_AiSuggestion_Review",
            new { SuggestionId = suggestionId, Decision = decision, EditedContent = editedContent, ReviewerUserId = reviewerUserId, ReviewNote = note }, ct);

    public Task<List<FeedbackExample>> GetFeedbackExamplesAsync(int categoryId, SuggestionType type, int top, CancellationToken ct = default)
        => _db.QueryAsync<FeedbackExample>("dbo.usp_Ai_GetFeedbackExamples", new { CategoryId = categoryId, Type = type, Top = top }, ct);
}

// ============================ Audit ============================
public interface IAuditRepository
{
    Task LogAsync(int? userId, string action, string? entityType, string? entityId, string? details, string? ipAddress, CancellationToken ct = default);
    Task<PagedResult<AuditEntry>> SearchAsync(string? action, int? userId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default);
}

public sealed class AuditRepository : IAuditRepository
{
    private readonly IStoredProcedureExecutor _db;
    public AuditRepository(IStoredProcedureExecutor db) => _db = db;

    public Task LogAsync(int? userId, string action, string? entityType, string? entityId, string? details, string? ipAddress, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Audit_Log", new { UserId = userId, Action = action, EntityType = entityType, EntityId = entityId, Details = details, IpAddress = ipAddress }, ct);

    public async Task<PagedResult<AuditEntry>> SearchAsync(string? action, int? userId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default)
    {
        var rows = await _db.QueryAsync<AuditEntry>("dbo.usp_Audit_Search",
            new { Action = action, UserId = userId, FromDate = from, ToDate = to, Page = page, PageSize = pageSize }, ct);
        return new PagedResult<AuditEntry> { Items = rows, Total = rows.Count == 0 ? 0 : rows[0].TotalCount, Page = page, PageSize = pageSize };
    }
}

// ============================ Reports ============================
public interface IReportRepository
{
    Task<DashboardSummary> GetDashboardAsync(int? teamId, CancellationToken ct = default);
    Task<List<TrendPoint>> GetTrendAsync(int days, int? teamId, CancellationToken ct = default);
    Task<List<CategoryReportRow>> GetByCategoryAsync(DateTime from, DateTime to, CancellationToken ct = default);
    Task<List<AgentReportRow>> GetAgentPerformanceAsync(DateTime from, DateTime to, CancellationToken ct = default);
    Task<AiEffectivenessReport> GetAiEffectivenessAsync(DateTime from, DateTime to, CancellationToken ct = default);
}

public sealed class ReportRepository : IReportRepository
{
    private readonly IStoredProcedureExecutor _db;
    public ReportRepository(IStoredProcedureExecutor db) => _db = db;

    public Task<DashboardSummary> GetDashboardAsync(int? teamId, CancellationToken ct = default)
        => _db.ReadMultipleAsync("dbo.usp_Report_DashboardSummary", new { TeamId = teamId }, async (r, token) =>
        {
            // The procedure returns four result sets in a fixed order: KPIs, status, priority, sentiment.
            var summary = new DashboardSummary { GeneratedAt = DateTime.UtcNow };
            summary.Kpis = (await RowMapper.ReadAllAsync<DashboardKpis>(r, token)).FirstOrDefault() ?? new DashboardKpis();
            await r.NextResultAsync(token);
            summary.ByStatus = await RowMapper.ReadAllAsync<NameCount>(r, token);
            await r.NextResultAsync(token);
            summary.ByPriority = await RowMapper.ReadAllAsync<NameCount>(r, token);
            await r.NextResultAsync(token);
            summary.BySentiment = await RowMapper.ReadAllAsync<NameCount>(r, token);
            return summary;
        }, ct);

    public Task<List<TrendPoint>> GetTrendAsync(int days, int? teamId, CancellationToken ct = default)
        => _db.QueryAsync<TrendPoint>("dbo.usp_Report_Trend", new { Days = days, TeamId = teamId }, ct);
    public Task<List<CategoryReportRow>> GetByCategoryAsync(DateTime from, DateTime to, CancellationToken ct = default)
        => _db.QueryAsync<CategoryReportRow>("dbo.usp_Report_ByCategory", new { FromDate = from, ToDate = to }, ct);
    public Task<List<AgentReportRow>> GetAgentPerformanceAsync(DateTime from, DateTime to, CancellationToken ct = default)
        => _db.QueryAsync<AgentReportRow>("dbo.usp_Report_AgentPerformance", new { FromDate = from, ToDate = to }, ct);

    public Task<AiEffectivenessReport> GetAiEffectivenessAsync(DateTime from, DateTime to, CancellationToken ct = default)
        => _db.ReadMultipleAsync("dbo.usp_Report_AiEffectiveness", new { FromDate = from, ToDate = to }, async (r, token) =>
        {
            var report = new AiEffectivenessReport { ByType = await RowMapper.ReadAllAsync<AiTypeStat>(r, token) };
            await r.NextResultAsync(token);
            report.Calls = await RowMapper.ReadAllAsync<AiOperationStat>(r, token);
            return report;
        }, ct);
}
