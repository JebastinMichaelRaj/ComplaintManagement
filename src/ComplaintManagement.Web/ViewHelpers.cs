using System.Text.RegularExpressions;
using ComplaintManagement.Web.Domain;

namespace ComplaintManagement.Web;

/// <summary>Small formatting helpers used by the Razor views.</summary>
public static class ViewHelpers
{
    public static string Utc(this DateTime? d) => d is null ? "-" : d.Value.Utc();
    public static string Utc(this DateTime d) => d.ToString("yyyy-MM-dd HH:mm") + " UTC";

    public static string StatusCss(ComplaintStatus s) => "badge st-" + s.ToString().ToLowerInvariant();
    public static string PriorityCss(ComplaintPriority p) => "badge pr-" + p.ToString().ToLowerInvariant();
    public static string SentimentCss(SentimentKind? s) => "badge se-" + (s?.ToString().ToLowerInvariant() ?? "unknown");

    /// <summary>"PendingCustomer" -> "Pending Customer".</summary>
    public static string Pretty(this object? value) => Regex.Replace(value?.ToString() ?? "", "(?<=[a-z])(?=[A-Z])", " ");

    /// <summary>Current query string with the page number replaced (used by the pager).</summary>
    public static string PageUrl(HttpRequest request, int page)
    {
        var pairs = request.Query.Where(q => !q.Key.Equals("page", StringComparison.OrdinalIgnoreCase))
            .SelectMany(q => q.Value.Select(v => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(v ?? "")}"))
            .Append($"page={page}");
        return request.Path + "?" + string.Join("&", pairs);
    }
}
