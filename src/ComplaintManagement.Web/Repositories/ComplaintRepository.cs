using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;

namespace ComplaintManagement.Web.Repositories;

/// <summary>Complaint persistence. Each method maps 1:1 onto a stored procedure and contains no logic.</summary>
public interface IComplaintRepository
{
    Task<CreateComplaintResult> CreateAsync(NewComplaint complaint, CancellationToken ct = default);
    Task<Complaint?> GetByIdAsync(int complaintId, CancellationToken ct = default);
    Task<Complaint?> GetByTrackingAsync(string trackingNumber, string email, CancellationToken ct = default);
    Task<PagedResult<ComplaintListItem>> SearchAsync(ComplaintSearchCriteria criteria, CancellationToken ct = default);
    Task UpdateAsync(int complaintId, string? subject, string? description, int? categoryId, ComplaintPriority? priority, int? actorUserId, CancellationToken ct = default);
    Task DeleteAsync(int complaintId, int? actorUserId, CancellationToken ct = default);
    Task ApplyAnalysisAsync(int complaintId, int categoryId, ComplaintPriority priority, SentimentKind sentiment, decimal? sentimentScore, int? actorUserId, int? suggestionId, CancellationToken ct = default);
    Task RouteAsync(int complaintId, int teamId, int slaHours, int? ruleId, int? actorUserId, CancellationToken ct = default);
    Task TransitionAsync(int complaintId, ComplaintStatus to, int? actorUserId, string? note, CancellationToken ct = default);
    Task AssignAsync(int complaintId, int assigneeUserId, int? actorUserId, CancellationToken ct = default);
    Task EscalateAsync(int complaintId, string reason, int? actorUserId, CancellationToken ct = default);
    Task<IReadOnlyList<int>> AutoEscalateOverdueAsync(int? actorUserId, CancellationToken ct = default);
    Task ResolveAsync(int complaintId, string summary, OutcomeKind outcome, int? actorUserId, CancellationToken ct = default);
    Task RecordSatisfactionAsync(int complaintId, byte rating, string? comment, CancellationToken ct = default);
    Task<BulkResult> BulkAssignAsync(IEnumerable<int> ids, int assigneeUserId, int? actorUserId, CancellationToken ct = default);
    Task<BulkResult> BulkTransitionAsync(IEnumerable<int> ids, ComplaintStatus to, int? actorUserId, string? note, CancellationToken ct = default);
    Task AddCommunicationAsync(NewCommunication message, CancellationToken ct = default);
    Task<List<TimelineItem>> GetTimelineAsync(int complaintId, bool includeInternal, CancellationToken ct = default);
}

public sealed class ComplaintRepository : IComplaintRepository
{
    private readonly IStoredProcedureExecutor _db;
    public ComplaintRepository(IStoredProcedureExecutor db) => _db = db;

    public async Task<CreateComplaintResult> CreateAsync(NewComplaint c, CancellationToken ct = default)
        => (await _db.QueryFirstOrDefaultAsync<CreateComplaintResult>("dbo.usp_Complaint_Create", new
        {
            c.CustomerName, c.CustomerEmail, c.CustomerPhone, c.Subject, c.Description, c.Channel,
            c.CategoryId, c.Priority, c.CreatedByUserId
        }, ct))!;

    public Task<Complaint?> GetByIdAsync(int complaintId, CancellationToken ct = default)
        => _db.QueryFirstOrDefaultAsync<Complaint>("dbo.usp_Complaint_GetById", new { ComplaintId = complaintId }, ct);

    public Task<Complaint?> GetByTrackingAsync(string trackingNumber, string email, CancellationToken ct = default)
        => _db.QueryFirstOrDefaultAsync<Complaint>("dbo.usp_Complaint_GetByTracking", new { TrackingNumber = trackingNumber, Email = email }, ct);

    public async Task<PagedResult<ComplaintListItem>> SearchAsync(ComplaintSearchCriteria f, CancellationToken ct = default)
    {
        var rows = await _db.QueryAsync<ComplaintListItem>("dbo.usp_Complaint_Search", new
        {
            f.Search, f.Status, f.OpenOnly, f.Priority, f.CategoryId, f.TeamId, f.AssignedUserId, f.Unassigned, f.Sentiment,
            f.FromDate, f.ToDate, f.OnlyOverdue, f.SortBy, f.SortDir, f.Page, f.PageSize
        }, ct);
        return new PagedResult<ComplaintListItem> { Items = rows, Total = rows.Count == 0 ? 0 : rows[0].TotalCount, Page = f.Page, PageSize = f.PageSize };
    }

    public Task UpdateAsync(int complaintId, string? subject, string? description, int? categoryId, ComplaintPriority? priority, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_Update", new { ComplaintId = complaintId, Subject = subject, Description = description, CategoryId = categoryId, Priority = priority, ActorUserId = actorUserId }, ct);

    public Task DeleteAsync(int complaintId, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_Delete", new { ComplaintId = complaintId, ActorUserId = actorUserId }, ct);

    public Task ApplyAnalysisAsync(int complaintId, int categoryId, ComplaintPriority priority, SentimentKind sentiment, decimal? sentimentScore, int? actorUserId, int? suggestionId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_ApplyAnalysis", new
        {
            ComplaintId = complaintId, CategoryId = categoryId, Priority = priority, Sentiment = sentiment,
            SentimentScore = sentimentScore, ActorUserId = actorUserId, SuggestionId = suggestionId
        }, ct);

    public Task RouteAsync(int complaintId, int teamId, int slaHours, int? ruleId, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_Route", new { ComplaintId = complaintId, TeamId = teamId, SlaHours = slaHours, RuleId = ruleId, ActorUserId = actorUserId }, ct);

    public Task TransitionAsync(int complaintId, ComplaintStatus to, int? actorUserId, string? note, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_Transition", new { ComplaintId = complaintId, ToStatus = to, ActorUserId = actorUserId, Note = note }, ct);

    public Task AssignAsync(int complaintId, int assigneeUserId, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_Assign", new { ComplaintId = complaintId, AssignedUserId = assigneeUserId, ActorUserId = actorUserId }, ct);

    public Task EscalateAsync(int complaintId, string reason, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_Escalate", new { ComplaintId = complaintId, Reason = reason, ActorUserId = actorUserId }, ct);

    public async Task<IReadOnlyList<int>> AutoEscalateOverdueAsync(int? actorUserId, CancellationToken ct = default)
        => (await _db.QueryAsync<IdRow>("dbo.usp_Complaint_AutoEscalateOverdue", new { ActorUserId = actorUserId }, ct)).Select(r => r.ComplaintId).ToList();

    public Task ResolveAsync(int complaintId, string summary, OutcomeKind outcome, int? actorUserId, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_Resolve", new { ComplaintId = complaintId, ResolutionSummary = summary, ResolutionOutcome = outcome, ActorUserId = actorUserId }, ct);

    public Task RecordSatisfactionAsync(int complaintId, byte rating, string? comment, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Complaint_RecordSatisfaction", new { ComplaintId = complaintId, Rating = rating, Comment = comment }, ct);

    public async Task<BulkResult> BulkAssignAsync(IEnumerable<int> ids, int assigneeUserId, int? actorUserId, CancellationToken ct = default)
        => (await _db.QueryFirstOrDefaultAsync<BulkResult>("dbo.usp_Complaint_BulkAssign",
            new { Ids = TvpParam.IdList(ids), AssignedUserId = assigneeUserId, ActorUserId = actorUserId }, ct)) ?? new BulkResult();

    public async Task<BulkResult> BulkTransitionAsync(IEnumerable<int> ids, ComplaintStatus to, int? actorUserId, string? note, CancellationToken ct = default)
        => (await _db.QueryFirstOrDefaultAsync<BulkResult>("dbo.usp_Complaint_BulkTransition",
            new { Ids = TvpParam.IdList(ids), ToStatus = to, ActorUserId = actorUserId, Note = note }, ct)) ?? new BulkResult();

    public Task AddCommunicationAsync(NewCommunication m, CancellationToken ct = default)
        => _db.ExecuteAsync("dbo.usp_Communication_Add", new { m.ComplaintId, m.Direction, m.Channel, m.Body, m.AuthorUserId, m.AiSuggestionId }, ct);

    public Task<List<TimelineItem>> GetTimelineAsync(int complaintId, bool includeInternal, CancellationToken ct = default)
        => _db.QueryAsync<TimelineItem>("dbo.usp_Timeline_Get", new { ComplaintId = complaintId, IncludeInternal = includeInternal }, ct);
}
