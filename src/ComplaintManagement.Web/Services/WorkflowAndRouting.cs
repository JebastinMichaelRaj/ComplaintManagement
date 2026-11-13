using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace ComplaintManagement.Web.Services;

/// <summary>
/// In-memory view of dbo.WorkflowTransitions. The database remains the enforcer (stored procedures re-check every
/// change); this class gives the UI and services early, friendly validation and the list of "next" actions.
/// </summary>
public sealed class WorkflowRules
{
    private readonly Dictionary<(ComplaintStatus, ComplaintStatus), bool> _edges;

    public WorkflowRules(IEnumerable<WorkflowTransition> transitions)
        => _edges = transitions.ToDictionary(t => (t.FromStatus, t.ToStatus), t => t.RequiresNote);

    public bool CanTransition(ComplaintStatus from, ComplaintStatus to) => _edges.ContainsKey((from, to));

    public bool RequiresNote(ComplaintStatus from, ComplaintStatus to) => _edges.TryGetValue((from, to), out var n) && n;

    public IReadOnlyList<ComplaintStatus> Next(ComplaintStatus from)
        => _edges.Keys.Where(k => k.Item1 == from).Select(k => k.Item2).OrderBy(s => (int)s).ToList();

    /// <summary>Throws BusinessRuleException when the move is illegal or a required note is missing.</summary>
    public void EnsureAllowed(ComplaintStatus from, ComplaintStatus to, string? note)
    {
        if (!CanTransition(from, to))
            throw new BusinessRuleException($"Transition {from} -> {to} is not allowed.");
        if (RequiresNote(from, to) && string.IsNullOrWhiteSpace(note))
            throw new BusinessRuleException("A note is required for this transition.");
    }
}

public interface IWorkflowProvider
{
    Task<WorkflowRules> GetAsync(CancellationToken ct = default);
}

public sealed class WorkflowProvider : IWorkflowProvider
{
    private readonly ILookupRepository _lookups;
    private readonly IMemoryCache _cache;
    public WorkflowProvider(ILookupRepository lookups, IMemoryCache cache) { _lookups = lookups; _cache = cache; }

    public async Task<WorkflowRules> GetAsync(CancellationToken ct = default)
        => (await _cache.GetOrCreateAsync("workflow-rules", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return new WorkflowRules(await _lookups.GetTransitionsAsync(ct));
        }))!;
}

// ===================================================================
public sealed record RoutingDecision(int TeamId, int SlaHours, int? RuleId, bool UsedDefault);

/// <summary>Pure routing logic (no I/O) so it can be unit tested exhaustively.</summary>
public static class RoutingEngine
{
    public const int DefaultSlaHours = 72;

    /// <summary>
    /// Candidate rules are active, match the category (or are wildcards) and have MinPriority &lt;= complaint priority.
    /// The winner has the highest MinPriority (so Critical rules beat everything), then category-specific beats wildcard,
    /// then the lowest RuleId. With no match the default team is used.
    /// </summary>
    public static RoutingDecision? Decide(int? categoryId, ComplaintPriority priority, IEnumerable<RoutingRule> rules, int? defaultTeamId)
    {
        var best = rules
            .Where(r => r.IsActive && r.MinPriority <= (byte)priority && (r.CategoryId is null || r.CategoryId == categoryId))
            .OrderByDescending(r => r.MinPriority)
            .ThenByDescending(r => r.CategoryId is not null)
            .ThenBy(r => r.RuleId)
            .FirstOrDefault();
        if (best is not null) return new RoutingDecision(best.TeamId, best.SlaHours, best.RuleId, false);
        return defaultTeamId is { } team ? new RoutingDecision(team, DefaultSlaHours, null, true) : null;
    }
}

public interface IRoutingService
{
    /// <summary>Routes a New/Triaged complaint using the current rules. Returns null if nothing was changed.</summary>
    Task<RoutingDecision?> RouteComplaintAsync(int complaintId, int? actorUserId, CancellationToken ct = default);
}

public sealed class RoutingService : IRoutingService
{
    private readonly IComplaintRepository _complaints;
    private readonly ILookupRepository _lookups;
    public RoutingService(IComplaintRepository complaints, ILookupRepository lookups) { _complaints = complaints; _lookups = lookups; }

    public async Task<RoutingDecision?> RouteComplaintAsync(int complaintId, int? actorUserId, CancellationToken ct = default)
    {
        var complaint = await _complaints.GetByIdAsync(complaintId, ct);
        // Work that has already been picked up keeps its team; only intake-stage complaints are (re)routed automatically.
        if (complaint is null || complaint.Status is not (ComplaintStatus.New or ComplaintStatus.Triaged)) return null;

        var rules = await _lookups.GetRoutingRulesAsync(ct);
        var teams = await _lookups.GetTeamsAsync(ct);
        var decision = RoutingEngine.Decide(complaint.CategoryId, complaint.Priority, rules, teams.FirstOrDefault(t => t.IsDefaultTeam)?.TeamId);
        if (decision is null) return null;

        await _complaints.RouteAsync(complaintId, decision.TeamId, decision.SlaHours, decision.RuleId, actorUserId, ct);
        return decision;
    }
}
