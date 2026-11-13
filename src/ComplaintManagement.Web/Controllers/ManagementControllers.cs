using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Services;
using ComplaintManagement.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ComplaintManagement.Web.Controllers;

[Authorize]
public class HomeController : Controller
{
    private readonly IReportService _reports;
    public HomeController(IReportService reports) => _reports = reports;

    public async Task<IActionResult> Index() => View(new DashboardViewModel
    {
        Summary = await _reports.DashboardAsync(null), Trend = await _reports.TrendAsync(14, null), IsManager = User.ToActor().IsManager
    });

    [AllowAnonymous]
    public IActionResult Error() => View();
}

/// <summary>The AI suggestion review panel: approve, edit-and-approve or reject. Supervisors and admins only.</summary>
[Authorize(Roles = RoleNames.Managers)]
public class AiSuggestionsController : Controller
{
    private readonly IAiAdminService _admin;
    private readonly IAiService _ai;
    private readonly ILookupService _lookups;
    public AiSuggestionsController(IAiAdminService admin, IAiService ai, ILookupService lookups) { _admin = admin; _ai = ai; _lookups = lookups; }

    [HttpGet]
    public async Task<IActionResult> Index(SuggestionStatus? status = SuggestionStatus.Pending, SuggestionType? type = null, int page = 1)
        => View(new SuggestionListViewModel
        {
            Status = status, Type = type, Result = await _admin.SearchSuggestionsAsync(status, type, null, page, 15), Categories = await _lookups.CategoriesAsync()
        });

    [HttpPost]
    public async Task<IActionResult> Review(ReviewRequest request, string? returnTo)
    {
        await _ai.ReviewAsync(request, User.GetUserId());
        TempData["Success"] = request.Approve ? "Suggestion approved." : "Suggestion rejected.";
        return !string.IsNullOrEmpty(returnTo) && Url.IsLocalUrl(returnTo) ? LocalRedirect(returnTo) : RedirectToAction(nameof(Index));
    }
}

[Authorize(Roles = RoleNames.Admin)]
public class UsersController : Controller
{
    private readonly IUserService _users;
    private readonly ILookupService _lookups;
    public UsersController(IUserService users, ILookupService lookups) { _users = users; _lookups = lookups; }

    public async Task<IActionResult> Index() => View(await _users.ListAsync());

    [HttpGet]
    public async Task<IActionResult> Create() => View("Edit", await Fill(new UserEditViewModel()));

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var u = await _users.GetAsync(id);
        if (u is null) return NotFound();
        return View(await Fill(new UserEditViewModel { UserId = u.UserId, Username = u.Username, Email = u.Email, DisplayName = u.DisplayName, RoleId = u.RoleId, TeamId = u.TeamId, IsActive = u.IsActive }));
    }

    [HttpPost]
    public async Task<IActionResult> Save(UserEditViewModel model)
    {
        if (model.UserId is null && string.IsNullOrEmpty(model.Password)) ModelState.AddModelError(nameof(model.Password), "A password is required for new users.");
        if (!ModelState.IsValid) return View("Edit", await Fill(model));
        var actor = User.GetUserId();
        if (model.UserId is null) await _users.CreateAsync(model.Username, model.Email, model.DisplayName, model.Password!, model.RoleId, model.TeamId, actor);
        else await _users.UpdateAsync(model.UserId.Value, model.Email, model.DisplayName, model.RoleId, model.TeamId, model.IsActive, model.Password, actor);
        TempData["Success"] = "User saved.";
        return RedirectToAction(nameof(Index));
    }

    private async Task<UserEditViewModel> Fill(UserEditViewModel m)
    {
        m.Roles = await _lookups.RolesAsync();
        m.Teams = await _lookups.TeamsAsync();
        return m;
    }
}

public class AdminController : Controller
{
    private readonly IAiAdminService _ai;
    private readonly IAuditService _audit;
    private readonly ILookupService _lookups;
    public AdminController(IAiAdminService ai, IAuditService audit, ILookupService lookups) { _ai = ai; _audit = audit; _lookups = lookups; }

    /// <summary>Every request/response exchanged with Qwen (model, prompt version, user, outcome).</summary>
    [HttpGet, Authorize(Roles = RoleNames.Managers)]
    public async Task<IActionResult> AiLog(string? operation, string? outcome, int page = 1)
        => View(new AiLogViewModel { Operation = operation, Outcome = outcome, Result = await _ai.SearchLogAsync(operation, outcome, null, page, 20) });

    [HttpGet, Authorize(Roles = RoleNames.Admin)]
    public async Task<IActionResult> Audit(string? action, int page = 1)
        => View(new AuditViewModel { Action = action, Result = await _audit.SearchAsync(action, null, null, page, 50) });

    [HttpGet, Authorize(Roles = RoleNames.Admin)]
    public async Task<IActionResult> Routing()
        => View(new RoutingAdminViewModel { Categories = await _lookups.CategoriesAsync(true), Teams = await _lookups.TeamsAsync(), Rules = await _lookups.RoutingRulesAsync() });

    [HttpPost, Authorize(Roles = RoleNames.Admin)]
    public async Task<IActionResult> SaveCategory(int? categoryId, string name, string? description, bool isActive = true)
    {
        await _lookups.SaveCategoryAsync(categoryId, name, description, isActive, User.GetUserId());
        TempData["Success"] = "Category saved.";
        return RedirectToAction(nameof(Routing));
    }

    [HttpPost, Authorize(Roles = RoleNames.Admin)]
    public async Task<IActionResult> SaveRule(int? ruleId, int? categoryId, ComplaintPriority minPriority, int teamId, int slaHours, bool isActive = true)
    {
        await _lookups.SaveRoutingRuleAsync(ruleId, categoryId, minPriority, teamId, slaHours, isActive, User.GetUserId());
        TempData["Success"] = "Routing rule saved.";
        return RedirectToAction(nameof(Routing));
    }

    [HttpPost, Authorize(Roles = RoleNames.Admin)]
    public async Task<IActionResult> DeleteRule(int id)
    {
        await _lookups.DeleteRoutingRuleAsync(id, User.GetUserId());
        TempData["Success"] = "Routing rule deleted.";
        return RedirectToAction(nameof(Routing));
    }
}

[Authorize(Roles = RoleNames.Managers)]
public class ReportsController : Controller
{
    private readonly IReportService _reports;
    public ReportsController(IReportService reports) => _reports = reports;

    public async Task<IActionResult> Index(DateTime? from, DateTime? to)
    {
        var end = (to ?? DateTime.UtcNow.Date).Date.AddDays(1);          // inclusive end date -> exclusive upper bound
        var start = (from ?? DateTime.UtcNow.Date.AddDays(-30)).Date;
        return View(new ReportsViewModel
        {
            From = start, To = end.AddDays(-1),
            Categories = await _reports.ByCategoryAsync(start, end), Agents = await _reports.AgentsAsync(start, end), Ai = await _reports.AiAsync(start, end)
        });
    }
}
