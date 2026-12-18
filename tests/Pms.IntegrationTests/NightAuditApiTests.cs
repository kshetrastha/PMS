using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pms.Application.Security;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reporting;
using Pms.Contracts.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using D = Pms.Domain.Reporting;
using R = Pms.Domain.Reservations;

namespace Pms.IntegrationTests;

/// <summary>
/// Phase 8: the night audit, KPIs, reports, exports and shifts against PostgreSQL. Each test has its own hotel (STD 101–103 at MYR 200 on BAR,
/// ONE 201 at MYR 300, no taxes) whose stored business date is set one or two days back, so the manual and scheduled time rules hold
/// whatever the time of day the tests run.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class NightAuditApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Audit = "/api/v1/night-audit";
    private const string Desk = "/api/v1/front-desk/reservations";

    private Task<HttpClient> Admin(ReservationHotel h) => app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);

    private async Task<(HttpClient Client, Guid UserId)> As(string role, ReservationHotel h)
    {
        var user = await app.CreateUserAsync(role, [h.PropertyId]);
        return (await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, h.PropertyId), user.Id);
    }

    private static async Task<T> OkAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task ErrorAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(status, body);
        if (code is not null) JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString().ShouldBe(code);
    }

    /// <summary>A hotel whose stored business date is <paramref name="daysBack"/> days before today (property time).</summary>
    private async Task<(ReservationHotel Hotel, DateOnly Day)> HotelAsync(int daysBack = 1)
    {
        var h = await ReservationHotel.CreateAsync(app);
        var day = h.Today.AddDays(-daysBack);
        await h.WithDbAsync(app, async db =>
        {
            db.BusinessDays.Add(new D.BusinessDay(h.PropertyId, day, DateTime.UtcNow));
            return await db.SaveChangesAsync(Ct);
        });
        var c = await Admin(h);
        var s = await OkAsync<FrontDeskSettings>(await c.GetAsync("/api/v1/front-desk/settings", Ct));
        await OkAsync<FrontDeskSettings>(await c.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime,
            s.AutoAssignTime, IdRequirement.None, false, s.AllowEarlyCheckIn, s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold), Ct));
        return (h, day);
    }

    private Task<Guid> RoomAsync(ReservationHotel h, string number) =>
        h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == number).Select(r => r.Id).SingleAsync(Ct));

    private Task<Guid> LineAsync(ReservationHotel h, Guid reservationId) =>
        h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == reservationId && !l.IsCancelled).OrderBy(l => l.LineNumber)
            .Select(l => l.Id).FirstAsync(Ct));

    private static async Task<Guid> BookAsync(HttpClient c, CreateReservationRequest r) =>
        (await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync("/api/v1/reservations", r, Ct), HttpStatusCode.Created)).Id;

    private async Task<Guid> InHouseAsync(ReservationHotel h, HttpClient c, DateOnly arrival, string room, int nights = 2, CreateReservationRequest? booking = null)
    {
        var id = await BookAsync(c, booking ?? h.Booking(arrival, nights));
        await OkAsync<AssignRoomResponse>(await c.PostAsJsonAsync($"{Desk}/{id}/rooms/{await LineAsync(h, id)}/assign",
            new AssignRoomRequest(await RoomAsync(h, room), null, false), Ct));
        await OkAsync<CheckInResponse>(await c.PostAsJsonAsync($"{Desk}/{id}/check-in", new CheckInRequest(), Ct));
        return id;
    }

    private static async Task<AuditRunDetails> WaitAsync(HttpClient c, Guid runId)
    {
        for (var i = 0; i < 120; i++)
        {
            var run = await OkAsync<AuditRunDetails>(await c.GetAsync($"{Audit}/runs/{runId}", Ct));
            if (run.Run.Status is not (AuditRunStatus.Pending or AuditRunStatus.Running)) return run;
            await Task.Delay(250, Ct);
        }
        throw new TimeoutException("The audit run did not finish.");
    }

    private static async Task<AuditRunDetails> RunAuditAsync(HttpClient c, string? reason = "Checked by the auditor")
    {
        var started = await OkAsync<AuditRunSummary>(await c.PostAsJsonAsync($"{Audit}/runs", new StartAuditRequest(reason), Ct), HttpStatusCode.Accepted);
        return await WaitAsync(c, started.Id);
    }

    /// <summary>Runs the scheduled job; retries briefly while the worker that just finished a run still holds the property's advisory lock.</summary>
    private async Task<int> ScheduledRunAsync(ReservationHotel h)
    {
        for (var i = 0; ; i++)
        {
            var n = await h.RunJobAsync(app, "night-audit");
            if (n > 0 || i >= 20) return n;
            await Task.Delay(250, Ct);
        }
    }

    private Task<DateOnly> StoredDateAsync(ReservationHotel h) =>
        h.WithDbAsync(app, db => db.BusinessDays.Where(b => b.PropertyId == h.PropertyId).Select(b => b.Date).SingleAsync(Ct));

    private Task<(int Count, decimal Sum)> EntriesAsync(ReservationHotel h) =>
        h.WithDbAsync(app, async db => (await db.FolioEntries.CountAsync(Ct), await db.FolioEntries.SumAsync(e => e.Debit - e.Credit, Ct)));

    // ---------- The audit ----------

    [Fact]
    public async Task The_audit_marks_no_shows_posts_the_night_records_the_day_advances_the_date_and_stores_the_pack()
    {
        var (h, day) = await HotelAsync();
        var admin = await Admin(h);
        var stay = await InHouseAsync(h, admin, day, "101");
        var missing = await BookAsync(admin, h.Booking(day, 1));

        var status = await OkAsync<NightAuditStatus>(await admin.GetAsync($"{Audit}/status", Ct));
        status.BusinessDate.ShouldBe(day);
        status.ManualAllowed.ShouldBeTrue();
        status.Warnings.Select(w => w.Code).ShouldContain("arrivals_pending");

        // Warnings need a reason.
        await ErrorAsync(await admin.PostAsJsonAsync($"{Audit}/runs", new StartAuditRequest(null), Ct), HttpStatusCode.BadRequest);
        var run = await RunAuditAsync(admin);
        run.Run.Status.ShouldBe(AuditRunStatus.Completed, string.Join(" | ", run.Steps.Select(s => $"{s.Step}: {s.Status} {s.Message}")));
        run.Steps.ShouldAllBe(s => s.Status == AuditStepStatus.Completed && s.Attempts == 1);
        run.Run.OverrideReason.ShouldBe("Checked by the auditor");
        run.Run.HasPack.ShouldBeTrue();

        (await StoredDateAsync(h)).ShouldBe(day.AddDays(1));
        (await OkAsync<NightAuditStatus>(await admin.GetAsync($"{Audit}/status", Ct))).BusinessDate.ShouldBe(day.AddDays(1));
        (await h.WithDbAsync(app, db => db.Reservations.Where(r => r.Id == missing).Select(r => r.Status).SingleAsync(Ct))).ShouldBe(R.ReservationStatus.NoShow);
        var key = $"night:{await LineAsync(h, stay)}:{day:yyyy-MM-dd}";
        (await h.WithDbAsync(app, db => db.FolioEntries.CountAsync(e => e.PostingKey == key, Ct))).ShouldBe(1);

        var stats = await h.WithDbAsync(app, db => db.DailyStatistics.SingleAsync(s => s.BusinessDate == day, Ct));
        stats.PhysicalRooms.ShouldBe(4);
        stats.AvailableRooms.ShouldBe(4);
        stats.OccupiedRooms.ShouldBe(1);
        stats.RoomsSold.ShouldBe(1);
        stats.RoomRevenue.ShouldBe(200m); // the no-show charge (1010) is total revenue, not room revenue
        stats.TotalRevenue.ShouldBe(400m);
        stats.Arrivals.ShouldBe(1);
        stats.NoShows.ShouldBe(1);
        (await h.WithDbAsync(app, db => db.LedgerCloses.CountAsync(l => l.BusinessDate == day, Ct))).ShouldBe(1);
        (await h.WithDbAsync(app, db => db.DailyRevenueSummaries.Where(s => s.BusinessDate == day).SumAsync(s => s.Net, Ct))).ShouldBe(400m);

        var kpi = await OkAsync<KpiReport>(await admin.GetAsync($"/api/v1/kpis?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct));
        kpi.Total.Current.Occupancy.ShouldBe(25m);
        kpi.Total.Current.Adr.ShouldBe(200m);
        kpi.Total.Current.RevPar.ShouldBe(50m);
        kpi.Total.ClosedDays.ShouldBe(1);
        (await OkAsync<KpiDashboard>(await admin.GetAsync("/api/v1/kpis/dashboard", Ct))).LastClosedDay!.Current.RoomsSold.ShouldBe(1);

        var pack = await admin.GetAsync($"{Audit}/runs/{run.Run.Id}/pack", Ct);
        pack.StatusCode.ShouldBe(HttpStatusCode.OK);
        pack.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        var bytes = await pack.Content.ReadAsByteArrayAsync(Ct);
        Encoding.ASCII.GetString(bytes, 0, 5).ShouldBe("%PDF-");
        Encoding.Latin1.GetString(bytes).ShouldContain("Manager's flash");
    }

    [Fact]
    public async Task Running_the_audit_again_for_a_closed_day_posts_nothing_and_moves_nothing()
    {
        var (h, day) = await HotelAsync(daysBack: 2);
        var admin = await Admin(h);
        await InHouseAsync(h, admin, day, "101", nights: 3);
        (await RunAuditAsync(admin)).Run.Status.ShouldBe(AuditRunStatus.Completed);
        var before = await EntriesAsync(h);

        // A second run for the same day (as if two schedulers had created it) stops at the pre-checks: the date has moved.
        var again = await h.WithDbAsync(app, async db =>
        {
            var r = new D.AuditRun(h.PropertyId, day, D.AuditTrigger.Scheduled, null, null, DateTime.UtcNow);
            db.AuditRuns.Add(r);
            await db.SaveChangesAsync(Ct);
            return r.Id;
        });
        await h.WithDbAsync(app, async db =>
        {
            await using var scope = app.Api.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<Pms.Infrastructure.Web.PropertyContext>().PropertyId = h.PropertyId;
            return await scope.ServiceProvider.GetRequiredService<Pms.Application.Features.Reporting.NightAuditEngine>().ExecuteAsync(again, Ct);
        });
        var second = await OkAsync<AuditRunDetails>(await admin.GetAsync($"{Audit}/runs/{again}", Ct));
        second.Run.Status.ShouldBe(AuditRunStatus.Failed);
        second.Steps.Single(s => s.Step == "pre-checks").Message!.ShouldContain("business date");

        (await EntriesAsync(h)).ShouldBe(before);
        (await StoredDateAsync(h)).ShouldBe(day.AddDays(1));
        (await h.WithDbAsync(app, db => db.DailyStatistics.CountAsync(s => s.BusinessDate == day, Ct))).ShouldBe(1);

        // The room-charge step itself is idempotent too.
        var posted = await OkAsync<RoomChargeRunResponse>(await admin.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(day), Ct));
        posted.Posted.ShouldBe(0);
        (await EntriesAsync(h)).ShouldBe(before);

        // The next day is the one to close now; its manual audit is not due until 18:00 on it, which is yesterday: allowed.
        (await OkAsync<NightAuditStatus>(await admin.GetAsync($"{Audit}/status", Ct))).BusinessDate.ShouldBe(day.AddDays(1));
        // The failed duplicate blocks new runs until handled (one unfinished run per property).
        await ErrorAsync(await admin.PostAsJsonAsync($"{Audit}/runs", new StartAuditRequest("x"), Ct), HttpStatusCode.Conflict, "audit_active");
    }

    [Fact]
    public async Task A_failed_step_rolls_back_and_resume_completes_without_posting_twice()
    {
        var (h, day) = await HotelAsync();
        var admin = await Admin(h);
        await InHouseAsync(h, admin, day, "101");
        await InHouseAsync(h, admin, day, "102");

        TestAuditStepHook.FailNext[h.PropertyId] = D.AuditSteps.Revenue;
        var failed = await RunAuditAsync(admin, reason: null);
        failed.Run.Status.ShouldBe(AuditRunStatus.Failed);
        var step = failed.Steps.Single(s => s.Step == D.AuditSteps.Revenue);
        step.Status.ShouldBe(AuditStepStatus.Failed);
        step.Message.ShouldNotBeNullOrEmpty();
        step.Message.ShouldNotContain("   at "); // no stack trace
        failed.Steps.Single(s => s.Step == D.AuditSteps.RoomCharges).Status.ShouldBe(AuditStepStatus.Completed);
        failed.Steps.Single(s => s.Step == D.AuditSteps.Advance).Status.ShouldBe(AuditStepStatus.Pending);

        // Nothing of the failed step was written, and the date did not move.
        (await h.WithDbAsync(app, db => db.DailyRevenueSummaries.CountAsync(Ct))).ShouldBe(0);
        (await h.WithDbAsync(app, db => db.LedgerCloses.CountAsync(Ct))).ShouldBe(0);
        (await StoredDateAsync(h)).ShouldBe(day);
        var posted = await EntriesAsync(h);
        posted.Sum.ShouldBe(400m);

        await ErrorAsync(await admin.PostAsJsonAsync($"{Audit}/runs", new StartAuditRequest(null), Ct), HttpStatusCode.Conflict, "audit_active");
        var resumed = await OkAsync<AuditRunSummary>(await admin.PostAsync($"{Audit}/runs/{failed.Run.Id}/resume", null, Ct), HttpStatusCode.Accepted);
        var done = await WaitAsync(admin, resumed.Id);
        done.Run.Status.ShouldBe(AuditRunStatus.Completed);
        done.Steps.Single(s => s.Step == D.AuditSteps.Revenue).Attempts.ShouldBe(2);
        done.Steps.Single(s => s.Step == D.AuditSteps.RoomCharges).Attempts.ShouldBe(1);

        (await EntriesAsync(h)).ShouldBe(posted);
        (await h.WithDbAsync(app, db => db.LedgerCloses.CountAsync(Ct))).ShouldBe(1);
        (await StoredDateAsync(h)).ShouldBe(day.AddDays(1));
        var stats = await h.WithDbAsync(app, db => db.DailyStatistics.SingleAsync(Ct));
        stats.RoomRevenue.ShouldBe(400m);
        stats.RoomsSold.ShouldBe(2);
    }

    [Fact]
    public async Task Two_audits_at_once_start_one_run_and_the_date_moves_once()
    {
        var (h, day) = await HotelAsync();
        var a = await Admin(h);
        var b = await Admin(h);
        var responses = await Task.WhenAll(
            a.PostAsJsonAsync($"{Audit}/runs", new StartAuditRequest(null), Ct),
            b.PostAsJsonAsync($"{Audit}/runs", new StartAuditRequest(null), Ct));
        responses.Count(r => r.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        var started = (await responses.Single(r => r.StatusCode == HttpStatusCode.Accepted).Content.ReadFromJsonAsync<AuditRunSummary>(Ct))!;
        (await WaitAsync(a, started.Id)).Run.Status.ShouldBe(AuditRunStatus.Completed);
        (await StoredDateAsync(h)).ShouldBe(day.AddDays(1));
        (await h.WithDbAsync(app, db => db.AuditRuns.CountAsync(Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task The_scheduled_audit_waits_for_an_override_and_closes_one_day_per_run()
    {
        var (h, day) = await HotelAsync(daysBack: 3);
        var admin = await Admin(h);
        await BookAsync(admin, h.Booking(day, 1)); // an arrival nobody checked in: a warning

        (await ScheduledRunAsync(h)).ShouldBe(1);
        var waiting = await OkAsync<NightAuditStatus>(await admin.GetAsync($"{Audit}/status", Ct));
        waiting.ActiveRun!.Status.ShouldBe(AuditRunStatus.WaitingForOverride);
        waiting.ActiveRun.Trigger.ShouldBe(AuditTrigger.Scheduled);
        (await h.RunJobAsync(app, "night-audit")).ShouldBe(0); // it waits for a person
        (await StoredDateAsync(h)).ShouldBe(day);

        await ErrorAsync(await admin.PostAsJsonAsync($"{Audit}/runs/{waiting.ActiveRun.Id}/override", new OverrideAuditRequest(""), Ct),
            HttpStatusCode.BadRequest);
        await OkAsync<AuditRunSummary>(await admin.PostAsJsonAsync($"{Audit}/runs/{waiting.ActiveRun.Id}/override",
            new OverrideAuditRequest("Guest confirmed cancelled by phone"), Ct), HttpStatusCode.Accepted);
        var done = await WaitAsync(admin, waiting.ActiveRun.Id);
        done.Run.Status.ShouldBe(AuditRunStatus.Completed);
        done.Run.OverrideReason.ShouldBe("Guest confirmed cancelled by phone");
        (await StoredDateAsync(h)).ShouldBe(day.AddDays(1));

        // Catch-up, one day per run. today−2 is always due (its cut-off was yesterday); today−1 is due only once today's
        // cut-off has passed in property time; today never is.
        var status = await OkAsync<NightAuditStatus>(await admin.GetAsync($"{Audit}/status", Ct));
        var expected = status.LocalNow >= h.Today.ToDateTime(status.CutoffTime) ? h.Today : h.Today.AddDays(-1);
        (await ScheduledRunAsync(h)).ShouldBe(1);
        (await StoredDateAsync(h)).ShouldBe(day.AddDays(2));
        (await h.RunJobAsync(app, "night-audit")).ShouldBe(expected == h.Today ? 1 : 0);
        (await StoredDateAsync(h)).ShouldBe(expected);
        (await h.RunJobAsync(app, "night-audit")).ShouldBe(0); // today's audit is never due today
        (await StoredDateAsync(h)).ShouldBe(expected);
    }

    [Fact]
    public async Task Only_auditors_run_the_audit_and_read_financial_reports()
    {
        var (h, _) = await HotelAsync();
        var (desk, _) = await As(SystemRoles.FrontOffice, h);
        await ErrorAsync(await desk.GetAsync($"{Audit}/status", Ct), HttpStatusCode.Forbidden);
        await ErrorAsync(await desk.PostAsJsonAsync($"{Audit}/runs", new StartAuditRequest("x"), Ct), HttpStatusCode.Forbidden);
        await ErrorAsync(await desk.GetAsync("/api/v1/kpis", Ct), HttpStatusCode.Forbidden);
        await ErrorAsync(await desk.GetAsync($"/api/v1/reports/{ReportNames.ManagerFlash}", Ct), HttpStatusCode.Forbidden);
        await ErrorAsync(await desk.GetAsync($"/api/v1/reports/{ReportNames.Arrivals}/export?format=Csv", Ct), HttpStatusCode.Forbidden);
        (await OkAsync<ReportResult>(await desk.GetAsync($"/api/v1/reports/{ReportNames.Arrivals}", Ct))).Report.Name.ShouldBe(ReportNames.Arrivals);
        var catalog = await OkAsync<List<ReportInfo>>(await desk.GetAsync("/api/v1/reports", Ct));
        catalog.Select(r => r.Name).ShouldContain(ReportNames.Arrivals);
        catalog.Select(r => r.Name).ShouldNotContain(ReportNames.RateDiscrepancies);
        await ErrorAsync(await desk.GetAsync("/api/v1/reports/no-such-report", Ct), HttpStatusCode.NotFound);
    }

    // ---------- Reports and exports ----------

    [Fact]
    public async Task Exports_are_csv_with_escaped_formulas_and_pdf_documents()
    {
        var (h, day) = await HotelAsync();
        var admin = await Admin(h);
        var evil = await h.WithDbAsync(app, async db =>
        {
            var g = new Pms.Domain.Guests.Guest(h.PropertyId, "Mallory", "=HYPERLINK(\"http://x\")");
            db.Guests.Add(g);
            await db.SaveChangesAsync(Ct);
            return g.Id;
        });
        var booking = h.Booking(day, 2);
        booking.BookerGuestId = evil;
        await BookAsync(admin, booking);
        await BookAsync(admin, h.Booking(day, 1));

        var page = await OkAsync<ReportResult>(await admin.GetAsync($"/api/v1/reports/{ReportNames.Arrivals}?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct));
        page.Rows.TotalCount.ShouldBe(2);
        await ErrorAsync(await admin.GetAsync($"/api/v1/reports/{ReportNames.Arrivals}?sortBy=nope", Ct), HttpStatusCode.BadRequest);
        await ErrorAsync(await admin.GetAsync($"/api/v1/reports/{ReportNames.Arrivals}?status=Bogus", Ct), HttpStatusCode.BadRequest);

        var csv = await admin.GetAsync($"/api/v1/reports/{ReportNames.Arrivals}/export?format=Csv&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct);
        csv.StatusCode.ShouldBe(HttpStatusCode.OK);
        csv.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
        csv.Content.Headers.ContentDisposition!.FileName!.ShouldContain("arrivals");
        var raw = await csv.Content.ReadAsByteArrayAsync(Ct);
        raw.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
        var lines = Encoding.UTF8.GetString(raw, 3, raw.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(3);
        lines[0].ShouldStartWith("Confirmation,Guest,Arrival");
        lines.ShouldContain(l => l.Contains("\"'=HYPERLINK(\"\"http://x\"\"), Mallory\""));

        var pdf = await admin.GetAsync($"/api/v1/reports/{ReportNames.Arrivals}/export?format=Pdf&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct);
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
        var doc = await pdf.Content.ReadAsByteArrayAsync(Ct);
        var text = Encoding.Latin1.GetString(doc);
        text.ShouldStartWith("%PDF-1.4");
        text.ShouldContain("/Count 1");
        text.ShouldContain("Page 1 of 1");
        text.ShouldContain("%%EOF");

        // Every catalogue report renders and exports (empty or not).
        foreach (var r in await OkAsync<List<ReportInfo>>(await admin.GetAsync("/api/v1/reports", Ct)))
        {
            (await admin.GetAsync($"/api/v1/reports/{r.Name}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK, r.Name);
            (await admin.GetAsync($"/api/v1/reports/{r.Name}/export?format=Pdf", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK, r.Name);
            (await admin.GetAsync($"/api/v1/reports/{r.Name}/export?format=Csv", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK, r.Name);
        }
    }

    [Fact]
    public async Task The_rate_discrepancy_report_finds_manual_prices_and_corrections()
    {
        var (h, day) = await HotelAsync();
        var admin = await Admin(h);
        var booking = h.Booking(day, 2);
        booking.Rooms = [new ReservationRoomRequest(null, h.Std, h.Bar, 2, 0, null, [new NightPriceRequest(day, 150m)])];
        booking.PriceOverrideReason = "Matched a competitor";
        var id = await InHouseAsync(h, admin, day, "101", booking: booking);
        (await RunAuditAsync(admin, reason: null)).Run.Status.ShouldBe(AuditRunStatus.Completed);

        var key = $"night:{await LineAsync(h, id)}:{day:yyyy-MM-dd}";
        var charge = await h.WithDbAsync(app, db => db.FolioEntries.Where(e => e.PostingKey == key).Select(e => e.Id).SingleAsync(Ct));
        await OkAsync<PostingResponse>(await admin.PostAsJsonAsync($"/api/v1/folio-entries/{charge}/adjust", new AdjustRequest(-20m, "Noisy room"), Ct));

        var report = await OkAsync<ReportResult>(await admin.GetAsync(
            $"/api/v1/reports/{ReportNames.RateDiscrepancies}?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct));
        var cause = report.Columns.Select(c => c.Key).ToList().IndexOf("cause");
        var reason = report.Columns.Select(c => c.Key).ToList().IndexOf("reason");
        var rows = report.Rows.Items.Select(r => (Cause: r.Cells[cause], Reason: r.Cells[reason])).ToList();
        rows.ShouldContain(r => r.Cause == "ManualPrice" && r.Reason == "Matched a competitor");
        rows.ShouldContain(r => r.Cause == "Correction" && r.Reason!.Contains("Noisy room"));
        rows.ShouldContain(r => r.Cause == "PostedDiffers");
    }

    [Fact]
    public async Task The_housekeeping_discrepancy_report_finds_skips_and_sleeps_from_the_room_count()
    {
        var (h, day) = await HotelAsync();
        var admin = await Admin(h);
        await InHouseAsync(h, admin, day, "101");
        var (hk, _) = await As(SystemRoles.Housekeeping, h);
        var sheet = await OkAsync<RoomCountSheet>(await hk.GetAsync("/api/v1/housekeeping/room-counts", Ct));
        sheet.BusinessDate.ShouldBe(day);
        sheet.Rooms.Count.ShouldBe(4);
        await ErrorAsync(await hk.PostAsJsonAsync("/api/v1/housekeeping/room-counts", new RoomCountRequest(
            [new RoomCountLine(await RoomAsync(h, "102"), ObservedOccupancy.Vacant, 2, null)]), Ct), HttpStatusCode.BadRequest);
        await OkAsync<RoomCountSheet>(await hk.PostAsJsonAsync("/api/v1/housekeeping/room-counts", new RoomCountRequest(
        [
            new RoomCountLine(await RoomAsync(h, "101"), ObservedOccupancy.Vacant, null, "Bed not used"),
            new RoomCountLine(await RoomAsync(h, "102"), ObservedOccupancy.Occupied, 1, "Luggage in room"),
            new RoomCountLine(await RoomAsync(h, "103"), ObservedOccupancy.Vacant, null, null),
        ]), Ct));

        var report = await OkAsync<ReportResult>(await admin.GetAsync($"/api/v1/reports/{ReportNames.HousekeepingDiscrepancies}", Ct));
        var rows = report.Rows.Items.Select(r => (Room: r.Cells[0], Kind: r.Cells[2])).ToList();
        rows.ShouldContain(("101", "Skip"));
        rows.ShouldContain(("102", "Sleep"));
        rows.ShouldContain(("201", "NotCounted"));
        rows.ShouldNotContain(r => r.Room == "103");
    }

    // ---------- Shifts (6g) ----------

    [Fact]
    public async Task A_shift_counts_its_cash_and_a_large_variance_needs_a_supervisor()
    {
        var (h, day) = await HotelAsync();
        var admin = await Admin(h);
        var (desk, deskId) = await As(SystemRoles.FrontOffice, h);
        var (next, nextId) = await As(SystemRoles.FrontOffice, h);
        var id = await InHouseAsync(h, admin, day, "101");

        var opened = await OkAsync<ShiftDetails>(await desk.PostAsJsonAsync("/api/v1/shifts/open", new OpenShiftRequest(ShiftKind.Cashier, 100m), Ct));
        await ErrorAsync(await desk.PostAsJsonAsync("/api/v1/shifts/open", new OpenShiftRequest(ShiftKind.Cashier, 0m), Ct), HttpStatusCode.Conflict,
            "shift_already_open");
        var folio = await h.WithDbAsync(app, db => db.Folios.Where(f => f.ReservationId == id).Select(f => f.Id).FirstAsync(Ct));
        await OkAsync<PostingResponse>(await desk.PostAsJsonAsync($"/api/v1/folios/{folio}/payments",
            new PaymentRequest(PaymentMethod.Cash, 80m, null, null, null), Ct));

        var current = await OkAsync<CurrentShift>(await desk.GetAsync("/api/v1/shifts/current", Ct));
        current.Open!.Totals.CashIn.ShouldBe(80m);
        current.Open.Totals.ExpectedCash.ShouldBe(180m);
        (await OkAsync<NightAuditStatus>(await admin.GetAsync($"{Audit}/status", Ct))).Warnings.Select(w => w.Code).ShouldContain("open_shifts");

        // Over by 120: a reason is required, and above MYR 50 a supervisor signs off.
        await ErrorAsync(await desk.PostAsJsonAsync($"/api/v1/shifts/{opened.Shift.Id}/close", new CloseShiftRequest(300m, null, null, null), Ct),
            HttpStatusCode.UnprocessableEntity, "variance_reason_required");
        var closed = await OkAsync<ShiftDetails>(await desk.PostAsJsonAsync($"/api/v1/shifts/{opened.Shift.Id}/close",
            new CloseShiftRequest(300m, "Float topped up from the safe", "Room 101 asked for a late check-out", nextId), Ct));
        closed.Shift.Status.ShouldBe(ShiftStatus.Closed);
        closed.Shift.Variance.ShouldBe(120m);
        closed.Shift.NeedsSignOff.ShouldBeTrue();

        await ErrorAsync(await desk.PostAsync($"/api/v1/shifts/{opened.Shift.Id}/sign-off", null, Ct), HttpStatusCode.Forbidden);
        var handed = await OkAsync<CurrentShift>(await next.GetAsync("/api/v1/shifts/current", Ct));
        handed.HandedToMe.Single().HandoverNotes.ShouldBe("Room 101 asked for a late check-out");
        (await OkAsync<ShiftDetails>(await next.PostAsync($"/api/v1/shifts/{opened.Shift.Id}/acknowledge", null, Ct))).Shift.AcknowledgedAtUtc.ShouldNotBeNull();
        var signed = await OkAsync<ShiftDetails>(await admin.PostAsync($"/api/v1/shifts/{opened.Shift.Id}/sign-off", null, Ct));
        signed.Shift.Status.ShouldBe(ShiftStatus.SignedOff);

        var report = await OkAsync<ReportResult>(await admin.GetAsync($"/api/v1/reports/{ReportNames.Shifts}", Ct));
        report.Rows.TotalCount.ShouldBe(1);
        deskId.ShouldNotBe(nextId);
    }

    // ---------- Demo data (approved default 15) ----------

    [Fact]
    public async Task The_demo_seeder_closes_two_days_and_adds_a_shift_and_a_room_count_once()
    {
        var (h, _) = await HotelAsync(daysBack: 0);
        var admin = await Admin(h);
        await InHouseAsync(h, admin, h.Today, "101");

        async Task<int> SeedAsync()
        {
            await using var scope = app.Api.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<Pms.Infrastructure.Web.PropertyContext>().PropertyId = h.PropertyId;
            return await scope.ServiceProvider.GetRequiredService<Pms.Application.Features.Reporting.IReportingDemoSeeder>().SeedAsync(h.PropertyId, Ct);
        }
        (await SeedAsync()).ShouldBe(4);
        (await SeedAsync()).ShouldBe(0);

        (await h.WithDbAsync(app, db => db.DailyStatistics.CountAsync(Ct))).ShouldBe(2);
        (await StoredDateAsync(h)).ShouldBe(h.Today);
        var dashboard = await OkAsync<KpiDashboard>(await admin.GetAsync("/api/v1/kpis/dashboard", Ct));
        dashboard.LastClosedDay!.From.ShouldBe(h.Today.AddDays(-1));
        dashboard.LastClosedDay.Current.RoomsSold.ShouldBe(3); // 71 % of 4 rooms
        var hk = await OkAsync<ReportResult>(await admin.GetAsync($"/api/v1/reports/{ReportNames.HousekeepingDiscrepancies}", Ct));
        hk.Rows.Items.Select(r => r.Cells[2]).ShouldContain("Skip");
        hk.Rows.Items.Select(r => r.Cells[2]).ShouldContain("Sleep");
        (await OkAsync<ReportResult>(await admin.GetAsync($"/api/v1/reports/{ReportNames.Shifts}?from={h.Today.AddDays(-1):yyyy-MM-dd}&to={h.Today:yyyy-MM-dd}", Ct)))
            .Rows.TotalCount.ShouldBe(1);
        // The next audit closes today, not a demo day.
        (await OkAsync<NightAuditStatus>(await admin.GetAsync($"{Audit}/status", Ct))).BusinessDate.ShouldBe(h.Today);
    }

    [Fact]
    public async Task A_complimentary_stay_is_occupied_but_not_sold()
    {
        var (h, day) = await HotelAsync();
        var admin = await Admin(h);
        var plan = await OkAsync<Pms.Contracts.Rates.RatePlanDetail>(await admin.GetAsync($"/api/v1/rate-plans/{h.NonRef}", Ct));
        plan.RoomUse.ShouldBe(Pms.Contracts.Rates.RoomUse.Revenue);
        var update = new Pms.Contracts.Rates.UpdateRatePlanRequest
        {
            Code = plan.Code, Name = plan.Name, Description = plan.Description, Type = plan.Type, MealPlan = plan.MealPlan,
            RoomUse = Pms.Contracts.Rates.RoomUse.Complimentary, ValidFrom = plan.ValidFrom, ValidTo = plan.ValidTo, Channels = plan.Channels,
            TaxInclusive = plan.TaxInclusive, UseDynamicPricing = plan.UseDynamicPricing, CancellationPolicyId = plan.CancellationPolicyId,
            DepositPolicyId = plan.DepositPolicyId, SortOrder = plan.SortOrder, RoomTypes = plan.RoomTypes, IsActive = true, Version = plan.Version,
        };
        (await admin.PutAsJsonAsync($"/api/v1/rate-plans/{h.NonRef}", update, Ct)).IsSuccessStatusCode.ShouldBeTrue();
        (await OkAsync<Pms.Contracts.Rates.RatePlanDetail>(await admin.GetAsync($"/api/v1/rate-plans/{h.NonRef}", Ct))).RoomUse
            .ShouldBe(Pms.Contracts.Rates.RoomUse.Complimentary);

        await InHouseAsync(h, admin, day, "101");
        await InHouseAsync(h, admin, day, "102", booking: h.Booking(day, 2, ratePlan: h.NonRef));
        (await RunAuditAsync(admin, reason: null)).Run.Status.ShouldBe(AuditRunStatus.Completed);

        var stats = await h.WithDbAsync(app, db => db.DailyStatistics.SingleAsync(Ct));
        stats.OccupiedRooms.ShouldBe(2);
        stats.CompRooms.ShouldBe(1);
        stats.RoomsSold.ShouldBe(1);
        var kpi = await OkAsync<KpiReport>(await admin.GetAsync($"/api/v1/kpis?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct));
        kpi.Total.Current.Occupancy.ShouldBe(25m);
        kpi.Total.Current.OccupancyInclComp.ShouldBe(50m);
    }
}
