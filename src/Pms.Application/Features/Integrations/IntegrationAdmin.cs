using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Security;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using D = Pms.Domain.Integrations;

namespace Pms.Application.Features.Integrations;

internal static class IntegrationMapping
{
    public static IntegrationConfigDto Dto(D.IntegrationConfig c) =>
        new(c.Id, c.Kind.Map<IntegrationKind>(), c.Adapter, c.Name, c.SettingsJson, c.IsActive, c.EncryptedCredentials is not null,
            c.CredentialsChangedAtUtc, c.EncryptedWebhookSecret is not null, $"/api/v1/webhooks/{c.Id}", c.LastTestedAtUtc, c.LastTestOk,
            c.LastTestMessage, c.Version);

    public static OutboxMessageRow Row(D.OutboxMessage m) =>
        new(m.Id, m.Kind.Map<IntegrationKind>(), m.MessageType, m.OrderingKey, m.Status.Map<OutboxStatus>(), m.Attempts, m.CreatedAtUtc,
            m.NextAttemptAtUtc, m.SentAtUtc, m.LastError, m.ExternalReference);

    public static InboxMessageRow Row(D.InboxMessage m) =>
        new(m.Id, m.Kind.Map<IntegrationKind>(), m.MessageType, m.ExternalId, m.Status.Map<InboxStatus>(), m.Attempts, m.ResultStatusCode,
            m.ReceivedAtUtc, m.ProcessedAtUtc, m.Error);

    public static IntegrationLogRow Row(D.IntegrationLog l) =>
        new(l.Id, l.Kind.Map<IntegrationKind>(), l.Direction.ToString(), l.Operation, l.Path, l.StatusCode, l.Success, l.DurationMs, l.Attempt,
            l.CreatedAtUtc, l.Error);

    public static InterfaceClientDto Dto(Domain.Identity.ApiClient c) =>
        new(c.Id, c.Name, (c.Kind ?? D.IntegrationKind.Pos).Map<IntegrationKind>(), c.KeyPrefix, c.RequireSignature, c.EncryptedSigningSecret is not null,
            c.SecretRotatedAtUtc, c.PreviousSecretValidUntilUtc, c.IsActive, c.CreatedAtUtc);

    public static string RoleFor(D.IntegrationKind kind) => SystemRoles.ForInterface(kind)
        ?? throw new DomainException($"{kind} has no inbound API.", "no_inbound_api");

    public static bool IsJsonObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return true;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

// ---------- Adapters and configs ----------

public sealed record GetIntegrationAdaptersQuery : IRequest<IReadOnlyList<IntegrationAdapterInfo>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class GetIntegrationAdaptersQueryHandler(IntegrationAdapters adapters) : IRequestHandler<GetIntegrationAdaptersQuery, IReadOnlyList<IntegrationAdapterInfo>>
{
    public Task<IReadOnlyList<IntegrationAdapterInfo>> Handle(GetIntegrationAdaptersQuery request, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<IntegrationAdapterInfo>>(adapters.All.OrderBy(a => a.Kind).ThenBy(a => a.Name)
            .Select(a => new IntegrationAdapterInfo(a.Kind.Map<IntegrationKind>(), a.Key, a.Name, a.Description, a.VendorNeutral)).ToList());
}

public sealed record GetIntegrationConfigsQuery : IRequest<IReadOnlyList<IntegrationConfigDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetIntegrationConfigsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetIntegrationConfigsQuery, IReadOnlyList<IntegrationConfigDto>>
{
    public async Task<IReadOnlyList<IntegrationConfigDto>> Handle(GetIntegrationConfigsQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var list = await db.IntegrationConfigs.AsNoTracking().OrderBy(c => c.Kind).ThenByDescending(c => c.IsActive).ThenBy(c => c.Name).ToListAsync(cancellationToken);
        return list.Select(IntegrationMapping.Dto).ToList();
    }
}

public sealed record GetIntegrationConfigQuery(Guid Id) : IRequest<IntegrationConfigDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetIntegrationConfigQueryHandler(IPmsDbContext db) : IRequestHandler<GetIntegrationConfigQuery, IntegrationConfigDto>
{
    public async Task<IntegrationConfigDto> Handle(GetIntegrationConfigQuery request, CancellationToken cancellationToken) =>
        IntegrationMapping.Dto(await db.IntegrationConfigs.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                               ?? throw new NotFoundException("Interface", request.Id));
}

public sealed record SaveIntegrationConfigCommand(Guid? Id, IntegrationConfigRequest Data) : IRequest<IntegrationConfigDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class SaveIntegrationConfigCommandValidator : AbstractValidator<SaveIntegrationConfigCommand>
{
    public SaveIntegrationConfigCommandValidator(IEnumerable<IIntegrationAdapter> all)
    {
        RuleFor(x => x.Data.Kind).IsInEnum().OverridePropertyName(nameof(IntegrationConfigRequest.Kind));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(100).OverridePropertyName(nameof(IntegrationConfigRequest.Name));
        RuleFor(x => x.Data.Adapter).NotEmpty().MaximumLength(40)
            .Must((x, a) => all.Any(ad => ad.Kind == x.Data.Kind.Map<D.IntegrationKind>() && string.Equals(ad.Key, a, StringComparison.OrdinalIgnoreCase)))
            .WithMessage("Choose an adapter available for this kind of interface.").OverridePropertyName(nameof(IntegrationConfigRequest.Adapter));
        RuleFor(x => x.Data.SettingsJson).Must(IntegrationMapping.IsJsonObject).WithMessage("Settings must be a JSON object.")
            .MaximumLength(D.IntegrationConfig.MaxSettingsLength).OverridePropertyName(nameof(IntegrationConfigRequest.SettingsJson));
        // Settings are not secret and are shown again: keep secrets in the credentials, and never card data anywhere.
        RuleFor(x => x.Data.SettingsJson).Must(s => !IntegrationSecurity.ContainsCardNumber(s))
            .WithMessage("Settings cannot contain card numbers.").OverridePropertyName(nameof(IntegrationConfigRequest.SettingsJson));
    }
}

internal sealed class SaveIntegrationConfigCommandHandler(IPmsDbContext db, ICurrentUser user, IntegrationSecrets secrets)
    : IRequestHandler<SaveIntegrationConfigCommand, IntegrationConfigDto>
{
    public async Task<IntegrationConfigDto> Handle(SaveIntegrationConfigCommand request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var d = request.Data;
        var kind = d.Kind.Map<D.IntegrationKind>();
        D.IntegrationConfig config;
        if (request.Id is { } id)
        {
            config = await db.IntegrationConfigs.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("Interface", id);
            if (d.Version is { } v && v != config.Version) throw new ConflictException("This interface was changed by someone else. Reload and try again.");
            if (config.Kind != kind) throw new DomainException("The kind of an interface cannot change; create a new one.");
            config.Update(d.Adapter, d.Name, d.SettingsJson ?? "{}");
        }
        else
        {
            config = new D.IntegrationConfig(propertyId, kind, d.Adapter, d.Name, d.SettingsJson ?? "{}");
            config.SetWebhookSecret(secrets.Encrypt(IntegrationSecurity.NewSecret(), config.Id));
            db.IntegrationConfigs.Add(config);
        }
        if (d.IsActive && !config.IsActive || d.IsActive && request.Id is null)
        {
            if (await db.IntegrationConfigs.AnyAsync(c => c.Kind == kind && c.IsActive && c.Id != config.Id, cancellationToken))
                throw new ConflictException($"Another {kind} interface is active. Deactivate it first.", "interface_already_active");
        }
        config.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return IntegrationMapping.Dto(config);
    }
}

public sealed record SetIntegrationCredentialsCommand(Guid Id, IntegrationCredentialsRequest Data) : IRequest<IntegrationConfigDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class SetIntegrationCredentialsCommandValidator : AbstractValidator<SetIntegrationCredentialsCommand>
{
    public SetIntegrationCredentialsCommandValidator()
    {
        RuleFor(x => x.Data.CredentialsJson).Must(IntegrationMapping.IsJsonObject).WithMessage("Credentials must be a JSON object, e.g. {\"apiKey\": \"...\"}.")
            .MaximumLength(4000).OverridePropertyName(nameof(IntegrationCredentialsRequest.CredentialsJson));
    }
}

internal sealed class SetIntegrationCredentialsCommandHandler(IPmsDbContext db, IntegrationSecrets secrets, IDateTimeProvider clock)
    : IRequestHandler<SetIntegrationCredentialsCommand, IntegrationConfigDto>
{
    public async Task<IntegrationConfigDto> Handle(SetIntegrationCredentialsCommand request, CancellationToken cancellationToken)
    {
        var config = await db.IntegrationConfigs.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Interface", request.Id);
        var json = request.Data.CredentialsJson;
        config.SetCredentials(string.IsNullOrWhiteSpace(json) || json.Trim() == "{}" ? null : secrets.Encrypt(json.Trim(), config.Id), clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return IntegrationMapping.Dto(config);
    }
}

/// <summary>Creates a new webhook secret for the vendor (shown once). Webhooks signed with the old one are refused from now on.</summary>
public sealed record RotateIntegrationWebhookSecretCommand(Guid Id) : IRequest<SecretResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class RotateIntegrationWebhookSecretCommandHandler(IPmsDbContext db, IntegrationSecrets secrets)
    : IRequestHandler<RotateIntegrationWebhookSecretCommand, SecretResponse>
{
    public async Task<SecretResponse> Handle(RotateIntegrationWebhookSecretCommand request, CancellationToken cancellationToken)
    {
        var config = await db.IntegrationConfigs.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Interface", request.Id);
        var secret = IntegrationSecurity.NewSecret();
        config.SetWebhookSecret(secrets.Encrypt(secret, config.Id));
        await db.SaveChangesAsync(cancellationToken);
        return new SecretResponse(secret);
    }
}

public sealed record TestIntegrationCommand(Guid Id) : IRequest<IntegrationTestResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class TestIntegrationCommandHandler(IPmsDbContext db, IntegrationConfigs configs, IntegrationAdapters adapters, IDateTimeProvider clock,
    IIntegrationLogSink logs, ICurrentUser user) : IRequestHandler<TestIntegrationCommand, IntegrationTestResponse>
{
    public async Task<IntegrationTestResponse> Handle(TestIntegrationCommand request, CancellationToken cancellationToken)
    {
        var config = await db.IntegrationConfigs.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Interface", request.Id);
        var adapter = adapters.Require<IIntegrationAdapter>(config);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        AdapterCall call;
        try
        {
            call = await adapter.PingAsync(configs.Context(config), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            call = AdapterCall.Fail(ex.Message, false);
        }
        var message = call.Success ? "Connected." : call.Error ?? $"HTTP {call.StatusCode}";
        config.RecordTest(call.Success, message, clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await logs.WriteAsync(new D.IntegrationLog(config.PropertyId, config.Id, config.Kind, D.IntegrationDirection.Outbound, "test", call.Path,
            call.StatusCode, call.Success, watch.ElapsedMilliseconds, 1, IntegrationSecurity.Redact(call.RequestBody),
            IntegrationSecurity.Redact(call.ResponseBody), call.Error, null, null, user.CorrelationId, clock.UtcNow), cancellationToken);
        return new IntegrationTestResponse(call.Success, message);
    }
}

// ---------- Interface API clients ----------

public sealed record GetInterfaceClientsQuery : IRequest<IReadOnlyList<InterfaceClientDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class GetInterfaceClientsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetInterfaceClientsQuery, IReadOnlyList<InterfaceClientDto>>
{
    public async Task<IReadOnlyList<InterfaceClientDto>> Handle(GetInterfaceClientsQuery request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var list = await db.ApiClients.AsNoTracking().Where(c => c.Kind != null && c.PropertyId == propertyId)
            .OrderByDescending(c => c.IsActive).ThenBy(c => c.Name).ToListAsync(cancellationToken);
        return list.Select(IntegrationMapping.Dto).ToList();
    }
}

public sealed record CreateInterfaceClientCommand(CreateInterfaceClientRequest Data) : IRequest<InterfaceClientCreated>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class CreateInterfaceClientCommandValidator : AbstractValidator<CreateInterfaceClientCommand>
{
    public CreateInterfaceClientCommandValidator()
    {
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(CreateInterfaceClientRequest.Name));
        RuleFor(x => x.Data.Kind).IsInEnum().Must(k => k is not IntegrationKind.Accounting)
            .WithMessage("Accounting has no inbound API.").OverridePropertyName(nameof(CreateInterfaceClientRequest.Kind));
    }
}

/// <summary>API keys look like "pms_{prefix}_{secret}" (as Phase 0's ApiKeyService); only the prefix and SHA-256 hash are kept.</summary>
internal sealed class CreateInterfaceClientCommandHandler(IPmsDbContext db, ICurrentUser user, IntegrationSecrets secrets, IDateTimeProvider clock)
    : IRequestHandler<CreateInterfaceClientCommand, InterfaceClientCreated>
{
    public async Task<InterfaceClientCreated> Handle(CreateInterfaceClientCommand request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var kind = request.Data.Kind.Map<D.IntegrationKind>();
        var roleName = IntegrationMapping.RoleFor(kind);
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Name == roleName, cancellationToken)
                   ?? throw new DomainException($"The role '{roleName}' is missing; restart the API so the seeder creates it.");

        var prefix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var key = $"pms_{prefix}_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var client = new Domain.Identity.ApiClient(request.Data.Name.Trim(), prefix, hash, role.Id, propertyId);
        string? secret = null;
        // Approved default 2: POS, channel manager and concierge sign every request; the booking engine's key is publishable.
        var requireSignature = request.Data.RequireSignature;
        if (requireSignature || kind != D.IntegrationKind.Ibe)
        {
            secret = IntegrationSecurity.NewSecret();
            client.RotateSecret(secrets.Encrypt(secret, client.Id), clock.UtcNow);
        }
        client.MakeInterface(kind, propertyId, requireSignature);
        db.ApiClients.Add(client);
        await db.SaveChangesAsync(cancellationToken);
        return new InterfaceClientCreated(client.Id, key, secret);
    }
}

public sealed record RotateInterfaceClientSecretCommand(Guid Id) : IRequest<SecretResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class RotateInterfaceClientSecretCommandHandler(IPmsDbContext db, ICurrentUser user, IntegrationSecrets secrets, IDateTimeProvider clock)
    : IRequestHandler<RotateInterfaceClientSecretCommand, SecretResponse>
{
    public async Task<SecretResponse> Handle(RotateInterfaceClientSecretCommand request, CancellationToken cancellationToken)
    {
        var client = await InterfaceClients.LoadAsync(db, user, request.Id, cancellationToken);
        var secret = IntegrationSecurity.NewSecret();
        client.RotateSecret(secrets.Encrypt(secret, client.Id), clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return new SecretResponse(secret);
    }
}

public sealed record SetInterfaceClientSignatureCommand(Guid Id, bool RequireSignature) : IRequest<InterfaceClientDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class SetInterfaceClientSignatureCommandHandler(IPmsDbContext db, ICurrentUser user, IPermissionService permissions)
    : IRequestHandler<SetInterfaceClientSignatureCommand, InterfaceClientDto>
{
    public async Task<InterfaceClientDto> Handle(SetInterfaceClientSignatureCommand request, CancellationToken cancellationToken)
    {
        var client = await InterfaceClients.LoadAsync(db, user, request.Id, cancellationToken);
        client.SetRequireSignature(request.RequireSignature);
        await db.SaveChangesAsync(cancellationToken);
        permissions.Invalidate(client.Id);
        return IntegrationMapping.Dto(client);
    }
}

public sealed record DeactivateInterfaceClientCommand(Guid Id) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class DeactivateInterfaceClientCommandHandler(IPmsDbContext db, ICurrentUser user, IPermissionService permissions)
    : IRequestHandler<DeactivateInterfaceClientCommand, Unit>
{
    public async Task<Unit> Handle(DeactivateInterfaceClientCommand request, CancellationToken cancellationToken)
    {
        var client = await InterfaceClients.LoadAsync(db, user, request.Id, cancellationToken);
        client.Deactivate();
        await db.SaveChangesAsync(cancellationToken);
        permissions.Invalidate(client.Id);
        return Unit.Value;
    }
}

internal static class InterfaceClients
{
    public static async Task<Domain.Identity.ApiClient> LoadAsync(IPmsDbContext db, ICurrentUser user, Guid id, CancellationToken ct)
    {
        var propertyId = user.RequireProperty();
        return await db.ApiClients.SingleOrDefaultAsync(c => c.Id == id && c.Kind != null && c.PropertyId == propertyId, ct)
               ?? throw new NotFoundException("Interface client", id);
    }
}

// ---------- Monitor: outbox, inbox, logs, alerts ----------

public sealed record GetIntegrationSummaryQuery : IRequest<IntegrationSummary>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetIntegrationSummaryQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetIntegrationSummaryQuery, IntegrationSummary>
{
    public async Task<IntegrationSummary> Handle(GetIntegrationSummaryQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var outbox = db.OutboxMessages.AsNoTracking().Where(m => m.PropertyId == p);
        var configs = await db.IntegrationConfigs.AsNoTracking().OrderBy(c => c.Kind).ToListAsync(cancellationToken);
        return new IntegrationSummary(
            await outbox.CountAsync(m => m.Status == D.OutboxStatus.Pending || m.Status == D.OutboxStatus.Sending, cancellationToken),
            await outbox.CountAsync(m => m.Status == D.OutboxStatus.Failed, cancellationToken),
            await outbox.CountAsync(m => m.Status == D.OutboxStatus.DeadLetter, cancellationToken),
            await db.InboxMessages.AsNoTracking().CountAsync(m => m.PropertyId == p && m.Status == D.InboxStatus.Failed, cancellationToken),
            await db.IntegrationAlerts.AsNoTracking().CountAsync(a => a.AcknowledgedAtUtc == null, cancellationToken),
            configs.Select(IntegrationMapping.Dto).ToList());
    }
}

public sealed record GetOutboxMessagesQuery : PagedQuery, IRequest<PagedResponse<OutboxMessageRow>>, IRequirePermission
{
    public OutboxStatus? Status { get; init; }
    public IntegrationKind? Kind { get; init; }
    public string RequiredPermission => Permissions.Interfaces.Monitor;

    internal static readonly SortMap<D.OutboxMessage> Sort = new("created",
        SortMap<D.OutboxMessage>.Key("created", m => m.CreatedAtUtc).Then(m => m.Id),
        SortMap<D.OutboxMessage>.Key("type", m => m.MessageType),
        SortMap<D.OutboxMessage>.Key("status", m => m.Status),
        SortMap<D.OutboxMessage>.Key("attempts", m => m.Attempts),
        SortMap<D.OutboxMessage>.Key("next", m => m.NextAttemptAtUtc));
}

internal sealed class GetOutboxMessagesQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetOutboxMessagesQuery, PagedResponse<OutboxMessageRow>>
{
    public async Task<PagedResponse<OutboxMessageRow>> Handle(GetOutboxMessagesQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var q = db.OutboxMessages.AsNoTracking().Where(m => m.PropertyId == p);
        if (request.Status is { } s) { var st = s.Map<D.OutboxStatus>(); q = q.Where(m => m.Status == st); }
        if (request.Kind is { } k) { var kind = k.Map<D.IntegrationKind>(); q = q.Where(m => m.Kind == kind); }
        if (request.Term is { } t) q = q.Where(m => m.MessageType.Contains(t) || m.OrderingKey.Contains(t) || (m.LastError != null && m.LastError.Contains(t)));
        var page = await GetOutboxMessagesQuery.Sort.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return page.Map(IntegrationMapping.Row);
    }
}

public sealed record GetOutboxMessageQuery(Guid Id) : IRequest<OutboxMessageDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetOutboxMessageQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetOutboxMessageQuery, OutboxMessageDetail>
{
    public async Task<OutboxMessageDetail> Handle(GetOutboxMessageQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var m = await db.OutboxMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id && x.PropertyId == p, cancellationToken)
                ?? throw new NotFoundException("Message", request.Id);
        var calls = await db.IntegrationLogs.AsNoTracking().Where(l => l.OutboxId == m.Id).OrderByDescending(l => l.Id).Take(50).ToListAsync(cancellationToken);
        return new OutboxMessageDetail(IntegrationMapping.Row(m), IntegrationSecurity.Redact(m.PayloadJson), m.HandledReason,
            calls.Select(IntegrationMapping.Row).ToList());
    }
}

public sealed record RetryOutboxMessageCommand(Guid Id, string Reason) : IRequest<OutboxMessageRow>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

public sealed record DiscardOutboxMessageCommand(Guid Id, string Reason) : IRequest<OutboxMessageRow>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class OutboxActionValidators : AbstractValidator<RetryOutboxMessageCommand>
{
    public OutboxActionValidators() => RuleFor(x => x.Reason).NotEmpty().WithMessage("A reason is required.").MaximumLength(500);
}

internal sealed class DiscardOutboxMessageValidator : AbstractValidator<DiscardOutboxMessageCommand>
{
    public DiscardOutboxMessageValidator() => RuleFor(x => x.Reason).NotEmpty().WithMessage("A reason is required.").MaximumLength(500);
}

/// <summary>A manual retry sends the message at once (and, if it fails again, it goes back to the normal backoff).</summary>
internal sealed class OutboxActionHandlers(IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, OutboxDispatcher dispatcher)
    : IRequestHandler<RetryOutboxMessageCommand, OutboxMessageRow>, IRequestHandler<DiscardOutboxMessageCommand, OutboxMessageRow>
{
    public async Task<OutboxMessageRow> Handle(RetryOutboxMessageCommand request, CancellationToken cancellationToken)
    {
        var m = await LoadAsync(request.Id, cancellationToken);
        m.Retry(user.ActorId ?? Guid.Empty, request.Reason, clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        var config = await db.IntegrationConfigs.SingleOrDefaultAsync(c => c.Id == m.ConfigId, cancellationToken);
        await dispatcher.SendAsync(m, config, cancellationToken);
        return IntegrationMapping.Row(m);
    }

    public async Task<OutboxMessageRow> Handle(DiscardOutboxMessageCommand request, CancellationToken cancellationToken)
    {
        var m = await LoadAsync(request.Id, cancellationToken);
        m.Discard(user.ActorId ?? Guid.Empty, request.Reason);
        await db.SaveChangesAsync(cancellationToken);
        return IntegrationMapping.Row(m);
    }

    private async Task<D.OutboxMessage> LoadAsync(Guid id, CancellationToken ct)
    {
        var p = user.RequireProperty();
        return await db.OutboxMessages.SingleOrDefaultAsync(x => x.Id == id && x.PropertyId == p, ct) ?? throw new NotFoundException("Message", id);
    }
}

public sealed record GetInboxMessagesQuery : PagedQuery, IRequest<PagedResponse<InboxMessageRow>>, IRequirePermission
{
    public InboxStatus? Status { get; init; }
    public IntegrationKind? Kind { get; init; }
    public string RequiredPermission => Permissions.Interfaces.Monitor;

    internal static readonly SortMap<D.InboxMessage> Sort = new("received",
        SortMap<D.InboxMessage>.Key("received", m => m.ReceivedAtUtc).Then(m => m.Id),
        SortMap<D.InboxMessage>.Key("type", m => m.MessageType),
        SortMap<D.InboxMessage>.Key("status", m => m.Status));
}

internal sealed class GetInboxMessagesQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetInboxMessagesQuery, PagedResponse<InboxMessageRow>>
{
    public async Task<PagedResponse<InboxMessageRow>> Handle(GetInboxMessagesQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var q = db.InboxMessages.AsNoTracking().Where(m => m.PropertyId == p);
        if (request.Status is { } s) { var st = s.Map<D.InboxStatus>(); q = q.Where(m => m.Status == st); }
        if (request.Kind is { } k) { var kind = k.Map<D.IntegrationKind>(); q = q.Where(m => m.Kind == kind); }
        if (request.Term is { } t) q = q.Where(m => m.ExternalId.Contains(t) || m.MessageType.Contains(t) || (m.Error != null && m.Error.Contains(t)));
        var page = await GetInboxMessagesQuery.Sort.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return page.Map(IntegrationMapping.Row);
    }
}

public sealed record GetInboxMessageQuery(Guid Id) : IRequest<InboxMessageDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetInboxMessageQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetInboxMessageQuery, InboxMessageDetail>
{
    public async Task<InboxMessageDetail> Handle(GetInboxMessageQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var m = await db.InboxMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id && x.PropertyId == p, cancellationToken)
                ?? throw new NotFoundException("Message", request.Id);
        var calls = await db.IntegrationLogs.AsNoTracking().Where(l => l.InboxId == m.Id).OrderByDescending(l => l.Id).Take(50).ToListAsync(cancellationToken);
        return new InboxMessageDetail(IntegrationMapping.Row(m), m.PayloadJson, m.ResultJson, calls.Select(IntegrationMapping.Row).ToList());
    }
}

/// <summary>Runs a stored inbound message of one type again (after fixing what made it fail).</summary>
public interface IInboxReplayer
{
    bool Handles(string messageType);
    Task ReplayAsync(D.InboxMessage row, string payloadJson, CancellationToken cancellationToken);
}

public sealed record ReprocessInboxMessageCommand(Guid Id) : IRequest<InboxMessageRow>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

public sealed record IgnoreInboxMessageCommand(Guid Id, string Reason) : IRequest<InboxMessageRow>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class IgnoreInboxMessageValidator : AbstractValidator<IgnoreInboxMessageCommand>
{
    public IgnoreInboxMessageValidator() => RuleFor(x => x.Reason).NotEmpty().WithMessage("A reason is required.").MaximumLength(500);
}

internal sealed class InboxActionHandlers(IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, InboxGate gate, IEnumerable<IInboxReplayer> replayers)
    : IRequestHandler<ReprocessInboxMessageCommand, InboxMessageRow>, IRequestHandler<IgnoreInboxMessageCommand, InboxMessageRow>
{
    public async Task<InboxMessageRow> Handle(ReprocessInboxMessageCommand request, CancellationToken cancellationToken)
    {
        var row = await LoadAsync(request.Id, cancellationToken);
        row.Reprocessing(user.ActorId ?? Guid.Empty);
        var replayer = replayers.FirstOrDefault(r => r.Handles(row.MessageType))
                       ?? throw new DomainException($"Messages of type {row.MessageType} cannot be processed again here; ask the sender to resend it.");
        var payload = gate.Payload(row) ?? throw new DomainException("The original message was not kept; ask the sender to resend it.");
        try
        {
            await replayer.ReplayAsync(row, payload, cancellationToken);
        }
        catch (Exception ex) when (InboxGate.Status(ex) is not null)
        {
            // Recorded on the inbox row by the gate; the row is returned with its new error.
        }
        db.ClearChanges();
        return IntegrationMapping.Row(await db.InboxMessages.AsNoTracking().SingleAsync(m => m.Id == row.Id, cancellationToken));
    }

    public async Task<InboxMessageRow> Handle(IgnoreInboxMessageCommand request, CancellationToken cancellationToken)
    {
        var row = await LoadAsync(request.Id, cancellationToken);
        row.MarkIgnored(user.ActorId ?? Guid.Empty, request.Reason, clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return IntegrationMapping.Row(row);
    }

    private async Task<D.InboxMessage> LoadAsync(Guid id, CancellationToken ct)
    {
        var p = user.RequireProperty();
        return await db.InboxMessages.SingleOrDefaultAsync(x => x.Id == id && x.PropertyId == p, ct) ?? throw new NotFoundException("Message", id);
    }
}

public sealed record GetIntegrationLogsQuery : PagedQuery, IRequest<PagedResponse<IntegrationLogRow>>, IRequirePermission
{
    public IntegrationKind? Kind { get; init; }
    public bool? Success { get; init; }
    public string RequiredPermission => Permissions.Interfaces.Monitor;

    internal static readonly SortMap<D.IntegrationLog> Sort = new("created",
        SortMap<D.IntegrationLog>.Key("created", l => l.CreatedAtUtc).Then(l => l.Id),
        SortMap<D.IntegrationLog>.Key("operation", l => l.Operation),
        SortMap<D.IntegrationLog>.Key("duration", l => l.DurationMs));
}

internal sealed class GetIntegrationLogsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetIntegrationLogsQuery, PagedResponse<IntegrationLogRow>>
{
    public async Task<PagedResponse<IntegrationLogRow>> Handle(GetIntegrationLogsQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var q = db.IntegrationLogs.AsNoTracking().Where(l => l.PropertyId == p);
        if (request.Kind is { } k) { var kind = k.Map<D.IntegrationKind>(); q = q.Where(l => l.Kind == kind); }
        if (request.Success is { } ok) q = q.Where(l => l.Success == ok);
        if (request.Term is { } t) q = q.Where(l => l.Operation.Contains(t) || (l.Error != null && l.Error.Contains(t)));
        var page = await GetIntegrationLogsQuery.Sort.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return page.Map(IntegrationMapping.Row);
    }
}

public sealed record GetIntegrationLogQuery(long Id) : IRequest<IntegrationLogDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetIntegrationLogQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetIntegrationLogQuery, IntegrationLogDetail>
{
    public async Task<IntegrationLogDetail> Handle(GetIntegrationLogQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var l = await db.IntegrationLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id && x.PropertyId == p, cancellationToken)
                ?? throw new NotFoundException("Log entry", request.Id);
        return new IntegrationLogDetail(IntegrationMapping.Row(l), l.RequestBody, l.ResponseBody, l.CorrelationId);
    }
}

public sealed record GetIntegrationAlertsQuery(bool IncludeAcknowledged) : IRequest<IReadOnlyList<IntegrationAlertRow>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetIntegrationAlertsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetIntegrationAlertsQuery, IReadOnlyList<IntegrationAlertRow>>
{
    public async Task<IReadOnlyList<IntegrationAlertRow>> Handle(GetIntegrationAlertsQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var q = db.IntegrationAlerts.AsNoTracking();
        if (!request.IncludeAcknowledged) q = q.Where(a => a.AcknowledgedAtUtc == null);
        var list = await q.OrderByDescending(a => a.CreatedAtUtc).Take(200).ToListAsync(cancellationToken);
        return list.Select(a => new IntegrationAlertRow(a.Id, a.Kind.Map<IntegrationKind>(), a.Severity.Map<AlertSeverity>(), a.Code, a.Message, a.Reference,
            a.ReservationId, a.CreatedAtUtc, a.AcknowledgedAtUtc)).ToList();
    }
}

public sealed record AcknowledgeIntegrationAlertCommand(Guid Id) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class AcknowledgeIntegrationAlertCommandHandler(IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock)
    : IRequestHandler<AcknowledgeIntegrationAlertCommand, Unit>
{
    public async Task<Unit> Handle(AcknowledgeIntegrationAlertCommand request, CancellationToken cancellationToken)
    {
        var alert = await db.IntegrationAlerts.SingleOrDefaultAsync(a => a.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Alert", request.Id);
        alert.Acknowledge(user.ActorId ?? Guid.Empty, clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------- Jobs ----------

/// <summary>The interface jobs (run per property by the Infrastructure job runner as the System actor, with the property selected).</summary>
public sealed class IntegrationJobs(IServiceProvider services)
{
    public Task<int> DispatchOutboxAsync(Guid propertyId, CancellationToken ct) =>
        services.GetRequiredService<OutboxDispatcher>().DispatchAsync(propertyId, ct);

    public Task<int> ExportAccountingAsync(Guid propertyId, CancellationToken ct) =>
        services.GetRequiredService<AccountingJobs>().ExportClosedDatesAsync(propertyId, ct);

    public Task<int> ChannelFullSyncAsync(Guid propertyId, CancellationToken ct) =>
        services.GetRequiredService<ChannelJobs>().FullSyncAsync(propertyId, ct);

    /// <summary>Call logs older than 90 days are removed (technical records; approved default 13).</summary>
    public Task<int> PurgeLogsAsync(Guid propertyId, CancellationToken ct)
    {
        var db = services.GetRequiredService<IPmsDbContext>();
        var cutoff = services.GetRequiredService<IDateTimeProvider>().UtcNow.AddDays(-D.IntegrationLog.RetentionDays);
        return db.IntegrationLogs.Where(l => l.PropertyId == propertyId && l.CreatedAtUtc < cutoff).ExecuteDeleteAsync(ct);
    }
}
