using System.Text.Json;
using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Repositories;
using ComplaintManagement.Web.Services.Qwen;
using Microsoft.Extensions.Options;

namespace ComplaintManagement.Web.Services;

public sealed record AiOperationResult(bool Success, string? Error, IReadOnlyList<int> SuggestionIds)
{
    public static AiOperationResult Fail(string error) => new(false, error, Array.Empty<int>());
}

/// <summary>A reviewer's decision. For Analysis suggestions the Edited* fields replace the raw JSON editing.</summary>
public sealed class ReviewRequest
{
    public int SuggestionId { get; set; }
    public bool Approve { get; set; }
    public string? EditedContent { get; set; }
    public int? EditedCategoryId { get; set; }
    public ComplaintPriority? EditedPriority { get; set; }
    public SentimentKind? EditedSentiment { get; set; }
    public string? Note { get; set; }
}

public interface IAiService
{
    bool IsConfigured { get; }
    Task<AiOperationResult> AnalyzeAsync(int complaintId, int? userId, CancellationToken ct = default);
    Task<AiOperationResult> DraftResponseAsync(int complaintId, int? userId, CancellationToken ct = default);
    Task ReviewAsync(ReviewRequest request, int reviewerUserId, CancellationToken ct = default);
}

/// <summary>
/// Orchestrates every Qwen interaction: build prompt -> call -> validate -> log (always) -> store as a PENDING suggestion.
/// Nothing the model says touches a complaint until a Supervisor/Admin approves it in ReviewAsync.
/// </summary>
public sealed class AiService : IAiService
{
    private readonly IQwenClient _qwen;
    private readonly IAiRepository _ai;
    private readonly IComplaintRepository _complaints;
    private readonly ILookupRepository _lookups;
    private readonly IRoutingService _routing;
    private readonly IAiJobQueue _queue;
    private readonly QwenOptions _options;

    public AiService(IQwenClient qwen, IAiRepository ai, IComplaintRepository complaints, ILookupRepository lookups,
                     IRoutingService routing, IAiJobQueue queue, IOptions<QwenOptions> options)
    {
        _qwen = qwen; _ai = ai; _complaints = complaints; _lookups = lookups; _routing = routing; _queue = queue; _options = options.Value;
    }

    public bool IsConfigured => _options.IsConfigured;

    // ------------------------------------------------------------------ analysis
    public async Task<AiOperationResult> AnalyzeAsync(int complaintId, int? userId, CancellationToken ct = default)
    {
        var complaint = await _complaints.GetByIdAsync(complaintId, ct);
        if (complaint is null) return AiOperationResult.Fail("Complaint not found.");
        if (!IsConfigured) return AiOperationResult.Fail("Qwen is not configured. Set the Qwen__ApiKey environment variable.");

        var categories = await _lookups.GetCategoriesAsync(false, ct);
        var (system, user) = PromptBuilder.BuildAnalysis(complaint, categories);

        var call = await CallAsync(complaintId, userId, AiOperations.Analysis, PromptVersions.Analysis, system, user, ct);
        if (call.Completion is null) return AiOperationResult.Fail(call.Error!);

        AnalysisResult result;
        try { result = AiResponseParser.ParseAnalysis(call.Completion.Content, categories); }
        catch (AiResponseException ex)
        {
            await LogAsync(call, "InvalidResponse", ex.Message, ct);
            return AiOperationResult.Fail("The AI answer was not valid and was discarded: " + ex.Message);
        }

        var logId = await LogAsync(call, "Success", null, ct);
        var json = JsonSerializer.Serialize(result, AiResponseParser.Json);
        var id = await _ai.CreateSuggestionAsync(complaintId, SuggestionType.Analysis, json, result.Confidence, PromptVersions.Analysis, logId, ct);
        return new AiOperationResult(true, null, new[] { id });
    }

    // ------------------------------------------------------------------ response + resolution path
    public async Task<AiOperationResult> DraftResponseAsync(int complaintId, int? userId, CancellationToken ct = default)
    {
        var complaint = await _complaints.GetByIdAsync(complaintId, ct);
        if (complaint is null) return AiOperationResult.Fail("Complaint not found.");
        if (!IsConfigured) return AiOperationResult.Fail("Qwen is not configured. Set the Qwen__ApiKey environment variable.");

        // FEEDBACK LOOP: pull earlier approved drafts from this category whose customers were satisfied.
        var responseExamples = new List<FeedbackExample>();
        var pathExamples = new List<FeedbackExample>();
        if (complaint.CategoryId is { } categoryId && _options.FeedbackExamples > 0)
        {
            responseExamples = await _ai.GetFeedbackExamplesAsync(categoryId, SuggestionType.Response, _options.FeedbackExamples, ct);
            pathExamples = await _ai.GetFeedbackExamplesAsync(categoryId, SuggestionType.ResolutionPath, Math.Min(2, _options.FeedbackExamples), ct);
        }

        var (system, user) = PromptBuilder.BuildResponseDraft(complaint, responseExamples, pathExamples);
        var call = await CallAsync(complaintId, userId, AiOperations.ResponseDraft, PromptVersions.Response, system, user, ct);
        if (call.Completion is null) return AiOperationResult.Fail(call.Error!);

        DraftResult draft;
        try { draft = AiResponseParser.ParseDraft(call.Completion.Content); }
        catch (AiResponseException ex)
        {
            await LogAsync(call, "InvalidResponse", ex.Message, ct);
            return AiOperationResult.Fail("The AI answer was not valid and was discarded: " + ex.Message);
        }

        var logId = await LogAsync(call, "Success", null, ct);
        var responseId = await _ai.CreateSuggestionAsync(complaintId, SuggestionType.Response, draft.Response, draft.Confidence, PromptVersions.Response, logId, ct);
        var pathId = await _ai.CreateSuggestionAsync(complaintId, SuggestionType.ResolutionPath, AiResponseParser.FormatSteps(draft.ResolutionSteps), draft.Confidence, PromptVersions.Response, logId, ct);
        return new AiOperationResult(true, null, new[] { responseId, pathId });
    }

    // ------------------------------------------------------------------ human review
    public async Task ReviewAsync(ReviewRequest request, int reviewerUserId, CancellationToken ct = default)
    {
        var suggestion = await _ai.GetSuggestionAsync(request.SuggestionId, ct)
                         ?? throw new BusinessRuleException("Suggestion not found.");
        if (suggestion.Status != SuggestionStatus.Pending)
            throw new BusinessRuleException("This suggestion has already been reviewed.");

        if (!request.Approve)
        {
            await _ai.ReviewSuggestionAsync(suggestion.SuggestionId, SuggestionStatus.Rejected, null, reviewerUserId, request.Note, ct);
            return;
        }

        string? edited = null;
        AnalysisResult? finalAnalysis = null;
        if (suggestion.Type == SuggestionType.Analysis)
        {
            var original = JsonSerializer.Deserialize<AnalysisResult>(suggestion.Content, AiResponseParser.Json)
                           ?? throw new BusinessRuleException("Stored analysis is unreadable.");
            var final = JsonSerializer.Deserialize<AnalysisResult>(suggestion.Content, AiResponseParser.Json)!;
            if (request.EditedCategoryId is { } cid && cid != original.CategoryId)
            {
                var category = (await _lookups.GetCategoriesAsync(false, ct)).FirstOrDefault(c => c.CategoryId == cid)
                               ?? throw new BusinessRuleException("Unknown category.");
                final.CategoryId = category.CategoryId;
                final.Category = category.Name;
            }
            if (request.EditedPriority is { } prio && Enum.IsDefined(prio)) final.Priority = prio;
            if (request.EditedSentiment is { } sent && Enum.IsDefined(sent)) final.Sentiment = sent;
            // Only store an edit when the reviewer actually changed something (feeds the "edited" statistic).
            if (final.CategoryId != original.CategoryId || final.Priority != original.Priority || final.Sentiment != original.Sentiment)
                edited = JsonSerializer.Serialize(final, AiResponseParser.Json);
            finalAnalysis = final;
        }
        else if (!string.IsNullOrWhiteSpace(request.EditedContent) && request.EditedContent.Trim() != suggestion.Content.Trim())
        {
            if (request.EditedContent.Length > 3800) throw new BusinessRuleException("The edited text is too long.");
            edited = request.EditedContent.Trim();
        }

        // The stored procedure re-checks that the suggestion is still Pending (guards against double submit).
        await _ai.ReviewSuggestionAsync(suggestion.SuggestionId, SuggestionStatus.Approved, edited, reviewerUserId, request.Note, ct);

        if (finalAnalysis is not null)
        {
            await _complaints.ApplyAnalysisAsync(suggestion.ComplaintId, finalAnalysis.CategoryId, finalAnalysis.Priority, finalAnalysis.Sentiment,
                finalAnalysis.SentimentScore, reviewerUserId, suggestion.SuggestionId, ct);
            await _routing.RouteComplaintAsync(suggestion.ComplaintId, reviewerUserId, ct);
            if (_options.AutoDraftAfterAnalysisApproval && IsConfigured)
                _queue.TryEnqueue(new AiJob(suggestion.ComplaintId, null, DraftResponse: true));
        }
    }

    // ------------------------------------------------------------------ plumbing
    private sealed record Call(int ComplaintId, int? UserId, string Operation, string PromptVersion, string RequestPayload,
                               QwenCompletion? Completion, string? Error, int DurationMs);

    /// <summary>Calls Qwen. Transport failures are logged here; validation outcomes are logged by the caller via LogAsync.</summary>
    private async Task<Call> CallAsync(int complaintId, int? userId, string operation, string promptVersion, string system, string user, CancellationToken ct)
    {
        // The payload stores both prompts verbatim for audit. The API key is never part of it.
        var payload = JsonSerializer.Serialize(new { model = _qwen.ModelName, system, user });
        var started = DateTime.UtcNow;
        try
        {
            var completion = await _qwen.CompleteAsync(new QwenRequest(system, user), ct);
            return new Call(complaintId, userId, operation, promptVersion, payload, completion, null, completion.DurationMs);
        }
        catch (QwenException ex)
        {
            var failed = new Call(complaintId, userId, operation, promptVersion, payload, null, ex.Message, (int)(DateTime.UtcNow - started).TotalMilliseconds);
            await LogAsync(failed, "Failed", ex.Message, ct);
            return failed with { Error = "Qwen request failed: " + ex.Message };
        }
    }

    private Task<long> LogAsync(Call call, string outcome, string? error, CancellationToken ct)
        => _ai.InsertLogAsync(new AiLogRecord
        {
            ComplaintId = call.ComplaintId,
            UserId = call.UserId,
            Operation = call.Operation,
            Model = call.Completion?.Model ?? _qwen.ModelName,
            PromptVersion = call.PromptVersion,
            RequestPayload = call.RequestPayload,
            ResponsePayload = call.Completion?.Content,
            Outcome = outcome,
            ErrorMessage = error is null ? null : (error.Length > 900 ? error[..900] : error),
            DurationMs = call.DurationMs,
            PromptTokens = call.Completion?.PromptTokens,
            CompletionTokens = call.Completion?.CompletionTokens
        }, ct);
}
