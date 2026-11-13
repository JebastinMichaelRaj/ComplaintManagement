using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Repositories;
using ComplaintManagement.Web.Services;
using ComplaintManagement.Web.Services.Qwen;
using Microsoft.Extensions.Options;

namespace ComplaintManagement.Tests;

/// <summary>Scriptable stand-in for Qwen: no network, records every request it receives.</summary>
public sealed class FakeQwenClient : IQwenClient
{
    private readonly Queue<Func<QwenRequest, QwenCompletion>> _script = new();
    public List<QwenRequest> Requests { get; } = new();
    public string ModelName => "qwen-test";

    public FakeQwenClient Returns(string content, int? promptTokens = 100, int? completionTokens = 50)
    { _script.Enqueue(_ => new QwenCompletion(content, "qwen-test", promptTokens, completionTokens, 12)); return this; }
    public FakeQwenClient Throws(string message = "boom")
    { _script.Enqueue(_ => throw new QwenException(message, 500)); return this; }

    public Task<QwenCompletion> CompleteAsync(QwenRequest request, CancellationToken ct = default)
    {
        Requests.Add(request);
        return Task.FromResult(_script.Dequeue()(request));
    }
}

public sealed class FakeAiRepository : IAiRepository
{
    public List<AiLogRecord> Logs { get; } = new();
    public List<(int ComplaintId, SuggestionType Type, string Content, decimal? Confidence, string PromptVersion, long? LogId)> Created { get; } = new();
    public Dictionary<int, AiSuggestion> Suggestions { get; } = new();
    public List<(int Id, SuggestionStatus Decision, string? Edited, int Reviewer)> Reviews { get; } = new();
    public List<FeedbackExample> Examples { get; } = new();
    private int _nextId = 1;

    public Task<long> InsertLogAsync(AiLogRecord record, CancellationToken ct = default) { Logs.Add(record); return Task.FromResult((long)Logs.Count); }
    public Task<int> CreateSuggestionAsync(int complaintId, SuggestionType type, string content, decimal? confidence, string promptVersion, long? aiLogId, CancellationToken ct = default)
    { Created.Add((complaintId, type, content, confidence, promptVersion, aiLogId)); return Task.FromResult(_nextId++); }
    public Task<AiSuggestion?> GetSuggestionAsync(int id, CancellationToken ct = default) => Task.FromResult(Suggestions.GetValueOrDefault(id));
    public Task ReviewSuggestionAsync(int id, SuggestionStatus decision, string? edited, int reviewer, string? note, CancellationToken ct = default)
    { Reviews.Add((id, decision, edited, reviewer)); return Task.CompletedTask; }
    public Task<List<FeedbackExample>> GetFeedbackExamplesAsync(int categoryId, SuggestionType type, int top, CancellationToken ct = default)
        => Task.FromResult(Examples.Where(e => e.SuggestionType == type.ToString()).Take(top).ToList());
    public Task<PagedResult<AiLogEntry>> SearchLogAsync(string? o, string? oc, int? c, DateTime? f, DateTime? t, int p, int ps, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<PagedResult<AiSuggestion>> SearchSuggestionsAsync(SuggestionStatus? s, SuggestionType? t, int? c, int p, int ps, CancellationToken ct = default) => throw new NotImplementedException();
}

public sealed class FakeComplaintRepository : IComplaintRepository
{
    public Dictionary<int, Complaint> Complaints { get; } = new();
    public List<string> Calls { get; } = new();
    public List<(int ComplaintId, int CategoryId, ComplaintPriority Priority, SentimentKind Sentiment)> AppliedAnalyses { get; } = new();
    public List<(int ComplaintId, int TeamId, int Sla, int? RuleId)> Routed { get; } = new();
    public List<ComplaintStatus> Transitions { get; } = new();
    public ComplaintSearchCriteria? LastSearch { get; private set; }

    public Task<CreateComplaintResult> CreateAsync(NewComplaint c, CancellationToken ct = default)
    {
        var id = Complaints.Count + 1;
        Complaints[id] = new Complaint { ComplaintId = id, TrackingNumber = $"CMP-{100000 + id}", Subject = c.Subject, Description = c.Description, CategoryId = c.CategoryId, Priority = c.Priority, Status = ComplaintStatus.New };
        Calls.Add("Create");
        return Task.FromResult(new CreateComplaintResult { ComplaintId = id, TrackingNumber = Complaints[id].TrackingNumber });
    }
    public Task<Complaint?> GetByIdAsync(int id, CancellationToken ct = default) => Task.FromResult(Complaints.GetValueOrDefault(id));
    public Task<Complaint?> GetByTrackingAsync(string t, string e, CancellationToken ct = default) => Task.FromResult(Complaints.Values.FirstOrDefault(c => c.TrackingNumber == t));
    public Task<PagedResult<ComplaintListItem>> SearchAsync(ComplaintSearchCriteria c, CancellationToken ct = default) { LastSearch = c; return Task.FromResult(new PagedResult<ComplaintListItem>()); }
    public Task UpdateAsync(int id, string? s, string? d, int? cat, ComplaintPriority? p, int? a, CancellationToken ct = default)
    { Calls.Add("Update"); if (cat is not null) Complaints[id].CategoryId = cat; if (p is not null) Complaints[id].Priority = p.Value; return Task.CompletedTask; }
    public Task DeleteAsync(int id, int? a, CancellationToken ct = default) { Calls.Add("Delete"); return Task.CompletedTask; }
    public Task ApplyAnalysisAsync(int id, int cat, ComplaintPriority p, SentimentKind s, decimal? score, int? a, int? sug, CancellationToken ct = default)
    { AppliedAnalyses.Add((id, cat, p, s)); Complaints[id].CategoryId = cat; Complaints[id].Priority = p; return Task.CompletedTask; }
    public Task RouteAsync(int id, int team, int sla, int? rule, int? a, CancellationToken ct = default) { Routed.Add((id, team, sla, rule)); Complaints[id].Status = ComplaintStatus.Triaged; return Task.CompletedTask; }
    public Task TransitionAsync(int id, ComplaintStatus to, int? a, string? note, CancellationToken ct = default) { Calls.Add("Transition"); Transitions.Add(to); return Task.CompletedTask; }
    public Task AssignAsync(int id, int u, int? a, CancellationToken ct = default) { Calls.Add("Assign"); return Task.CompletedTask; }
    public Task EscalateAsync(int id, string r, int? a, CancellationToken ct = default) { Calls.Add("Escalate"); return Task.CompletedTask; }
    public Task<IReadOnlyList<int>> AutoEscalateOverdueAsync(int? a, CancellationToken ct = default) { Calls.Add("Sweep"); return Task.FromResult<IReadOnlyList<int>>(new[] { 1 }); }
    public Task ResolveAsync(int id, string s, OutcomeKind o, int? a, CancellationToken ct = default) { Calls.Add("Resolve"); return Task.CompletedTask; }
    public Task RecordSatisfactionAsync(int id, byte r, string? c, CancellationToken ct = default) { Calls.Add("Rate"); return Task.CompletedTask; }
    public Task<BulkResult> BulkAssignAsync(IEnumerable<int> ids, int u, int? a, CancellationToken ct = default) { Calls.Add("BulkAssign"); return Task.FromResult(new BulkResult { Updated = ids.Count() }); }
    public Task<BulkResult> BulkTransitionAsync(IEnumerable<int> ids, ComplaintStatus to, int? a, string? n, CancellationToken ct = default) { Calls.Add("BulkTransition"); return Task.FromResult(new BulkResult { Updated = ids.Count() }); }
    public Task AddCommunicationAsync(NewCommunication m, CancellationToken ct = default) { Calls.Add("Message:" + m.Direction); return Task.CompletedTask; }
    public Task<List<TimelineItem>> GetTimelineAsync(int id, bool i, CancellationToken ct = default) => Task.FromResult(new List<TimelineItem>());
}

public sealed class FakeLookupRepository : ILookupRepository
{
    public List<Category> Categories { get; set; } = TestData.Categories();
    public List<Team> Teams { get; set; } = TestData.Teams();
    public List<RoutingRule> Rules { get; set; } = TestData.Rules();
    public Task<List<Category>> GetCategoriesAsync(bool inc = false, CancellationToken ct = default) => Task.FromResult(Categories);
    public Task<List<Team>> GetTeamsAsync(CancellationToken ct = default) => Task.FromResult(Teams);
    public Task<List<Role>> GetRolesAsync(CancellationToken ct = default) => Task.FromResult(new List<Role>());
    public Task<List<RoutingRule>> GetRoutingRulesAsync(CancellationToken ct = default) => Task.FromResult(Rules);
    public Task<List<WorkflowTransition>> GetTransitionsAsync(CancellationToken ct = default) => Task.FromResult(TestData.Transitions());
    public Task UpsertCategoryAsync(int? id, string n, string? d, bool a, int? u, CancellationToken ct = default) => Task.CompletedTask;
    public Task UpsertRoutingRuleAsync(int? id, int? c, byte m, int t, int s, bool a, int? u, CancellationToken ct = default) => Task.CompletedTask;
    public Task DeleteRoutingRuleAsync(int id, int? u, CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class FakeJobQueue : IAiJobQueue
{
    public List<AiJob> Jobs { get; } = new();
    public bool TryEnqueue(AiJob job) { Jobs.Add(job); return true; }
    public IAsyncEnumerable<AiJob> ReadAllAsync(CancellationToken ct) => throw new NotSupportedException();
}

public sealed class FakeRoutingService : IRoutingService
{
    public List<int> Routed { get; } = new();
    public Task<RoutingDecision?> RouteComplaintAsync(int id, int? actor, CancellationToken ct = default) { Routed.Add(id); return Task.FromResult<RoutingDecision?>(null); }
}

public sealed class FakeWorkflowProvider : IWorkflowProvider
{
    public Task<WorkflowRules> GetAsync(CancellationToken ct = default) => Task.FromResult(new WorkflowRules(TestData.Transitions()));
}

public static class TestData
{
    public static List<Category> Categories() => new()
    {
        new() { CategoryId = 1, Name = "Billing", Description = "Charges and refunds", IsActive = true },
        new() { CategoryId = 2, Name = "Technical", Description = "App problems", IsActive = true },
        new() { CategoryId = 3, Name = "Other", IsActive = true },
        new() { CategoryId = 9, Name = "Retired", IsActive = false }
    };

    public static List<Team> Teams() => new()
    {
        new() { TeamId = 10, Name = "Customer Care", IsDefaultTeam = true },
        new() { TeamId = 11, Name = "Billing Support" },
        new() { TeamId = 12, Name = "Technical Support" },
        new() { TeamId = 13, Name = "Escalations", IsEscalationTeam = true }
    };

    /// <summary>Same shape as database/03_ReferenceData.sql.</summary>
    public static List<RoutingRule> Rules() => new()
    {
        new() { RuleId = 1, CategoryId = 1, MinPriority = 1, TeamId = 11, SlaHours = 48, IsActive = true },
        new() { RuleId = 2, CategoryId = 1, MinPriority = 3, TeamId = 11, SlaHours = 24, IsActive = true },
        new() { RuleId = 3, CategoryId = 2, MinPriority = 1, TeamId = 12, SlaHours = 48, IsActive = true },
        new() { RuleId = 4, CategoryId = null, MinPriority = 1, TeamId = 10, SlaHours = 72, IsActive = true },
        new() { RuleId = 5, CategoryId = null, MinPriority = 4, TeamId = 13, SlaHours = 4, IsActive = true }
    };

    public static List<WorkflowTransition> Transitions()
    {
        WorkflowTransition T(ComplaintStatus f, ComplaintStatus t, bool note = false) => new() { FromStatus = f, ToStatus = t, RequiresNote = note };
        var (N, Tr, A, I, P, E, R, C) = (ComplaintStatus.New, ComplaintStatus.Triaged, ComplaintStatus.Assigned, ComplaintStatus.InProgress,
            ComplaintStatus.PendingCustomer, ComplaintStatus.Escalated, ComplaintStatus.Resolved, ComplaintStatus.Closed);
        return new()
        {
            T(N, Tr), T(N, A), T(N, E), T(N, C, true), T(Tr, A), T(Tr, E), T(Tr, C, true), T(A, I), T(A, E), T(I, P), T(I, E), T(I, R),
            T(P, I), T(P, R), T(P, C, true), T(E, A), T(E, I), T(E, R), T(R, C), T(R, I, true)
        };
    }

    public static Complaint Complaint(int id = 1, ComplaintStatus status = ComplaintStatus.New, int? categoryId = null, ComplaintPriority priority = ComplaintPriority.Medium, string description = "My card was charged twice.")
        => new() { ComplaintId = id, TrackingNumber = "CMP-100001", Subject = "Double charge", Description = description, Channel = "Web", Status = status, CategoryId = categoryId, Priority = priority };

    public const string ValidAnalysisJson = """{"category":"Billing","sentiment":"Negative","sentimentScore":-0.7,"priority":"High","confidence":0.9,"summary":"Double charge.","rationale":"Money involved."}""";
    public const string ValidDraftJson = """{"response":"Dear customer, we are sorry. We are refunding the duplicate charge.","resolutionSteps":["Check payments","Refund duplicate"],"rationale":"Clear duplicate.","confidence":0.8}""";

    public static IOptions<QwenOptions> Options(string apiKey = "test-key", bool autoAnalyze = true, bool autoDraft = true)
        => Microsoft.Extensions.Options.Options.Create(new QwenOptions { ApiKey = apiKey, AutoAnalyzeOnSubmit = autoAnalyze, AutoDraftAfterAnalysisApproval = autoDraft, FeedbackExamples = 3, RetryBaseDelayMs = 0, MaxRetries = 2 });
}
