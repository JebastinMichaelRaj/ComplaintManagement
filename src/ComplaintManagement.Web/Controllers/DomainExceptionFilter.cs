using ComplaintManagement.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ComplaintManagement.Web;

/// <summary>
/// Turns expected failures (business-rule violations from the database or services, permission problems) into
/// user-friendly results instead of 500 pages: JSON problem details for /api, otherwise a flash message and a redirect back.
/// </summary>
public sealed class DomainExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not (BusinessRuleException or ForbiddenException)) return;
        var forbidden = context.Exception is ForbiddenException;
        var message = context.Exception.Message;

        if (context.HttpContext.Request.Path.StartsWithSegments("/api"))
        {
            context.Result = new ObjectResult(new ProblemDetails { Title = forbidden ? "Forbidden" : "Request rejected", Detail = message, Status = forbidden ? 403 : 400 })
            { StatusCode = forbidden ? 403 : 400 };
        }
        else
        {
            var tempData = (Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataDictionaryFactory?)context.HttpContext.RequestServices
                .GetService(typeof(Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataDictionaryFactory));
            var data = tempData?.GetTempData(context.HttpContext);
            if (data is not null) { data["Error"] = message; data.Save(); }
            // Go back to the page the user came from, but only if it is on this site (no open redirect).
            var referer = context.HttpContext.Request.Headers.Referer.ToString();
            var target = Uri.TryCreate(referer, UriKind.Absolute, out var uri) && uri.Host == context.HttpContext.Request.Host.Host ? uri.PathAndQuery : "/";
            context.Result = new RedirectResult(target);
        }
        context.ExceptionHandled = true;
    }
}
