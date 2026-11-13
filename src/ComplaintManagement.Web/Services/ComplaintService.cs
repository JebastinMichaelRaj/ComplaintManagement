using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Repositories;
using ComplaintManagement.Web.Services.Qwen;
using Microsoft.Extensions.Options;

namespace ComplaintManagement.Web.Services;

/// <summary>The acting staff member, passed explicitly so services stay independent of HttpContext.</summary>
public sealed record Actor(int UserId, string Role, int? TeamId)
{
    public bool IsManager => Role is RoleNames.Admin or RoleNames.Supervisor;
}

public sealed class SubmitComplaintRequest
{
    public string CustomerName { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string? CustomerPhone { get; set; }
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public string Channel { get; set; } = "Web";
    public int? CategoryId { get; set; }
    public ComplaintPriority Priority { get; set; } = ComplaintPriority.Medium;
}

public interface IComplaintService
{
    Task<CreateComplaintResult> SubmitAsync(SubmitComplaintRequest request, Actor? staff, CancellationToken ct = default);
    Task<Complaint?> GetAsync(int id, CancellationToken ct = default);
    Task<Complaint?> GetByTrackingAsync(string trackingNumber, string email, CancellationToken ct = default);
    Task<PagedResult<ComplaintListItem>> SearchAsync(ComplaintSearchCriteria criteria, CancellationToken ct = default);
    Task<List<TimelineItem>> GetTimelineAsync(int id, bool staffView, CancellationToken ct = default);
    Task<IReadOnlyList<ComplaintStatus>> GetNextStatusesAsync(ComplaintStatus from, CancellationToken ct = default);

    Task ReclassifyAsync(int id, int? categoryId, ComplaintPriority? priority, Actor actor, CancellationToken ct = default);
    Task TransitionAsync(int id, ComplaintStatus to, string? note, Actor actor, CancellationToken ct = default);
    Task AssignAsync(int id, int assigneeUserId, Actor actor, CancellationToken ct = default);
    Task ClaimAsync(int id, Actor actor, CancellationToken ct = default);
    Task EscalateAsync(int id, string reason, Actor actor, CancellationToken ct = default);
    Task ResolveAsync(int id, string summary, OutcomeKind outcome, Actor actor, CancellationToken ct = default);
    Task DeleteAsync(int id, Actor actor, CancellationToken ct = default);
    Task AddStaffMessageAsync(int id, MessageDirection direction, string body, int? aiSuggestionId, Actor actor, CancellationToken ct = default);
    Task AddCustomerReplyAsync(string trackingNumber, string email, string body, CancellationToken ct = default);
    Task RecordSatisfactionAsync(string trackingNumber, string email, byte rating, string? comment, CancellationToken ct = default);

    Task<BulkResult> BulkAssignAsync(IReadOnlyCollection<int> ids, int assigneeUserId, Actor actor, CancellationToken ct = default);
    Task<BulkResult> BulkTransitionAsync(IReadOnlyCollection<int> ids, ComplaintStatus to, string? note, Actor actor, CancellationToken ct = default);
    int QueueAnalysis(IEnumerable<int> ids, Actor actor);
    Task<IReadOnlyList<int>> RunSlaSweepAsync(Actor actor, CancellationToken ct = default);
}

public sealed class ComplaintService : IComplaintService
{
    public const int MaxBulk = 200;

    private readonly IComplaintRepository _repo;
    private readonly IWorkflowProvider _workflow;
    private readonly IRoutingService _routing;
    private readonly IAiJobQueue _queue;
    private readonly QwenOptions _qwen;

    public ComplaintService(IComplaintRepository repo, IWorkflowProvider workflow, IRoutingService routing, IAiJobQueue queue, IOptions<QwenOptions> qwen)
    { _repo = repo; _workflow = workflow; _routing = routing; _queue = queue; _qwen = qwen.Value; }

    // ---------------------------------------------------------------- intake
    public async Task<CreateComplaintResult> SubmitAsync(SubmitComplaintRequest r, Actor? staff, CancellationToken ct = default)
    {
        Require(r.CustomerName, "Name", 120); Require(r.CustomerEmail, "Email", 256); Require(r.Subject, "Subject", 200); Require(r.Description, "Description", 4000);
        if (!r.CustomerEmail.Contains('@')) throw new BusinessRuleException("Please enter a valid email address.");

        var created = await _repo.CreateAsync(new NewComplaint
        {
            CustomerName = r.CustomerName.Trim(), CustomerEmail = r.CustomerEmail.Trim(), CustomerPhone = r.CustomerPhone?.Trim(),
            Subject = r.Subject.Trim(), Description = r.Description.Trim(), Channel = string.IsNullOrWhiteSpace(r.Channel) ? "Web" : r.Channel,
            CategoryId = r.CategoryId, Priority = r.Priority, CreatedByUserId = staff?.UserId
        }, ct);

        // Deterministic routing first (default queue if uncategorised), so the complaint is never unowned...
        await _routing.RouteComplaintAsync(created.ComplaintId, staff?.UserId, ct);
        // ...then ask Qwen in the background; its analysis waits in the review queue.
        if (_qwen.AutoAnalyzeOnSubmit && _qwen.IsConfigured)
            _queue.TryEnqueue(new AiJob(created.ComplaintId, staff?.UserId, DraftResponse: false));
        return created;
    }

    // ---------------------------------------------------------------- reads
    public Task<Complaint?> GetAsync(int id, CancellationToken ct = default) => _repo.GetByIdAsync(id, ct);
    public Task<Complaint?> GetByTrackingAsync(string trackingNumber, string email, CancellationToken ct = default)
        => _repo.GetByTrackingAsync(trackingNumber.Trim().ToUpperInvariant(), email.Trim(), ct);

    private static readonly HashSet<string> SortColumns = new(StringComparer.OrdinalIgnoreCase) { "CreatedAt", "Priority", "SlaDueAt", "Status" };

    public Task<PagedResult<ComplaintListItem>> SearchAsync(ComplaintSearchCriteria c, CancellationToken ct = default)
    {
        // Normalise untrusted query-string values before they reach the procedure.
        c.Page = Math.Max(1, c.Page);
        c.PageSize = Math.Clamp(c.PageSize, 5, 5000);
        if (!SortColumns.Contains(c.SortBy)) c.SortBy = "CreatedAt";
        c.SortDir = string.Equals(c.SortDir, "ASC", StringComparison.OrdinalIgnoreCase) ? "ASC" : "DESC";
        if (c.Search is { Length: > 200 }) c.Search = c.Search[..200];
        if (string.IsNullOrWhiteSpace(c.Search)) c.Search = null;
        return _repo.SearchAsync(c, ct);
    }

    public Task<List<TimelineItem>> GetTimelineAsync(int id, bool staffView, CancellationToken ct = default)
        => _repo.GetTimelineAsync(id, staffView, ct);

    public async Task<IReadOnlyList<ComplaintStatus>> GetNextStatusesAsync(ComplaintStatus from, CancellationToken ct = default)
        => (await _workflow.GetAsync(ct)).Next(from);

    // ---------------------------------------------------------------- staff actions
    public async Task ReclassifyAsync(int id, int? categoryId, ComplaintPriority? priority, Actor actor, CancellationToken ct = default)
    {
        var complaint = await LoadForActorAsync(id, actor, ct);
        var categoryChanged = categoryId is not null && categoryId != complaint.CategoryId;
        var priorityChanged = priority is not null && priority != complaint.Priority;
        if (!categoryChanged && !priorityChanged) return;

        await _repo.UpdateAsync(id, null, null, categoryId, priority, actor.UserId, ct);
        // Category or severity changed, so the routing rules may now point somewhere else.
        await _routing.RouteComplaintAsync(id, actor.UserId, ct);
    }

    public async Task TransitionAsync(int id, ComplaintStatus to, string? note, Actor actor, CancellationToken ct = default)
    {
        if (to is ComplaintStatus.Assigned or ComplaintStatus.Resolved or ComplaintStatus.Escalated)
            throw new BusinessRuleException($"Use the dedicated Assign / Resolve / Escalate action to move a complaint to {to}.");
        var complaint = await LoadForActorAsync(id, actor, ct);
        (await _workflow.GetAsync(ct)).EnsureAllowed(complaint.Status, to, note);   // fail fast, before touching the database
        await _repo.TransitionAsync(id, to, actor.UserId, note?.Trim(), ct);
    }

    public async Task AssignAsync(int id, int assigneeUserId, Actor actor, CancellationToken ct = default)
    {
        if (!actor.IsManager) throw new ForbiddenException("Only supervisors and admins can assign complaints to others.");
        await _repo.AssignAsync(id, assigneeUserId, actor.UserId, ct);
    }

    public async Task ClaimAsync(int id, Actor actor, CancellationToken ct = default)
    {
        var complaint = await _repo.GetByIdAsync(id, ct) ?? throw new BusinessRuleException("Complaint not found.");
        if (complaint.AssignedUserId is not null && complaint.AssignedUserId != actor.UserId && !actor.IsManager)
            throw new ForbiddenException("This complaint is already assigned to someone else.");
        await _repo.AssignAsync(id, actor.UserId, actor.UserId, ct);
    }

    public async Task EscalateAsync(int id, string reason, Actor actor, CancellationToken ct = default)
    {
        Require(reason, "Reason", 1000);
        var complaint = await LoadForActorAsync(id, actor, ct);
        (await _workflow.GetAsync(ct)).EnsureAllowed(complaint.Status, ComplaintStatus.Escalated, reason);
        await _repo.EscalateAsync(id, reason.Trim(), actor.UserId, ct);
    }

    public async Task ResolveAsync(int id, string summary, OutcomeKind outcome, Actor actor, CancellationToken ct = default)
    {
        Require(summary, "Resolution summary", 2000);
        var complaint = await LoadForActorAsync(id, actor, ct);
        (await _workflow.GetAsync(ct)).EnsureAllowed(complaint.Status, ComplaintStatus.Resolved, summary);
        await _repo.ResolveAsync(id, summary.Trim(), outcome, actor.UserId, ct);
    }

    public Task DeleteAsync(int id, Actor actor, CancellationToken ct = default)
        => actor.Role == RoleNames.Admin ? _repo.DeleteAsync(id, actor.UserId, ct) : throw new ForbiddenException("Only administrators can delete complaints.");

    public async Task AddStaffMessageAsync(int id, MessageDirection direction, string body, int? aiSuggestionId, Actor actor, CancellationToken ct = default)
    {
        if (direction == MessageDirection.Inbound) throw new BusinessRuleException("Staff cannot add inbound messages.");
        Require(body, "Message", 4000);
        await LoadForActorAsync(id, actor, ct);
        await _repo.AddCommunicationAsync(new NewCommunication
        {
            ComplaintId = id, Direction = direction, Channel = "Web", Body = body.Trim(), AuthorUserId = actor.UserId,
            AiSuggestionId = direction == MessageDirection.Outbound ? aiSuggestionId : null   // links an approved AI draft to the sent message
        }, ct);
    }

    public async Task AddCustomerReplyAsync(string trackingNumber, string email, string body, CancellationToken ct = default)
    {
        Require(body, "Message", 4000);
        var complaint = await GetByTrackingAsync(trackingNumber, email, ct) ?? throw new BusinessRuleException("We could not find that complaint.");
        await _repo.AddCommunicationAsync(new NewCommunication { ComplaintId = complaint.ComplaintId, Direction = MessageDirection.Inbound, Channel = "Web", Body = body.Trim() }, ct);
    }

    public async Task RecordSatisfactionAsync(string trackingNumber, string email, byte rating, string? comment, CancellationToken ct = default)
    {
        var complaint = await GetByTrackingAsync(trackingNumber, email, ct) ?? throw new BusinessRuleException("We could not find that complaint.");
        if (complaint.SatisfactionRating is not null) throw new BusinessRuleException("This complaint has already been rated.");
        if (rating is < 1 or > 5) throw new BusinessRuleException("Rating must be between 1 and 5.");
        await _repo.RecordSatisfactionAsync(complaint.ComplaintId, rating, comment?.Trim(), ct);
    }

    // ---------------------------------------------------------------- bulk / batch
    public Task<BulkResult> BulkAssignAsync(IReadOnlyCollection<int> ids, int assigneeUserId, Actor actor, CancellationToken ct = default)
    {
        if (!actor.IsManager) throw new ForbiddenException("Bulk assignment requires a supervisor or admin.");
        return _repo.BulkAssignAsync(CheckBulk(ids), assigneeUserId, actor.UserId, ct);
    }

    public async Task<BulkResult> BulkTransitionAsync(IReadOnlyCollection<int> ids, ComplaintStatus to, string? note, Actor actor, CancellationToken ct = default)
    {
        if (!actor.IsManager) throw new ForbiddenException("Bulk status changes require a supervisor or admin.");
        if (to is ComplaintStatus.Assigned or ComplaintStatus.Resolved or ComplaintStatus.Escalated)
            throw new BusinessRuleException($"{to} cannot be set in bulk.");
        return await _repo.BulkTransitionAsync(CheckBulk(ids), to, actor.UserId, note?.Trim(), ct);
    }

    public int QueueAnalysis(IEnumerable<int> ids, Actor actor)
    {
        if (!_qwen.IsConfigured) throw new BusinessRuleException("Qwen is not configured. Set the Qwen__ApiKey environment variable.");
        var queued = 0;
        foreach (var id in CheckBulk(ids.ToList()))
            if (_queue.TryEnqueue(new AiJob(id, actor.UserId, DraftResponse: false))) queued++;
        return queued;
    }

    public Task<IReadOnlyList<int>> RunSlaSweepAsync(Actor actor, CancellationToken ct = default)
        => actor.IsManager ? _repo.AutoEscalateOverdueAsync(actor.UserId, ct) : throw new ForbiddenException("Only supervisors and admins can run the SLA sweep.");

    // ---------------------------------------------------------------- helpers
    /// <summary>Loads the complaint and enforces: agents may only act on unassigned complaints or their own.</summary>
    private async Task<Complaint> LoadForActorAsync(int id, Actor actor, CancellationToken ct)
    {
        var complaint = await _repo.GetByIdAsync(id, ct) ?? throw new BusinessRuleException("Complaint not found.");
        EnsureCanAct(complaint, actor);
        return complaint;
    }

    public static void EnsureCanAct(Complaint complaint, Actor actor)
    {
        if (actor.IsManager) return;
        if (complaint.AssignedUserId is not null && complaint.AssignedUserId != actor.UserId)
            throw new ForbiddenException("This complaint is assigned to another agent.");
    }

    private static IReadOnlyCollection<int> CheckBulk(IReadOnlyCollection<int> ids)
    {
        var distinct = ids.Distinct().ToList();
        if (distinct.Count == 0) throw new BusinessRuleException("Select at least one complaint.");
        if (distinct.Count > MaxBulk) throw new BusinessRuleException($"At most {MaxBulk} complaints can be processed at once.");
        return distinct;
    }

    private static void Require(string? value, string field, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new BusinessRuleException($"{field} is required.");
        if (value.Trim().Length > max) throw new BusinessRuleException($"{field} must be at most {max} characters.");
    }
}
