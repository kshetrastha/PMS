using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pms.Application.Common.Exceptions;
using Pms.Domain.Common;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

[Collection(PmsCollection.Name)]
public sealed class AuditAndIntegrityTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Updating_an_entity_writes_an_audit_row_with_old_and_new_values()
    {
        var created = await app.CreateUserAsync("FrontOffice");
        var actor = new TestCurrentUser { PropertyId = app.MainPropertyId, CorrelationId = "corr-123", IpAddress = "192.0.2.10" };

        await using (var db = app.CreateAppContext(actor))
        {
            var user = await db.Users.SingleAsync(u => u.Id == created.Id, Ct);
            user.UpdateProfile("new@example.com", "Renamed User");
            await db.SaveChangesAsync(Ct);

            user.UpdatedBy.ShouldBe(actor.ActorId);
            user.UpdatedAtUtc.ShouldNotBeNull();
        }

        await using var read = app.CreateAppContext(actor);
        var audit = await read.AuditLogs.AsNoTracking()
            .Where(a => a.EntityName == "User" && a.EntityId == created.Id.ToString() && a.Action == AuditAction.Update)
            .SingleAsync(Ct);

        audit.UserId.ShouldBe(actor.ActorId);
        audit.ActorType.ShouldBe(ActorType.User);
        audit.CorrelationId.ShouldBe("corr-123");
        audit.IpAddress.ShouldBe("192.0.2.10");
        audit.PropertyId.ShouldBe(app.MainPropertyId);

        var oldValues = JsonDocument.Parse(audit.OldValues!).RootElement;
        var newValues = JsonDocument.Parse(audit.NewValues!).RootElement;
        oldValues.GetProperty("Email").GetString().ShouldBe("user@example.com");
        newValues.GetProperty("Email").GetString().ShouldBe("new@example.com");
        newValues.GetProperty("DisplayName").GetString().ShouldBe("Renamed User");
        newValues.TryGetProperty("PasswordHash", out _).ShouldBeFalse();
        newValues.TryGetProperty("SecurityStamp", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Creating_and_deactivating_are_audited_and_secrets_never_logged()
    {
        var created = await app.CreateUserAsync("Accounting");
        var actor = new TestCurrentUser();

        await using (var db = app.CreateAppContext(actor))
        {
            var user = await db.Users.SingleAsync(u => u.Id == created.Id, Ct);
            user.Deactivate();
            await db.SaveChangesAsync(Ct);
            user.DeactivatedAtUtc.ShouldNotBeNull();
            user.DeactivatedBy.ShouldBe(actor.ActorId);
        }

        await using var read = app.CreateAppContext(actor);
        var rows = await read.AuditLogs.AsNoTracking().Where(a => a.EntityId == created.Id.ToString()).ToListAsync(Ct);
        rows.ShouldContain(a => a.Action == AuditAction.Create && a.ActorType == ActorType.System);
        rows.ShouldContain(a => a.Action == AuditAction.StatusChange && a.UserId == actor.ActorId);
        rows.ShouldAllBe(a => (a.NewValues ?? "").Contains("PasswordHash") == false);
    }

    [Fact]
    public async Task Audit_log_is_insert_only_in_the_database()
    {
        await using var db = app.CreateAppContext(new TestCurrentUser());

        var update = await Should.ThrowAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE audit_logs SET entity_name = 'tampered'"));
        update.MessageText.ShouldContain("insert-only");

        var delete = await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM audit_logs"));
        delete.MessageText.ShouldContain("insert-only");

        await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("TRUNCATE audit_logs"));
    }

    [Fact]
    public async Task Audit_log_rows_cannot_be_changed_through_EF()
    {
        await using var db = app.CreateAppContext(new TestCurrentUser());
        var row = await db.AuditLogs.FirstAsync(Ct);
        db.AuditLogs.Remove(row);
        await Should.ThrowAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Entities_cannot_be_hard_deleted()
    {
        await using var db = app.CreateAppContext(new TestCurrentUser());
        var property = await db.Properties.SingleAsync(p => p.Id == app.OtherPropertyId, Ct);
        db.Properties.Remove(property);
        var ex = await Should.ThrowAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        ex.Message.ShouldContain("Deactivate");
    }

    [Fact]
    public async Task Posted_financial_entity_cannot_be_modified_or_deleted_only_reversed()
    {
        var actor = new TestCurrentUser { PropertyId = app.MainPropertyId };
        Guid lineId;

        await using (var db = app.CreateModelContext(actor))
        {
            var line = new TestFolioLine(new Money(250.00m, "MYR"), DateTime.UtcNow);
            db.FolioLines.Add(line);
            await db.SaveChangesAsync(Ct);
            lineId = line.Id;
        }

        await using (var db = app.CreateModelContext(actor))
        {
            var line = await db.FolioLines.SingleAsync(l => l.Id == lineId, Ct);
            line.Amount = new Money(1.00m, "MYR");
            await Should.ThrowAsync<ImmutableFinancialEntityException>(() => db.SaveChangesAsync(Ct));
        }

        await using (var db = app.CreateModelContext(actor))
        {
            var line = await db.FolioLines.SingleAsync(l => l.Id == lineId, Ct);
            db.FolioLines.Remove(line);
            await Should.ThrowAsync<ImmutableFinancialEntityException>(() => db.SaveChangesAsync(Ct));
        }

        // The correct path: a reversing entry, audited as Void.
        await using (var db = app.CreateModelContext(actor))
        {
            var original = await db.FolioLines.AsNoTracking().SingleAsync(l => l.Id == lineId, Ct);
            original.Amount.Amount.ShouldBe(250.00m);
            db.FolioLines.Add(new TestFolioLine(original.Amount.Negate(), DateTime.UtcNow, AuditAction.Void, lineId));
            await db.SaveChangesAsync(Ct);

            var voidAudit = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.EntityName == "TestFolioLine" && a.Action == AuditAction.Void, Ct);
            voidAudit.NewValues!.ShouldContain(lineId.ToString());
            voidAudit.NewValues!.ShouldContain("-250");
        }
    }

    [Fact]
    public async Task Property_query_filter_isolates_data_between_properties()
    {
        var tag = Guid.NewGuid().ToString("N");

        await using (var a = app.CreateModelContext(new TestCurrentUser { PropertyId = app.MainPropertyId }))
        {
            a.Notes.Add(new TestNote($"{tag}-main"));
            await a.SaveChangesAsync(Ct);
        }

        await using (var b = app.CreateModelContext(new TestCurrentUser { PropertyId = app.OtherPropertyId }))
        {
            b.Notes.Add(new TestNote($"{tag}-other"));
            await b.SaveChangesAsync(Ct);
        }

        await using (var a = app.CreateModelContext(new TestCurrentUser { PropertyId = app.MainPropertyId }))
            (await a.Notes.Where(n => n.Text.StartsWith(tag)).Select(n => n.Text).ToListAsync(Ct)).ShouldBe([$"{tag}-main"]);

        await using (var b = app.CreateModelContext(new TestCurrentUser { PropertyId = app.OtherPropertyId }))
            (await b.Notes.Where(n => n.Text.StartsWith(tag)).Select(n => n.Text).ToListAsync(Ct)).ShouldBe([$"{tag}-other"]);

        // No selected property: nothing at all (fail closed).
        await using (var none = app.CreateModelContext(new TestCurrentUser { PropertyId = null }))
            (await none.Notes.Where(n => n.Text.StartsWith(tag)).CountAsync(Ct)).ShouldBe(0);

        // Only an explicit, named opt-out sees both (reports across properties later).
        await using (var all = app.CreateModelContext(new TestCurrentUser { PropertyId = app.MainPropertyId }))
            (await all.Notes.IgnoreQueryFilters([Pms.Infrastructure.Persistence.PmsDbContext.PropertyFilter])
                .Where(n => n.Text.StartsWith(tag)).CountAsync(Ct)).ShouldBe(2);
    }

    [Fact]
    public async Task Cannot_write_into_another_property()
    {
        await using var db = app.CreateModelContext(new TestCurrentUser { PropertyId = app.MainPropertyId });
        db.Notes.Add(new TestNote("sneaky", app.OtherPropertyId));
        await Should.ThrowAsync<ForbiddenAccessException>(() => db.SaveChangesAsync(Ct));
    }
}
