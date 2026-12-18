using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Security;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Reservations;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using D = Pms.Domain.Reservations;

namespace Pms.IntegrationTests;

/// <summary>Phase 4: reservations and inventory through the API against PostgreSQL. Each test books in a hotel of its own.</summary>
[Collection(PmsCollection.Name)]
public sealed class ReservationsApiTests(PmsAppFixture app)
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

    private static async Task<CreateReservationResponse> BookAsync(HttpClient c, CreateReservationRequest r) =>
        await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync("/api/v1/reservations", r, Ct), HttpStatusCode.Created);

    private static async Task<ReservationResponse> GetAsync(HttpClient c, Guid id) =>
        await OkAsync<ReservationResponse>(await c.GetAsync($"/api/v1/reservations/{id}", Ct));

    private static async Task ExpectErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        (await ApiHelpers.ErrorCodeAsync(response)).ShouldBe(code);
    }

    // ---------- Booking and price snapshot ----------

    [Fact]
    public async Task Booking_stores_a_price_snapshot_that_later_rate_changes_do_not_touch()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var arrival = h.Today.AddDays(10);

        var created = await BookAsync(c, h.Booking(arrival, 2));
        created.Status.ShouldBe(ReservationStatus.Confirmed);
        created.Total.ShouldBe(400m);
        created.ConfirmationNumber.ShouldStartWith("R");

        var res = await GetAsync(c, created.Id);
        res.Rooms.Single().Nights.Select(n => n.Price).ShouldBe([200m, 200m]);
        res.Rooms.Single().CancellationPolicyName.ShouldBe("Free until 24 h before");
        res.Rooms.Single().Guests.Single().GuestId.ShouldBe(h.Booker);
        res.History.Single().To.ShouldBe(ReservationStatus.Confirmed);
        res.AllowedTransitions.ShouldBe([ReservationStatus.CheckedIn, ReservationStatus.Cancelled, ReservationStatus.NoShow], ignoreOrder: true);

        // Raise BAR to 999 after booking: the stored nights keep 200.
        await h.WithDbAsync(app, async db =>
        {
            var plan = await db.RatePlans.Include(p => p.RoomTypes).SingleAsync(p => p.Id == h.Bar, Ct);
            plan.SetPrices([(h.Std, new Money(999, "MYR"), new Money(50, "MYR"), new Money(25, "MYR")),
                (h.One, new Money(300, "MYR"), new Money(50, "MYR"), new Money(25, "MYR"))]);
            return await db.SaveChangesAsync(Ct);
        });
        (await GetAsync(c, created.Id)).Total.ShouldBe(400m);

        // Extending by one night keeps the two stored nights and prices only the new one at today's rate.
        var update = Update(res, arrival, arrival.AddDays(3), "Guest stays longer");
        (await c.PutAsJsonAsync($"/api/v1/reservations/{created.Id}", update, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var extended = await GetAsync(c, created.Id);
        extended.Rooms.Single().Nights.Select(n => n.Price).ShouldBe([200m, 200m, 999m]);
        extended.Total.ShouldBe(1399m);

        // The change is audited, with the reason.
        var audits = await h.WithDbAsync(app, db => db.AuditLogs.Where(a => a.EntityName == "Reservation" && a.EntityId == created.Id.ToString())
            .Select(a => a.NewValues).ToListAsync(Ct));
        audits.ShouldContain(v => v != null && v.Contains("Guest stays longer"));
    }

    private static UpdateReservationRequest Update(ReservationResponse r, DateOnly arrival, DateOnly departure, string? reason) => new()
    {
        BookerGuestId = r.BookerGuestId, Arrival = arrival, Departure = departure, Version = r.Version, Reason = reason,
        Guarantee = r.Guarantee, SourceOfBusinessId = r.SourceOfBusinessId, BusinessSegmentId = r.BusinessSegmentId, ChannelId = r.ChannelId,
        Rooms = r.Rooms.Where(x => !x.IsCancelled).Select(x => new ReservationRoomRequest(x.Id, x.RoomTypeId, x.RatePlanId, x.Adults, x.Children,
            x.Guests.Select(g => g.GuestId).ToList())).ToList(),
    };

    [Fact]
    public async Task Expected_total_that_no_longer_matches_returns_price_changed()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var r = h.Booking(h.Today.AddDays(5), 1);
        r.ExpectedTotal = 150m;
        await ExpectErrorAsync(await c.PostAsJsonAsync("/api/v1/reservations", r, Ct), HttpStatusCode.Conflict, ReservationErrorCodes.PriceChanged);
        r.ExpectedTotal = 200m;
        await BookAsync(c, r);
    }

    // ---------- Concurrency: the last room ----------

    [Fact]
    public async Task Two_parallel_bookings_for_the_last_room_only_one_succeeds()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c1 = await Admin(h);
        var c2 = await Admin(h);

        for (var round = 0; round < 6; round++)
        {
            var arrival = h.Today.AddDays(20 + round * 3);
            var results = await Task.WhenAll(
                c1.PostAsJsonAsync("/api/v1/reservations", h.Booking(arrival, 2, h.One), Ct),
                c2.PostAsJsonAsync("/api/v1/reservations", h.Booking(arrival.AddDays(1), 2, h.One), Ct));
            results.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1, $"round {round}");
            var loser = results.Single(r => r.StatusCode != HttpStatusCode.Created);
            await ExpectErrorAsync(loser, HttpStatusCode.Conflict, ReservationErrorCodes.NoAvailability);
            (await ReservationHotel.DayAsync(c1, h.One, arrival.AddDays(1))).Available.ShouldBe(0);
        }

        // A hold and a booking racing for the last room: one wins.
        var d = h.Today.AddDays(60);
        var race = await Task.WhenAll(
            c1.PostAsJsonAsync("/api/v1/holds", new HoldRequest(h.One, d, d.AddDays(1), 1, null, "Race"), Ct),
            c2.PostAsJsonAsync("/api/v1/reservations", h.Booking(d, 1, h.One), Ct));
        race.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        (await ReservationHotel.DayAsync(c1, h.One, d)).Available.ShouldBe(0);
    }

    [Fact]
    public async Task Overbooking_needs_the_permission_and_a_reason()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var front = await As(SystemRoles.FrontOffice, h);
        var arrival = h.Today.AddDays(7);
        await BookAsync(front, h.Booking(arrival, 1, h.One));

        await ExpectErrorAsync(await front.PostAsJsonAsync("/api/v1/reservations", h.Booking(arrival, 1, h.One), Ct),
            HttpStatusCode.Conflict, ReservationErrorCodes.NoAvailability);
        var again = h.Booking(arrival, 1, h.One);
        again.OverbookReason = "VIP, will walk another guest";
        (await front.PostAsJsonAsync("/api/v1/reservations", again, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var ok = await BookAsync(admin, again);
        (await GetAsync(admin, ok.Id)).OverbookReason.ShouldBe("VIP, will walk another guest");
        (await ReservationHotel.DayAsync(admin, h.One, arrival)).Available.ShouldBe(-1);
    }

    // ---------- Restrictions ----------

    [Fact]
    public async Task Restriction_violations_block_the_booking_unless_overridden()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var front = await As(SystemRoles.FrontOffice, h);
        var arrival = h.Today.AddDays(12);
        await h.WithDbAsync(app, async db =>
        {
            var minStay = new RateRestriction(h.PropertyId, h.Bar, null, arrival);
            minStay.Set(3, null, false, false, false);
            var stop = new RateRestriction(h.PropertyId, null, h.One, arrival.AddDays(5));
            stop.Set(null, null, false, false, true);
            db.RateRestrictions.AddRange(minStay, stop);
            return await db.SaveChangesAsync(Ct);
        });

        await ExpectErrorAsync(await front.PostAsJsonAsync("/api/v1/reservations", h.Booking(arrival, 1), Ct),
            HttpStatusCode.UnprocessableEntity, ReservationErrorCodes.RestrictionViolated);
        await ExpectErrorAsync(await front.PostAsJsonAsync("/api/v1/reservations", h.Booking(arrival.AddDays(5), 1, h.One), Ct),
            HttpStatusCode.UnprocessableEntity, ReservationErrorCodes.RestrictionViolated);
        await BookAsync(front, h.Booking(arrival, 3)); // meets the minimum stay

        var overridden = h.Booking(arrival, 1);
        overridden.RestrictionOverrideReason = "Manager approved";
        (await front.PostAsJsonAsync("/api/v1/reservations", overridden, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var ok = await BookAsync(admin, overridden);
        (await GetAsync(admin, ok.Id)).RestrictionOverrideReason.ShouldBe("Manager approved");
    }

    // ---------- Status machine ----------

    [Fact]
    public async Task Invalid_status_transitions_are_rejected_and_every_transition_is_recorded()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var arrival = h.Today.AddDays(9);
        var tentative = h.Booking(arrival, 1);
        tentative.Status = ReservationStatus.Tentative;
        var res = await BookAsync(c, tentative);
        res.Status.ShouldBe(ReservationStatus.Tentative);

        // No-show before arrival is refused; Tentative → NoShow is not a transition at all.
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/no-show", new ReasonRequest("x"), Ct),
            HttpStatusCode.UnprocessableEntity, ReservationErrorCodes.InvalidStatusTransition);
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/reinstate", new ReasonRequest("x"), Ct),
            HttpStatusCode.UnprocessableEntity, ReservationErrorCodes.InvalidStatusTransition);

        (await c.PostAsync($"/api/v1/reservations/{res.Id}/confirm", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ExpectErrorAsync(await c.PostAsync($"/api/v1/reservations/{res.Id}/confirm", null, Ct),
            HttpStatusCode.UnprocessableEntity, ReservationErrorCodes.InvalidStatusTransition);
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/no-show", new ReasonRequest("Did not arrive"), Ct),
            HttpStatusCode.UnprocessableEntity, "business_rule"); // before the arrival date

        var cancel = await OkAsync<CancellationQuoteResponse>(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/cancel", new ReasonRequest("Plans changed"), Ct));
        cancel.Penalty.ShouldBe(0m); // flexible rate, more than 24 h before arrival
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/cancel", new ReasonRequest("Again"), Ct),
            HttpStatusCode.UnprocessableEntity, ReservationErrorCodes.InvalidStatusTransition);
        (await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/cancel", new ReasonRequest(""), Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Changing a cancelled booking is refused.
        var cancelled = await GetAsync(c, res.Id);
        await ExpectErrorAsync(await c.PutAsJsonAsync($"/api/v1/reservations/{res.Id}", Update(cancelled, arrival, arrival.AddDays(2), "x"), Ct),
            HttpStatusCode.UnprocessableEntity, ReservationErrorCodes.NotModifiable);

        (await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/reinstate", new ReasonRequest("Guest called back"), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var final = await GetAsync(c, res.Id);
        final.Status.ShouldBe(ReservationStatus.Confirmed);
        final.History.Select(x => (x.From, x.To)).ShouldBe([
            (null, ReservationStatus.Tentative),
            (ReservationStatus.Tentative, ReservationStatus.Confirmed),
            (ReservationStatus.Confirmed, ReservationStatus.Cancelled),
            (ReservationStatus.Cancelled, ReservationStatus.Confirmed),
        ]);
        final.History.Select(x => x.Reason).ShouldContain("Plans changed");
        final.History.Select(x => x.Reason).ShouldContain("Guest called back");

        var statusAudits = await h.WithDbAsync(app, db => db.AuditLogs
            .CountAsync(a => a.EntityName == "Reservation" && a.EntityId == res.Id.ToString() && a.Action == AuditAction.StatusChange, Ct));
        statusAudits.ShouldBe(3);

        // The timeline is insert-only in the database.
        await Should.ThrowAsync<DbUpdateException>(() => h.WithDbAsync(app, async db =>
        {
            var row = await db.ReservationStatusChanges.FirstAsync(x => x.ReservationId == res.Id, Ct);
            db.Entry(row).Property(x => x.Reason).CurrentValue = "tampered";
            return await db.SaveChangesAsync(Ct);
        }));
    }

    [Fact]
    public async Task Non_refundable_cancellation_returns_the_penalty_and_reinstate_rechecks_availability()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var arrival = h.Today.AddDays(15);
        var res = await BookAsync(c, h.Booking(arrival, 2, h.One, h.NonRef));
        var quote = await OkAsync<CancellationQuoteResponse>(await c.PostAsync($"/api/v1/reservations/{res.Id}/cancellation-quote", null, Ct));
        quote.CanCancel.ShouldBeTrue();
        quote.Penalty.ShouldBe(540m);

        var cancel = await OkAsync<CancellationQuoteResponse>(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/cancel", new ReasonRequest("No longer travelling"), Ct));
        cancel.Penalty.ShouldBe(540m);
        (await GetAsync(c, res.Id)).Penalty.ShouldBe(540m);

        // The room is sold to someone else; reinstating now finds no availability.
        await BookAsync(c, h.Booking(arrival, 1, h.One));
        await ExpectErrorAsync(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/reinstate", new ReasonRequest("Back on"), Ct),
            HttpStatusCode.Conflict, ReservationErrorCodes.NoAvailability);
    }

    // ---------- Holds and options ----------

    [Fact]
    public async Task Expired_holds_stop_counting_at_once_and_the_job_records_the_expiry()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var arrival = h.Today.AddDays(6);
        var created = await OkAsync<Dictionary<string, Guid>>(await c.PostAsJsonAsync("/api/v1/holds",
            new HoldRequest(h.Std, arrival, arrival.AddDays(2), 2, DateTime.UtcNow.AddSeconds(2), "Tour operator"), Ct), HttpStatusCode.Created);
        var holdId = created["id"];
        (await ReservationHotel.DayAsync(c, h.Std, arrival)).ShouldSatisfyAllConditions(d => d.Held.ShouldBe(2), d => d.Available.ShouldBe(1));

        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        // Before any job runs the hold no longer counts.
        (await ReservationHotel.DayAsync(c, h.Std, arrival)).Available.ShouldBe(3);
        (await h.RunJobAsync(app, "hold-expiry")).ShouldBe(1);
        (await h.RunJobAsync(app, "hold-expiry")).ShouldBe(0); // idempotent

        var list = await OkAsync<PagedResponse<HoldListItem>>(await c.GetAsync("/api/v1/holds", Ct));
        var hold = list.Items.Single(x => x.Id == holdId);
        hold.Status.ShouldBe(HoldStatus.Expired);
        hold.CloseReason.ShouldBe("Hold expired");
        var audit = await h.WithDbAsync(app, db => db.AuditLogs.SingleAsync(a => a.EntityName == "InventoryHold" && a.EntityId == holdId.ToString()
            && a.Action == AuditAction.StatusChange, Ct));
        audit.ActorType.ShouldBe(ActorType.System);
    }

    [Fact]
    public async Task Converting_a_hold_books_its_rooms_even_when_nothing_else_is_free()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var arrival = h.Today.AddDays(8);
        var hold = (await OkAsync<Dictionary<string, Guid>>(await c.PostAsJsonAsync("/api/v1/holds",
            new HoldRequest(h.One, arrival, arrival.AddDays(1), 1, null, "Phone enquiry"), Ct), HttpStatusCode.Created))["id"];
        await ExpectErrorAsync(await c.PostAsJsonAsync("/api/v1/reservations", h.Booking(arrival, 1, h.One), Ct),
            HttpStatusCode.Conflict, ReservationErrorCodes.NoAvailability);

        var res = await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync($"/api/v1/holds/{hold}/convert", h.Booking(arrival, 1, h.One), Ct),
            HttpStatusCode.Created);
        var holds = await OkAsync<PagedResponse<HoldListItem>>(await c.GetAsync("/api/v1/holds", Ct));
        holds.Items.Single(x => x.Id == hold).ShouldSatisfyAllConditions(x => x.Status.ShouldBe(HoldStatus.Converted), x => x.ReservationId.ShouldBe(res.Id));
        (await ReservationHotel.DayAsync(c, h.One, arrival)).ShouldSatisfyAllConditions(d => d.Sold.ShouldBe(1), d => d.Held.ShouldBe(0), d => d.Available.ShouldBe(0));
    }

    [Fact]
    public async Task Option_expiry_cancels_the_on_hold_booking_as_system()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var r = h.Booking(h.Today.AddDays(11), 1);
        r.Status = ReservationStatus.OnHold;
        r.OptionUntilUtc = DateTime.UtcNow.AddSeconds(2);
        var res = await BookAsync(c, r);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        (await h.RunJobAsync(app, "option-expiry")).ShouldBe(1);

        var after = await GetAsync(c, res.Id);
        after.Status.ShouldBe(ReservationStatus.Cancelled);
        after.History.Last().ShouldSatisfyAllConditions(x => x.Reason.ShouldBe("Option expired"), x => x.By.ShouldBe("System"));
        after.Penalty.ShouldBe(0m);
    }

    // ---------- Groups ----------

    [Fact]
    public async Task Group_blocks_set_rooms_aside_until_cut_off_and_the_job_releases_them()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var arrival = h.Today.AddDays(30);

        // Cut-off in the future: two STD rooms set aside on the first night.
        var g1 = await OkAsync<GroupResponse>(await c.PostAsJsonAsync("/api/v1/groups",
            new GroupRequest($"G{Guid.NewGuid():N}"[..8], "Sales kick-off", arrival, arrival.AddDays(2), arrival.AddDays(-10), h.Bar), Ct), HttpStatusCode.Created);
        var pickup = await OkAsync<GroupPickupResponse>(await c.PutAsJsonAsync($"/api/v1/groups/{g1.Id}/blocks",
            new GroupBlocksRequest([new GroupBlockCell(h.Std, arrival, 2)]), Ct));
        pickup.Blocked.ShouldBe(2);
        (await ReservationHotel.DayAsync(c, h.Std, arrival)).ShouldSatisfyAllConditions(d => d.Blocked.ShouldBe(2), d => d.Available.ShouldBe(1));

        // A non-group booking takes the last free room; the group can still book into its block.
        await BookAsync(c, h.Booking(arrival, 1));
        await ExpectErrorAsync(await c.PostAsJsonAsync("/api/v1/reservations", h.Booking(arrival, 1), Ct), HttpStatusCode.Conflict, ReservationErrorCodes.NoAvailability);
        var inGroup = h.Booking(arrival, 1);
        inGroup.GroupId = g1.Id;
        await BookAsync(c, inGroup);
        (await OkAsync<GroupPickupResponse>(await c.GetAsync($"/api/v1/groups/{g1.Id}/pickup", Ct))).Picked.ShouldBe(1);
        (await ReservationHotel.DayAsync(c, h.Std, arrival)).ShouldSatisfyAllConditions(d => d.Sold.ShouldBe(2), d => d.Blocked.ShouldBe(1), d => d.Available.ShouldBe(0));

        // Enlarging the block beyond what is free is refused.
        await ExpectErrorAsync(await c.PutAsJsonAsync($"/api/v1/groups/{g1.Id}/blocks", new GroupBlocksRequest([new GroupBlockCell(h.Std, arrival, 3)]), Ct),
            HttpStatusCode.Conflict, ReservationErrorCodes.NoAvailability);

        // A group whose cut-off has passed sets nothing aside, even before the job runs; the job then records the release.
        var g2 = await OkAsync<GroupResponse>(await c.PostAsJsonAsync("/api/v1/groups",
            new GroupRequest($"G{Guid.NewGuid():N}"[..8], "Late group", arrival.AddDays(5), arrival.AddDays(6), h.Today.AddDays(-1), h.Bar), Ct), HttpStatusCode.Created);
        await h.WithDbAsync(app, async db =>
        {
            // Blocks are normally entered before cut-off; write one directly to model a group whose cut-off has just passed.
            var g = await db.Groups.Include(x => x.Blocks).SingleAsync(x => x.Id == g2.Id, Ct);
            g.SetBlock(h.Std, arrival.AddDays(5), 3);
            return await db.SaveChangesAsync(Ct);
        });
        (await ReservationHotel.DayAsync(c, h.Std, arrival.AddDays(5))).ShouldSatisfyAllConditions(d => d.Blocked.ShouldBe(0), d => d.Available.ShouldBe(3));
        (await h.RunJobAsync(app, "group-cutoff-release")).ShouldBe(1);
        (await OkAsync<GroupResponse>(await c.GetAsync($"/api/v1/groups/{g2.Id}", Ct))).ShouldSatisfyAllConditions(
            g => g.Status.ShouldBe(GroupStatus.Released), g => g.HoldsInventory.ShouldBeFalse(), g => g.ReleasedAtUtc.ShouldNotBeNull());
        (await OkAsync<GroupResponse>(await c.GetAsync($"/api/v1/groups/{g1.Id}", Ct))).Status.ShouldBe(GroupStatus.Active);
    }

    [Fact]
    public async Task Rooming_list_previews_then_imports_all_or_nothing()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var arrival = h.Today.AddDays(40);
        var group = await OkAsync<GroupResponse>(await c.PostAsJsonAsync("/api/v1/groups",
            new GroupRequest($"G{Guid.NewGuid():N}"[..8], "Wedding", arrival, arrival.AddDays(2), null, h.Bar), Ct), HttpStatusCode.Created);
        group.CutOffDate.ShouldBe(arrival.AddDays(-21));
        await OkAsync<GroupPickupResponse>(await c.PutAsJsonAsync($"/api/v1/groups/{group.Id}/blocks", new GroupBlocksRequest([
            new GroupBlockCell(h.Std, arrival, 2), new GroupBlockCell(h.Std, arrival.AddDays(1), 2)]), Ct));

        var bookerEmail = await h.WithDbAsync(app, db => db.Guests.Where(g => g.Id == h.Booker).Select(g => g.Email!).SingleAsync(Ct));
        var bad = $"FirstName,LastName,Email,RoomType\nAna,Lee,ana@example.com,STD\nBen,Tan,,XXX\n";
        var preview = await OkAsync<RoomingListPreviewResponse>(await c.PostAsync($"/api/v1/groups/{group.Id}/rooming-list/preview", Csv(bad), Ct));
        preview.ShouldSatisfyAllConditions(p => p.Valid.ShouldBe(1), p => p.Invalid.ShouldBe(1), p => p.CanCommit.ShouldBeFalse());
        preview.Lines[1].Errors.ShouldContain("Unknown room type 'XXX'.");
        (await c.PostAsync($"/api/v1/groups/{group.Id}/rooming-list/commit", Csv(bad), Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await OkAsync<GroupResponse>(await c.GetAsync($"/api/v1/groups/{group.Id}", Ct))).Reservations.ShouldBe(0);

        var good = $"FirstName,LastName,Email,Phone,RoomType,Adults,Requests\n\"Ana\",Lee,ana.{h.PropertyId:N}@example.com,,STD,2,\"Late arrival, after 11pm\"\nBooker,Test,{bookerEmail},,std,1,\n";
        var ok = await OkAsync<RoomingListPreviewResponse>(await c.PostAsync($"/api/v1/groups/{group.Id}/rooming-list/preview", Csv(good), Ct));
        ok.CanCommit.ShouldBeTrue();
        ok.Lines[1].MatchedGuestId.ShouldBe(h.Booker);
        var committed = await OkAsync<RoomingListCommitResponse>(await c.PostAsync($"/api/v1/groups/{group.Id}/rooming-list/commit", Csv(good), Ct));
        committed.ShouldSatisfyAllConditions(x => x.Reservations.ShouldBe(2), x => x.GuestsCreated.ShouldBe(1), x => x.GuestsMatched.ShouldBe(1));
        (await OkAsync<GroupPickupResponse>(await c.GetAsync($"/api/v1/groups/{group.Id}/pickup", Ct))).Picked.ShouldBe(4);

        var list = await OkAsync<PagedResponse<ReservationListItem>>(await c.GetAsync($"/api/v1/reservations?groupId={group.Id}", Ct));
        list.TotalCount.ShouldBe(2);
        var ana = await GetAsync(c, list.Items.Single(x => x.BookerName.StartsWith("Lee")).Id);
        ana.SpecialRequests.ShouldBe("Late arrival, after 11pm");
    }

    private static MultipartFormDataContent Csv(string text)
    {
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        return new MultipartFormDataContent { { file, "File", "rooming.csv" } };
    }

    // ---------- Allocations, waitlist, outbox ----------

    [Fact]
    public async Task Hard_allocations_set_rooms_aside_for_their_channel_and_soft_ones_only_cap()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var d = h.Today.AddDays(30);
        var set = await OkAsync<SetChannelAllocationsResponse>(await c.PutAsJsonAsync("/api/v1/channel-allocations",
            new SetChannelAllocationsRequest(h.OtaChannel, h.Std, d, d.AddDays(1), 2, AllocationMode.Hard), Ct));
        set.Changed.ShouldBe(2);
        (await ReservationHotel.DayAsync(c, h.Std, d)).ShouldSatisfyAllConditions(x => x.Allocated.ShouldBe(2), x => x.Available.ShouldBe(1));
        (await ReservationHotel.DayAsync(c, h.Std, d, channel: h.OtaChannel)).Sellable.ShouldBe(3);

        var ota = h.Booking(d, 1);
        ota.ChannelId = h.OtaChannel;
        await BookAsync(c, ota);
        (await ReservationHotel.DayAsync(c, h.Std, d)).ShouldSatisfyAllConditions(x => x.Allocated.ShouldBe(1), x => x.Available.ShouldBe(1));

        // Soft: a cap on the channel, nothing set aside.
        await OkAsync<SetChannelAllocationsResponse>(await c.PutAsJsonAsync("/api/v1/channel-allocations",
            new SetChannelAllocationsRequest(h.OtaChannel, h.One, d, d, 0, AllocationMode.Soft), Ct));
        await OkAsync<SetChannelAllocationsResponse>(await c.PutAsJsonAsync("/api/v1/channel-allocations",
            new SetChannelAllocationsRequest(h.OtaChannel, h.Std, d.AddDays(1), d.AddDays(1), 1, AllocationMode.Soft), Ct));
        var day2 = await ReservationHotel.DayAsync(c, h.Std, d.AddDays(1), channel: h.OtaChannel);
        day2.ShouldSatisfyAllConditions(x => x.Available.ShouldBe(3), x => x.Sellable.ShouldBe(1));

        var grid = await OkAsync<ChannelAllocationGridResponse>(await c.GetAsync($"/api/v1/channel-allocations?from={d:yyyy-MM-dd}&to={d.AddDays(1):yyyy-MM-dd}", Ct));
        grid.Rows.Single(r => r.RoomTypeId == h.Std).Days.First().ShouldSatisfyAllConditions(x => x.Allocated.ShouldBe(2), x => x.Picked.ShouldBe(1));

        // A hard allocation can't set aside more than is free.
        await BookAsync(c, h.Booking(d.AddDays(2), 1, rooms: 3));
        await ExpectErrorAsync(await c.PutAsJsonAsync("/api/v1/channel-allocations",
            new SetChannelAllocationsRequest(h.OtaChannel, h.Std, d.AddDays(2), d.AddDays(2), 1, AllocationMode.Hard), Ct),
            HttpStatusCode.Conflict, ReservationErrorCodes.NoAvailability);
    }

    [Fact]
    public async Task Waitlist_entries_become_available_when_rooms_open_up()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var d = h.Today.AddDays(14);
        var res = await BookAsync(c, h.Booking(d, 2, h.One));
        var entry = (await OkAsync<Dictionary<string, Guid>>(await c.PostAsJsonAsync("/api/v1/waitlist",
            new WaitlistRequest(d, d.AddDays(2), h.One, 1, 2, 0, "Ms Waiting", Phone: "+60 12 345 6789"), Ct), HttpStatusCode.Created))["id"];
        var lost = await c.PostAsJsonAsync("/api/v1/lost-demand", new LostDemandRequest(LostDemandKind.Denial, LostDemandReason.NoAvailability, d, d.AddDays(2),
            RoomTypeId: h.One, ContactName: "Ms Waiting"), Ct);
        lost.StatusCode.ShouldBe(HttpStatusCode.Created);

        WaitlistItem Item(PagedResponse<WaitlistItem> p) => p.Items.Single(x => x.Id == entry);
        Item(await OkAsync<PagedResponse<WaitlistItem>>(await c.GetAsync("/api/v1/waitlist", Ct))).Status.ShouldBe(WaitlistStatus.Waiting);

        await OkAsync<CancellationQuoteResponse>(await c.PostAsJsonAsync($"/api/v1/reservations/{res.Id}/cancel", new ReasonRequest("Cancelled"), Ct));
        var now = Item(await OkAsync<PagedResponse<WaitlistItem>>(await c.GetAsync("/api/v1/waitlist", Ct)));
        now.ShouldSatisfyAllConditions(x => x.Status.ShouldBe(WaitlistStatus.Available), x => x.AvailableNow.ShouldBe(1));

        var booked = h.Booking(d, 2, h.One);
        booked.WaitlistEntryId = entry;
        var b = await BookAsync(c, booked);
        Item(await OkAsync<PagedResponse<WaitlistItem>>(await c.GetAsync("/api/v1/waitlist", Ct))).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(WaitlistStatus.Booked), x => x.ReservationId.ShouldBe(b.Id));
        (await OkAsync<PagedResponse<LostDemandItem>>(await c.GetAsync("/api/v1/lost-demand", Ct))).Items.ShouldContain(x => x.ContactName == "Ms Waiting");
    }

    [Fact]
    public async Task Inventory_changes_go_to_the_channel_outbox_and_the_job_publishes_them()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        await BookAsync(c, h.Booking(h.Today.AddDays(3), 2));
        var pending = await h.WithDbAsync(app, db => db.ChannelInventoryChanges.Where(x => x.PropertyId == h.PropertyId && x.PublishedAtUtc == null).ToListAsync(Ct));
        pending.ShouldContain(x => x.RoomTypeId == h.Std && x.From == h.Today.AddDays(3) && x.To == h.Today.AddDays(4));
        (await h.RunJobAsync(app, "channel-outbox")).ShouldBe(pending.Count);
        (await h.WithDbAsync(app, db => db.ChannelInventoryChanges.CountAsync(x => x.PropertyId == h.PropertyId && x.PublishedAtUtc == null, Ct))).ShouldBe(0);
        // Not audited (technical table).
        (await h.WithDbAsync(app, db => db.AuditLogs.CountAsync(a => a.EntityName == "ChannelInventoryChange", Ct))).ShouldBe(0);
    }

    // ---------- Occupancy, history, merge, isolation, lists ----------

    [Fact]
    public async Task Occupancy_from_bookings_feeds_the_high_occupancy_rule()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var d = h.Today.AddDays(25);
        await h.WithDbAsync(app, async db =>
        {
            var plan = await db.RatePlans.SingleAsync(p => p.Id == h.Bar, Ct);
            plan.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk, false, true, plan.CancellationPolicyId, null, 10);
            var rule = new DynamicPricingRule(h.PropertyId, "High occupancy", DynamicRuleKind.Occupancy);
            rule.Update("High occupancy", DynamicRuleKind.Occupancy, h.Bar, null, 10, PriceAdjustmentType.Percent, 25m, 50m, 100m, DaysOfWeek.None, null, null);
            db.DynamicPricingRules.Add(rule);
            return await db.SaveChangesAsync(Ct);
        });

        async Task<decimal> QuoteAsync() => (await OkAsync<Pms.Contracts.Rates.RateQuoteResponse>(await c.PostAsJsonAsync("/api/v1/rates/quote",
            new Pms.Contracts.Rates.RateQuoteRequest { RatePlanId = h.Bar, RoomTypeId = h.Std, Arrival = d, Departure = d.AddDays(1), Adults = 2 }, Ct))).Total;

        (await QuoteAsync()).ShouldBe(200m);
        await BookAsync(c, h.Booking(d, 1, rooms: 2)); // 2 of 4 rooms = 50%
        (await OkAsync<AvailabilityResponse>(await c.GetAsync($"/api/v1/availability?from={d:yyyy-MM-dd}&to={d:yyyy-MM-dd}", Ct))).Occupancy[d].ShouldBe(50m);
        (await QuoteAsync()).ShouldBe(250m);
    }

    [Fact]
    public async Task Stay_history_lists_bookings_and_a_guest_merge_moves_them()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var other = (await OkAsync<GuestSaveResult>(await c.PostAsJsonAsync("/api/v1/guests", new GuestRequest
        {
            FirstName = "Second", LastName = "Profile", Email = $"second.{h.PropertyId:N}@example.com",
        }, Ct), HttpStatusCode.Created)).Id;
        var r = h.Booking(h.Today.AddDays(4), 1);
        r.BookerGuestId = other;
        r.Rooms = [new ReservationRoomRequest(null, h.Std, h.Bar, 2, 0, [other])];
        var res = await BookAsync(c, r);

        var stays = await OkAsync<PagedResponse<GuestStayItem>>(await c.GetAsync($"/api/v1/guests/{other}/stays", Ct));
        stays.Items.Single().ShouldSatisfyAllConditions(s => s.ConfirmationNumber.ShouldBe(res.ConfirmationNumber), s => s.RoomType.ShouldBe("STD"),
            s => s.Status.ShouldBe("Confirmed"), s => s.Total.ShouldBe(200m));

        var survivor = await OkAsync<GuestDetail>(await c.GetAsync($"/api/v1/guests/{h.Booker}", Ct));
        var merged = await OkAsync<GuestDetail>(await c.GetAsync($"/api/v1/guests/{other}", Ct));
        var result = await OkAsync<MergeGuestsResult>(await c.PostAsJsonAsync($"/api/v1/guests/{h.Booker}/merge",
            new MergeGuestsRequest(other, [], survivor.Version, merged.Version), Ct));
        result.OtherRecordsMoved.ShouldBe(2);
        var after = await GetAsync(c, res.Id);
        after.BookerGuestId.ShouldBe(h.Booker);
        after.Rooms.Single().Guests.Single().GuestId.ShouldBe(h.Booker);
        (await OkAsync<PagedResponse<GuestStayItem>>(await c.GetAsync($"/api/v1/guests/{h.Booker}/stays", Ct))).Items.ShouldContain(s => s.ReservationId == res.Id);
    }

    [Fact]
    public async Task Reservations_are_isolated_per_property_and_the_list_filters_in_the_database()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var a = await BookAsync(c, h.Booking(h.Today.AddDays(3), 1));
        var t = h.Booking(h.Today.AddDays(20), 2, h.One);
        t.Status = ReservationStatus.Tentative;
        var b = await BookAsync(c, t);

        var elsewhere = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, app.OtherPropertyId);
        (await elsewhere.GetAsync($"/api/v1/reservations/{a.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await OkAsync<PagedResponse<ReservationListItem>>(await elsewhere.GetAsync($"/api/v1/reservations?search={a.ConfirmationNumber}", Ct))).TotalCount.ShouldBe(0);

        var tentative = await OkAsync<PagedResponse<ReservationListItem>>(await c.GetAsync("/api/v1/reservations?status=Tentative", Ct));
        tentative.Items.Select(x => x.Id).ShouldBe([b.Id]);
        var late = await OkAsync<PagedResponse<ReservationListItem>>(await c.GetAsync($"/api/v1/reservations?arrivalFrom={h.Today.AddDays(10):yyyy-MM-dd}&sortBy=arrival&sortDir=desc", Ct));
        late.Items.Single().ShouldSatisfyAllConditions(x => x.Id.ShouldBe(b.Id), x => x.RoomTypes.ShouldBe("ONE"), x => x.Nights.ShouldBe(2));
        (await OkAsync<PagedResponse<ReservationListItem>>(await c.GetAsync($"/api/v1/reservations?search={a.ConfirmationNumber}", Ct))).Items.Single().Id.ShouldBe(a.Id);
        (await c.GetAsync("/api/v1/reservations?sortBy=nope", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Housekeeping cannot read reservations at all.
        var hk = await As(SystemRoles.Housekeeping, h);
        (await hk.GetAsync("/api/v1/reservations", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Search_returns_room_types_with_availability_and_quotes()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var d = h.Today.AddDays(18);
        await BookAsync(c, h.Booking(d, 1, h.One));
        var search = await OkAsync<AvailabilitySearchResponse>(await c.PostAsJsonAsync("/api/v1/availability/search",
            new AvailabilitySearchRequest(d, d.AddDays(2), 2), Ct));
        search.Nights.ShouldBe(2);
        var std = search.Options.Single(o => o.RoomTypeId == h.Std);
        std.ShouldSatisfyAllConditions(o => o.Available.ShouldBe(3), o => o.FitsOccupancy.ShouldBeTrue());
        std.Rates.Single(r => r.RatePlanCode == "BAR").ShouldSatisfyAllConditions(r => r.Total.ShouldBe(400m), r => r.AveragePerNight.ShouldBe(200m), r => r.Sellable.ShouldBeTrue());
        search.Options.Single(o => o.RoomTypeId == h.One).Available.ShouldBe(0);
    }

    [Fact]
    public async Task Validation_errors_name_the_field()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var r = h.Booking(h.Today.AddDays(3), 1);
        r.Departure = r.Arrival;
        r.Rooms = [];
        var response = await c.PostAsJsonAsync("/api/v1/reservations", r, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.ShouldContain("\"Departure\"");
        body.ShouldContain("\"Rooms\"");

        var past = h.Booking(h.Today.AddDays(-1), 1);
        (await c.PostAsJsonAsync("/api/v1/reservations", past, Ct)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }
}
