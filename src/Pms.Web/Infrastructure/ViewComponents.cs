using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Properties;
using Pms.Web.ApiClients;
using Pms.Web.Auth;
using Pms.Web.Models;
using Pms.Web.Navigation;

namespace Pms.Web.Infrastructure;

/// <summary>Data the layout needs (property switcher, business date). Loaded before the view renders.</summary>
public sealed record LayoutData(IReadOnlyList<PropertySummary> Properties, CurrentPropertyResponse? Current);

/// <summary>
/// Runs before every result is executed:
///  1. For full-page views, loads <see cref="LayoutData"/> through the API before rendering starts (so a token refresh
///     can still update the session cookie). If the selected property is no longer accessible, switches to the first one.
///  2. If the session ended during this request (refresh failed in BearerTokenHandler), replaces the result with the
///     login page (or 401 for AJAX, which site.js turns into a redirect).
/// </summary>
public sealed class LayoutDataFilter(PropertiesApiClient properties, WebSession session) : IAsyncAlwaysRunResultFilter
{
    public const string ItemKey = "pms.layout";

    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (context.Result is ViewResult && session.IsAuthenticated && http.Items[WebSession.EndedKey] is null)
        {
            var ct = http.RequestAborted;
            var list = await properties.GetAccessibleAsync(ct);
            var accessible = list.IsSuccess ? list.Data! : [];

            if (list.IsSuccess && (session.SelectedPropertyId is not { } selected || accessible.All(p => p.Id != selected)))
            {
                if (accessible.FirstOrDefault() is { } first) await session.SelectPropertyAsync(first.Id);
            }

            CurrentPropertyResponse? current = null;
            if (list.IsSuccess && session.SelectedPropertyId is not null)
            {
                var result = await properties.GetCurrentAsync(ct);
                current = result.IsSuccess ? result.Data : null;
            }
            http.Items[ItemKey] = new LayoutData(accessible, current);
        }

        if (http.Items[WebSession.EndedKey] is true && context.Result is not (RedirectResult or RedirectToActionResult or LocalRedirectResult))
        {
            if (http.Request.IsAjax())
            {
                ApiExceptionFilter.DisableStatusPages(http);
                context.Result = new StatusCodeResult(StatusCodes.Status401Unauthorized);
            }
            else
            {
                context.Result = new RedirectToActionResult("Login", "Account", new { area = "", returnUrl = http.Request.Path + http.Request.QueryString });
            }
        }

        await next();
    }
}

public sealed class SidebarViewComponent(WebSession session) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var granted = await session.GetPermissionsAsync();
        var items = Menu.Items.Where(i => i.Permission is null || granted.Contains(i.Permission)).ToList();
        return View(new SidebarViewModel(items, RouteData.Values["area"] as string, RouteData.Values["controller"] as string, RouteData.Values["action"] as string));
    }
}

public sealed class TopBarViewComponent(WebSession session) : ViewComponent
{
    public IViewComponentResult Invoke()
    {
        var data = HttpContext.Items[LayoutDataFilter.ItemKey] as LayoutData ?? new LayoutData([], null);
        var selected = data.Current?.Id ?? session.SelectedPropertyId;
        return View(new TopBarViewModel(
            session.DisplayName, selected, data.Current?.Name, data.Current?.BusinessDate,
            data.Properties.Select(p => new SelectListItem(p.Name, p.Id.ToString(), p.Id == selected)).ToList()));
    }
}
