using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Services;
using Xunit;

namespace ComplaintManagement.Tests;

public class RoutingEngineTests
{
    private static RoutingDecision? Decide(int? category, ComplaintPriority p, IEnumerable<RoutingRule>? rules = null, int? def = 10)
        => RoutingEngine.Decide(category, p, rules ?? TestData.Rules(), def);

    [Fact]
    public void Category_specific_rule_beats_wildcard_at_same_level()
    {
        var d = Decide(1, ComplaintPriority.Medium)!;
        Assert.Equal(11, d.TeamId);          // Billing Support, not the wildcard Customer Care
        Assert.Equal(48, d.SlaHours);
    }

    [Fact]
    public void Higher_priority_selects_stricter_rule()
    {
        var d = Decide(1, ComplaintPriority.High)!;
        Assert.Equal(2, d.RuleId);
        Assert.Equal(24, d.SlaHours);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(null)]
    public void Critical_always_goes_to_escalations_whatever_the_category(int? category)
    {
        var d = Decide(category, ComplaintPriority.Critical)!;
        Assert.Equal(13, d.TeamId);
        Assert.Equal(4, d.SlaHours);
    }

    [Fact]
    public void Uncategorised_complaint_uses_wildcard_rule()
        => Assert.Equal(10, Decide(null, ComplaintPriority.Low)!.TeamId);

    [Fact]
    public void Category_without_rules_falls_back_to_wildcard()
        => Assert.Equal(10, Decide(3, ComplaintPriority.High)!.TeamId);

    [Fact]
    public void Inactive_rules_are_ignored()
    {
        var rules = TestData.Rules();
        rules.Single(r => r.RuleId == 5).IsActive = false;
        Assert.Equal(10, Decide(null, ComplaintPriority.Critical, rules)!.TeamId);
    }

    [Fact]
    public void No_matching_rule_uses_default_team_and_default_sla()
    {
        var d = Decide(1, ComplaintPriority.Low, Array.Empty<RoutingRule>())!;
        Assert.True(d.UsedDefault);
        Assert.Equal(10, d.TeamId);
        Assert.Equal(RoutingEngine.DefaultSlaHours, d.SlaHours);
    }

    [Fact]
    public void No_rules_and_no_default_team_returns_null()
        => Assert.Null(Decide(1, ComplaintPriority.Low, Array.Empty<RoutingRule>(), def: null));
}

public class RoutingServiceTests
{
    [Fact]
    public async Task Routes_a_new_complaint_using_category_and_priority()
    {
        var repo = new FakeComplaintRepository();
        repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.New, categoryId: 2, priority: ComplaintPriority.Medium);
        var decision = await new RoutingService(repo, new FakeLookupRepository()).RouteComplaintAsync(1, 5);

        Assert.Equal(12, decision!.TeamId);
        Assert.Single(repo.Routed);
        Assert.Equal((1, 12, 48, (int?)3), repo.Routed[0]);
    }

    [Theory]
    [InlineData(ComplaintStatus.Assigned)]
    [InlineData(ComplaintStatus.InProgress)]
    [InlineData(ComplaintStatus.Resolved)]
    public async Task Does_not_reroute_work_that_is_already_underway(ComplaintStatus status)
    {
        var repo = new FakeComplaintRepository();
        repo.Complaints[1] = TestData.Complaint(1, status, categoryId: 1);
        Assert.Null(await new RoutingService(repo, new FakeLookupRepository()).RouteComplaintAsync(1, null));
        Assert.Empty(repo.Routed);
    }
}

public class WorkflowRulesTests
{
    private static WorkflowRules Rules() => new(TestData.Transitions());

    [Theory]
    [InlineData(ComplaintStatus.New, ComplaintStatus.Triaged)]
    [InlineData(ComplaintStatus.Assigned, ComplaintStatus.InProgress)]
    [InlineData(ComplaintStatus.InProgress, ComplaintStatus.Resolved)]
    [InlineData(ComplaintStatus.Resolved, ComplaintStatus.Closed)]
    [InlineData(ComplaintStatus.Escalated, ComplaintStatus.Resolved)]
    public void Allows_legal_transitions(ComplaintStatus from, ComplaintStatus to) => Assert.True(Rules().CanTransition(from, to));

    [Theory]
    [InlineData(ComplaintStatus.New, ComplaintStatus.Resolved)]
    [InlineData(ComplaintStatus.Closed, ComplaintStatus.InProgress)]
    [InlineData(ComplaintStatus.Resolved, ComplaintStatus.Assigned)]
    [InlineData(ComplaintStatus.InProgress, ComplaintStatus.New)]
    [InlineData(ComplaintStatus.Assigned, ComplaintStatus.Assigned)]
    public void Rejects_illegal_transitions(ComplaintStatus from, ComplaintStatus to)
    {
        var rules = Rules();
        Assert.False(rules.CanTransition(from, to));
        Assert.Throws<BusinessRuleException>(() => rules.EnsureAllowed(from, to, "note"));
    }

    [Fact]
    public void Closed_is_terminal()
        => Assert.Empty(Rules().Next(ComplaintStatus.Closed));

    [Fact]
    public void Next_lists_every_exit_of_a_status()
        => Assert.Equal(new[] { ComplaintStatus.PendingCustomer, ComplaintStatus.Escalated, ComplaintStatus.Resolved }, Rules().Next(ComplaintStatus.InProgress));

    [Theory]
    [InlineData(ComplaintStatus.New, ComplaintStatus.Closed)]
    [InlineData(ComplaintStatus.Resolved, ComplaintStatus.InProgress)]
    public void Some_transitions_require_a_note(ComplaintStatus from, ComplaintStatus to)
    {
        var rules = Rules();
        Assert.True(rules.RequiresNote(from, to));
        Assert.Throws<BusinessRuleException>(() => rules.EnsureAllowed(from, to, "  "));
        rules.EnsureAllowed(from, to, "duplicate of CMP-100002");   // no exception
    }
}
