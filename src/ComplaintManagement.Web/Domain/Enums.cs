namespace ComplaintManagement.Web.Domain;

/// <summary>Workflow states. Stored as text in dbo.Complaints.Status; allowed edges live in dbo.WorkflowTransitions.</summary>
public enum ComplaintStatus { New, Triaged, Assigned, InProgress, PendingCustomer, Escalated, Resolved, Closed }

/// <summary>Stored as tinyint (1..4) so that ORDER BY Priority sorts by severity.</summary>
public enum ComplaintPriority : byte { Low = 1, Medium = 2, High = 3, Critical = 4 }

public enum SentimentKind { Negative, Neutral, Positive }

public enum SuggestionType { Analysis, Response, ResolutionPath }

public enum SuggestionStatus { Pending, Approved, Rejected, Superseded }

public enum MessageDirection { Inbound, Outbound, Internal }

public enum OutcomeKind { Remedied, Explained, Refunded, Replaced, Compensated, Unsubstantiated }

public static class RoleNames
{
    public const string Admin = "Admin";
    public const string Supervisor = "Supervisor";
    public const string Agent = "Agent";
    /// <summary>Roles allowed to review AI suggestions, run reports and bulk-manage complaints.</summary>
    public const string Managers = Admin + "," + Supervisor;
}

public static class AiOperations
{
    public const string Analysis = "Analysis";
    public const string ResponseDraft = "ResponseDraft";
}

public static class PromptVersions
{
    // Bump when a prompt template changes: the version is stored with every log row and suggestion,
    // so results can be compared across prompt revisions.
    public const string Analysis = "analysis-v1";
    public const string Response = "response-v1";
}
