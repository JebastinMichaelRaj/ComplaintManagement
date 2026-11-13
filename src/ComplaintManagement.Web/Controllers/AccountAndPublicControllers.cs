using System.Security.Claims;
using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Services;
using ComplaintManagement.Web.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ComplaintManagement.Web.Controllers;

[AllowAnonymous]
public class AccountController : Controller
{
    private readonly IAuthService _auth;
    private readonly IAuditService _audit;
    public AccountController(IAuthService auth, IAuditService audit) { _auth = auth; _audit = audit; }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null) => View(new LoginViewModel { ReturnUrl = returnUrl });

    [HttpPost, EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        if (!ModelState.IsValid) return View(model);
        var result = await _auth.LoginAsync(model.Username, model.Password, HttpContext.Connection.RemoteIpAddress?.ToString());
        if (!result.Success || result.User is null)
        {
            ModelState.AddModelError("", result.Error ?? "Sign-in failed.");
            model.Password = "";
            return View(model);
        }

        var user = result.User;
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
            new(ClaimTypes.Name, user.DisplayName),
            new(ClaimTypes.Role, user.RoleName),
            new("username", user.Username)
        };
        if (user.TeamId is { } team) claims.Add(new Claim("team", team.ToString()));
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));

        // Url.IsLocalUrl blocks open-redirect attacks via the returnUrl parameter.
        return !string.IsNullOrEmpty(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl) ? LocalRedirect(model.ReturnUrl) : RedirectToAction("Index", "Home");
    }

    [HttpPost, Authorize]
    public async Task<IActionResult> Logout()
    {
        await _audit.LogAsync(User.GetUserId(), "Logout", "User", User.GetUserId().ToString(), null, HttpContext.Connection.RemoteIpAddress?.ToString());
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    public IActionResult AccessDenied() => View();
}

/// <summary>Customer-facing pages: submit a complaint, track it, reply, rate the outcome. No sign-in required.</summary>
[AllowAnonymous]
public class PublicController : Controller
{
    private readonly IComplaintService _complaints;
    private readonly ILookupService _lookups;
    public PublicController(IComplaintService complaints, ILookupService lookups) { _complaints = complaints; _lookups = lookups; }

    [HttpGet]
    public async Task<IActionResult> Submit() => View(new ComplaintFormViewModel { Categories = await _lookups.CategoriesAsync() });

    [HttpPost, EnableRateLimiting("public")]
    public async Task<IActionResult> Submit(ComplaintFormViewModel model)
    {
        // Honeypot: pretend it worked so bots learn nothing.
        if (!string.IsNullOrEmpty(model.Website)) return RedirectToAction(nameof(Submitted), new { id = "CMP-000000" });
        if (!ModelState.IsValid) { model.Categories = await _lookups.CategoriesAsync(); return View(model); }

        // Customers may suggest a category but never set priority/channel: those are fixed server-side.
        var request = model.ToRequest();
        request.Channel = "Web";
        request.Priority = ComplaintPriority.Medium;
        var created = await _complaints.SubmitAsync(request, null);
        return RedirectToAction(nameof(Submitted), new { id = created.TrackingNumber });
    }

    [HttpGet]
    public IActionResult Submitted(string id) => View((object)id);

    [HttpGet]
    public IActionResult Track() => View(new TrackViewModel());

    [HttpPost, EnableRateLimiting("public")]
    public async Task<IActionResult> Track(TrackViewModel model)
    {
        if (!ModelState.IsValid) return View(model);
        await LoadAsync(model);
        return View(model);
    }

    [HttpPost, EnableRateLimiting("public")]
    public async Task<IActionResult> Reply(TrackViewModel model)
    {
        if (string.IsNullOrWhiteSpace(model.ReplyBody)) ModelState.AddModelError(nameof(model.ReplyBody), "Please type a message.");
        else
        {
            await _complaints.AddCustomerReplyAsync(model.TrackingNumber, model.Email, model.ReplyBody);
            TempData["Success"] = "Your message was sent.";
            model.ReplyBody = null;
        }
        ModelState.Remove(nameof(model.ReplyBody));
        await LoadAsync(model);
        return View("Track", model);
    }

    [HttpPost, EnableRateLimiting("public")]
    public async Task<IActionResult> Rate(TrackViewModel model)
    {
        await _complaints.RecordSatisfactionAsync(model.TrackingNumber, model.Email, model.Rating ?? 0, model.RatingComment);
        TempData["Success"] = "Thank you for your feedback.";
        await LoadAsync(model);
        return View("Track", model);
    }

    private async Task LoadAsync(TrackViewModel model)
    {
        model.Complaint = await _complaints.GetByTrackingAsync(model.TrackingNumber, model.Email);
        model.NotFound = model.Complaint is null;
        // Customers only ever see messages, never internal notes or workflow events.
        if (model.Complaint is not null) model.Timeline = await _complaints.GetTimelineAsync(model.Complaint.ComplaintId, staffView: false);
    }
}
