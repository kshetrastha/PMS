using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pms.Web.ApiClients;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;
using Pms.Web.Models;

namespace Pms.Web.Controllers;

public sealed class HomeController(PropertiesApiClient properties, WebSession session) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var current = session.SelectedPropertyId is null ? null : (await properties.GetCurrentAsync(ct)) is { IsSuccess: true } r ? r.Data : null;
        // Shortcuts are the sidebar's links (the same permission filter: a UI hint only; the API enforces), grouped by section.
        var granted = await session.GetPermissionsAsync();
        var shortcuts = Navigation.Menu.Items
            .Where(i => i.Section is not null && (i.Permission is null || granted.Contains(i.Permission)))
            .GroupBy(i => i.Section!)
            .Select(g => new ShortcutGroup(g.Key, g.ToList()))
            .ToList();
        return View(new DashboardViewModel(session.DisplayName, current?.Name, current?.BusinessDate, current?.TimeZoneId, current?.CurrencyCode, shortcuts));
    }

    [AllowAnonymous, IgnoreAntiforgeryToken]
    [Route("/Home/Error")]
    public IActionResult Error()
    {
        Response.StatusCode = StatusCodes.Status500InternalServerError;
        return View(new ErrorViewModel(500, "Something went wrong",
            "Something went wrong. If it keeps happening, give the reference below to support.",
            HttpContext.Items[CorrelationIdMiddleware.ItemKey] as string));
    }

    [AllowAnonymous, IgnoreAntiforgeryToken]
    [Route("/Home/Status/{code:int}")]
    public IActionResult Status(int code)
    {
        Response.StatusCode = code;
        var (title, message) = code switch
        {
            404 => ("Not found", "The page or record was not found."),
            403 => ("Access denied", "You do not have permission to view this page."),
            _ => ("Error", "The request could not be completed."),
        };
        return View("Error", new ErrorViewModel(code, title, message, HttpContext.Items[CorrelationIdMiddleware.ItemKey] as string));
    }
}
