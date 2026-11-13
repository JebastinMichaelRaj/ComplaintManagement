using System.Net;
using System.Text;
using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Services;
using ComplaintManagement.Web.Services.Qwen;
using Microsoft.Extensions.Options;
using Xunit;

namespace ComplaintManagement.Tests;

public class ComplaintServiceTests
{
    private readonly FakeComplaintRepository _repo = new();
    private readonly FakeRoutingService _routing = new();
    private readonly FakeJobQueue _queue = new();
    private static readonly Actor Agent = new(5, RoleNames.Agent, 12);
    private static readonly Actor Supervisor = new(2, RoleNames.Supervisor, 13);
    private static readonly Actor Admin = new(1, RoleNames.Admin, null);

    private ComplaintService Sut(bool autoAnalyze = true, string apiKey = "k")
        => new(_repo, new FakeWorkflowProvider(), _routing, _queue, TestData.Options(apiKey, autoAnalyze));

    private static SubmitComplaintRequest Valid() => new() { CustomerName = "Ann", CustomerEmail = "ann@example.test", Subject = "Late parcel", Description = "It never arrived." };

    [Fact]
    public async Task Submit_routes_immediately_and_queues_ai_analysis()
    {
        var created = await Sut().SubmitAsync(Valid(), null);
        Assert.Equal(new[] { created.ComplaintId }, _routing.Routed);
        var job = Assert.Single(_queue.Jobs);
        Assert.False(job.DraftResponse);
        Assert.Equal(created.ComplaintId, job.ComplaintId);
    }

    [Theory]
    [InlineData(false, "k")]
    [InlineData(true, "")]
    public async Task Submit_skips_ai_when_disabled_or_unconfigured(bool autoAnalyze, string key)
    {
        await Sut(autoAnalyze, key).SubmitAsync(Valid(), null);
        Assert.Empty(_queue.Jobs);
        Assert.Single(_routing.Routed);   // routing never depends on AI
    }

    [Theory]
    [InlineData("", "a@b.test", "s", "d")]
    [InlineData("n", "not-an-email", "s", "d")]
    [InlineData("n", "a@b.test", " ", "d")]
    [InlineData("n", "a@b.test", "s", "")]
    public async Task Submit_validates_required_fields(string name, string email, string subject, string description)
    {
        var request = new SubmitComplaintRequest { CustomerName = name, CustomerEmail = email, Subject = subject, Description = description };
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().SubmitAsync(request, null));
        Assert.Empty(_repo.Calls);
    }

    // ---------------- state transitions
    [Fact]
    public async Task Legal_transition_reaches_the_repository()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.Assigned);
        _repo.Complaints[1].AssignedUserId = Agent.UserId;
        await Sut().TransitionAsync(1, ComplaintStatus.InProgress, null, Agent);
        Assert.Equal(new[] { ComplaintStatus.InProgress }, _repo.Transitions);
    }

    [Fact]
    public async Task Illegal_transition_is_rejected_before_touching_the_database()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.New);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().TransitionAsync(1, ComplaintStatus.InProgress, null, Supervisor));
        Assert.Empty(_repo.Transitions);
    }

    [Fact]
    public async Task Closing_needs_a_note()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.New);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().TransitionAsync(1, ComplaintStatus.Closed, "", Supervisor));
        await Sut().TransitionAsync(1, ComplaintStatus.Closed, "spam", Supervisor);
        Assert.Single(_repo.Transitions);
    }

    [Theory]
    [InlineData(ComplaintStatus.Assigned)]
    [InlineData(ComplaintStatus.Resolved)]
    [InlineData(ComplaintStatus.Escalated)]
    public async Task Statuses_with_dedicated_operations_cannot_use_the_generic_transition(ComplaintStatus to)
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.InProgress);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().TransitionAsync(1, to, "x", Admin));
        Assert.Empty(_repo.Transitions);
    }

    [Fact]
    public async Task Resolve_requires_a_summary_and_a_legal_source_status()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.InProgress);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().ResolveAsync(1, " ", OutcomeKind.Remedied, Supervisor));
        _repo.Complaints[2] = TestData.Complaint(2, ComplaintStatus.New);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().ResolveAsync(2, "done", OutcomeKind.Remedied, Supervisor));
        await Sut().ResolveAsync(1, "Refund issued", OutcomeKind.Refunded, Supervisor);
        Assert.Equal(new[] { "Resolve" }, _repo.Calls);
    }

    [Fact]
    public async Task Escalation_needs_a_reason_and_a_legal_source_status()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.InProgress);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().EscalateAsync(1, "", Supervisor));
        _repo.Complaints[2] = TestData.Complaint(2, ComplaintStatus.Resolved);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().EscalateAsync(2, "angry", Supervisor));
        await Sut().EscalateAsync(1, "customer threatens legal action", Supervisor);
        Assert.Equal(new[] { "Escalate" }, _repo.Calls);
    }

    // ---------------- re-routing when classification changes
    [Fact]
    public async Task Changing_category_updates_and_reroutes()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.Triaged, categoryId: 1);
        await Sut().ReclassifyAsync(1, 2, null, Supervisor);
        Assert.Contains("Update", _repo.Calls);
        Assert.Equal(new[] { 1 }, _routing.Routed);
    }

    [Fact]
    public async Task Saving_identical_classification_does_nothing()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.Triaged, categoryId: 1, priority: ComplaintPriority.High);
        await Sut().ReclassifyAsync(1, 1, ComplaintPriority.High, Supervisor);
        Assert.Empty(_repo.Calls);
        Assert.Empty(_routing.Routed);
    }

    // ---------------- permissions
    [Fact]
    public async Task Agents_cannot_act_on_a_colleagues_complaint_but_supervisors_can()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.InProgress);
        _repo.Complaints[1].AssignedUserId = 99;
        await Assert.ThrowsAsync<ForbiddenException>(() => Sut().ResolveAsync(1, "done", OutcomeKind.Remedied, Agent));
        await Sut().ResolveAsync(1, "done", OutcomeKind.Remedied, Supervisor);
    }

    [Fact]
    public async Task Only_managers_can_assign_bulk_process_or_sweep()
    {
        var sut = Sut();
        await Assert.ThrowsAsync<ForbiddenException>(() => sut.AssignAsync(1, 3, Agent));
        await Assert.ThrowsAsync<ForbiddenException>(() => sut.BulkAssignAsync(new[] { 1 }, 3, Agent));
        await Assert.ThrowsAsync<ForbiddenException>(() => sut.BulkTransitionAsync(new[] { 1 }, ComplaintStatus.Closed, "x", Agent));
        await Assert.ThrowsAsync<ForbiddenException>(() => sut.RunSlaSweepAsync(Agent));
        Assert.Empty(_repo.Calls);
    }

    [Fact]
    public async Task Only_admins_can_delete()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => Sut().DeleteAsync(1, Supervisor));
        await Sut().DeleteAsync(1, Admin);
        Assert.Equal(new[] { "Delete" }, _repo.Calls);
    }

    // ---------------- bulk
    [Fact]
    public async Task Bulk_input_is_deduplicated_and_size_limited()
    {
        var result = await Sut().BulkAssignAsync(new[] { 1, 1, 2, 2, 3 }, 7, Supervisor);
        Assert.Equal(3, result.Updated);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().BulkAssignAsync(Array.Empty<int>(), 7, Supervisor));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().BulkAssignAsync(Enumerable.Range(1, ComplaintService.MaxBulk + 1).ToArray(), 7, Supervisor));
    }

    [Fact]
    public async Task Bulk_status_change_refuses_assign_resolve_escalate()
        => await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().BulkTransitionAsync(new[] { 1 }, ComplaintStatus.Resolved, "x", Supervisor));

    [Fact]
    public void Batch_ai_analysis_queues_one_job_per_complaint()
    {
        Assert.Equal(3, Sut().QueueAnalysis(new[] { 4, 5, 6, 5 }, Supervisor));
        Assert.All(_queue.Jobs, j => Assert.False(j.DraftResponse));
    }

    [Fact]
    public void Batch_ai_analysis_needs_a_configured_key()
        => Assert.Throws<BusinessRuleException>(() => Sut(apiKey: "").QueueAnalysis(new[] { 1 }, Supervisor));

    // ---------------- search normalisation
    [Fact]
    public async Task Search_sanitises_sort_and_paging_input()
    {
        await Sut().SearchAsync(new ComplaintSearchCriteria { SortBy = "Password; DROP TABLE", SortDir = "sideways", Page = -4, PageSize = 100000, Search = "  " });
        var c = _repo.LastSearch!;
        Assert.Equal("CreatedAt", c.SortBy);
        Assert.Equal("DESC", c.SortDir);
        Assert.Equal(1, c.Page);
        Assert.Equal(5000, c.PageSize);
        Assert.Null(c.Search);
    }

    // ---------------- customer self-service
    [Fact]
    public async Task Customer_cannot_rate_twice()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.Resolved);
        _repo.Complaints[1].SatisfactionRating = 4;
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().RecordSatisfactionAsync("CMP-100001", "a@b.test", 5, null));
    }

    [Fact]
    public async Task Staff_cannot_forge_inbound_customer_messages()
    {
        _repo.Complaints[1] = TestData.Complaint(1, ComplaintStatus.InProgress);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Sut().AddStaffMessageAsync(1, MessageDirection.Inbound, "hi", null, Supervisor));
    }
}

public class QwenClientTests
{
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new();
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string> Bodies { get; } = new();
        public ScriptedHandler Enqueue(HttpStatusCode code, string body) { _responses.Enqueue(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") }); return this; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return _responses.Dequeue();
        }
    }

    private const string Ok = """{"model":"qwen-plus-2025","choices":[{"message":{"role":"assistant","content":"{\"a\":1}"}}],"usage":{"prompt_tokens":11,"completion_tokens":7}}""";

    private static QwenClient Client(ScriptedHandler handler, string key = "secret-key")
        => new(new HttpClient(handler), Options.Create(new QwenOptions { ApiKey = key, Endpoint = "https://example.test/v1/chat/completions", Model = "qwen-plus", RetryBaseDelayMs = 0, MaxRetries = 2 }));

    [Fact]
    public async Task Sends_an_openai_style_request_with_bearer_key_and_parses_the_answer()
    {
        var handler = new ScriptedHandler().Enqueue(HttpStatusCode.OK, Ok);
        var result = await Client(handler).CompleteAsync(new QwenRequest("sys", "usr"));

        Assert.Equal("{\"a\":1}", result.Content);
        Assert.Equal("qwen-plus-2025", result.Model);
        Assert.Equal((11, 7), (result.PromptTokens, result.CompletionTokens));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("secret-key", request.Headers.Authorization.Parameter);
        Assert.Contains("\"model\":\"qwen-plus\"", handler.Bodies[0]);
        Assert.Contains("\"json_object\"", handler.Bodies[0]);
        Assert.DoesNotContain("secret-key", handler.Bodies[0]);     // the key travels only in the header
    }

    [Fact]
    public async Task Retries_rate_limits_and_server_errors_then_succeeds()
    {
        var handler = new ScriptedHandler().Enqueue(HttpStatusCode.TooManyRequests, "{}").Enqueue(HttpStatusCode.BadGateway, "{}").Enqueue(HttpStatusCode.OK, Ok);
        var result = await Client(handler).CompleteAsync(new QwenRequest("s", "u"));
        Assert.Equal(3, handler.Requests.Count);
        Assert.NotEmpty(result.Content);
    }

    [Fact]
    public async Task Gives_up_after_the_configured_retries()
    {
        var handler = new ScriptedHandler().Enqueue(HttpStatusCode.InternalServerError, "{}").Enqueue(HttpStatusCode.InternalServerError, "{}").Enqueue(HttpStatusCode.InternalServerError, "{}");
        var ex = await Assert.ThrowsAsync<QwenException>(() => Client(handler).CompleteAsync(new QwenRequest("s", "u")));
        Assert.Equal(500, ex.StatusCode);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Does_not_retry_authentication_errors()
    {
        var handler = new ScriptedHandler().Enqueue(HttpStatusCode.Unauthorized, "{}");
        var ex = await Assert.ThrowsAsync<QwenException>(() => Client(handler).CompleteAsync(new QwenRequest("s", "u")));
        Assert.Equal(401, ex.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"\"}}]}")]
    public async Task Malformed_success_bodies_become_qwen_exceptions(string body)
    {
        var handler = new ScriptedHandler().Enqueue(HttpStatusCode.OK, body);
        await Assert.ThrowsAsync<QwenException>(() => Client(handler).CompleteAsync(new QwenRequest("s", "u")));
    }

    [Fact]
    public async Task Refuses_to_call_out_without_an_api_key()
    {
        var handler = new ScriptedHandler();
        await Assert.ThrowsAsync<QwenException>(() => Client(handler, key: "").CompleteAsync(new QwenRequest("s", "u")));
        Assert.Empty(handler.Requests);
    }
}

public class PasswordAndAuthTests
{
    private readonly PasswordHasher _hasher = new();

    [Fact]
    public void Hash_roundtrips_and_is_salted()
    {
        var a = _hasher.Hash("Correct-Horse-1");
        Assert.True(_hasher.Verify("Correct-Horse-1", a));
        Assert.False(_hasher.Verify("correct-horse-1", a));
        Assert.NotEqual(a, _hasher.Hash("Correct-Horse-1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v1.1.2")]
    [InlineData("v2.210000.AAAA.BBBB")]
    [InlineData("v1.210000.!!!.???")]
    public void Garbage_hashes_never_verify(string stored) => Assert.False(_hasher.Verify("x", stored));

    [Fact]
    public void Seed_data_hash_matches_the_documented_dev_password()
        => Assert.True(_hasher.Verify("Passw0rd!Dev", "v1.210000.EBESExQVFhcYGRobHB0eHw==.K1j5axTB1IP2kn7s/hlbQ+VmI8X3XRjLfmqullsVoTo="));

    [Theory]
    [InlineData("short1A", false)]
    [InlineData("alllowercase123", false)]
    [InlineData("ALLUPPERCASE123", false)]
    [InlineData("NoDigitsHereAtAll", false)]
    [InlineData("Valid-Passw0rd", true)]
    public void Password_policy(string password, bool ok) => Assert.Equal(ok, PasswordHasher.Validate(password) is null);

    private sealed class FakeUsers : ComplaintManagement.Web.Repositories.IUserRepository
    {
        public UserAccount? User { get; set; }
        public List<bool> Logins { get; } = new();
        public Task<UserAccount?> GetForLoginAsync(string u, CancellationToken ct = default) => Task.FromResult(User);
        public Task RecordLoginAsync(int id, bool ok, string? ip, CancellationToken ct = default) { Logins.Add(ok); return Task.CompletedTask; }
        public Task<List<UserAccount>> ListAsync(string? s = null, int? t = null, bool a = false, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<UserAccount?> GetByIdAsync(int id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CreateAsync(string u, string e, string d, string p, int r, int? t, int? a, CancellationToken ct = default) => throw new NotImplementedException();
        public Task UpdateAsync(int id, string e, string d, int r, int? t, bool a, string? p, int? ac, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeAudit : ComplaintManagement.Web.Repositories.IAuditRepository
    {
        public List<string> Actions { get; } = new();
        public Task LogAsync(int? u, string a, string? et, string? ei, string? d, string? ip, CancellationToken ct = default) { Actions.Add(a); return Task.CompletedTask; }
        public Task<PagedResult<AuditEntry>> SearchAsync(string? a, int? u, DateTime? f, DateTime? t, int p, int ps, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private (AuthService Sut, FakeUsers Users, FakeAudit Audit) Make(bool active = true, DateTime? lockout = null)
    {
        var users = new FakeUsers { User = new UserAccount { UserId = 1, Username = "ann", PasswordHash = _hasher.Hash("Right-Passw0rd"), IsActive = active, LockoutUntil = lockout } };
        var audit = new FakeAudit();
        return (new AuthService(users, audit, _hasher), users, audit);
    }

    [Fact]
    public async Task Correct_password_signs_in_and_resets_failures()
    {
        var (sut, users, _) = Make();
        Assert.True((await sut.LoginAsync("ann", "Right-Passw0rd", "1.2.3.4")).Success);
        Assert.Equal(new[] { true }, users.Logins);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_give_the_same_message()
    {
        var (sut, users, audit) = Make();
        var wrong = await sut.LoginAsync("ann", "nope", null);
        users.User = null;
        var unknown = await sut.LoginAsync("ghost", "nope", null);
        Assert.False(wrong.Success || unknown.Success);
        Assert.Equal(wrong.Error, unknown.Error);
        Assert.Contains("LoginFailedUnknownUser", audit.Actions);
    }

    [Fact]
    public async Task Locked_and_disabled_accounts_cannot_sign_in_even_with_the_right_password()
    {
        var (locked, lockedUsers, _) = Make(lockout: DateTime.UtcNow.AddMinutes(10));
        Assert.False((await locked.LoginAsync("ann", "Right-Passw0rd", null)).Success);
        Assert.Empty(lockedUsers.Logins);                     // no extra failure counted during lockout

        var (disabled, _, _) = Make(active: false);
        Assert.False((await disabled.LoginAsync("ann", "Right-Passw0rd", null)).Success);
    }
}
