using System.Diagnostics;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Reservations;
using Pms.Domain.Common;
using D = Pms.Domain.Integrations;

namespace Pms.Application.Features.Integrations;

/// <summary>An incoming message as the inbox sees it. <see cref="Source"/> scopes the id (the API client or config id).</summary>
public sealed record InboundMessage(D.IntegrationKind Kind, string Source, Guid? ConfigId, Guid? ApiClientId, string ExternalId, string MessageType,
    object Body);

/// <summary>
/// Idempotent processing of incoming messages (plan section 2.4). The inbox row is inserted first in the same transaction as the work:
/// a parallel duplicate waits on the unique index and then finds the stored result; a replay of a processed message returns that result
/// without running the work; the same id with a different body is refused (409). A failed message is stored as Failed (after the
/// rollback) and runs again when the sender retries it or someone reprocesses it.
/// </summary>
public sealed class InboxGate(IPmsDbContext db, ITransactionRunner tx, IDateTimeProvider clock, ICurrentUser currentUser, IIntegrationLogSink logs,
    IntegrationSecrets secrets)
{
    private D.InboxMessage NewRow(Guid propertyId, InboundMessage message, string hash, string redacted, string body)
    {
        var row = new D.InboxMessage(propertyId, message.ConfigId, message.ApiClientId, message.Kind, message.Source, message.ExternalId,
            message.MessageType, hash, redacted, clock.UtcNow);
        row.SetEncryptedPayload(secrets.Encrypt(body, row.Id));
        return row;
    }

    /// <summary>The original body of a stored message (for reprocessing).</summary>
    public string? Payload(D.InboxMessage row) => row.EncryptedPayload is { } e ? secrets.Decrypt(e, row.Id) : null;

    public async Task<T> RunAsync<T>(InboundMessage message, Func<D.InboxMessage, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var propertyId = currentUser.RequireProperty();
        var body = IntegrationJson.Serialize(message.Body);
        var hash = IntegrationSecurity.Sha256Hex(body);
        var redacted = IntegrationSecurity.Redact(body);
        var watch = Stopwatch.StartNew();

        if (await StoredAsync<T>(message, hash, ct) is { } stored)
        {
            await LogAsync(propertyId, message, stored.Row, 200, true, watch, redacted, "Replay: stored result returned.", ct);
            return stored.Result;
        }

        try
        {
            var result = await tx.RunAsync(async c =>
            {
                var row = await db.InboxMessages.SingleOrDefaultAsync(m => m.Source == message.Source && m.ExternalId == message.ExternalId, c);
                if (row is null)
                {
                    row = NewRow(propertyId, message, hash, redacted, body);
                    db.InboxMessages.Add(row);
                    await db.SaveChangesAsync(c); // a parallel duplicate blocks here until this transaction ends
                }
                else if (row.BodyHash != hash)
                {
                    throw ReusedId();
                }
                var value = await work(row, c);
                row.MarkProcessed(200, IntegrationJson.Serialize(value), clock.UtcNow);
                await db.SaveChangesAsync(c);
                return (Value: value, Row: row);
            }, ct);
            await LogAsync(propertyId, message, result.Row, 200, true, watch, redacted, null, ct);
            return result.Value;
        }
        catch (DbUpdateException)
        {
            // The parallel duplicate committed first: answer with its result.
            db.ClearChanges();
            if (await StoredAsync<T>(message, hash, ct) is { } winner) return winner.Result;
            throw new ConflictException("The same message is being processed; try again shortly.", "message_in_progress");
        }
        catch (Exception ex) when (Status(ex) is { } status)
        {
            var row = await RecordFailureAsync(propertyId, message, hash, redacted, body, status, ex.Message, ct);
            await LogAsync(propertyId, message, row, status, false, watch, redacted, ex.Message, ct);
            throw;
        }
    }

    private async Task<(T Result, D.InboxMessage Row)?> StoredAsync<T>(InboundMessage message, string hash, CancellationToken ct)
    {
        var row = await db.InboxMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Source == message.Source && m.ExternalId == message.ExternalId, ct);
        if (row is null) return null;
        if (row.BodyHash != hash) throw ReusedId();
        if (row.Status != D.InboxStatus.Processed || row.ResultJson is null) return null;
        return (IntegrationJson.Deserialize<T>(row.ResultJson)!, row);
    }

    private async Task<D.InboxMessage?> RecordFailureAsync(Guid propertyId, InboundMessage message, string hash, string redacted, string body, int status,
        string error, CancellationToken ct)
    {
        try
        {
            db.ClearChanges();
            var row = await db.InboxMessages.SingleOrDefaultAsync(m => m.Source == message.Source && m.ExternalId == message.ExternalId, ct);
            if (row is null)
            {
                row = NewRow(propertyId, message, hash, redacted, body);
                db.InboxMessages.Add(row);
            }
            else if (row.BodyHash != hash || row.Status == D.InboxStatus.Processed)
            {
                return row;
            }
            row.MarkFailed(status, error, null, clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return row;
        }
        catch (DbUpdateException)
        {
            db.ClearChanges();
            return null;
        }
    }

    private static ConflictException ReusedId() =>
        new("This message id was already used for a different message.", IntegrationErrorCodes.MessageIdReused);

    /// <summary>The HTTP status an expected failure maps to (as GlobalExceptionHandler does); null for unexpected errors (rethrown as 500).</summary>
    public static int? Status(Exception ex) => ex switch
    {
        ValidationException => 400,
        ForbiddenAccessException => 403,
        NotFoundException => 404,
        ConflictException => 409,
        DomainException => 422,
        _ => null,
    };

    private Task LogAsync(Guid propertyId, InboundMessage message, D.InboxMessage? row, int status, bool success, Stopwatch watch, string body,
        string? error, CancellationToken ct) =>
        logs.WriteAsync(new D.IntegrationLog(propertyId, message.ConfigId, message.Kind, D.IntegrationDirection.Inbound, message.MessageType, null,
            status, success, watch.ElapsedMilliseconds, row?.Attempts ?? 1, body, null, error, null, row?.Id, currentUser.CorrelationId, clock.UtcNow), ct);
}

/// <summary>Builds the payload of an outbox message just before it is sent (e.g. the accounting journal). Optional per message type.</summary>
public interface IOutboxPayloadPreparer
{
    bool Handles(string messageType);
    Task<string> PrepareAsync(D.OutboxMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Sends due outbox messages for one property (job <c>integration-outbox</c>). Per ordering key only the oldest open message is sent, so an
/// older value never overtakes a newer one; failures wait with backoff; after the last attempt (or a permanent error) the message is a
/// dead letter, shown in the monitor for a manual retry.
/// </summary>
public sealed class OutboxDispatcher(IPmsDbContext db, IDateTimeProvider clock, IntegrationAdapters adapters, IntegrationSecrets secrets,
    IIntegrationLogSink logs, IEnumerable<IOutboxPayloadPreparer> preparers)
{
    public const int Batch = 100;
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(5);

    public async Task<int> DispatchAsync(Guid propertyId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var open = await db.OutboxMessages
            .Where(m => m.PropertyId == propertyId && (m.Status == D.OutboxStatus.Pending || m.Status == D.OutboxStatus.Failed || m.Status == D.OutboxStatus.Sending))
            .OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id).Take(1000).ToListAsync(ct);
        if (open.Count == 0) return 0;

        foreach (var stuck in open.Where(m => m.Status == D.OutboxStatus.Sending && m.LastAttemptAtUtc < now - StuckAfter))
            stuck.RecoverStuck(now);
        await db.SaveChangesAsync(ct);

        var due = open.GroupBy(m => (m.ConfigId, m.OrderingKey)).Select(g => g.First())
            .Where(m => m.Status != D.OutboxStatus.Sending && m.NextAttemptAtUtc <= now).Take(Batch).ToList();
        var configs = await db.IntegrationConfigs.Where(c => c.PropertyId == propertyId).ToDictionaryAsync(c => c.Id, ct);

        var sent = 0;
        foreach (var message in due)
            if (await SendAsync(message, configs.GetValueOrDefault(message.ConfigId), ct)) sent++;
        return sent;
    }

    /// <summary>Sends one message now (also used by the monitor's retry). Returns true when it was delivered.</summary>
    public async Task<bool> SendAsync(D.OutboxMessage message, D.IntegrationConfig? config, CancellationToken ct)
    {
        var now = clock.UtcNow;
        message.MarkSending(now);
        await db.SaveChangesAsync(ct);

        var watch = Stopwatch.StartNew();
        AdapterCall call;
        if (config is null || !config.IsActive)
        {
            call = AdapterCall.Fail("The interface is not active.", permanent: true);
        }
        else if (adapters.Find(config.Kind, config.Adapter) is not IOutboundAdapter adapter)
        {
            call = AdapterCall.Fail($"The adapter '{config.Adapter}' cannot send messages.", permanent: true);
        }
        else
        {
            try
            {
                var payload = preparers.FirstOrDefault(p => p.Handles(message.MessageType)) is { } preparer
                    ? await preparer.PrepareAsync(message, ct)
                    : message.PayloadJson;
                call = await adapter.SendAsync(new IntegrationConfigs(db, secrets).Context(config), new OutboxEnvelope(message.Id, message.MessageType, payload), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                call = AdapterCall.Fail(ex is DomainException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}", permanent: ex is DomainException);
            }
        }

        now = clock.UtcNow;
        if (call.Success) message.MarkSent(call.ExternalReference, now);
        else message.MarkFailed(call.Error ?? $"HTTP {call.StatusCode}", call.Permanent, call.RetryAfter, now);
        if (message.Status == D.OutboxStatus.DeadLetter)
            IntegrationAlerts.Raise(db, message.PropertyId, message.Kind, D.AlertSeverity.Warning, "dead_letter",
                $"A {message.MessageType} message could not be delivered after {message.Attempts} attempt(s): {message.LastError}", message.Id.ToString());
        await db.SaveChangesAsync(ct);

        await logs.WriteAsync(new D.IntegrationLog(message.PropertyId, message.ConfigId, message.Kind, D.IntegrationDirection.Outbound,
            message.MessageType, call.Path, call.StatusCode, call.Success, watch.ElapsedMilliseconds, message.Attempts,
            IntegrationSecurity.Redact(call.RequestBody), IntegrationSecurity.Redact(call.ResponseBody), call.Error, message.Id, null,
            message.CorrelationId, now), ct);
        return call.Success;
    }
}
