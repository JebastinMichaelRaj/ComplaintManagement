// Plain data classes. Property names match stored-procedure column names exactly (case-insensitive),
// which is how RowMapper fills them - there is no ORM and no attribute mapping.
namespace ComplaintManagement.Web.Domain;

public class Complaint
{
    public int ComplaintId { get; set; }
    public string TrackingNumber { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string? CustomerPhone { get; set; }
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public string Channel { get; set; } = "Web";
    public int? CategoryId { get; set; }
    public string? CategoryName { get; set; }
    public string? CategorySource { get; set; }
    public ComplaintPriority Priority { get; set; } = ComplaintPriority.Medium;
    public SentimentKind? Sentiment { get; set; }
    public decimal? SentimentScore { get; set; }
    public ComplaintStatus Status { get; set; }
    public int? AssignedTeamId { get; set; }
    public string? TeamName { get; set; }
    public int? AssignedUserId { get; set; }
    public string? AssignedUserName { get; set; }
    public byte EscalationLevel { get; set; }
    public DateTime? SlaDueAt { get; set; }
    public bool IsOverdue { get; set; }
    public string? ResolutionSummary { get; set; }
    public OutcomeKind? ResolutionOutcome { get; set; }
    public byte? SatisfactionRating { get; set; }
    public string? SatisfactionComment { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
}

public class ComplaintListItem
{
    public int ComplaintId { get; set; }
    public string TrackingNumber { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string Subject { get; set; } = "";
    public ComplaintStatus Status { get; set; }
    public ComplaintPriority Priority { get; set; }
    public SentimentKind? Sentiment { get; set; }
    public int? CategoryId { get; set; }
    public string? CategoryName { get; set; }
    public string? TeamName { get; set; }
    public int? AssignedUserId { get; set; }
    public string? AssignedUserName { get; set; }
    public byte EscalationLevel { get; set; }
    public DateTime? SlaDueAt { get; set; }
    public bool IsOverdue { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public byte? SatisfactionRating { get; set; }
    public int TotalCount { get; set; }
}

public class TimelineItem
{
    public string ItemType { get; set; } = "";      // "Message" | "Event"
    public DateTime CreatedAt { get; set; }
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public string? Direction { get; set; }
    public string? Channel { get; set; }
    public string? Actor { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public int? AiSuggestionId { get; set; }
}

public class Category
{
    public int CategoryId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsActive { get; set; }
}

public class Team
{
    public int TeamId { get; set; }
    public string Name { get; set; } = "";
    public bool IsEscalationTeam { get; set; }
    public bool IsDefaultTeam { get; set; }
}

public class Role
{
    public int RoleId { get; set; }
    public string Name { get; set; } = "";
}

public class RoutingRule
{
    public int RuleId { get; set; }
    public int? CategoryId { get; set; }
    public string? CategoryName { get; set; }
    public byte MinPriority { get; set; }
    public int TeamId { get; set; }
    public string? TeamName { get; set; }
    public int SlaHours { get; set; }
    public bool IsActive { get; set; }
}

public class WorkflowTransition
{
    public ComplaintStatus FromStatus { get; set; }
    public ComplaintStatus ToStatus { get; set; }
    public bool RequiresNote { get; set; }
}

public class UserAccount
{
    public int UserId { get; set; }
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? PasswordHash { get; set; }
    public int RoleId { get; set; }
    public string RoleName { get; set; } = "";
    public int? TeamId { get; set; }
    public string? TeamName { get; set; }
    public bool IsActive { get; set; }
    public DateTime? LockoutUntil { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class AiSuggestion
{
    public int SuggestionId { get; set; }
    public int ComplaintId { get; set; }
    public string TrackingNumber { get; set; } = "";
    public string ComplaintSubject { get; set; } = "";
    public SuggestionType Type { get; set; }
    public SuggestionStatus Status { get; set; }
    public string Content { get; set; } = "";
    public string? EditedContent { get; set; }
    public decimal? Confidence { get; set; }
    public string PromptVersion { get; set; } = "";
    public long? AiLogId { get; set; }
    public int? ReviewedBy { get; set; }
    public string? ReviewerName { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
    public DateTime? UsedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public int TotalCount { get; set; }

    /// <summary>What production should use: the reviewer's edit if there is one, otherwise the model output.</summary>
    public string EffectiveContent => EditedContent ?? Content;
}

public class AiLogEntry
{
    public long LogId { get; set; }
    public int? ComplaintId { get; set; }
    public int? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Model { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public string? RequestPayload { get; set; }
    public string? ResponsePayload { get; set; }
    public string Outcome { get; set; } = "";
    public string? ErrorMessage { get; set; }
    public int? DurationMs { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public DateTime CreatedAt { get; set; }
    public int TotalCount { get; set; }
}

public class AuditEntry
{
    public long AuditId { get; set; }
    public int? UserId { get; set; }
    public string? UserName { get; set; }
    public string Action { get; set; } = "";
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? Details { get; set; }
    public string? IpAddress { get; set; }
    public DateTime CreatedAt { get; set; }
    public int TotalCount { get; set; }
}

/// <summary>A past, successful AI draft shown to the model as an example (the feedback loop).</summary>
public class FeedbackExample
{
    public string SuggestionType { get; set; } = "";
    public string ComplaintSubject { get; set; } = "";
    public string ComplaintExcerpt { get; set; } = "";
    public string? ResolutionOutcome { get; set; }
    public string Content { get; set; } = "";
    public byte? Satisfaction { get; set; }
    public bool WasEdited { get; set; }
}

public class CreateComplaintResult
{
    public int ComplaintId { get; set; }
    public string TrackingNumber { get; set; } = "";
}

public class BulkResult
{
    public int Updated { get; set; }
    public int Skipped { get; set; }
}

public class IdRow { public int ComplaintId { get; set; } }

public sealed class PagedResult<T>
{
    public IReadOnlyList<T> Items { get; init; } = Array.Empty<T>();
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

// ---- Command objects --------------------------------------------------------
public sealed class NewComplaint
{
    public string CustomerName { get; set; } = "";
    public string CustomerEmail { get; set; } = "";
    public string? CustomerPhone { get; set; }
    public string Subject { get; set; } = "";
    public string Description { get; set; } = "";
    public string Channel { get; set; } = "Web";
    public int? CategoryId { get; set; }
    public ComplaintPriority Priority { get; set; } = ComplaintPriority.Medium;
    public int? CreatedByUserId { get; set; }
}

public sealed class NewCommunication
{
    public int ComplaintId { get; set; }
    public MessageDirection Direction { get; set; }
    public string Channel { get; set; } = "Web";
    public string Body { get; set; } = "";
    public int? AuthorUserId { get; set; }
    public int? AiSuggestionId { get; set; }
}

public sealed class AiLogRecord
{
    public int? ComplaintId { get; set; }
    public int? UserId { get; set; }
    public string Operation { get; set; } = "";
    public string Model { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public string? RequestPayload { get; set; }
    public string? ResponsePayload { get; set; }
    public string Outcome { get; set; } = "Success";   // Success | InvalidResponse | Failed
    public string? ErrorMessage { get; set; }
    public int? DurationMs { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
}

/// <summary>Filter / sort / paging options for the complaint list (bound from the query string).</summary>
public sealed class ComplaintSearchCriteria
{
    public string? Search { get; set; }
    public ComplaintStatus? Status { get; set; }
    public bool OpenOnly { get; set; }
    public ComplaintPriority? Priority { get; set; }
    public int? CategoryId { get; set; }
    public int? TeamId { get; set; }
    public int? AssignedUserId { get; set; }
    public bool Unassigned { get; set; }
    public SentimentKind? Sentiment { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public bool OnlyOverdue { get; set; }
    public string SortBy { get; set; } = "CreatedAt";
    public string SortDir { get; set; } = "DESC";
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
}

// ---- Reporting --------------------------------------------------------------
public class DashboardKpis
{
    public int OpenCount { get; set; }
    public int NewToday { get; set; }
    public int OverdueCount { get; set; }
    public int EscalatedCount { get; set; }
    public int UnassignedCount { get; set; }
    public int ResolvedLast30 { get; set; }
    public decimal AvgResolutionHours { get; set; }
    public decimal AvgSatisfaction { get; set; }
    public int PendingAiReview { get; set; }
}

public class NameCount
{
    public string Name { get; set; } = "";
    public int Total { get; set; }
}

public class DashboardSummary
{
    public DashboardKpis Kpis { get; set; } = new();
    public List<NameCount> ByStatus { get; set; } = new();
    public List<NameCount> ByPriority { get; set; } = new();
    public List<NameCount> BySentiment { get; set; } = new();
    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
}

public class TrendPoint
{
    public DateTime Day { get; set; }
    public int Created { get; set; }
    public int Resolved { get; set; }
}

public class CategoryReportRow
{
    public string Category { get; set; } = "";
    public int Total { get; set; }
    public int Resolved { get; set; }
    public decimal AvgResolutionHours { get; set; }
    public decimal AvgSatisfaction { get; set; }
    public int NegativeCount { get; set; }
}

public class AgentReportRow
{
    public string Agent { get; set; } = "";
    public string? Team { get; set; }
    public int OpenAssigned { get; set; }
    public int ResolvedInPeriod { get; set; }
    public decimal AvgResolutionHours { get; set; }
    public int OverdueOpen { get; set; }
    public decimal AvgSatisfaction { get; set; }
}

public class AiTypeStat
{
    public string Type { get; set; } = "";
    public int Generated { get; set; }
    public int Approved { get; set; }
    public int Edited { get; set; }
    public int Rejected { get; set; }
    public int Pending { get; set; }
    public decimal AvgSatisfaction { get; set; }
}

public class AiOperationStat
{
    public string Operation { get; set; } = "";
    public int Calls { get; set; }
    public int Success { get; set; }
    public int InvalidResponse { get; set; }
    public int Failed { get; set; }
    public int AvgDurationMs { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
}

public class AiEffectivenessReport
{
    public List<AiTypeStat> ByType { get; set; } = new();
    public List<AiOperationStat> Calls { get; set; } = new();
}
