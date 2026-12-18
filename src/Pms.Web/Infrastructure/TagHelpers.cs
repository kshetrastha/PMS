using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Pms.Web.Auth;

namespace Pms.Web.Infrastructure;

/// <summary>
/// &lt;button asp-permission="rates.create"&gt; renders nothing unless the access token carries the permission.
/// Cosmetic only: the API enforces every permission.
/// </summary>
[HtmlTargetElement(Attributes = AttributeName)]
public sealed class PermissionTagHelper(WebSession session) : TagHelper
{
    public const string AttributeName = "asp-permission";

    [HtmlAttributeName(AttributeName)]
    public string Permission { get; set; } = string.Empty;

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        if (!await session.HasPermissionAsync(Permission))
            output.SuppressOutput();
    }
}

/// <summary>
/// &lt;th pms-sort="userName" pms-sort-by="@Model.SortBy" pms-sort-dir="@Model.SortDir" pms-route="@Model.RouteValues(page: 1)"&gt;
/// renders a header link that toggles asc/desc for that column and keeps the other list state.
/// </summary>
[HtmlTargetElement("th", Attributes = "pms-sort")]
public sealed class SortableHeaderTagHelper(IUrlHelperFactory urlHelperFactory) : TagHelper
{
    [HtmlAttributeName("pms-sort")] public string Key { get; set; } = string.Empty;
    [HtmlAttributeName("pms-sort-by")] public string? CurrentSortBy { get; set; }
    [HtmlAttributeName("pms-sort-dir")] public string? CurrentSortDir { get; set; }
    [HtmlAttributeName("pms-default")] public bool IsDefault { get; set; }
    [HtmlAttributeName("pms-route")] public Microsoft.AspNetCore.Routing.RouteValueDictionary RouteValues { get; set; } = [];

    [ViewContext, HtmlAttributeNotBound] public ViewContext ViewContext { get; set; } = default!;

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var active = string.Equals(CurrentSortBy, Key, StringComparison.OrdinalIgnoreCase) || (IsDefault && string.IsNullOrEmpty(CurrentSortBy));
        var currentDir = string.Equals(CurrentSortDir, "desc", StringComparison.OrdinalIgnoreCase) ? "desc" : "asc";
        var nextDir = active && currentDir == "asc" ? "desc" : "asc";

        var values = new Microsoft.AspNetCore.Routing.RouteValueDictionary(RouteValues) { ["sortBy"] = Key, ["sortDir"] = nextDir, ["page"] = 1 };
        var url = urlHelperFactory.GetUrlHelper(ViewContext).Action(new UrlActionContext { Values = values });

        var label = (await output.GetChildContentAsync()).GetContent();
        var icon = !active ? "bi-arrow-down-up text-body-tertiary" : currentDir == "asc" ? "bi-sort-up" : "bi-sort-down";
        output.Attributes.SetAttribute("aria-sort", active ? (currentDir == "asc" ? "ascending" : "descending") : "none");
        output.Content.SetHtmlContent(
            $"<a href=\"{System.Net.WebUtility.HtmlEncode(url)}\" class=\"pms-sort-link text-reset text-decoration-none\" data-pms-list-link>" +
            $"{label} <i class=\"bi {icon} small\" aria-hidden=\"true\"></i></a>");
    }
}
