using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Security;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;
using Pms.Domain.Common;
using Pms.Domain.Taxes;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Web;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using D = Pms.Domain.Billing;

namespace Pms.IntegrationTests;

/// <summary>
/// Phase 5: billing and folios against PostgreSQL. Each test uses a hotel of its own (rooms 101–103 STD at MYR 200, 201 ONE at 300) with
/// the demo taxes: service charge 10%, SST 8% compound, tourism tax MYR 10 per room-night (Malaysians exempt). The booker is not Malaysian.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class BillingApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpClient> Admin(ReservationHotel h) => app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);

    private async Task<HttpClient> As(string role, ReservationHotel h)
    {
        var user = await app.CreateUserAsync(role, [h.PropertyId]);
        return await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, h.PropertyId);
    }

    private static async Task<T> OkAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task ExpectErrorAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        if (code is not null) (await ApiHelpers.ErrorCodeAsync(response)).ShouldBe(code);
    }

    private async Task<ReservationHotel> HotelAsync()
    {
        var h = await ReservationHotel.CreateAsync(app);
        await h.WithDbAsync(app, async db =>
        {
            var sc = new TaxDefinition(h.PropertyId, "SERVICE_CHARGE", "Service charge", TaxType.Percentage, 10m, null, new DateOnly(2020, 1, 1), null,
                ChargeCategory.Room | ChargeCategory.FoodAndBeverage, 10);
            var sst = new TaxDefinition(h.PropertyId, "SST", "Sales and service tax", TaxType.Percentage, 8m, null, new DateOnly(2020, 1, 1), null,
                ChargeCategory.Room | ChargeCategory.FoodAndBeverage | ChargeCategory.Minibar, 20);
            sst.Update(sst.Code, sst.Name, sst.Type, 8m, null, sst.EffectiveFrom, null, sst.AppliesTo, 20, true, false, "2200-SST");
            var ttx = new TaxDefinition(h.PropertyId, "TOURISM_TAX", "Tourism tax", TaxType.FixedPerRoomPerNight, null, new Money(10m, "MYR"),
                new DateOnly(2020, 1, 1), null, ChargeCategory.Room, 30);
            ttx.SetExemption(TaxExemptionKind.NationalityIn, ["MY"]);
            db.TaxDefinitions.AddRange(sc, sst, ttx);
            var booker = await db.Guests.SingleAsync(g => g.Id == h.Booker, Ct);
            booker.SetPersonal("GB", null, null, h.Today);
            return await db.SaveChangesAsync(Ct);
        });
        return h;
    }

    private static async Task<Guid> BookAsync(HttpClient c, CreateReservationRequest r) =>
        (await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync("/api/v1/reservations", r, Ct), HttpStatusCode.Created)).Id;

    private static async Task<Guid> OpenFolioAsync(HttpClient c, Guid reservationId) =>
        (await OkAsync<OpenFoliosResponse>(await c.PostAsync($"/api/v1/folios/reservation/{reservationId}", null, Ct))).FolioIds.First();

    private static async Task<Dictionary<string, Guid>> CodesAsync(HttpClient c)
    {
        var page = await OkAsync<PagedResponse<TransactionCodeDto>>(await c.GetAsync("/api/v1/transaction-codes?pageSize=100", Ct));
        return page.Items.ToDictionary(x => x.Code, x => x.Id);
    }

    private static async Task<PostingResponse> ChargeAsync(HttpClient c, Guid folio, Guid code, decimal price, int? window = null, decimal qty = 1) =>
        await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folios/{folio}/charges",
            new PostChargeRequest(code, qty, price, window, null, null, null), Ct));

    private static async Task<List<FolioEntryDto>> EntriesAsync(HttpClient c, Guid folio) =>
        await OkAsync<List<FolioEntryDto>>(await c.GetAsync($"/api/v1/folios/{folio}/entries", Ct));

    private static async Task<FolioDetail> FolioAsync(HttpClient c, Guid folio) =>
        await OkAsync<FolioDetail>(await c.GetAsync($"/api/v1/folios/{folio}", Ct));

    /// <summary>Gives every room line a physical room and checks the booking in (Phase 6 will do this through the front desk).</summary>
    private async Task CheckInAsync(ReservationHotel h, Guid reservationId, params string[] roomNumbers)
    {
        await h.WithDbAsync(app, async db =>
        {
            var res = await db.Reservations.Include(r => r.Rooms).SingleAsync(r => r.Id == reservationId, Ct);
            var lines = res.ActiveRooms.OrderBy(r => r.LineNumber).ToList();
            for (var i = 0; i < lines.Count; i++)
            {
                var number = roomNumbers[i];
                var room = await db.Rooms.SingleAsync(r => r.RoomNumber == number, Ct);
                res.AssignRoom(lines[i].Id, room.Id);
            }
            res.CheckIn(h.Today);
            return await db.SaveChangesAsync(Ct);
        });
    }

    /// <summary>Balance straight from the table, without the API: sum(debit) − sum(credit).</summary>
    private Task<decimal> LedgerBalanceAsync(ReservationHotel h, Guid folioId) =>
        h.WithDbAsync(app, db => db.FolioEntries.Where(e => e.FolioId == folioId).SumAsync(e => e.Debit - e.Credit, Ct));

    // ---------- Immutability (10g) ----------

    [Fact]
    public async Task Folio_entries_cannot_be_updated_or_deleted_through_EF_or_SQL()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));
        var posted = await ChargeAsync(c, folio, codes["5000"], 50m);
        var id = posted.EntryIds[0];

        // EF: the interceptor refuses Modified and Deleted before anything reaches the database.
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = h.PropertyId;
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            var entry = await db.FolioEntries.SingleAsync(e => e.Id == id, Ct);
            db.Entry(entry).Property(e => e.Debit).CurrentValue = 1m;
            await Should.ThrowAsync<ImmutableFinancialEntityException>(() => db.SaveChangesAsync(Ct));
            db.ChangeTracker.Clear();
            db.FolioEntries.Remove(await db.FolioEntries.SingleAsync(e => e.Id == id, Ct));
            await Should.ThrowAsync<ImmutableFinancialEntityException>(() => db.SaveChangesAsync(Ct));
        }

        // SQL: the trigger refuses every role, even the owner.
        await using var raw = app.CreateAppContext(new TestCurrentUser());
        foreach (var table in new[] { "folio_entries", "advance_deposit_entries", "invoices", "invoice_lines", "invoice_tax_lines" })
#pragma warning disable EF1002 // table names come from the fixed list above, not from input
        {
            // The row trigger fires only for rows that exist: test UPDATE/DELETE where there are rows (always folio_entries, posted above);
            // trigger coverage of every table is InsertOnlyCoverageTests. TRUNCATE is refused by a statement trigger either way.
            var hasRows = await raw.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM (SELECT 1 FROM {table} LIMIT 1) x").SingleAsync(Ct) == 1;
            if (table == "folio_entries") hasRows.ShouldBeTrue();
            if (hasRows)
            {
                (await Should.ThrowAsync<PostgresException>(() => raw.Database.ExecuteSqlRawAsync($"UPDATE {table} SET id = id"))).MessageText.ShouldContain("insert-only");
                (await Should.ThrowAsync<PostgresException>(() => raw.Database.ExecuteSqlRawAsync($"DELETE FROM {table}"))).MessageText.ShouldContain("insert-only");
            }
            await Should.ThrowAsync<PostgresException>(() => raw.Database.ExecuteSqlRawAsync($"TRUNCATE {table} CASCADE"));
        }
#pragma warning restore EF1002
        (await LedgerBalanceAsync(h, folio)).ShouldBe(posted.Total);

        // The runtime role, where it exists, has no UPDATE/DELETE/TRUNCATE privilege on the ledger tables.
        var roleExists = await raw.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_roles WHERE rolname = 'pms_app'").SingleAsync(Ct) == 1;
        if (roleExists)
        {
            var granted = await raw.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value" FROM unnest(ARRAY['folio_entries','advance_deposit_entries','invoices','invoice_lines','invoice_tax_lines']) t
                WHERE has_table_privilege('pms_app', t, 'UPDATE') OR has_table_privilege('pms_app', t, 'DELETE') OR has_table_privilege('pms_app', t, 'TRUNCATE')
                """).SingleAsync(Ct);
            granted.ShouldBe(0);
        }
    }

    [Fact]
    public async Task There_is_no_update_or_delete_endpoint_for_entries_deposits_or_invoices()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));
        var id = (await ChargeAsync(c, folio, codes["5000"], 50m)).EntryIds[0];

        (await c.DeleteAsync($"/api/v1/folio-entries/{id}", Ct)).StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        (await c.PutAsJsonAsync($"/api/v1/folio-entries/{id}", new { debit = 1 }, Ct)).StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
    }

    // ---------- Taxes (4b) ----------

    [Fact]
    public async Task Charges_get_tax_and_service_charge_lines_as_children_rounded_half_away_from_zero()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));

        // F&B 100.05: service charge 10.01 (10.005 rounds up), SST 8% of 110.06 = 8.80 (8.8048).
        var fb = await ChargeAsync(c, folio, codes["2000"], 100.05m);
        fb.EntryIds.Count.ShouldBe(3);
        fb.Total.ShouldBe(100.05m + 10.01m + 8.80m);

        // Minibar: SST only, no service charge.
        var mb = await ChargeAsync(c, folio, codes["3000"], 12.50m, qty: 2);
        mb.EntryIds.Count.ShouldBe(2);
        mb.Total.ShouldBe(25.00m + 2.00m);

        // Miscellaneous: no tax.
        (await ChargeAsync(c, folio, codes["5000"], 30m)).EntryIds.Count.ShouldBe(1);

        var entries = await EntriesAsync(c, folio);
        var fbLines = entries.Where(e => e.Id == fb.EntryIds[0] || e.ParentEntryId == fb.EntryIds[0]).ToList();
        fbLines.Single(e => e.TaxCode == "SERVICE_CHARGE").Debit.ShouldBe(10.01m);
        fbLines.Single(e => e.TaxCode == "SST").Debit.ShouldBe(8.80m);
        fbLines.Where(e => e.TaxCode != null).ShouldAllBe(e => e.ParentEntryId == fb.EntryIds[0]);
        entries[^1].RunningBalance.ShouldBe(fb.Total + mb.Total + 30m);
        (await FolioAsync(c, folio)).Balance.ShouldBe(await LedgerBalanceAsync(h, folio));
    }

    // ---------- Nightly room charges (4a) ----------

    [Fact]
    public async Task Room_charges_post_rate_and_taxes_once_however_often_the_run_repeats()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var resId = await BookAsync(c, h.Booking(h.Today, 2));
        await CheckInAsync(h, resId, "101");
        var folio = await OpenFolioAsync(c, resId);

        // Two runs at once and a third afterwards: one room charge.
        var runs = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => c.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct)));
        foreach (var r in runs) r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync(Ct));
        var again = await OkAsync<RoomChargeRunResponse>(await c.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct));
        again.Posted.ShouldBe(0);

        var entries = await EntriesAsync(c, folio);
        var room = entries.Single(e => e.Code == "1000");
        room.Debit.ShouldBe(200m);
        room.ServiceDate.ShouldBe(h.Today);
        // 200 + service charge 20 + SST 8% of 220 = 17.60 + tourism tax 10 (not Malaysian).
        entries.Where(e => e.ParentEntryId == room.Id).Select(e => (e.TaxCode, e.Debit))
            .ShouldBe([("SERVICE_CHARGE", 20m), ("SST", 17.60m), ("TOURISM_TAX", 10m)], ignoreOrder: true);
        (await FolioAsync(c, folio)).Balance.ShouldBe(247.60m);
        (await LedgerBalanceAsync(h, folio)).ShouldBe(247.60m);

        // A run for a future date is refused.
        await ExpectErrorAsync(await c.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(h.Today.AddDays(1)), Ct),
            HttpStatusCode.UnprocessableEntity);
    }

    // ---------- Void and adjustment (10h) ----------

    [Fact]
    public async Task Void_reverses_the_charge_and_its_taxes_exactly_once_and_needs_folio_void()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));
        var fb = await ChargeAsync(c, folio, codes["2000"], 80m);

        var clerk = await As(SystemRoles.FrontOffice, h);
        await ExpectErrorAsync(await clerk.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[0]}/void", new ReasonRequest("Wrong room"), Ct),
            HttpStatusCode.Forbidden);
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[0]}/void", new ReasonRequest(""), Ct),
            HttpStatusCode.BadRequest);
        // A tax line is voided with its charge, never alone.
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[1]}/void", new ReasonRequest("Tax only"), Ct),
            HttpStatusCode.UnprocessableEntity);

        var voided = await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[0]}/void", new ReasonRequest("Wrong room"), Ct));
        voided.EntryIds.Count.ShouldBe(3);
        voided.Total.ShouldBe(-fb.Total);

        var entries = await EntriesAsync(c, folio);
        foreach (var original in entries.Where(e => fb.EntryIds.Contains(e.Id)))
        {
            original.IsVoided.ShouldBeTrue();
            var reversal = entries.Single(e => e.VoidOfEntryId == original.Id);
            reversal.Debit.ShouldBe(-original.Debit);
            reversal.Credit.ShouldBe(-original.Credit);
            reversal.Reason.ShouldBe("Wrong room");
            reversal.Kind.ShouldBe(EntryKind.Void);
        }
        (await FolioAsync(c, folio)).Balance.ShouldBe(0m);
        (await LedgerBalanceAsync(h, folio)).ShouldBe(0m);

        // Twice: 422, and a race cannot post two reversals (unique void_of_entry_id).
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[0]}/void", new ReasonRequest("Again"), Ct),
            HttpStatusCode.UnprocessableEntity);
        (await h.WithDbAsync(app, db => db.FolioEntries.CountAsync(e => e.VoidOfEntryId == fb.EntryIds[0], Ct))).ShouldBe(1);

        // audit_logs is not property-scoped: count only the rows for this void's reversal entries.
        var reversalIds = voided.EntryIds.Select(x => x.ToString()).ToList();
        var audit = await h.WithDbAsync(app, db => db.AuditLogs.Where(a => a.EntityName == "FolioEntry" && a.Action == Pms.Domain.Common.AuditAction.Void
            && reversalIds.Contains(a.EntityId)).CountAsync(Ct));
        audit.ShouldBe(3);
    }

    [Fact]
    public async Task Parallel_voids_of_one_entry_post_one_reversal()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));
        var id = (await ChargeAsync(c, folio, codes["5000"], 40m)).EntryIds[0];

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            c.PostAsJsonAsync($"/api/v1/folio-entries/{id}/void", new ReasonRequest("Duplicate"), Ct)));
        results.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        (await h.WithDbAsync(app, db => db.FolioEntries.CountAsync(e => e.VoidOfEntryId == id, Ct))).ShouldBe(1);
        (await LedgerBalanceAsync(h, folio)).ShouldBe(0m);
    }

    [Fact]
    public async Task Adjustment_is_a_new_entry_with_a_reason_and_scales_the_tax_lines()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));
        var fb = await ChargeAsync(c, folio, codes["2000"], 100m); // 100 + 10 + 8.80

        var adj = await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[0]}/adjust",
            new AdjustRequest(-50m, "Half portion"), Ct));
        adj.Total.ShouldBe(-59.40m);

        var entries = await EntriesAsync(c, folio);
        entries.Where(e => fb.EntryIds.Contains(e.Id)).ShouldAllBe(e => !e.IsVoided); // the original stays as posted
        entries.Single(e => e.AdjustmentOfEntryId == fb.EntryIds[0] && e.TaxCode == null).Reason.ShouldBe("Half portion");
        (await FolioAsync(c, folio)).Balance.ShouldBe(59.40m);
        (await LedgerBalanceAsync(h, folio)).ShouldBe(59.40m);

        var clerk = await As(SystemRoles.FrontOffice, h);
        await ExpectErrorAsync(await clerk.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[0]}/adjust", new AdjustRequest(-1m, "x"), Ct),
            HttpStatusCode.Forbidden);
    }

    // ---------- Split folios and routing (4e) ----------

    [Fact]
    public async Task Company_booking_routes_room_to_the_company_and_incidentals_to_the_guest()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var company = await h.WithDbAsync(app, async db =>
        {
            var co = new Pms.Domain.Guests.CompanyProfile(h.PropertyId, "ACME", "Acme Sdn Bhd", Pms.Domain.Guests.CompanyType.Company);
            db.CompanyProfiles.Add(co);
            await db.SaveChangesAsync(Ct);
            return co.Id;
        });
        var booking = h.Booking(h.Today, 1);
        booking.CompanyId = company;
        booking.Guarantee = GuaranteeType.Company;
        var resId = await BookAsync(c, booking);
        await CheckInAsync(h, resId, "102");
        var folio = await OpenFolioAsync(c, resId);

        var detail = await FolioAsync(c, folio);
        detail.Windows.Select(w => (w.Number, w.PayeeType)).ShouldBe([(1, PayeeType.Company), (2, PayeeType.Guest)]);

        await OkAsync<RoomChargeRunResponse>(await c.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct));
        var fb = await ChargeAsync(c, folio, codes["2000"], 50m);
        fb.WindowNumber.ShouldBe(2);
        var mb = await ChargeAsync(c, folio, codes["3000"], 10m);
        mb.WindowNumber.ShouldBe(2);
        // An explicit window wins over the rule.
        (await ChargeAsync(c, folio, codes["5000"], 5m, window: 1)).WindowNumber.ShouldBe(1);

        var entries = await EntriesAsync(c, folio);
        entries.Where(e => e.Code == "1000" || e.ParentEntryId == entries.Single(x => x.Code == "1000").Id).ShouldAllBe(e => e.WindowNumber == 1);
        entries.Where(e => e.ParentEntryId == fb.EntryIds[0]).ShouldAllBe(e => e.WindowNumber == 2);

        // Transfer the F&B line (with its taxes) to the company window: reversed in 2, posted in 1, same transfer id.
        var moved = await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folio-entries/{fb.EntryIds[0]}/transfer",
            new TransferRequest(folio, 1, "Company pays dinner"), Ct));
        moved.EntryIds.Count.ShouldBe(6);
        entries = await EntriesAsync(c, folio);
        var transfers = entries.Where(e => e.TransferOfEntryId != null && fb.EntryIds.Contains(e.TransferOfEntryId.Value)).ToList();
        transfers.Select(e => e.TransferId).Distinct().Count().ShouldBe(1);
        transfers.Where(e => e.WindowNumber == 2).Sum(e => e.Debit).ShouldBe(-fb.Total);
        transfers.Where(e => e.WindowNumber == 1).Sum(e => e.Debit).ShouldBe(fb.Total);

        detail = await FolioAsync(c, folio);
        detail.Windows.Single(w => w.Number == 2).Balance.ShouldBe(mb.Total);
        detail.Balance.ShouldBe(await LedgerBalanceAsync(h, folio));
    }

    // ---------- Payments and refunds (4f) ----------

    [Fact]
    public async Task Card_payments_use_a_token_and_refunds_cannot_exceed_the_refundable_amount()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));
        await ChargeAsync(c, folio, codes["5000"], 300m);

        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/folios/{folio}/payments",
            new PaymentRequest(PaymentMethod.Card, 100m, null, null, "decline_card"), Ct), HttpStatusCode.PaymentRequired, "payment_declined");
        var paid = await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folios/{folio}/payments",
            new PaymentRequest(PaymentMethod.Card, 300m, null, "Front desk", "tok_visa_4111"), Ct));
        var entries = await EntriesAsync(c, folio);
        var payment = entries.Single(e => e.Id == paid.EntryIds[0]);
        payment.Credit.ShouldBe(300m);
        payment.CardLast4.ShouldBe("4111");
        payment.Refundable.ShouldBe(300m);

        var clerk = await As(SystemRoles.FrontOffice, h);
        await ExpectErrorAsync(await clerk.PostAsJsonAsync($"/api/v1/folio-entries/{payment.Id}/refund", new RefundRequest(10m, "Overcharge"), Ct),
            HttpStatusCode.Forbidden);

        await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folio-entries/{payment.Id}/refund", new RefundRequest(120m, "Overcharge"), Ct));
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/folio-entries/{payment.Id}/refund", new RefundRequest(180.01m, "More"), Ct),
            HttpStatusCode.UnprocessableEntity);
        await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folio-entries/{payment.Id}/refund", new RefundRequest(180m, "Rest"), Ct));

        entries = await EntriesAsync(c, folio);
        entries.Single(e => e.Id == payment.Id).Refundable.ShouldBe(0m);
        entries.Where(e => e.RefundOfEntryId == payment.Id).Sum(e => e.Debit).ShouldBe(300m);
        (await FolioAsync(c, folio)).Balance.ShouldBe(300m);
        (await LedgerBalanceAsync(h, folio)).ShouldBe(300m);
    }

    // ---------- Deposits (4c) and penalties ----------

    [Fact]
    public async Task Deposit_is_held_before_the_folio_and_applied_at_check_in()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var resId = await BookAsync(c, h.Booking(h.Today, 1));

        await OkAsync<Guid>(await c.PostAsJsonAsync($"/api/v1/reservations/{resId}/deposits",
            new TakeDepositRequest(PaymentMethod.Cash, 150m, "Advance", null), Ct));
        var summary = await OkAsync<DepositSummary>(await c.GetAsync($"/api/v1/reservations/{resId}/deposits", Ct));
        summary.Held.ShouldBe(150m);
        summary.HasFolio.ShouldBeFalse();

        await CheckInAsync(h, resId, "103");
        (await OkAsync<decimal>(await c.PostAsync($"/api/v1/reservations/{resId}/deposits/apply", null, Ct))).ShouldBe(150m);
        // Nothing is left to apply the second time.
        await ExpectErrorAsync(await c.PostAsync($"/api/v1/reservations/{resId}/deposits/apply", null, Ct), HttpStatusCode.UnprocessableEntity);

        summary = await OkAsync<DepositSummary>(await c.GetAsync($"/api/v1/reservations/{resId}/deposits", Ct));
        summary.Held.ShouldBe(0m);
        summary.Applied.ShouldBe(150m);
        var folios = await OkAsync<PagedResponse<FolioListItem>>(await c.GetAsync($"/api/v1/folios?reservationId={resId}", Ct));
        var folio = folios.Items.Single();
        folio.Balance.ShouldBe(-150m);
        (await EntriesAsync(c, folio.Id)).Single().Kind.ShouldBe(EntryKind.DepositApplied);
    }

    [Fact]
    public async Task Cancelling_a_non_refundable_booking_posts_the_penalty_and_applies_the_deposit()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var resId = await BookAsync(c, h.Booking(h.Today.AddDays(5), 2, ratePlan: h.NonRef));
        await OkAsync<Guid>(await c.PostAsJsonAsync($"/api/v1/reservations/{resId}/deposits",
            new TakeDepositRequest(PaymentMethod.BankTransfer, 100m, null, null), Ct));

        (await c.PostAsJsonAsync($"/api/v1/reservations/{resId}/cancel", new { reason = "Plans changed" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var folio = (await OkAsync<PagedResponse<FolioListItem>>(await c.GetAsync($"/api/v1/folios?reservationId={resId}", Ct))).Items.Single();
        var entries = await EntriesAsync(c, folio.Id);
        // The penalty is the quoted stay total (2 × 180 + service charge 36 + SST 31.68 + tourism tax 20), posted as one fee line.
        entries.Single(e => e.Code == "1020").Debit.ShouldBe(447.68m);
        entries.Single(e => e.Kind == EntryKind.DepositApplied).Credit.ShouldBe(100m);
        folio.Balance.ShouldBe(347.68m);
    }

    // ---------- POS (4d) ----------

    [Fact]
    public async Task Pos_posting_finds_the_in_house_room_and_is_idempotent_by_key()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var resId = await BookAsync(c, h.Booking(h.Today, 1, roomType: h.One));
        await CheckInAsync(h, resId, "201");
        var folio = await OpenFolioAsync(c, resId);

        var request = new ExternalPostingRequest(null, "201", "2000", 1, 45m, "POS-LOBBY", "chk-778", "CHK 778", "Lunch");
        var first = await OkAsync<PostingResponse>(await c.PostAsJsonAsync("/api/v1/billing/postings", request, Ct));
        var second = await OkAsync<PostingResponse>(await c.PostAsJsonAsync("/api/v1/billing/postings", request, Ct));
        first.AlreadyPosted.ShouldBeFalse();
        second.AlreadyPosted.ShouldBeTrue();
        second.EntryIds.ShouldBe(first.EntryIds);

        var parallel = await Task.WhenAll(Enumerable.Range(0, 3).Select(i =>
            c.PostAsJsonAsync("/api/v1/billing/postings", request with { IdempotencyKey = "chk-779" }, Ct)));
        foreach (var r in parallel) r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync(Ct));

        var entries = await EntriesAsync(c, folio);
        entries.Count(e => e.Code == "2000").ShouldBe(2);
        entries.Where(e => e.Code == "2000").ShouldAllBe(e => e.SourceSystem == "POS-LOBBY");

        await ExpectErrorAsync(await c.PostAsJsonAsync("/api/v1/billing/postings", request with { RoomNumber = "999", IdempotencyKey = "x1" }, Ct),
            HttpStatusCode.UnprocessableEntity);
    }

    // ---------- Invoices (4g) ----------

    [Fact]
    public async Task Invoice_numbers_are_gap_free_under_concurrency_and_a_rollback_leaves_no_gap()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);

        // 20 windows with a charge each: 5 bookings (one per future week), 4 windows per folio.
        var targets = new List<(Guid Folio, int Window)>();
        for (var i = 0; i < 5; i++)
        {
            var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(7 * (i + 1)), 1)));
            for (var w = 1; w <= 4; w++)
            {
                if (w > 1) await OkAsync<int>(await c.PostAsJsonAsync($"/api/v1/folios/{folio}/windows", new WindowRequest(PayeeType.Guest, h.Booker), Ct));
                await ChargeAsync(c, folio, codes["5000"], 10m + w, window: w);
                targets.Add((folio, w));
            }
        }

        // A number taken inside a transaction that rolls back is given out again.
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = h.PropertyId;
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            var numbers = scope.ServiceProvider.GetRequiredService<IDocumentNumbers>();
            await using (var tx = await db.Database.BeginTransactionAsync(Ct))
            {
                (await numbers.NextAsync(h.PropertyId, D.DocumentSequence.Invoice, h.Today.Year, Ct)).ShouldBe(1);
                await tx.RollbackAsync(Ct);
            }
        }

        var responses = await Task.WhenAll(targets.Select(t => c.PostAsync($"/api/v1/folios/{t.Folio}/windows/{t.Window}/invoices", null, Ct)));
        var issued = new List<IssueInvoiceResponse>();
        foreach (var r in responses) issued.Add(await OkAsync<IssueInvoiceResponse>(r));
        var seq = issued.Select(i => int.Parse(i.Number[^6..])).Order().ToList();
        seq.ShouldBe(Enumerable.Range(1, 20).ToList());
        issued.ShouldAllBe(i => i.Number.Contains($"-INV-{h.Today.Year}-"));

        // Nothing new to invoice in an invoiced window.
        await ExpectErrorAsync(await c.PostAsync($"/api/v1/folios/{targets[0].Folio}/windows/{targets[0].Window}/invoices", null, Ct),
            HttpStatusCode.UnprocessableEntity, BillingErrorCodes.NothingToInvoice);
    }

    [Fact]
    public async Task Issued_invoice_is_immutable_and_corrected_by_a_credit_note()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var codes = await CodesAsync(c);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));
        await ChargeAsync(c, folio, codes["2000"], 100m);
        await OkAsync<PostingResponse>(await c.PostAsJsonAsync($"/api/v1/folios/{folio}/payments",
            new PaymentRequest(PaymentMethod.Cash, 50m, null, null, null), Ct));

        var preview = await OkAsync<InvoicePreview>(await c.GetAsync($"/api/v1/folios/{folio}/windows/1/invoice-preview", Ct));
        preview.Total.ShouldBe(118.80m);
        var inv = await OkAsync<IssueInvoiceResponse>(await c.PostAsync($"/api/v1/folios/{folio}/windows/1/invoices", null, Ct));
        var detail = await OkAsync<InvoiceDetail>(await c.GetAsync($"/api/v1/invoices/{inv.Id}", Ct));
        detail.Subtotal.ShouldBe(100m);
        detail.TaxLines.Select(t => (t.TaxCode, t.Amount)).ShouldBe([("SERVICE_CHARGE", 10m), ("SST", 8.80m)], ignoreOrder: true);
        detail.Total.ShouldBe(118.80m);
        detail.Settled.ShouldBe(50m);
        detail.BalanceDue.ShouldBe(68.80m);
        detail.SellerName.ShouldNotBeNullOrWhiteSpace();

        var pdf = await c.GetAsync($"/api/v1/invoices/{inv.Id}/pdf", Ct);
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        var bytes = await pdf.Content.ReadAsByteArrayAsync(Ct);
        System.Text.Encoding.ASCII.GetString(bytes, 0, 5).ShouldBe("%PDF-");

        // The issued invoice cannot be changed, even through EF.
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = h.PropertyId;
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            var row = await db.Invoices.SingleAsync(i => i.Id == inv.Id, Ct);
            db.Entry(row).Property(i => i.Total).CurrentValue = 1m;
            await Should.ThrowAsync<ImmutableFinancialEntityException>(() => db.SaveChangesAsync(Ct));
        }

        var cn = await OkAsync<IssueInvoiceResponse>(await c.PostAsJsonAsync($"/api/v1/invoices/{inv.Id}/credit-note", new ReasonRequest("Wrong payee"), Ct));
        cn.Number.ShouldContain("-CN-");
        var cnDetail = await OkAsync<InvoiceDetail>(await c.GetAsync($"/api/v1/invoices/{cn.Id}", Ct));
        cnDetail.Total.ShouldBe(-118.80m);
        cnDetail.CreditedInvoiceNumber.ShouldBe(inv.Number);
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/invoices/{inv.Id}/credit-note", new ReasonRequest("Twice"), Ct),
            HttpStatusCode.UnprocessableEntity);

        // The credited charges can be invoiced again, with the next number.
        var again = await OkAsync<IssueInvoiceResponse>(await c.PostAsync($"/api/v1/folios/{folio}/windows/1/invoices", null, Ct));
        int.Parse(again.Number[^6..]).ShouldBe(int.Parse(inv.Number[^6..]) + 1);
    }

    // ---------- Isolation ----------

    [Fact]
    public async Task Folios_of_another_property_are_not_visible()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var folio = await OpenFolioAsync(c, await BookAsync(c, h.Booking(h.Today.AddDays(3), 1)));

        var other = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, app.MainPropertyId);
        await ExpectErrorAsync(await other.GetAsync($"/api/v1/folios/{folio}", Ct), HttpStatusCode.NotFound);
        var codes = await CodesAsync(c);
        await ExpectErrorAsync(await other.PostAsJsonAsync($"/api/v1/folios/{folio}/charges",
            new PostChargeRequest(codes["5000"], 1, 5m, null, null, null, null), Ct), HttpStatusCode.NotFound);
    }
}
