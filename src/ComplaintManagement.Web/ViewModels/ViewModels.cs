using System.ComponentModel.DataAnnotations;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Services;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ComplaintManagement.Web.ViewModels;

public class LoginViewModel
{
    [Required, StringLength(60)] public string Username { get; set; } = "";
    [Required, DataType(DataType.Password), StringLength(200)] public string Password { get; set; } = "";
    public string? ReturnUrl { get; set; }
}

/// <summary>Used by both the public form and the staff "log a complaint" form.</summary>
public class ComplaintFormViewModel
{
    [Required, StringLength(120), Display(Name = "Your name")] public string CustomerName { get; set; } = "";
    [Required, EmailAddress, StringLength(256), Display(Name = "Email")] public string CustomerEmail { get; set; } = "";
    [StringLength(40), Display(Name = "Phone (optional)")] public string? CustomerPhone { get; set; }
    [Required, StringLength(200)] public string Subject { get; set; } = "";
    [Required, StringLength(4000, MinimumLength = 10), Display(Name = "What happened?")] public string Description { get; set; } = "";
    public int? CategoryId { get; set; }
    public string Channel { get; set; } = "Web";
    public ComplaintPriority Priority { get; set; } = ComplaintPriority.Medium;
    /// <summary>Honeypot: hidden field that real users leave empty. Bots fill it in.</summary>
    public string? Website { get; set; }
    public List<Category> Categories { get; set; } = new();

    public SubmitComplaintRequest ToRequest() => new()
    {
        CustomerName = CustomerName, CustomerEmail = CustomerEmail, CustomerPhone = CustomerPhone, Subject = Subject,
        Description = Description, CategoryId = CategoryId, Channel = Channel, Priority = Priority
    };
}

public class TrackViewModel
{
    [Required, StringLength(20), Display(Name = "Tracking number")] public string TrackingNumber { get; set; } = "";
    [Required, EmailAddress, StringLength(256)] public string Email { get; set; } = "";
    public string? ReplyBody { get; set; }
    public byte? Rating { get; set; }
    public string? RatingComment { get; set; }
    public Complaint? Complaint { get; set; }
    public List<TimelineItem> Timeline { get; set; } = new();
    public bool NotFound { get; set; }
}

public class DashboardViewModel
{
    public DashboardSummary Summary { get; set; } = new();
    public List<TrendPoint> Trend { get; set; } = new();
    public bool IsManager { get; set; }
}

public class ComplaintListViewModel
{
    public ComplaintSearchCriteria Criteria { get; set; } = new();
    public PagedResult<ComplaintListItem> Result { get; set; } = new();
    public List<Category> Categories { get; set; } = new();
    public List<Team> Teams { get; set; } = new();
    public List<UserAccount> Users { get; set; } = new();
    public bool IsManager { get; set; }
    public bool AiConfigured { get; set; }
    public bool Mine { get; set; }
}

public class ComplaintDetailsViewModel
{
    public Complaint Complaint { get; set; } = new();
    public List<TimelineItem> Timeline { get; set; } = new();
    public List<ComplaintStatus> NextStatuses { get; set; } = new();
    public List<AiSuggestion> Suggestions { get; set; } = new();
    public List<Category> Categories { get; set; } = new();
    public List<UserAccount> Users { get; set; } = new();
    public bool IsManager { get; set; }
    public bool IsAdmin { get; set; }
    public bool CanAct { get; set; }
    public bool AiConfigured { get; set; }
}

public class SuggestionListViewModel
{
    public PagedResult<AiSuggestion> Result { get; set; } = new();
    public SuggestionStatus? Status { get; set; }
    public SuggestionType? Type { get; set; }
    public List<Category> Categories { get; set; } = new();
}

public class UserEditViewModel
{
    public int? UserId { get; set; }
    [Required, StringLength(60)] public string Username { get; set; } = "";
    [Required, EmailAddress, StringLength(256)] public string Email { get; set; } = "";
    [Required, StringLength(120), Display(Name = "Display name")] public string DisplayName { get; set; } = "";
    [Required, Display(Name = "Role")] public int RoleId { get; set; }
    [Display(Name = "Team")] public int? TeamId { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    [DataType(DataType.Password), StringLength(200), Display(Name = "Password")] public string? Password { get; set; }
    public List<Role> Roles { get; set; } = new();
    public List<Team> Teams { get; set; } = new();
}

public class RoutingAdminViewModel
{
    public List<Category> Categories { get; set; } = new();
    public List<Team> Teams { get; set; } = new();
    public List<RoutingRule> Rules { get; set; } = new();
}

public class AiLogViewModel
{
    public PagedResult<AiLogEntry> Result { get; set; } = new();
    public string? Operation { get; set; }
    public string? Outcome { get; set; }
}

public class AuditViewModel
{
    public PagedResult<AuditEntry> Result { get; set; } = new();
    public string? Action { get; set; }
}

public class ReportsViewModel
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public List<CategoryReportRow> Categories { get; set; } = new();
    public List<AgentReportRow> Agents { get; set; } = new();
    public AiEffectivenessReport Ai { get; set; } = new();
}
