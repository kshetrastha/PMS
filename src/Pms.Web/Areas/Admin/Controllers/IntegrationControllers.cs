using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Integrations;
using Pms.Contracts.Rates;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Admin.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Controllers;

// Interfaces (doc 9). Configuration, API keys, the monitor with its dead letters, and channel mapping. All decisions are the API's;
// secrets it returns once (API keys, signing and webhook secrets) are rendered on a no-store page and never kept by the Web app.

[Area("Admin")]
public sealed class IntegrationsController(InterfacesApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var summary = (await api.SummaryAsync(ct)).Value;
        var canManage = await session.HasPermissionAsync(Permissions.Interfaces.Manage);
        var clients = canManage ? (await api.ClientsAsync(ct)).Value : [];
        var adapters = canManage ? (await api.AdaptersAsync(ct)).Value : [];
        return View(new IntegrationsIndexViewModel(summary, clients, adapters, canManage));
    }

    private async Task<ConfigFormViewModel> WithOptions(ConfigFormViewModel m, CancellationToken ct)
    {
        var adapters = (await api.AdaptersAsync(ct)).Value;
        m.KindOptions = IntFormat.Kinds(m.Kind);
        m.AdapterOptions = adapters.Select(a => new SelectListItem($"{IntFormat.Kind(a.Kind)}: {a.Name}{(a.VendorNeutral ? "" : " (vendor)")}", a.Key,
            a.Key == m.Adapter && a.Kind == m.Kind)).DistinctBy(i => i.Value).ToList();
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> CreateConfig(CancellationToken ct) => PartialView("_ConfigForm", await WithOptions(new ConfigFormViewModel(), ct));

    [HttpGet]
    public async Task<IActionResult> EditConfig(Guid id, CancellationToken ct)
    {
        var c = (await api.ConfigAsync(id, ct)).Value;
        return PartialView("_ConfigForm", await WithOptions(new ConfigFormViewModel
        {
            Id = c.Id, Version = c.Version, Kind = c.Kind, Adapter = c.Adapter, Name = c.Name, SettingsJson = c.SettingsJson, IsActive = c.IsActive,
            WebhookPath = c.WebhookPath,
        }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> SaveConfig(ConfigFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_ConfigForm", await WithOptions(m, ct));
        var request = new IntegrationConfigRequest(m.Kind, m.Adapter, m.Name.Trim(), string.IsNullOrWhiteSpace(m.SettingsJson) ? "{}" : m.SettingsJson, m.IsActive,
            m.Version);
        var result = m.Id is { } id ? await api.UpdateConfigAsync(id, request, ct) : await api.CreateConfigAsync(request, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ConfigForm", await WithOptions(m, ct));
        return this.ModalSaved($"Interface {m.Name} saved.");
    }

    [HttpGet]
    public async Task<IActionResult> Credentials(Guid id, CancellationToken ct)
    {
        var c = (await api.ConfigAsync(id, ct)).Value;
        return PartialView("_CredentialsForm", new CredentialsFormViewModel { Id = c.Id, Name = c.Name, CredentialsSet = c.CredentialsSet });
    }

    [HttpPost]
    public async Task<IActionResult> Credentials(CredentialsFormViewModel m, CancellationToken ct)
    {
        var result = await api.SetCredentialsAsync(m.Id, new IntegrationCredentialsRequest(m.CredentialsJson), ct);
        m.CredentialsJson = null; // never echoed back
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_CredentialsForm", m);
        return this.ModalSaved("Credentials saved.");
    }

    [HttpPost]
    public async Task<IActionResult> Test(Guid id, CancellationToken ct)
    {
        var r = (await api.TestAsync(id, ct)).Value;
        this.Flash(r.Ok ? $"Connection test passed. {r.Message}".Trim() : $"Connection test failed: {r.Message}");
        return RedirectToAction(nameof(Index));
    }

    private ViewResult Secret(SecretViewModel model)
    {
        Response.Headers.CacheControl = "no-store";
        return View("Secret", model);
    }

    [HttpPost]
    public async Task<IActionResult> WebhookSecret(Guid id, CancellationToken ct)
    {
        var c = (await api.ConfigAsync(id, ct)).Value;
        var s = (await api.RotateWebhookSecretAsync(id, ct)).Value;
        return Secret(new SecretViewModel($"Webhook secret for {c.Name}", null, s.Secret,
            $"Give it to the vendor with the webhook address {c.WebhookPath}. The previous secret stopped working now."));
    }

    [HttpGet]
    public IActionResult NewClient() => View(new ClientFormViewModel { KindOptions = IntFormat.Kinds(IntegrationKind.Pos) });

    [HttpPost]
    public async Task<IActionResult> NewClient(ClientFormViewModel m, CancellationToken ct)
    {
        m.KindOptions = IntFormat.Kinds(m.Kind);
        if (!ModelState.IsValid) return View(m);
        var result = await api.CreateClientAsync(new CreateInterfaceClientRequest(m.Name.Trim(), m.Kind, m.RequireSignature), ct);
        if (ModelState.TryAddFormErrors(result)) return View(m);
        var created = result.Value;
        return Secret(new SecretViewModel($"API key for {m.Name}", created.ApiKey, created.SigningSecret,
            "Send the key as X-Api-Key. " + (created.SigningSecret is null ? "" : "Sign each request with the secret (X-Pms-Timestamp, X-Pms-Signature). ")
            + "Neither is shown again."));
    }

    [HttpPost]
    public async Task<IActionResult> RotateClientSecret(Guid id, CancellationToken ct)
    {
        var s = (await api.RotateClientSecretAsync(id, ct)).Value;
        return Secret(new SecretViewModel("New signing secret", null, s.Secret, "The previous secret keeps working for 24 hours so the vendor can switch."));
    }

    [HttpPost]
    public async Task<IActionResult> Signature(Guid id, bool required, CancellationToken ct)
    {
        _ = (await api.SetSignatureAsync(id, required, ct)).Value;
        this.Flash(required ? "Signed requests are now required." : "Signatures are no longer required for this key.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> DeactivateClient(Guid id, CancellationToken ct)
    {
        _ = (await api.DeactivateClientAsync(id, ct)).Value;
        this.Flash("API key deactivated.");
        return RedirectToAction(nameof(Index));
    }
}

/// <summary>The interface monitor: outgoing messages (retry or discard dead letters), incoming messages, call logs and alerts.</summary>
[Area("Admin")]
public sealed class InterfaceMonitorController(InterfacesApiClient api) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] OutboxListQuery query, CancellationToken ct)
    {
        var page = (await api.OutboxAsync(query, ct)).Value;
        var model = new OutboxIndexViewModel(IntPaged.Of(page, query, new Dictionary<string, object?> { ["status"] = query.Status, ["kind"] = query.Kind }),
            query.Status, query.Kind, (await api.SummaryAsync(ct)).Value);
        return Request.IsAjax() ? PartialView("_OutboxList", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Outbox(Guid id, CancellationToken ct)
    {
        var d = (await api.OutboxMessageAsync(id, ct)).Value;
        var m = d.Message;
        return PartialView("_MessageDetail", new MessageDetailViewModel($"{m.MessageType} ({IntFormat.Kind(m.Kind)})", m.Status.ToString(), IntFormat.StatusCss(m.Status),
        [
            ("Message id", m.Id.ToString()), ("Ordering key", m.OrderingKey), ("Attempts", m.Attempts.ToString()), ("Created", IntFormat.When(m.CreatedAtUtc)),
            ("Next attempt", IntFormat.When(m.NextAttemptAtUtc)), ("Sent", IntFormat.When(m.SentAtUtc)), ("Vendor reference", m.ExternalReference ?? "—"),
            ("Last error", m.LastError ?? "—"), ("Handled", d.HandledReason ?? "—"),
        ], d.PayloadJson, null, d.Calls));
    }

    [HttpGet]
    public IActionResult Retry(Guid id) => PartialView("_ReasonForm", new ReasonFormViewModel
    {
        Title = "Send the message again", Action = nameof(Retry), Id = id, Button = "Retry now",
    });

    [HttpPost]
    public async Task<IActionResult> Retry(ReasonFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var result = await api.RetryAsync(m.Id, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved(result.Value.Status == OutboxStatus.Sent ? "Message sent." : $"Retried: {result.Value.Status}. {result.Value.LastError}".Trim());
    }

    [HttpGet]
    public IActionResult Discard(Guid id) => PartialView("_ReasonForm", new ReasonFormViewModel
    {
        Title = "Discard the message", Action = nameof(Discard), Id = id, Button = "Discard", ButtonCss = "btn-danger",
    });

    [HttpPost]
    public async Task<IActionResult> Discard(ReasonFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var result = await api.DiscardAsync(m.Id, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved("Message discarded.");
    }

    [HttpGet]
    public async Task<IActionResult> Inbox([FromQuery] InboxListQuery query, CancellationToken ct)
    {
        var page = (await api.InboxAsync(query, ct)).Value;
        var model = new InboxIndexViewModel(IntPaged.Of(page, query, new Dictionary<string, object?> { ["status"] = query.Status, ["kind"] = query.Kind }),
            query.Status, query.Kind);
        return Request.IsAjax() ? PartialView("_InboxList", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> InboxMessage(Guid id, CancellationToken ct)
    {
        var d = (await api.InboxMessageAsync(id, ct)).Value;
        var m = d.Message;
        return PartialView("_MessageDetail", new MessageDetailViewModel($"{m.MessageType} ({IntFormat.Kind(m.Kind)})", m.Status.ToString(), IntFormat.StatusCss(m.Status),
        [
            ("Message id", m.ExternalId), ("Attempts", m.Attempts.ToString()), ("Received", IntFormat.When(m.ReceivedAtUtc)),
            ("Processed", IntFormat.When(m.ProcessedAtUtc)), ("Result", m.ResultStatusCode?.ToString() ?? "—"), ("Error", m.Error ?? "—"),
        ], d.PayloadJson, d.ResultJson, d.Calls));
    }

    [HttpPost]
    public async Task<IActionResult> Reprocess(Guid id, CancellationToken ct)
    {
        var result = await api.ReprocessAsync(id, ct);
        this.Flash(result.IsSuccess ? $"Reprocessed: {result.Value.Status}." : result.Problem!.Message);
        return RedirectToAction(nameof(Inbox));
    }

    [HttpGet]
    public IActionResult Ignore(Guid id) => PartialView("_ReasonForm", new ReasonFormViewModel
    {
        Title = "Ignore the message", Action = nameof(Ignore), Id = id, Button = "Ignore", ButtonCss = "btn-danger",
    });

    [HttpPost]
    public async Task<IActionResult> Ignore(ReasonFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var result = await api.IgnoreAsync(m.Id, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved("Message ignored.");
    }

    [HttpGet]
    public async Task<IActionResult> Logs([FromQuery] IntegrationLogQuery query, CancellationToken ct)
    {
        var page = (await api.LogsAsync(query, ct)).Value;
        var model = new LogsIndexViewModel(IntPaged.Of(page, query, new Dictionary<string, object?> { ["kind"] = query.Kind, ["success"] = query.Success }),
            query.Kind, query.Success);
        return Request.IsAjax() ? PartialView("_LogList", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Log(long id, CancellationToken ct)
    {
        var d = (await api.LogAsync(id, ct)).Value;
        return PartialView("_LogDetail", new LogDetailViewModel(d.Log, d.RequestBody, d.ResponseBody, d.CorrelationId));
    }

    [HttpGet]
    public async Task<IActionResult> Alerts(bool includeAcknowledged, CancellationToken ct) =>
        View(new AlertsViewModel((await api.AlertsAsync(includeAcknowledged, ct)).Value, includeAcknowledged, (await api.DisputesAsync(true, ct)).Value));

    [HttpPost]
    public async Task<IActionResult> Acknowledge(Guid id, CancellationToken ct)
    {
        _ = (await api.AcknowledgeAsync(id, ct)).Value;
        this.Flash("Alert acknowledged.");
        return RedirectToAction(nameof(Alerts));
    }
}

/// <summary>Room type, rate and channel codes at the channel manager (doc 9(c)).</summary>
[Area("Admin")]
public sealed class ChannelMappingController(InterfacesApiClient api, RoomTypesApiClient roomTypes, RatesApiClient rates) : Controller
{
    private async Task<ChannelMappingViewModel> BuildAsync(CancellationToken ct)
    {
        var current = await api.ChannelMappingsAsync(ct);
        if (!current.IsSuccess && current.Problem?.ErrorCode == "interface_not_configured") return new ChannelMappingViewModel { Configured = false };
        var mapped = current.Value.Mappings;
        string? Code(ChannelMappingKind kind, Guid local, Guid? roomType = null) =>
            mapped.FirstOrDefault(x => x.Kind == kind && x.LocalId == local && x.RoomTypeId == roomType)?.ExternalCode;

        var types = (await roomTypes.ListAsync(new RoomTypeListQuery { PageSize = 100, IsActive = true }, ct)).Value.Items;
        var plans = (await rates.PlansAsync(new RatePlanListQuery { PageSize = 100, IsActive = true }, ct)).Value.Items;
        var channels = (await rates.ChannelsAsync(new RatesListQuery { PageSize = 100, IsActive = true }, ct)).Value.Items;
        var model = new ChannelMappingViewModel { Configured = true };
        model.Rows.AddRange(types.Select(t => new MappingRowViewModel
        {
            Kind = ChannelMappingKind.RoomType, LocalId = t.Id, Label = $"{t.Code} – {t.Name}", ExternalCode = Code(ChannelMappingKind.RoomType, t.Id),
        }));
        var typeNames = types.ToDictionary(t => t.Id, t => t.Code);
        foreach (var p in plans)
        {
            var detail = (await rates.PlanAsync(p.Id, ct)).Value;
            foreach (var rt in detail.RoomTypes.Where(r => typeNames.ContainsKey(r.RoomTypeId)))
                model.Rows.Add(new MappingRowViewModel
                {
                    Kind = ChannelMappingKind.RatePlan, LocalId = p.Id, RoomTypeId = rt.RoomTypeId, Label = $"{p.Code} on {typeNames[rt.RoomTypeId]}",
                    ExternalCode = Code(ChannelMappingKind.RatePlan, p.Id, rt.RoomTypeId),
                });
        }
        model.Rows.AddRange(channels.Select(c => new MappingRowViewModel
        {
            Kind = ChannelMappingKind.Channel, LocalId = c.Id, Label = $"{c.Code} – {c.Name}", ExternalCode = Code(ChannelMappingKind.Channel, c.Id),
        }));
        return model;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await BuildAsync(ct));

    [HttpPost]
    public async Task<IActionResult> Index(ChannelMappingViewModel m, CancellationToken ct)
    {
        var request = new SaveChannelMappingsRequest(m.Rows.Where(r => !string.IsNullOrWhiteSpace(r.ExternalCode))
            .Select(r => new ChannelMappingItem(r.Kind, r.LocalId, r.RoomTypeId, r.ExternalCode!.Trim())).ToList());
        var result = await api.SaveChannelMappingsAsync(request, ct);
        if (ModelState.TryAddFormErrors(result))
        {
            m.Configured = true;
            return View(m);
        }
        this.Flash($"{request.Mappings.Count} mapping(s) saved.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Sync(CancellationToken ct)
    {
        var r = (await api.ChannelSyncAsync(ct)).Value;
        this.Flash($"Full sync queued: {r.Messages} message(s), {r.From:d MMM yyyy} to {r.To:d MMM yyyy}.");
        return RedirectToAction(nameof(Index));
    }
}
