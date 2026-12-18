using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Pms.Web.ApiClients;

namespace Pms.Web.Infrastructure;

/// <summary>
/// Renders an unhandled <see cref="ApiException"/>: 401 => session over (login page, or 401 for AJAX so site.js redirects),
/// 403 => access denied, 404 => not found, other => error page. AJAX callers receive the API's ProblemDetails.
/// </summary>
public sealed class ApiExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not ApiException ex) return;
        var http = context.HttpContext;
        var status = (int)ex.StatusCode;

        if (http.Request.IsAjax())
        {
            DisableStatusPages(http);
            context.Result = new ObjectResult(ex.Problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
        }
        else
        {
            context.Result = ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new RedirectToActionResult("Login", "Account",
                    new { area = "", returnUrl = http.Request.Path + http.Request.QueryString }),
                HttpStatusCode.Forbidden => new RedirectToActionResult("AccessDenied", "Account", new { area = "" }),
                _ => new ViewResult
                {
                    ViewName = "Error",
                    StatusCode = status,
                    ViewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary(
                        new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), context.ModelState)
                    {
                        Model = new Models.ErrorViewModel(status,
                            ex.StatusCode == HttpStatusCode.NotFound ? "Not found" : "Something went wrong",
                            ex.StatusCode == HttpStatusCode.NotFound ? "That item does not exist or you cannot see it." : ex.Problem.Message,
                            ex.Problem.CorrelationId ?? http.Items[CorrelationIdMiddleware.ItemKey] as string),
                    },
                },
            };
        }
        context.ExceptionHandled = true;
    }

    internal static void DisableStatusPages(HttpContext context)
    {
        if (context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } f) f.Enabled = false;
    }
}
