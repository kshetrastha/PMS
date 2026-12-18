using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Models;

public static class IntFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string When(DateTime? utc) => utc is { } d ? d.ToString("d MMM yyyy HH:mm", Inv) + " UTC" : "—";

    public static string Kind(IntegrationKind k) => k switch
    {
        IntegrationKind.Pos => "Point of sale",
        IntegrationKind.Accounting => "Accounting",
        IntegrationKind.ChannelManager => "Channel manager",
        IntegrationKind.Ibe => "Booking engine",
        IntegrationKind.PaymentGateway => "Payment gateway",
        IntegrationKind.Concierge => "Concierge",
        _ => k.ToString(),
    };

    public static string StatusCss(OutboxStatus s) => s switch
    {
        OutboxStatus.Sent => "text-bg-success",
        OutboxStatus.Failed => "text-bg-warning",
        OutboxStatus.DeadLetter => "text-bg-danger",
        OutboxStatus.Discarded => "text-bg-secondary",
        _ => "text-bg-light border",
    };

    public static string StatusCss(InboxStatus s) => s switch
    {
        InboxStatus.Processed => "text-bg-success",
        InboxStatus.Failed => "text-bg-danger",
        InboxStatus.Ignored => "text-bg-secondary",
        _ => "text-bg-light border",
    };

    public static string SeverityCss(AlertSeverity s) => s switch
    {
        AlertSeverity.Critical => "text-bg-danger",
        AlertSeverity.Warning => "text-bg-warning",
        _ => "text-bg-info",
    };

    public static List<SelectListItem> Kinds(IntegrationKind? selected, string? any = null)
    {
        var items = Enum.GetValues<IntegrationKind>().Select(k => new SelectListItem(Kind(k), k.ToString(), k == selected)).ToList();
        if (any is not null) items.Insert(0, new SelectListItem(any, "", selected is null));
        return items;
    }

    public static List<SelectListItem> Options<T>(T? selected, string any) where T : struct, Enum
    {
        var items = Enum.GetValues<T>().Select(v => new SelectListItem(v.ToString(), v.ToString(), selected is { } s && s.Equals(v))).ToList();
        items.Insert(0, new SelectListItem(any, "", selected is null));
        return items;
    }
}

internal static class IntPaged
{
    public static PagedViewModel<T> Of<T>(PagedResponse<T> page, ListQuery query, IDictionary<string, object?> filters) => new(page, query, filters);
}

public sealed record IntegrationsIndexViewModel(IntegrationSummary Summary, IReadOnlyList<InterfaceClientDto> Clients,
    IReadOnlyList<IntegrationAdapterInfo> Adapters, bool CanManage);

public sealed class ConfigFormViewModel
{
    public Guid? Id { get; set; }
    public uint? Version { get; set; }
    [Display(Name = "Interface")] public IntegrationKind Kind { get; set; } = IntegrationKind.ChannelManager;
    [Required, Display(Name = "Adapter")] public string Adapter { get; set; } = "";
    [Required, StringLength(128), Display(Name = "Name")] public string Name { get; set; } = "";
    [Display(Name = "Settings (JSON object)")] public string? SettingsJson { get; set; } = "{}";
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public List<SelectListItem> KindOptions { get; set; } = [];
    public List<SelectListItem> AdapterOptions { get; set; } = [];
    public string? WebhookPath { get; set; }
}

public sealed class CredentialsFormViewModel
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool CredentialsSet { get; set; }
    [Display(Name = "Credentials (JSON object)")] public string? CredentialsJson { get; set; }
}

public sealed class ClientFormViewModel
{
    [Required, StringLength(128), Display(Name = "Name")] public string Name { get; set; } = "";
    [Display(Name = "Interface")] public IntegrationKind Kind { get; set; } = IntegrationKind.Pos;
    [Display(Name = "Require signed requests (HMAC)")] public bool RequireSignature { get; set; } = true;
    public List<SelectListItem> KindOptions { get; set; } = [];
}

/// <summary>A secret shown once (never stored by the Web app; the page is not cached).</summary>
public sealed record SecretViewModel(string Title, string? ApiKey, string? Secret, string Note);

public sealed class ReasonFormViewModel
{
    public string Title { get; set; } = "";
    public string Action { get; set; } = "";
    public Guid Id { get; set; }
    public string Button { get; set; } = "Save";
    public string ButtonCss { get; set; } = "btn-primary";
    [Required(ErrorMessage = "Give a reason."), StringLength(500), Display(Name = "Reason")] public string Reason { get; set; } = "";
}

public sealed record OutboxIndexViewModel(PagedViewModel<OutboxMessageRow> List, OutboxStatus? Status, IntegrationKind? Kind, IntegrationSummary Summary);
public sealed record InboxIndexViewModel(PagedViewModel<InboxMessageRow> List, InboxStatus? Status, IntegrationKind? Kind);
public sealed record LogsIndexViewModel(PagedViewModel<IntegrationLogRow> List, IntegrationKind? Kind, bool? Success);
public sealed record AlertsViewModel(IReadOnlyList<IntegrationAlertRow> Alerts, bool IncludeAcknowledged, IReadOnlyList<PaymentDisputeRow> Disputes);
public sealed record MessageDetailViewModel(string Title, string Status, string StatusCss, IReadOnlyList<(string Label, string Value)> Facts, string Payload,
    string? Result, IReadOnlyList<IntegrationLogRow> Calls);
public sealed record LogDetailViewModel(IntegrationLogRow Log, string? Request, string? Response, string? CorrelationId);

public sealed class MappingRowViewModel
{
    public ChannelMappingKind Kind { get; set; }
    public Guid LocalId { get; set; }
    public Guid? RoomTypeId { get; set; }
    public string Label { get; set; } = "";
    public string? ExternalCode { get; set; }
}

public sealed class ChannelMappingViewModel
{
    public bool Configured { get; set; }
    public List<MappingRowViewModel> Rows { get; set; } = [];
}
