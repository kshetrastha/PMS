using Microsoft.EntityFrameworkCore;
using Pms.Domain.Common;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>
/// Global rule 1 at the database level, for every table at once: each table of an <see cref="IImmutableFinancialEntity"/>
/// (and audit_logs) has the insert-only triggers, and the runtime role has no UPDATE, DELETE or TRUNCATE on any of them.
/// A new financial table that forgets <c>MakeInsertOnly</c> fails here.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class InsertOnlyCoverageTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_financial_table_and_the_audit_log_is_insert_only()
    {
        await using var db = app.CreateAppContext(new TestCurrentUser());
        var required = db.Model.GetEntityTypes()
            .Where(t => typeof(IImmutableFinancialEntity).IsAssignableFrom(t.ClrType) && t.GetTableName() is not null)
            .Select(t => t.GetTableName()!)
            .Append("audit_logs")
            .Distinct().Order().ToList();
        required.Count.ShouldBeGreaterThan(5);

        var triggers = await db.Database.SqlQueryRaw<string>("""
            SELECT c.relname || ':' || t.tgname AS "Value"
            FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND NOT t.tgisinternal
            """).ToListAsync(Ct);

        var missing = required
            .SelectMany(table => new[] { $"{table}:trg_{table}_no_update_delete", $"{table}:trg_{table}_no_truncate" })
            .Except(triggers).ToList();
        missing.ShouldBeEmpty("These insert-only triggers are missing (add migrationBuilder.MakeInsertOnly)");

        // Every insert-only table, financial or not, also lacks the privileges for the runtime role where that role exists.
        var insertOnly = triggers.Where(t => t.EndsWith("_no_update_delete")).Select(t => t[..t.IndexOf(':')]).Distinct().ToList();
        required.ShouldBeSubsetOf(insertOnly);
        var roleExists = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_roles WHERE rolname = 'pms_app'").SingleAsync(Ct) == 1;
        if (!roleExists) return;
        var tables = string.Join(",", insertOnly.Select(t => $"'{t}'"));
#pragma warning disable EF1002 // table names come from pg_trigger, not from input
        var granted = await db.Database.SqlQueryRaw<string>($"""
            SELECT t AS "Value" FROM unnest(ARRAY[{tables}]::text[]) t
            WHERE has_table_privilege('pms_app', t, 'UPDATE') OR has_table_privilege('pms_app', t, 'DELETE') OR has_table_privilege('pms_app', t, 'TRUNCATE')
            """).ToListAsync(Ct);
#pragma warning restore EF1002
        granted.ShouldBeEmpty("pms_app must not be able to change these tables");
    }
}
