using System.Text;
using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Services;
using ComplaintManagement.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ComplaintManagement.Web.Controllers;

[Authorize]
public class ComplaintsController : Controller
{
    private readonly IComplaintService _complaints;
    private readonly ILookupService _lookups;
    private readonly IUserService _users;
    private readonly IAiService _ai;
    private readonly IAiAdminService _aiAdmin;

    public ComplaintsController(IComplaintService complaints, ILookupService lookups, IUserService users, IAiService ai, IAiAdminService aiAdmin)
    { _complaints = complaints; _lookups = lookups; _users = users; _ai = ai; _aiAdmin = aiAdmin; }

    private Actor Me => User.ToActor();

    // ------------------------------------------------------------ list / search / filter
    [HttpGet]
    public async Task<IActionResult> Index(ComplaintSearchCriteria criteria, bool mine = false)
    {
        if (mine) criteria.AssignedUserId = Me.UserId;
        return View(new ComplaintListViewModel
        {
            Criteria = criteria, Mine = mine, Result = await _complaints.SearchAsync(criteria),
            Categories = await _lookups.CategoriesAsync(), Teams = await _lookups.TeamsAsync(), Users = await _users.ListAssignableAsync(),
            IsManager = Me.IsManager, AiConfigured = _ai.IsConfigured
        });
    }

    [HttpGet, Authorize(Roles = RoleNames.Managers)]
    public async Task<IActionResult> ExportCsv(ComplaintSearchCriteria criteria)
    {
        criteria.Page = 1; criteria.PageSize = 5000;
        var rows = (await _complaints.SearchAsync(criteria)).Items;
        var sb = new StringBuilder("Tracking,Customer,Email,Subject,Status,Priority,Sentiment,Category,Team,Assignee,SlaDueUtc,CreatedUtc,ResolvedUtc,Rating\r\n");
        foreach (var r in rows)
            sb.AppendLine(string.Join(',', new[]
            {
                r.TrackingNumber, r.CustomerName, r.CustomerEmail, r.Subject, r.Status.ToString(), r.Priority.ToString(), r.Sentiment?.ToString(),
                r.CategoryName, r.TeamName, r.AssignedUserName, r.SlaDueAt?.ToString("u"), r.CreatedAt.ToString("u"), r.ResolvedAt?.ToString("u"), r.SatisfactionRating?.ToString()
            }.Select(Csv)));
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv", $"complaints-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    /// <summary>Quotes a CSV cell and defuses spreadsheet formula injection (cells starting with = + - @).</summary>
    private static string Csv(string? value)
    {
        value ??= "";
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    // ------------------------------------------------------------ details
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var complaint = await _complaints.GetAsync(id);
        if (complaint is null) return NotFound();
        var me = Me;
        var suggestions = await _aiAdmin.GetForComplaintAsync(id);
        // Agents only see AI output that a reviewer has already approved: pending drafts are not "in production" yet.
        if (!me.IsManager) suggestions = suggestions.Where(s => s.Status == SuggestionStatus.Approved).ToList();

        return View(new ComplaintDetailsViewModel
        {
            Complaint = complaint, Timeline = await _complaints.GetTimelineAsync(id, staffView: true),
            NextStatuses = (await _complaints.GetNextStatusesAsync(complaint.Status)).Where(s => s is not (ComplaintStatus.Assigned or ComplaintStatus.Resolved or ComplaintStatus.Escalated)).ToList(),
            Suggestions = suggestions, Categories = await _lookups.CategoriesAsync(), Users = await _users.ListAssignableAsync(),
            IsManager = me.IsManager, IsAdmin = me.Role == RoleNames.Admin, AiConfigured = _ai.IsConfigured,
            CanAct = me.IsManager || complaint.AssignedUserId is null || complaint.AssignedUserId == me.UserId
        });
    }

    // ------------------------------------------------------------ staff intake (phone / email / chat)
    [HttpGet]
    public async Task<IActionResult> Create() => View(new ComplaintFormViewModel { Categories = await _lookups.CategoriesAsync(), Channel = "Phone" });

    [HttpPost]
    public async Task<IActionResult> Create(ComplaintFormViewModel model)
    {
        if (!ModelState.IsValid) { model.Categories = await _lookups.CategoriesAsync(); return View(model); }
        var created = await _complaints.SubmitAsync(model.ToRequest(), Me);
        TempData["Success"] = $"Complaint {created.TrackingNumber} created.";
        return RedirectToAction(nameof(Details), new { id = created.ComplaintId });
    }

    // ------------------------------------------------------------ workflow actions
    [HttpPost]
    public async Task<IActionResult> Reclassify(int id, int? categoryId, ComplaintPriority? priority)
    {
        await _complaints.ReclassifyAsync(id, categoryId, priority, Me);
        TempData["Success"] = "Classification updated and routing re-evaluated.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Transition(int id, ComplaintStatus to, string? note)
    {
        await _complaints.TransitionAsync(id, to, note, Me);
        TempData["Success"] = $"Status changed to {to}.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Assign(int id, int assigneeId)
    {
        await _complaints.AssignAsync(id, assigneeId, Me);
        TempData["Success"] = "Complaint assigned.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Claim(int id)
    {
        await _complaints.ClaimAsync(id, Me);
        TempData["Success"] = "You now own this complaint.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Escalate(int id, string reason)
    {
        await _complaints.EscalateAsync(id, reason, Me);
        TempData["Success"] = "Complaint escalated.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Resolve(int id, string summary, OutcomeKind outcome)
    {
        await _complaints.ResolveAsync(id, summary, outcome, Me);
        TempData["Success"] = "Complaint resolved. AI feedback was recorded.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = RoleNames.Admin)]
    public async Task<IActionResult> Delete(int id)
    {
        await _complaints.DeleteAsync(id, Me);
        TempData["Success"] = "Complaint deleted.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Reply(int id, string body, bool internalNote = false, int? suggestionId = null)
    {
        await _complaints.AddStaffMessageAsync(id, internalNote ? MessageDirection.Internal : MessageDirection.Outbound, body, suggestionId, Me);
        TempData["Success"] = internalNote ? "Internal note added." : "Reply recorded in the customer timeline.";
        return RedirectToAction(nameof(Details), new { id });
    }

    // ------------------------------------------------------------ AI actions (create PENDING suggestions)
    [HttpPost]
    public async Task<IActionResult> Analyze(int id)
    {
        var result = await _ai.AnalyzeAsync(id, Me.UserId);
        TempData[result.Success ? "Success" : "Error"] = result.Success ? "AI analysis created and is waiting for supervisor review." : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> DraftResponse(int id)
    {
        var result = await _ai.DraftResponseAsync(id, Me.UserId);
        TempData[result.Success ? "Success" : "Error"] = result.Success ? "AI reply and resolution path drafted and waiting for review." : result.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    // ------------------------------------------------------------ bulk / batch
    [HttpPost, Authorize(Roles = RoleNames.Managers)]
    public async Task<IActionResult> Bulk(string action, int[] ids, int? assigneeId, ComplaintStatus? status, string? note, string? returnQuery)
    {
        var me = Me;
        switch (action)
        {
            case "assign" when assigneeId is not null:
                var a = await _complaints.BulkAssignAsync(ids, assigneeId.Value, me);
                TempData["Success"] = $"Assigned {a.Updated}, skipped {a.Skipped} (resolved/closed).";
                break;
            case "status" when status is not null:
                var s = await _complaints.BulkTransitionAsync(ids, status.Value, note, me);
                TempData["Success"] = $"{s.Updated} moved to {status}, {s.Skipped} skipped (transition not allowed from their current status).";
                break;
            case "analyze":
                var queued = _complaints.QueueAnalysis(ids, me);
                TempData["Success"] = $"{queued} complaint(s) queued for AI analysis. Results appear in the AI review queue.";
                break;
            default:
                TempData["Error"] = "Choose an action and its option first.";
                break;
        }
        // returnQuery is user-supplied: only ever used as a query string on our own action.
        return Redirect(Url.Action(nameof(Index)) + (string.IsNullOrEmpty(returnQuery) ? "" : "?" + returnQuery.TrimStart('?')));
    }

    [HttpPost, Authorize(Roles = RoleNames.Managers)]
    public async Task<IActionResult> SlaSweep()
    {
        var escalated = await _complaints.RunSlaSweepAsync(Me);
        TempData["Success"] = $"SLA sweep complete: {escalated.Count} complaint(s) escalated.";
        return RedirectToAction(nameof(Index), new { onlyOverdue = false });
    }
}
