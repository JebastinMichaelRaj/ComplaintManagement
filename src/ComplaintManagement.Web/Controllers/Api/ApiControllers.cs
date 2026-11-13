using System.ComponentModel.DataAnnotations;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ComplaintManagement.Web.Controllers.Api;

/// <summary>Polled by the dashboard every few seconds for near-real-time numbers.</summary>
[ApiController, Route("api/dashboard"), Authorize]
public class DashboardApiController : ControllerBase
{
    private readonly IReportService _reports;
    public DashboardApiController(IReportService reports) => _reports = reports;

    [HttpGet("summary")]
    public async Task<ActionResult<DashboardSummary>> Summary([FromQuery] int? teamId, CancellationToken ct)
        => await _reports.DashboardAsync(teamId, ct);

    [HttpGet("trend")]
    public async Task<ActionResult<List<TrendPoint>>> Trend([FromQuery] int days = 14, [FromQuery] int? teamId = null, CancellationToken ct = default)
        => await _reports.TrendAsync(days, teamId, ct);
}

[ApiController, Route("api/complaints"), Authorize]
public class ComplaintsApiController : ControllerBase
{
    private readonly IComplaintService _complaints;
    private readonly IAiService _ai;
    public ComplaintsApiController(IComplaintService complaints, IAiService ai) { _complaints = complaints; _ai = ai; }

    [HttpGet]
    public async Task<ActionResult<PagedResult<ComplaintListItem>>> Search([FromQuery] ComplaintSearchCriteria criteria, CancellationToken ct)
        => await _complaints.SearchAsync(criteria, ct);

    [HttpGet("{id:int}")]
    public async Task<ActionResult<Complaint>> Get(int id, CancellationToken ct)
        => await _complaints.GetAsync(id, ct) is { } c ? c : NotFound();

    [HttpGet("{id:int}/timeline")]
    public async Task<ActionResult<List<TimelineItem>>> Timeline(int id, CancellationToken ct)
        => await _complaints.GetTimelineAsync(id, staffView: true, ct);

    /// <summary>Runs Qwen analysis now and stores the result as a PENDING suggestion.</summary>
    [HttpPost("{id:int}/analyze")]
    public async Task<IActionResult> Analyze(int id, CancellationToken ct)
    {
        var r = await _ai.AnalyzeAsync(id, User.GetUserId(), ct);
        return r.Success ? Ok(new { suggestionIds = r.SuggestionIds }) : UnprocessableEntity(new ProblemDetails { Title = "AI analysis failed", Detail = r.Error });
    }

    [HttpPost("{id:int}/suggest-response")]
    public async Task<IActionResult> SuggestResponse(int id, CancellationToken ct)
    {
        var r = await _ai.DraftResponseAsync(id, User.GetUserId(), ct);
        return r.Success ? Ok(new { suggestionIds = r.SuggestionIds }) : UnprocessableEntity(new ProblemDetails { Title = "AI draft failed", Detail = r.Error });
    }

    [HttpPost("{id:int}/transition")]
    public async Task<IActionResult> Transition(int id, [FromBody] TransitionDto dto, CancellationToken ct)
    {
        await _complaints.TransitionAsync(id, dto.To, dto.Note, User.ToActor(), ct);
        return NoContent();
    }

    public sealed class TransitionDto { [Required] public ComplaintStatus To { get; set; } public string? Note { get; set; } }
}

/// <summary>Anonymous customer endpoints (e.g. for embedding the complaint form in another site).</summary>
[ApiController, Route("api/public/complaints"), AllowAnonymous, IgnoreAntiforgeryToken, EnableRateLimiting("public")]
public class PublicApiController : ControllerBase
{
    private readonly IComplaintService _complaints;
    public PublicApiController(IComplaintService complaints) => _complaints = complaints;

    [HttpPost]
    public async Task<IActionResult> Submit([FromBody] PublicSubmitDto dto, CancellationToken ct)
    {
        var created = await _complaints.SubmitAsync(new SubmitComplaintRequest
        {
            CustomerName = dto.CustomerName, CustomerEmail = dto.CustomerEmail, CustomerPhone = dto.CustomerPhone,
            Subject = dto.Subject, Description = dto.Description, CategoryId = dto.CategoryId, Channel = "Web", Priority = ComplaintPriority.Medium
        }, null, ct);
        return Created($"/api/public/complaints/track", new { created.TrackingNumber });
    }

    /// <summary>POST (not GET) so the e-mail address never appears in URLs or server logs.</summary>
    [HttpPost("track")]
    public async Task<IActionResult> Track([FromBody] TrackDto dto, CancellationToken ct)
    {
        var c = await _complaints.GetByTrackingAsync(dto.TrackingNumber, dto.Email, ct);
        if (c is null) return NotFound();   // same answer whether the number or the e-mail was wrong
        var timeline = await _complaints.GetTimelineAsync(c.ComplaintId, staffView: false, ct);
        return Ok(new { c.TrackingNumber, c.Subject, c.Status, c.CreatedAt, c.UpdatedAt, c.ResolutionSummary, messages = timeline });
    }

    public sealed class PublicSubmitDto
    {
        [Required, StringLength(120)] public string CustomerName { get; set; } = "";
        [Required, EmailAddress, StringLength(256)] public string CustomerEmail { get; set; } = "";
        [StringLength(40)] public string? CustomerPhone { get; set; }
        [Required, StringLength(200)] public string Subject { get; set; } = "";
        [Required, StringLength(4000, MinimumLength = 10)] public string Description { get; set; } = "";
        public int? CategoryId { get; set; }
    }

    public sealed class TrackDto
    {
        [Required, StringLength(20)] public string TrackingNumber { get; set; } = "";
        [Required, EmailAddress] public string Email { get; set; } = "";
    }
}
