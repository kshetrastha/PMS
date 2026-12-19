using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Security;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;
using RoomOperationalStatus = Pms.Domain.Rooms.RoomOperationalStatus;
using RoomStatusPeriod = Pms.Domain.Rooms.RoomStatusPeriod;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using D = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.IntegrationTests;

/// <summary>
/// Phase 6: the front desk against PostgreSQL. Each test has a hotel of its own (STD 101–103 at MYR 200, ONE 201 at MYR 300, no taxes).
/// Unless a test says otherwise the property asks for no identity documents, so a test only meets the checks it is about.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class FrontDeskApiTests(PmsAppFixture app)
{
    private const string Card = "tok_visa_4242";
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

    private static async Task<JsonElement> ErrorAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(status, body);
        var json = JsonDocument.Parse(body).RootElement;
        if (code is not null) json.GetProperty("errorCode").GetString().ShouldBe(code);
        return json;
    }

    private async Task<ReservationHotel> HotelAsync(R.GuaranteeType? _ = null)
    {
        var h = await ReservationHotel.CreateAsync(app);
        await SettingsAsync(h, s => s with { IdRequirement = IdRequirement.None });
        return h;
    }

    private async Task SettingsAsync(ReservationHotel h, Func<UpdateFrontDeskSettingsRequest, UpdateFrontDeskSettingsRequest> change)
    {
        var c = await Admin(h);
        var s = await OkAsync<FrontDeskSettings>(await c.GetAsync("/api/v1/front-desk/settings", Ct));
        var r = change(new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime, s.AutoAssignTime, s.IdRequirement, s.RequireIdScan, s.AllowEarlyCheckIn,
            s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold));
        await OkAsync<FrontDeskSettings>(await c.PutAsJsonAsync("/api/v1/front-desk/settings", r, Ct));
    }

    private static async Task<Guid> BookAsync(HttpClient c, CreateReservationRequest r) =>
        (await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync("/api/v1/reservations", r, Ct), HttpStatusCode.Created)).Id;

    private Task<List<(Guid Id, int Number)>> LinesAsync(ReservationHotel h, Guid reservationId) =>
        h.WithDbAsync(app, async db => (await db.ReservationRooms.Where(l => l.ReservationId == reservationId && !l.IsCancelled).OrderBy(l => l.LineNumber)
            .Select(l => new { l.Id, l.LineNumber }).ToListAsync(Ct)).Select(x => (x.Id, x.LineNumber)).ToList());

    private Task<Guid> RoomAsync(ReservationHotel h, string number) =>
        h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == number).Select(r => r.Id).SingleAsync(Ct));

    private static Task<HttpResponseMessage> AssignAsync(HttpClient c, Guid res, Guid line, Guid room, string? reason = null, bool force = false) =>
        c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{res}/rooms/{line}/assign", new AssignRoomRequest(room, reason, force), Ct);

    private async Task<Guid> ArrivalAssignedAsync(ReservationHotel h, HttpClient c, string roomNumber = "101", int nights = 1,
        GuaranteeType guarantee = GuaranteeType.CardOnFile)
    {
        var booking = h.Booking(h.Today, nights);
        booking.Guarantee = guarantee;
        var id = await BookAsync(c, booking);
        var line = (await LinesAsync(h, id))[0].Id;
        await OkAsync<AssignRoomResponse>(await AssignAsync(c, id, line, await RoomAsync(h, roomNumber)));
        return id;
    }

    private static Task<HttpResponseMessage> CheckInAsync(HttpClient c, Guid id, CheckInRequest? r = null) =>
        c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-in", r ?? new CheckInRequest(), Ct);

    private static async Task PostTonightAsync(HttpClient c) =>
        await OkAsync<RoomChargeRunResponse>(await c.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct));

    // ---------- Room assignment (1c) ----------

    [Fact]
    public async Task Suggestions_rank_same_type_ready_rooms_first_and_a_room_cannot_be_given_twice_for_overlapping_nights()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var a = await BookAsync(c, h.Booking(h.Today.AddDays(2), 3));
        var b = await BookAsync(c, h.Booking(h.Today.AddDays(4), 2));
        var lineA = (await LinesAsync(h, a))[0].Id;
        var lineB = (await LinesAsync(h, b))[0].Id;

        var s = await OkAsync<RoomSuggestionsResponse>(await c.GetAsync($"/api/v1/front-desk/reservations/{a}/rooms/{lineA}/suggestions?includeUpgrades=true", Ct));
        s.Rooms.Select(r => r.RoomNumber).ShouldBe(["101", "102", "103", "201"]);
        s.Rooms[^1].IsUpgrade.ShouldBeTrue();

        var r101 = await RoomAsync(h, "101");
        await OkAsync<AssignRoomResponse>(await AssignAsync(c, a, lineA, r101));
        await ErrorAsync(await AssignAsync(c, b, lineB, r101), HttpStatusCode.Conflict, "room_unavailable");
        (await OkAsync<RoomSuggestionsResponse>(await c.GetAsync($"/api/v1/front-desk/reservations/{b}/rooms/{lineB}/suggestions", Ct)))
            .Rooms.Select(r => r.RoomNumber).ShouldNotContain("101");

        // A stay that starts on A's departure day does not overlap.
        var after = await BookAsync(c, h.Booking(h.Today.AddDays(5), 1));
        await OkAsync<AssignRoomResponse>(await AssignAsync(c, after, (await LinesAsync(h, after))[0].Id, r101));
    }

    [Fact]
    public async Task Two_parallel_assignments_of_one_room_give_it_to_only_one_booking()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var a = await BookAsync(c, h.Booking(h.Today.AddDays(3), 2));
        var b = await BookAsync(c, h.Booking(h.Today.AddDays(3), 2));
        var room = await RoomAsync(h, "102");
        var la = (await LinesAsync(h, a))[0].Id;
        var lb = (await LinesAsync(h, b))[0].Id;
        var c2 = await Admin(h);

        var results = await Task.WhenAll(AssignAsync(c, a, la, room), AssignAsync(c2, b, lb, room));
        results.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        results.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        (await h.WithDbAsync(app, db => db.ReservationRooms.CountAsync(l => l.AssignedRoomId == room, Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task Out_of_order_rooms_are_refused_and_dirty_rooms_need_force_on_the_arrival_date()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var r102 = await RoomAsync(h, "102");
        await h.WithDbAsync(app, async db =>
        {
            db.RoomStatusPeriods.Add(new RoomStatusPeriod(h.PropertyId, r102, RoomOperationalStatus.OutOfOrder, h.Today, h.Today.AddDays(5), "Leak", h.Today));
            return await db.SaveChangesAsync(Ct);
        });
        var id = await BookAsync(c, h.Booking(h.Today, 2));
        var line = (await LinesAsync(h, id))[0].Id;
        await ErrorAsync(await AssignAsync(c, id, line, r102), HttpStatusCode.Conflict, "room_unavailable");

        var r103 = await RoomAsync(h, "103");
        (await c.PostAsJsonAsync($"/api/v1/rooms/{r103}/housekeeping-state", new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ErrorAsync(await AssignAsync(c, id, line, r103), (HttpStatusCode)422, "room_not_ready");
        var forced = await OkAsync<AssignRoomResponse>(await AssignAsync(c, id, line, r103, force: true));
        forced.Warnings.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task An_upgrade_needs_a_reason_moves_the_line_to_the_new_type_and_keeps_the_price()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var id = await BookAsync(c, h.Booking(h.Today.AddDays(1), 2));
        var line = (await LinesAsync(h, id))[0].Id;
        var suite = await RoomAsync(h, "201");
        var before = await OkAsync<ReservationResponse>(await c.GetAsync($"/api/v1/reservations/{id}", Ct));

        await ErrorAsync(await AssignAsync(c, id, line, suite), HttpStatusCode.BadRequest);
        var done = await OkAsync<AssignRoomResponse>(await AssignAsync(c, id, line, suite, "Loyal guest"));
        done.Upgraded.ShouldBeTrue();

        var after = await OkAsync<ReservationResponse>(await c.GetAsync($"/api/v1/reservations/{id}", Ct));
        after.Total.ShouldBe(before.Total);
        var stored = await h.WithDbAsync(app, db => db.ReservationRooms.SingleAsync(l => l.Id == line, Ct));
        stored.RoomTypeId.ShouldBe(h.One);
        stored.OriginalRoomTypeId.ShouldBe(h.Std);
        stored.UpgradeReason.ShouldBe("Loyal guest");
        (await ReservationHotel.DayAsync(c, h.One, h.Today.AddDays(1))).Available.ShouldBe(0);
    }

    [Fact]
    public async Task Auto_assign_gives_same_type_rooms_only_and_reports_what_it_could_not_assign()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var tomorrow = h.Today.AddDays(1);
        var std = await BookAsync(c, h.Booking(tomorrow, 1, rooms: 2));
        var one = await BookAsync(c, h.Booking(tomorrow, 1, roomType: h.One));
        // The only suite is blocked, so the ONE booking cannot be served without an upgrade.
        var suite = await RoomAsync(h, "201");
        await h.WithDbAsync(app, async db =>
        {
            db.RoomStatusPeriods.Add(new RoomStatusPeriod(h.PropertyId, suite, RoomOperationalStatus.OutOfOrder, tomorrow, tomorrow, "Paint", h.Today));
            return await db.SaveChangesAsync(Ct);
        });

        var result = await OkAsync<AutoAssignResponse>(await c.PostAsJsonAsync("/api/v1/front-desk/auto-assign", new AutoAssignRequest(null), Ct));
        result.Date.ShouldBe(tomorrow);
        result.Assigned.ShouldBe(2);
        result.NotAssigned.ShouldBe(1);
        result.Lines.Single(l => l.RoomNumber is null).ReservationId.ShouldBe(one);
        var assigned = await h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == std).Select(l => l.AssignedRoomId).ToListAsync(Ct));
        assigned.ShouldAllBe(x => x != null);
        assigned.Distinct().Count().ShouldBe(2);

        // A second run changes nothing.
        (await OkAsync<AutoAssignResponse>(await c.PostAsJsonAsync("/api/v1/front-desk/auto-assign", new AutoAssignRequest(null), Ct))).Assigned.ShouldBe(0);
    }

    // ---------- Check-in (1a, 1d) ----------

    [Fact]
    public async Task Check_in_reports_every_failed_pre_check_at_once()
    {
        var h = await HotelAsync();
        await SettingsAsync(h, s => s with { IdRequirement = IdRequirement.AllAdults });
        var c = await Admin(h);
        var id = await BookAsync(c, h.Booking(h.Today, 1));

        var report = await OkAsync<CheckInReport>(await c.GetAsync($"/api/v1/front-desk/reservations/{id}/check-in", Ct));
        report.CanCheckIn.ShouldBeFalse();
        report.Checks.Where(x => !x.Passed).Select(x => x.Code).ShouldBe(["room_not_assigned", "id_required"], ignoreOrder: true);

        var error = await ErrorAsync(await CheckInAsync(c, id), (HttpStatusCode)422, "room_not_assigned");
        var errors = error.GetProperty("errors");
        errors.TryGetProperty("room_not_assigned", out _).ShouldBeTrue();
        errors.TryGetProperty("id_required", out _).ShouldBeTrue();
        (await h.WithDbAsync(app, db => db.Reservations.Where(r => r.Id == id).Select(r => r.Status).SingleAsync(Ct))).ShouldBe(R.ReservationStatus.Confirmed);

        // Not the arrival date.
        var later = await BookAsync(c, h.Booking(h.Today.AddDays(2), 1));
        await ErrorAsync(await CheckInAsync(c, later), (HttpStatusCode)422);
    }

    [Fact]
    public async Task Check_in_opens_folios_applies_deposits_holds_the_card_and_prints_a_registration_card()
    {
        var h = await HotelAsync();
        await SettingsAsync(h, s => s with { IdRequirement = IdRequirement.PrimaryGuest, RegistrationTerms = "Check-out is at noon." });
        var c = await As(SystemRoles.FrontOffice, h);
        var id = await ArrivalAssignedAsync(h, c, nights: 2);
        (await c.PostAsJsonAsync($"/api/v1/reservations/{id}/deposits", new TakeDepositRequest(PaymentMethod.Cash, 150m, null, null), Ct))
            .IsSuccessStatusCode.ShouldBeTrue();

        // The booker's passport.
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Passport"), "Type" }, { new StringContent("GB"), "IssuingCountryCode" }, { new StringContent("P1234567"), "Number" },
            { new StringContent(h.Today.AddYears(3).ToString("yyyy-MM-dd")), "ExpiryDate" },
        };
        (await c.PostAsync($"/api/v1/guests/{h.Booker}/documents", form, Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var report = await OkAsync<CheckInReport>(await c.GetAsync($"/api/v1/front-desk/reservations/{id}/check-in", Ct));
        report.CanCheckIn.ShouldBeTrue();
        var doc = report.Guests.Single().Documents.Single();
        doc.Counts.ShouldBeTrue();
        report.SuggestedPreAuthorization.ShouldBe(400m - 150m + 2 * 50m);

        // Without the verified document the ID check fails.
        await ErrorAsync(await CheckInAsync(c, id), (HttpStatusCode)422, "id_required");

        var done = await OkAsync<CheckInResponse>(await CheckInAsync(c, id, new CheckInRequest
        {
            VerifiedDocuments = [new VerifiedDocument(h.Booker, doc.DocumentId)], PreAuthorization = new PreAuthorizationRequest(Card, null),
        }));
        done.FolioIds.Count.ShouldBe(1);
        done.DepositApplied.ShouldBe(150m);
        done.PreAuthorizationId.ShouldNotBeNull();

        await h.WithDbAsync(app, async db =>
        {
            (await db.Reservations.SingleAsync(r => r.Id == id, Ct)).Status.ShouldBe(R.ReservationStatus.CheckedIn);
            var auth = await db.PaymentAuthorizations.SingleAsync(a => a.ReservationId == id, Ct);
            auth.Amount.ShouldBe(350m);
            auth.GatewayReference.ShouldStartWith("fakeauth_");
            auth.CardLast4.ShouldBe("4242");
            var record = await db.CheckInRecords.SingleAsync(r => r.ReservationId == id, Ct);
            record.VerifiedDocumentsJson.ShouldContain(doc.DocumentId.ToString());
            (await db.FolioEntries.Where(e => e.FolioId == done.FolioIds[0]).SumAsync(e => e.Debit - e.Credit, Ct)).ShouldBe(-150m);
            return 0;
        });

        var pdf = await c.GetAsync($"/api/v1/front-desk/reservations/{id}/registration-card", Ct);
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        (await pdf.Content.ReadAsByteArrayAsync(Ct))[..5].ShouldBe("%PDF-"u8.ToArray());

        // Checked in twice: refused.
        await ErrorAsync(await CheckInAsync(c, id), (HttpStatusCode)422);
    }

    [Fact]
    public async Task A_declined_pre_authorisation_leaves_the_booking_untouched()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var id = await ArrivalAssignedAsync(h, c);
        await ErrorAsync(await CheckInAsync(c, id, new CheckInRequest { PreAuthorization = new PreAuthorizationRequest("decline_insufficient_funds", null) }),
            HttpStatusCode.PaymentRequired);
        await h.WithDbAsync(app, async db =>
        {
            (await db.Reservations.SingleAsync(r => r.Id == id, Ct)).Status.ShouldBe(R.ReservationStatus.Confirmed);
            (await db.Folios.CountAsync(f => f.ReservationId == id, Ct)).ShouldBe(0);
            (await db.CheckInRecords.CountAsync(r => r.ReservationId == id, Ct)).ShouldBe(0);
            return 0;
        });
    }

    // ---------- Check-out (1b) ----------

    [Fact]
    public async Task Check_out_needs_zero_balances_then_invoices_closes_the_folio_and_leaves_the_room_dirty()
    {
        var h = await HotelAsync();
        var c = await As(SystemRoles.FrontOffice, h);
        var id = await ArrivalAssignedAsync(h, c, "102", nights: 2);
        await OkAsync<CheckInResponse>(await CheckInAsync(c, id));
        await PostTonightAsync(await Admin(h));

        var summary = await OkAsync<CheckOutSummary>(await c.GetAsync($"/api/v1/front-desk/reservations/{id}/check-out", Ct));
        summary.EarlyDeparture.ShouldBeTrue();
        summary.TotalBalance.ShouldBe(200m);
        summary.CanExpress.ShouldBeFalse();
        var w = summary.Windows.Single();

        await ErrorAsync(await c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-out",
            new CheckOutRequest { EarlyDepartureReason = "Flight changed" }, Ct), HttpStatusCode.Conflict, "balance_due");
        await ErrorAsync(await c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-out", new CheckOutRequest
        {
            Settlements = [new SettlementRequest(w.FolioId, 1, PaymentMethod.Cash, 200m)],
        }, Ct), HttpStatusCode.BadRequest);

        var done = await OkAsync<CheckOutResponse>(await c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-out", new CheckOutRequest
        {
            Settlements = [new SettlementRequest(w.FolioId, 1, PaymentMethod.Cash, 200m)], EarlyDepartureReason = "Flight changed",
        }, Ct));
        done.Invoices.Count.ShouldBe(1);
        done.ClosedFolioIds.ShouldBe([w.FolioId]);

        await h.WithDbAsync(app, async db =>
        {
            (await db.Reservations.SingleAsync(r => r.Id == id, Ct)).Status.ShouldBe(R.ReservationStatus.CheckedOut);
            (await db.Folios.SingleAsync(f => f.Id == w.FolioId, Ct)).Status.ShouldBe(D.FolioStatus.Closed);
            (await db.Rooms.SingleAsync(r => r.RoomNumber == "102", Ct)).HousekeepingState.ShouldBe(Pms.Domain.Rooms.HousekeepingState.Dirty);
            var record = await db.CheckOutRecords.SingleAsync(r => r.ReservationId == id, Ct);
            record.EarlyDepartureReason.ShouldBe("Flight changed");
            record.Express.ShouldBeFalse();
            return 0;
        });
    }

    [Fact]
    public async Task Express_check_out_captures_the_pre_authorisation_and_releases_the_rest()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var id = await ArrivalAssignedAsync(h, c);
        await OkAsync<CheckInResponse>(await CheckInAsync(c, id, new CheckInRequest { PreAuthorization = new PreAuthorizationRequest(Card, 300m) }));
        await PostTonightAsync(c);

        var summary = await OkAsync<CheckOutSummary>(await c.GetAsync($"/api/v1/front-desk/reservations/{id}/check-out", Ct));
        summary.CanExpress.ShouldBeTrue();
        var done = await OkAsync<CheckOutResponse>(await c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/express-check-out",
            new ExpressCheckOutRequest("Left early"), Ct));
        done.Captured.ShouldBe(200m);
        done.Released.ShouldBe(100m);
        await h.WithDbAsync(app, async db =>
        {
            var auth = await db.PaymentAuthorizations.SingleAsync(a => a.ReservationId == id, Ct);
            auth.CapturedAmount.ShouldBe(200m);
            (await db.CheckOutRecords.SingleAsync(r => r.ReservationId == id, Ct)).Express.ShouldBeTrue();
            return 0;
        });
    }

    [Fact]
    public async Task City_ledger_needs_its_permission_and_a_company_payee()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var id = await ArrivalAssignedAsync(h, admin);
        var folio = (await OkAsync<CheckInResponse>(await CheckInAsync(admin, id))).FolioIds[0];
        await PostTonightAsync(admin);
        var request = new CheckOutRequest { CityLedger = [new CityLedgerRequest(folio, 1)], EarlyDepartureReason = "Left early" };

        var desk = await As(SystemRoles.FrontOffice, h);
        await ErrorAsync(await desk.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-out", request, Ct), HttpStatusCode.Forbidden);
        // The window is paid by the guest.
        await ErrorAsync(await admin.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-out", request, Ct), (HttpStatusCode)422);
        (await h.WithDbAsync(app, db => db.Reservations.Where(r => r.Id == id).Select(r => r.Status).SingleAsync(Ct))).ShouldBe(R.ReservationStatus.CheckedIn);
    }

    // ---------- Walk-in (1e) ----------

    [Fact]
    public async Task A_walk_in_books_captures_id_assigns_pays_and_checks_in_in_one_call()
    {
        var h = await HotelAsync();
        await SettingsAsync(h, s => s with { IdRequirement = IdRequirement.PrimaryGuest });
        var c = await As(SystemRoles.FrontOffice, h);
        var done = await OkAsync<WalkInResponse>(await c.PostAsJsonAsync("/api/v1/front-desk/walk-ins", new WalkInRequest
        {
            RoomTypeId = h.Std, RatePlanId = h.Bar, Nights = 2, Adults = 1, ExpectedTotal = 400m,
            NewGuest = new WalkInGuest("Walk", "In", null, "+60123456789", "SG"),
            Documents = [new WalkInDocument(null, Pms.Contracts.Guests.IdentityDocumentType.Passport, "SG", "E1234567X", h.Today.AddYears(2))],
            PaymentMethod = PaymentMethod.Card, PaymentAmount = 400m, CardToken = Card,
        }, Ct));
        done.Total.ShouldBe(400m);
        done.RoomNumber.ShouldBe("101");

        await h.WithDbAsync(app, async db =>
        {
            var res = await db.Reservations.SingleAsync(r => r.Id == done.ReservationId, Ct);
            res.Status.ShouldBe(R.ReservationStatus.CheckedIn);
            res.Arrival.ShouldBe(h.Today);
            res.BookerGuestId.ShouldBe(done.GuestId);
            (await db.CheckInRecords.SingleAsync(r => r.ReservationId == res.Id, Ct)).WalkIn.ShouldBeTrue();
            (await db.GuestIdentityDocuments.CountAsync(d => d.GuestId == done.GuestId, Ct)).ShouldBe(1);
            (await db.FolioEntries.Where(e => e.FolioId == done.FolioIds[0]).SumAsync(e => e.Debit - e.Credit, Ct)).ShouldBe(-400m);
            return 0;
        });
    }

    [Fact]
    public async Task A_walk_in_for_two_adults_names_and_documents_the_second_adult_when_all_adults_need_id()
    {
        var h = await HotelAsync();
        await SettingsAsync(h, s => s with { IdRequirement = IdRequirement.AllAdults });
        var c = await As(SystemRoles.FrontOffice, h);
        var passport = Pms.Contracts.Guests.IdentityDocumentType.Passport;
        WalkInRequest Request(List<WalkInCompanion> companions) => new()
        {
            RoomTypeId = h.Std, RatePlanId = h.Bar, Nights = 1, Adults = 2,
            NewGuest = new WalkInGuest("Asha", "Rai", null, "+9779800000000", "NP"),
            Documents = [new WalkInDocument(null, passport, "NP", "PA1234567", h.Today.AddYears(3))],
            Companions = companions,
            PaymentMethod = PaymentMethod.Cash, PaymentAmount = 200m,
        };

        // Only the main guest: the second adult is unnamed, so check-in stops (the walk-in form used to have no way to add them).
        await ErrorAsync(await c.PostAsJsonAsync("/api/v1/front-desk/walk-ins", Request([]), Ct), (HttpStatusCode)422, "id_required");

        // More other guests than the party allows.
        var tooMany = await c.PostAsJsonAsync("/api/v1/front-desk/walk-ins", Request(
            [new WalkInCompanion { FirstName = "A", LastName = "B" }, new WalkInCompanion { FirstName = "C", LastName = "D" }]), Ct);
        tooMany.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // A companion with neither a guest nor a name.
        var nameless = await c.PostAsJsonAsync("/api/v1/front-desk/walk-ins", Request([new WalkInCompanion()]), Ct);
        nameless.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await nameless.Content.ReadAsStringAsync(Ct)).ShouldContain("Companions[0].FirstName");

        var done = await OkAsync<WalkInResponse>(await c.PostAsJsonAsync("/api/v1/front-desk/walk-ins", Request(
        [
            new WalkInCompanion { FirstName = "Bikash", LastName = "Rai", NationalityCode = "np",
                Document = new WalkInCompanionDocument(passport, "np", "PB7654321", h.Today.AddYears(4)) },
        ]), Ct));

        await h.WithDbAsync(app, async db =>
        {
            var res = await db.Reservations.Include(r => r.Rooms).ThenInclude(l => l.Guests).SingleAsync(r => r.Id == done.ReservationId, Ct);
            res.Status.ShouldBe(R.ReservationStatus.CheckedIn);
            var guestIds = res.Rooms.Single().Guests.Select(g => g.GuestId).ToList();
            guestIds.Count.ShouldBe(2);
            guestIds.ShouldContain(done.GuestId);
            var companion = await db.Guests.SingleAsync(g => g.Id == guestIds.Single(id => id != done.GuestId), Ct);
            companion.LastName.ShouldBe("Rai");
            companion.NationalityCode.ShouldBe("NP");
            (await db.GuestIdentityDocuments.CountAsync(d => d.GuestId == companion.Id, Ct)).ShouldBe(1);
            return 0;
        });
    }

    [Fact]
    public async Task A_walk_in_that_fails_a_step_leaves_nothing_behind()
    {
        var h = await HotelAsync();
        await SettingsAsync(h, s => s with { IdRequirement = IdRequirement.PrimaryGuest });
        var c = await Admin(h);
        var guests = await h.WithDbAsync(app, db => db.Guests.CountAsync(Ct));
        var reservations = await h.WithDbAsync(app, db => db.Reservations.CountAsync(Ct));

        // No document: the check-in pre-check fails after the guest, booking, room and payment steps.
        await ErrorAsync(await c.PostAsJsonAsync("/api/v1/front-desk/walk-ins", new WalkInRequest
        {
            RoomTypeId = h.Std, RatePlanId = h.Bar, Nights = 1, NewGuest = new WalkInGuest("No", "Papers", null, null, "GB"),
            PaymentMethod = PaymentMethod.Cash, PaymentAmount = 200m,
        }, Ct), (HttpStatusCode)422, "id_required");

        (await h.WithDbAsync(app, db => db.Guests.CountAsync(Ct))).ShouldBe(guests);
        (await h.WithDbAsync(app, db => db.Reservations.CountAsync(Ct))).ShouldBe(reservations);
        (await h.WithDbAsync(app, db => db.AdvanceDepositEntries.CountAsync(Ct))).ShouldBe(0);
    }

    // ---------- No-shows (1f) ----------

    /// <summary>Check-in from midnight and a cut-off one minute later: every arrival of the business date is past its cut-off.</summary>
    private async Task CutOffPassedAsync(ReservationHotel h)
    {
        await h.WithDbAsync(app, async db =>
        {
            var p = await db.Properties.SingleAsync(x => x.Id == h.PropertyId, Ct);
            p.SetTimes(new TimeOnly(0, 0), p.CheckOutTime, p.NightAuditCutoffTime);
            return await db.SaveChangesAsync(Ct);
        });
        await SettingsAsync(h, s => s with { NoShowCutoffTime = new TimeOnly(0, 1) });
    }

    [Fact]
    public async Task The_no_show_job_charges_guaranteed_bookings_once_frees_inventory_and_undo_reverses_the_penalty()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        var guaranteed = await BookAsync(c, h.Booking(h.Today, 2, ratePlan: h.NonRef));
        var openBooking = h.Booking(h.Today, 1);
        openBooking.Guarantee = GuaranteeType.None;
        var open = await BookAsync(c, openBooking);
        (await ReservationHotel.DayAsync(c, h.Std, h.Today)).Available.ShouldBe(1);

        // Before the cut-off nothing happens.
        (await h.RunJobAsync(app, "no-show")).ShouldBe(0);
        await CutOffPassedAsync(h);
        (await h.RunJobAsync(app, "no-show")).ShouldBe(2);
        (await h.RunJobAsync(app, "no-show")).ShouldBe(0);

        (await ReservationHotel.DayAsync(c, h.Std, h.Today)).Available.ShouldBe(3);
        Task<List<decimal>> Penalties(Guid id) => h.WithDbAsync(app, db =>
            (from e in db.FolioEntries
             join f in db.Folios on e.FolioId equals f.Id
             where f.ReservationId == id && e.Kind == D.EntryKind.Charge
             select e.Debit - e.Credit).ToListAsync(Ct));
        (await Penalties(guaranteed)).ShouldBe([360m]);
        (await Penalties(open)).ShouldBeEmpty();
        (await h.WithDbAsync(app, db => db.Reservations.Where(r => r.Id == open).Select(r => r.PenaltyAmount).SingleAsync(Ct))).ShouldBe(0m);

        var list = await OkAsync<PagedResponse<FrontDeskRow>>(await c.GetAsync("/api/v1/front-desk/lists?kind=NoShows&pending=false", Ct));
        list.Items.Select(x => x.ReservationId).ShouldBe([guaranteed, open], ignoreOrder: true);

        // Undo needs folio.adjust as well.
        var desk = await As(SystemRoles.FrontOffice, h);
        await ErrorAsync(await desk.PostAsJsonAsync($"/api/v1/front-desk/no-shows/{guaranteed}/undo", new ReasonRequest("Guest arrived late"), Ct),
            HttpStatusCode.Forbidden);
        (await c.PostAsJsonAsync($"/api/v1/front-desk/no-shows/{guaranteed}/undo", new ReasonRequest("Guest arrived late"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await h.WithDbAsync(app, async db =>
        {
            var res = await db.Reservations.SingleAsync(r => r.Id == guaranteed, Ct);
            res.Status.ShouldBe(R.ReservationStatus.Confirmed);
            res.PenaltyAmount.ShouldBeNull();
            var folioIds = await db.Folios.Where(f => f.ReservationId == guaranteed).Select(f => f.Id).ToListAsync(Ct);
            (await db.FolioEntries.Where(e => folioIds.Contains(e.FolioId)).SumAsync(e => e.Debit - e.Credit, Ct)).ShouldBe(0m);
            (await db.FolioEntries.CountAsync(e => folioIds.Contains(e.FolioId) && e.VoidOfEntryId != null, Ct)).ShouldBe(1);
            return 0;
        });
        (await ReservationHotel.DayAsync(c, h.Std, h.Today)).Available.ShouldBe(2);
    }

    // ---------- Dashboard and lists ----------

    [Fact]
    public async Task The_dashboard_and_lists_count_the_days_movements()
    {
        var h = await HotelAsync();
        var c = await Admin(h);
        await BookAsync(c, h.Booking(h.Today, 1));
        var inHouse = await ArrivalAssignedAsync(h, c, "103");
        await OkAsync<CheckInResponse>(await CheckInAsync(c, inHouse));
        var r101 = await RoomAsync(h, "101");
        await c.PostAsJsonAsync($"/api/v1/rooms/{r101}/housekeeping-state", new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct);

        var d = await OkAsync<FrontDeskDashboard>(await c.GetAsync("/api/v1/front-desk/dashboard", Ct));
        d.BusinessDate.ShouldBe(h.Today);
        d.ArrivalsExpected.ShouldBe(2);
        d.ArrivalsCheckedIn.ShouldBe(1);
        d.ArrivalsUnassigned.ShouldBe(1);
        d.InHouse.ShouldBe(1);
        d.RoomsNotReady.ShouldBe(1);
        d.RoomsNotReadyList.Single().RoomNumber.ShouldBe("101");

        var arrivals = await OkAsync<PagedResponse<FrontDeskRow>>(await c.GetAsync("/api/v1/front-desk/lists?kind=Arrivals&unassigned=true", Ct));
        arrivals.TotalCount.ShouldBe(1);
        arrivals.Items[0].AllAssigned.ShouldBeFalse();
        var house = await OkAsync<PagedResponse<FrontDeskRow>>(await c.GetAsync("/api/v1/front-desk/lists?kind=InHouse&sortBy=balance&sortDir=desc", Ct));
        house.Items.Single().RoomNumbers.ShouldBe("103");
        await ErrorAsync(await c.GetAsync("/api/v1/front-desk/lists?sortBy=nope", Ct), HttpStatusCode.BadRequest);
    }
}
