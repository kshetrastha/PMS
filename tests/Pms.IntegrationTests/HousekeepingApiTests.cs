using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Security;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Reporting;
using Pms.Contracts.Reservations;
using Pms.Contracts.Rooms;
using Pms.IntegrationTests.Infrastructure;
using Pms.Domain.Taxes;
using Shouldly;
using D = Pms.Domain.Billing;
using DomainHk = Pms.Domain.Rooms.HousekeepingState;

namespace Pms.IntegrationTests;

/// <summary>
/// Phase 7: room status, housekeeping, maintenance and mid-stay changes against PostgreSQL. Each test has a hotel of its own (STD 101–103 at
/// MYR 200 on BAR and 180 on NONREF, ONE 201 at MYR 300, no taxes). Stay fees are off unless a test turns them on.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class HousekeepingApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Hk = "/api/v1/housekeeping";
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

    private static async Task OkAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode}: {body}");
    }

    private static async Task ErrorAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(status, body);
        if (code is not null) JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString().ShouldBe(code);
    }

    private async Task<ReservationHotel> HotelAsync()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var s = await OkAsync<FrontDeskSettings>(await c.GetAsync("/api/v1/front-desk/settings", Ct));
        await OkAsync<FrontDeskSettings>(await c.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime,
            s.AutoAssignTime, IdRequirement.None, false, s.AllowEarlyCheckIn, s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold), Ct));
        return h;
    }

    private Task<Guid> RoomAsync(ReservationHotel h, string number) =>
        h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == number).Select(r => r.Id).SingleAsync(Ct));

    private Task<Guid> LineAsync(ReservationHotel h, Guid reservationId) =>
        h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == reservationId && !l.IsCancelled).OrderBy(l => l.LineNumber)
            .Select(l => l.Id).FirstAsync(Ct));

    private static async Task<Guid> BookAsync(HttpClient c, CreateReservationRequest r) =>
        (await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync("/api/v1/reservations", r, Ct), HttpStatusCode.Created)).Id;

    /// <summary>A booking arriving today in the given room, checked in.</summary>
    private async Task<Guid> InHouseAsync(ReservationHotel h, HttpClient c, string room, int nights = 2, Guid? type = null)
    {
        var booking = h.Booking(h.Today, nights, type);
        booking.Guarantee = GuaranteeType.CardOnFile;
        var id = await BookAsync(c, booking);
        await OkAsync<AssignRoomResponse>(await c.PostAsJsonAsync($"{Desk}/{id}/rooms/{await LineAsync(h, id)}/assign",
            new AssignRoomRequest(await RoomAsync(h, room), null, false), Ct));
        await OkAsync<CheckInResponse>(await c.PostAsJsonAsync($"{Desk}/{id}/check-in", new CheckInRequest(), Ct));
        return id;
    }

    private static async Task<RoomStatusDto> BoardRoomAsync(HttpClient c, string number) =>
        (await OkAsync<RoomBoardResponse>(await c.GetAsync($"{Hk}/rooms", Ct))).Rooms.Single(r => r.RoomNumber == number);

    private static async Task<List<HousekeepingTaskDto>> TasksAsync(HttpClient c, string room) =>
        (await OkAsync<PagedResponse<HousekeepingTaskDto>>(await c.GetAsync($"{Hk}/tasks?pageSize=100", Ct))).Items.Where(t => t.RoomNumber == room).ToList();

    private static async Task CheckOutAsync(HttpClient c, Guid id)
    {
        var s = await OkAsync<CheckOutSummary>(await c.GetAsync($"{Desk}/{id}/check-out", Ct));
        await OkAsync<CheckOutResponse>(await c.PostAsJsonAsync($"{Desk}/{id}/check-out", new CheckOutRequest
        {
            Settlements = s.Windows.Where(w => w.Balance > 0m).Select(w => new SettlementRequest(w.FolioId, w.WindowNumber, PaymentMethod.Cash, w.Balance)).ToList(),
            EarlyDepartureReason = s.EarlyDeparture ? "Plans changed" : null,
        }, Ct));
    }

    // ---------- Status and inspection (3a) ----------

    [Fact]
    public async Task Check_out_leaves_the_room_vacant_dirty_and_the_clean_and_inspection_flow_returns_it_to_sale()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var id = await InHouseAsync(h, admin, "102", nights: 1);
        (await BoardRoomAsync(admin, "102")).Code.ShouldBe("OC");
        await CheckOutAsync(admin, id);

        var room = await BoardRoomAsync(admin, "102");
        room.Code.ShouldBe("VD");
        room.Ready.ShouldBeFalse();
        var task = (await TasksAsync(admin, "102")).Single();
        task.Type.ShouldBe(HousekeepingTaskType.Departure);
        task.Status.ShouldBe(HousekeepingTaskStatus.Pending);
        task.ReservationId.ShouldBe(id);

        // The attendant starts (and so takes) the task and finishes it: the room is clean and waits for a supervisor.
        var (anna, annaId) = await As(SystemRoles.Housekeeping, h);
        (await OkAsync<List<AttendantDto>>(await admin.GetAsync($"{Hk}/attendants", Ct))).Select(a => a.UserId).ShouldContain(annaId);
        (await OkAsync<HousekeepingTaskDto>(await anna.PostAsync($"{Hk}/tasks/{task.Id}/start", null, Ct))).AssignedToUserId.ShouldBe(annaId);
        (await OkAsync<HousekeepingTaskDto>(await anna.PostAsJsonAsync($"{Hk}/tasks/{task.Id}/finish", new TaskNoteRequest(null), Ct)))
            .Status.ShouldBe(HousekeepingTaskStatus.Done);
        (await BoardRoomAsync(admin, "102")).Code.ShouldBe("VC");
        var queued = (await OkAsync<List<InspectionQueueItem>>(await admin.GetAsync($"{Hk}/inspections", Ct))).Single(q => q.RoomNumber == "102");
        queued.CleanedById.ShouldBe(annaId);
        queued.TaskId.ShouldBe(task.Id);

        // Nobody inspects their own work; a failed inspection sends a re-clean back to the cleaner.
        await ErrorAsync(await anna.PostAsJsonAsync($"{Hk}/inspections", new InspectRequest(room.RoomId, task.Id, true, null), Ct),
            HttpStatusCode.Conflict, "self_inspection");
        var failed = await OkAsync<InspectResponse>(await admin.PostAsJsonAsync($"{Hk}/inspections",
            new InspectRequest(room.RoomId, task.Id, false, "Hair in the shower"), Ct));
        failed.Housekeeping.ShouldBe(HousekeepingState.Dirty);
        var reclean = (await TasksAsync(admin, "102")).Single(t => t.Id == failed.RecleanTaskId);
        reclean.Type.ShouldBe(HousekeepingTaskType.Reclean);
        reclean.Priority.ShouldBe(TaskPriority.High);
        reclean.AssignedToUserId.ShouldBe(annaId);
        (await TasksAsync(admin, "102")).Single(t => t.Id == task.Id).Status.ShouldBe(HousekeepingTaskStatus.Failed);

        await OkAsync<HousekeepingTaskDto>(await anna.PostAsync($"{Hk}/tasks/{reclean.Id}/start", null, Ct));
        await OkAsync<HousekeepingTaskDto>(await anna.PostAsJsonAsync($"{Hk}/tasks/{reclean.Id}/finish", new TaskNoteRequest("Bathroom redone"), Ct));
        (await OkAsync<InspectResponse>(await admin.PostAsJsonAsync($"{Hk}/inspections", new InspectRequest(room.RoomId, reclean.Id, true, null), Ct)))
            .Housekeeping.ShouldBe(HousekeepingState.Inspected);
        room = await BoardRoomAsync(admin, "102");
        room.Code.ShouldBe("VI");
        room.Ready.ShouldBeTrue();

        await h.WithDbAsync(app, async db =>
        {
            (await db.HousekeepingInspections.CountAsync(i => i.RoomId == room.RoomId, Ct)).ShouldBe(2);
            (await db.RoomStatusEvents.Where(e => e.RoomId == room.RoomId).Select(e => e.To).ToListAsync(Ct))
                .ShouldContain(x => x == "Inspected");
            return 0;
        });
    }

    [Fact]
    public async Task A_departure_clean_cannot_start_while_the_guest_is_in_the_room_and_front_office_cannot_work_tasks()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        await InHouseAsync(h, admin, "101", nights: 1);
        var created = await OkAsync<JsonElement>(await admin.PostAsJsonAsync($"{Hk}/tasks",
            new CreateTaskRequest(await RoomAsync(h, "101"), HousekeepingTaskType.Departure, null, null, null), Ct), HttpStatusCode.Created);
        var taskId = created.GetProperty("id").GetGuid();
        await ErrorAsync(await admin.PostAsJsonAsync($"{Hk}/tasks",
            new CreateTaskRequest(await RoomAsync(h, "101"), HousekeepingTaskType.Departure, null, null, null), Ct), HttpStatusCode.Conflict, "task_exists");
        await ErrorAsync(await admin.PostAsync($"{Hk}/tasks/{taskId}/start", null, Ct), HttpStatusCode.Conflict, "guest_in_room");

        var (desk, _) = await As(SystemRoles.FrontOffice, h);
        (await desk.GetAsync($"{Hk}/rooms", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await desk.PostAsync($"{Hk}/tasks/{taskId}/start", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await desk.PostAsJsonAsync($"{Hk}/inspections", new InspectRequest(await RoomAsync(h, "101"), null, true, null), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Generation_gives_dirty_rooms_a_task_first_for_arrivals_and_runs_once()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var booking = h.Booking(h.Today, 1);
        var id = await BookAsync(admin, booking);
        var r103 = await RoomAsync(h, "103");
        await OkAsync<AssignRoomResponse>(await admin.PostAsJsonAsync($"{Desk}/{id}/rooms/{await LineAsync(h, id)}/assign",
            new AssignRoomRequest(r103, null, false), Ct));
        await OkAsync(await admin.PostAsJsonAsync($"/api/v1/rooms/{r103}/housekeeping-state", new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct));
        await OkAsync(await admin.PostAsJsonAsync($"/api/v1/rooms/{await RoomAsync(h, "101")}/housekeeping-state",
            new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct));

        var first = await OkAsync<GenerateTasksResponse>(await admin.PostAsync($"{Hk}/tasks/generate", null, Ct));
        first.Created.ShouldBe(2);
        (await TasksAsync(admin, "103")).Single().Priority.ShouldBe(TaskPriority.High); // an arrival waits for this room
        (await TasksAsync(admin, "101")).Single().Priority.ShouldBe(TaskPriority.Normal);
        (await OkAsync<GenerateTasksResponse>(await admin.PostAsync($"{Hk}/tasks/generate", null, Ct))).Created.ShouldBe(0);

        var board = await OkAsync<TaskBoardResponse>(await admin.GetAsync($"{Hk}/board", Ct));
        board.Columns[0].UserId.ShouldBeNull();
        board.Columns[0].Tasks.Select(t => t.RoomNumber).ShouldBe(["103", "101"]); // priority order
    }

    // ---------- Maintenance (3a) ----------

    [Fact]
    public async Task An_out_of_order_ticket_takes_the_room_out_of_availability_and_closing_it_returns_the_room_dirty()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var before = await ReservationHotel.DayAsync(admin, h.Std, h.Today);
        var r103 = await RoomAsync(h, "103");

        var (desk, _) = await As(SystemRoles.FrontOffice, h);
        // Front office reports problems but cannot take rooms out of order.
        (await desk.PostAsJsonAsync($"{Hk}/maintenance", new CreateMaintenanceRequest(r103, null, MaintenanceCategory.Plumbing, TaskPriority.High,
            "Toilet leaking", RoomOperationalStatus.OutOfOrder, h.Today.AddDays(2)), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await ErrorAsync(await admin.PostAsJsonAsync($"{Hk}/maintenance", new CreateMaintenanceRequest(r103, "Lobby", MaintenanceCategory.Plumbing,
            TaskPriority.High, "Both", null, null), Ct), HttpStatusCode.BadRequest);

        var ticket = await OkAsync<MaintenanceCreatedResponse>(await admin.PostAsJsonAsync($"{Hk}/maintenance", new CreateMaintenanceRequest(r103, null,
            MaintenanceCategory.Plumbing, TaskPriority.High, "Toilet leaking", RoomOperationalStatus.OutOfOrder, h.Today.AddDays(2)), Ct), HttpStatusCode.Created);
        ticket.Number.ShouldStartWith("MT-");

        var during = await ReservationHotel.DayAsync(admin, h.Std, h.Today);
        during.OutOfOrder.ShouldBe(before.OutOfOrder + 1);
        during.Sellable.ShouldBe(before.Sellable - 1);
        (await BoardRoomAsync(admin, "103")).Code.ShouldBe("OOO");
        (await BoardRoomAsync(admin, "103")).OpenTicket.ShouldBeTrue();

        // A photo (sniffed, not trusted from the name) goes with the ticket.
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52];
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(png), "photo", "leak.png");
            await OkAsync(await desk.PostAsync($"{Hk}/maintenance/{ticket.Id}/photos", form, Ct));
        }
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent("not an image"u8.ToArray()), "photo", "leak.png");
            (await desk.PostAsync($"{Hk}/maintenance/{ticket.Id}/photos", form, Ct)).IsSuccessStatusCode.ShouldBeFalse();
        }

        await ErrorAsync(await admin.PostAsJsonAsync($"{Hk}/maintenance/{ticket.Id}/close", new TaskNoteRequest(null), Ct), HttpStatusCode.UnprocessableEntity);
        await OkAsync(await admin.PostAsJsonAsync($"{Hk}/maintenance/{ticket.Id}/resolve", new ResolveMaintenanceRequest("Seal replaced"), Ct));
        await OkAsync(await admin.PostAsJsonAsync($"{Hk}/maintenance/{ticket.Id}/close", new TaskNoteRequest(null), Ct));

        var detail = await OkAsync<MaintenanceTicketDetail>(await admin.GetAsync($"{Hk}/maintenance/{ticket.Id}", Ct));
        detail.Status.ShouldBe(MaintenanceStatus.Closed);
        detail.Photos.Count.ShouldBe(1);
        var room = await BoardRoomAsync(admin, "103");
        room.Operational.ShouldBe(RoomOperationalStatus.InService);
        room.Code.ShouldBe("VD");
        (await ReservationHotel.DayAsync(admin, h.Std, h.Today)).Sellable.ShouldBe(before.Sellable);
        (await ReservationHotel.DayAsync(admin, h.Std, h.Today.AddDays(1))).OutOfOrder.ShouldBe(before.OutOfOrder);
    }

    // ---------- Room moves (3c) ----------

    [Fact]
    public async Task A_move_leaves_the_old_room_vacant_dirty_keeps_the_folio_and_refuses_a_taken_room()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var (desk, _) = await As(SystemRoles.FrontOffice, h);
        var id = await InHouseAsync(h, admin, "101");
        var other = await InHouseAsync(h, admin, "103");
        var line = await LineAsync(h, id);
        var folio = await h.WithDbAsync(app, db => db.Folios.Where(f => f.ReservationId == id).Select(f => f.Id).SingleAsync(Ct));

        await ErrorAsync(await desk.PostAsJsonAsync($"{Desk}/{id}/rooms/{line}/move", new MoveRoomRequest(await RoomAsync(h, "103"), "Noise"), Ct),
            HttpStatusCode.Conflict, "room_taken");
        await ErrorAsync(await desk.PostAsJsonAsync($"{Desk}/{id}/rooms/{line}/move", new MoveRoomRequest(await RoomAsync(h, "102"), " "), Ct),
            HttpStatusCode.BadRequest);

        var moved = await OkAsync<MoveRoomResponse>(await desk.PostAsJsonAsync($"{Desk}/{id}/rooms/{line}/move",
            new MoveRoomRequest(await RoomAsync(h, "102"), "Air conditioning noisy"), Ct));
        moved.FromRoomNumber.ShouldBe("101");
        moved.ToRoomNumber.ShouldBe("102");
        moved.TypeChanged.ShouldBeFalse();
        moved.NightsRepriced.ShouldBe(0);

        (await BoardRoomAsync(admin, "101")).Code.ShouldBe("VD");
        (await BoardRoomAsync(admin, "102")).Occupancy.ShouldBe(Occupancy.Occupied);
        (await TasksAsync(admin, "101")).Single().Type.ShouldBe(HousekeepingTaskType.Departure);
        await h.WithDbAsync(app, async db =>
        {
            (await db.Folios.Where(f => f.ReservationId == id).Select(f => f.Id).ToListAsync(Ct)).ShouldBe([folio]);
            (await db.ReservationRooms.SingleAsync(l => l.Id == line, Ct)).AssignedRoomId.ShouldBe(await db.Rooms.Where(r => r.RoomNumber == "102")
                .Select(r => r.Id).SingleAsync(Ct));
            return 0;
        });
        var changes = await OkAsync<List<StayChangeDto>>(await admin.GetAsync($"/api/v1/reservations/{id}/stay-changes", Ct));
        changes.Single().Kind.ShouldBe(StayChangeKind.Move);
        changes.Single().FromRoom.ShouldBe("101");
        changes.Single().ToRoom.ShouldBe("102");
        _ = other;
    }

    [Fact]
    public async Task An_upgrade_move_can_reprice_the_remaining_nights()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var id = await InHouseAsync(h, admin, "101", nights: 2);
        var moved = await OkAsync<MoveRoomResponse>(await admin.PostAsJsonAsync($"{Desk}/{id}/rooms/{await LineAsync(h, id)}/move",
            new MoveRoomRequest(await RoomAsync(h, "201"), "Upgrade sold", MoveRateOption.Reprice), Ct));
        moved.TypeChanged.ShouldBeTrue();
        moved.NightsRepriced.ShouldBe(2);
        moved.NewTotal.ShouldBe(600m);
        (await ReservationHotel.DayAsync(admin, h.One, h.Today)).Sold.ShouldBe(1);
        (await ReservationHotel.DayAsync(admin, h.Std, h.Today)).Sold.ShouldBe(0);
    }

    [Fact]
    public async Task Two_parallel_moves_into_one_room_give_it_to_only_one_guest()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var a = await InHouseAsync(h, admin, "101");
        var b = await InHouseAsync(h, admin, "102");
        var target = await RoomAsync(h, "103");
        var la = await LineAsync(h, a);
        var lb = await LineAsync(h, b);
        var admin2 = await Admin(h);

        var results = await Task.WhenAll(
            admin.PostAsJsonAsync($"{Desk}/{a}/rooms/{la}/move", new MoveRoomRequest(target, "Parallel A"), Ct),
            admin2.PostAsJsonAsync($"{Desk}/{b}/rooms/{lb}/move", new MoveRoomRequest(target, "Parallel B"), Ct));
        results.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        results.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        (await h.WithDbAsync(app, db => db.ReservationRooms.CountAsync(l => l.AssignedRoomId == target, Ct))).ShouldBe(1);
    }

    // ---------- Extensions (3c) ----------

    [Fact]
    public async Task An_extension_is_quoted_then_blocked_when_a_night_is_sold_out_and_extends_the_stay_when_it_is_not()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var (desk, _) = await As(SystemRoles.FrontOffice, h);
        var std = await InHouseAsync(h, admin, "101", nights: 1);
        await BookAsync(admin, h.Booking(h.Today.AddDays(1), 1, rooms: 3)); // every STD room is sold tomorrow

        var quote = await OkAsync<ExtensionQuote>(await desk.GetAsync($"{Desk}/{std}/extend/quote?newDeparture={h.Today.AddDays(2):yyyy-MM-dd}", Ct));
        quote.Available.ShouldBeFalse();
        quote.Problems.ShouldNotBeEmpty();
        await ErrorAsync(await desk.PostAsJsonAsync($"{Desk}/{std}/extend", new ExtendStayRequest(h.Today.AddDays(2), "Staying on"), Ct),
            HttpStatusCode.Conflict, "no_availability");
        // Overbooking needs reservations.overbook, which front office does not have.
        (await desk.PostAsJsonAsync($"{Desk}/{std}/extend", new ExtendStayRequest(h.Today.AddDays(2), "Staying on", Overbook: true), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await h.WithDbAsync(app, db => db.Reservations.Where(r => r.Id == std).Select(r => r.Departure).SingleAsync(Ct))).ShouldBe(h.Today.AddDays(1));

        var suite = await InHouseAsync(h, admin, "201", nights: 1, type: h.One);
        quote = await OkAsync<ExtensionQuote>(await desk.GetAsync($"{Desk}/{suite}/extend/quote?newDeparture={h.Today.AddDays(3):yyyy-MM-dd}", Ct));
        quote.Available.ShouldBeTrue();
        quote.ExtraNights.ShouldBe(2);
        quote.ExtraTotal.ShouldBe(600m);
        quote.NewTotal.ShouldBe(900m);
        var done = await OkAsync<ExtendStayResponse>(await desk.PostAsJsonAsync($"{Desk}/{suite}/extend",
            new ExtendStayRequest(h.Today.AddDays(3), "Conference extended", Payment: new ExtensionPayment(PaymentMethod.Cash, 600m)), Ct));
        done.NewDeparture.ShouldBe(h.Today.AddDays(3));
        done.Paid.ShouldBe(600m);
        await h.WithDbAsync(app, async db =>
        {
            var res = await db.Reservations.Include(r => r.Rooms).ThenInclude(l => l.Nights).SingleAsync(r => r.Id == suite, Ct);
            res.Departure.ShouldBe(h.Today.AddDays(3));
            res.Rooms.Single().Nights.Count.ShouldBe(3);
            (await db.FolioEntries.Where(e => e.ReservationId == suite && e.Kind == D.EntryKind.Payment).SumAsync(e => e.Credit, Ct)).ShouldBe(600m);
            return 0;
        });
        (await ReservationHotel.DayAsync(admin, h.One, h.Today.AddDays(2))).Sold.ShouldBe(1);
    }

    // ---------- Split rates (3c) ----------

    [Fact]
    public async Task A_night_moved_to_another_plan_is_posted_at_that_plan_and_a_posted_night_cannot_change()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var id = await InHouseAsync(h, admin, "101", nights: 2);
        var line = await LineAsync(h, id);

        var changed = await OkAsync<ChangeNightRatesResponse>(await admin.PutAsJsonAsync($"/api/v1/reservations/{id}/rooms/{line}/rates",
            new ChangeNightRatesRequest(h.Today, h.Today.AddDays(1), h.NonRef, "Corporate rate for the first night"), Ct));
        changed.Nights.ShouldBe(1);
        changed.OldTotal.ShouldBe(400m);
        changed.NewTotal.ShouldBe(380m);
        var segments = await OkAsync<List<NightRateSegmentDto>>(await admin.GetAsync($"/api/v1/reservations/{id}/rate-segments", Ct));
        segments.Select(s => (s.RatePlanCode, s.From, s.Total)).ShouldBe([("NONREF", h.Today, 180m), ("BAR", h.Today.AddDays(1), 200m)]);

        await OkAsync<RoomChargeRunResponse>(await admin.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct));
        await h.WithDbAsync(app, async db =>
        {
            var charges = await db.FolioEntries.Where(e => e.ReservationId == id && e.Kind == D.EntryKind.Charge).ToListAsync(Ct);
            charges.Sum(e => e.Debit).ShouldBe(180m);
            charges.ShouldAllBe(e => e.ServiceDate == h.Today);
            (await db.ReservationNights.SingleAsync(n => n.ReservationRoomId == line && n.Date == h.Today, Ct)).RatePlanId.ShouldBe(h.NonRef);
            return 0;
        });
        await ErrorAsync(await admin.PutAsJsonAsync($"/api/v1/reservations/{id}/rooms/{line}/rates",
            new ChangeNightRatesRequest(h.Today, h.Today.AddDays(2), h.Bar, "Back to BAR"), Ct), HttpStatusCode.Conflict, "night_posted");
    }

    // ---------- Fees (3b) ----------

    [Fact]
    public async Task An_agreed_late_check_out_posts_its_fee_and_charging_less_needs_folio_adjust_and_a_reason()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var s = await OkAsync<HousekeepingSettings>(await admin.GetAsync($"{Hk}/settings", Ct));
        await OkAsync<HousekeepingSettings>(await admin.PutAsJsonAsync($"{Hk}/settings", new UpdateHousekeepingSettingsRequest(s.HousekeepingTaskTime,
            s.TurndownEnabled, s.TurndownTime, s.DeepCleanEveryDays, s.InspectionRequired, 30, new TimeOnly(18, 0), 50m, false, 60, new TimeOnly(6, 0), 50m,
            LateCheckOutFeeEnabled: true), Ct));
        var (desk, _) = await As(SystemRoles.FrontOffice, h);
        var id = await InHouseAsync(h, admin, "101", nights: 1);

        await ErrorAsync(await desk.PutAsJsonAsync($"{Desk}/{id}/late-check-out", new LateCheckOutRequest(new TimeOnly(11, 0)), Ct),
            HttpStatusCode.BadRequest);
        var half = await OkAsync<LateCheckOutResponse>(await desk.PutAsJsonAsync($"{Desk}/{id}/late-check-out", new LateCheckOutRequest(new TimeOnly(15, 0)), Ct));
        half.FeePosted.ShouldBe(100m);
        // Later still: the rest of the full night, not the full night again.
        var full = await OkAsync<LateCheckOutResponse>(await desk.PutAsJsonAsync($"{Desk}/{id}/late-check-out", new LateCheckOutRequest(new TimeOnly(19, 0)), Ct));
        full.FeePosted.ShouldBe(100m);
        await h.WithDbAsync(app, async db =>
        {
            var fees = await (from e in db.FolioEntries
                              join c in db.TransactionCodes on e.TransactionCodeId equals c.Id
                              where e.ReservationId == id && c.SystemKey == D.SystemCodeKeys.LateCheckOutFee
                              select e.Debit).ToListAsync(Ct);
            fees.ShouldBe([100m, 100m], ignoreOrder: true);
            (await db.ReservationRooms.SingleAsync(l => l.ReservationId == id, Ct)).LateCheckOutUntil.ShouldBe(new TimeOnly(19, 0));
            return 0;
        });

        var other = await InHouseAsync(h, admin, "102", nights: 1);
        (await desk.PutAsJsonAsync($"{Desk}/{other}/late-check-out", new LateCheckOutRequest(new TimeOnly(15, 0), 0m, "Loyal guest"), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await ErrorAsync(await admin.PutAsJsonAsync($"{Desk}/{other}/late-check-out", new LateCheckOutRequest(new TimeOnly(15, 0), 0m), Ct),
            HttpStatusCode.BadRequest);
        (await OkAsync<LateCheckOutResponse>(await admin.PutAsJsonAsync($"{Desk}/{other}/late-check-out",
            new LateCheckOutRequest(new TimeOnly(15, 0), 0m, "Loyal guest"), Ct))).FeePosted.ShouldBe(0m);
    }

    [Fact]
    public async Task Check_out_after_the_departure_date_tells_the_desk_the_late_fee_with_tax_so_the_payment_settles()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        // Yesterday's business day is still open, so a one-night stay from yesterday is due out and still in house.
        await h.WithDbAsync(app, async db =>
        {
            db.BusinessDays.Add(new Pms.Domain.Reporting.BusinessDay(h.PropertyId, h.Today.AddDays(-1), DateTime.UtcNow));
            // Service charge 10%, SST 8% on top of it, and a fixed tourism tax per room night for a foreign guest, as in a Malaysian hotel.
            var sc = new TaxDefinition(h.PropertyId, "SERVICE_CHARGE", "Service charge", TaxType.Percentage, 10m, null, new DateOnly(2020, 1, 1), null,
                ChargeCategory.Room, 10);
            var sst = new TaxDefinition(h.PropertyId, "SST", "Sales and service tax", TaxType.Percentage, 8m, null, new DateOnly(2020, 1, 1), null,
                ChargeCategory.Room, 20);
            sst.Update(sst.Code, sst.Name, sst.Type, 8m, null, sst.EffectiveFrom, null, sst.AppliesTo, 20, true, false, "2200-SST");
            var ttx = new TaxDefinition(h.PropertyId, "TOURISM_TAX", "Tourism tax", TaxType.FixedPerRoomPerNight, null, new Pms.Domain.Common.Money(10m, "MYR"),
                new DateOnly(2020, 1, 1), null, ChargeCategory.Room, 30);
            db.TaxDefinitions.AddRange(sc, sst, ttx);
            (await db.Guests.SingleAsync(g => g.Id == h.Booker, Ct)).SetPersonal("GB", null, null, h.Today);
            return await db.SaveChangesAsync(Ct);
        });
        var s = await OkAsync<HousekeepingSettings>(await admin.GetAsync($"{Hk}/settings", Ct));
        await OkAsync<HousekeepingSettings>(await admin.PutAsJsonAsync($"{Hk}/settings", new UpdateHousekeepingSettingsRequest(s.HousekeepingTaskTime,
            s.TurndownEnabled, s.TurndownTime, s.DeepCleanEveryDays, s.InspectionRequired, 30, new TimeOnly(18, 0), 50m, false, 60, new TimeOnly(6, 0), 50m,
            LateCheckOutFeeEnabled: true), Ct));
        var booking = h.Booking(h.Today.AddDays(-1), 1);
        booking.Guarantee = GuaranteeType.CardOnFile;
        var id = await BookAsync(admin, booking);
        await OkAsync<AssignRoomResponse>(await admin.PostAsJsonAsync($"{Desk}/{id}/rooms/{await LineAsync(h, id)}/assign",
            new AssignRoomRequest(await RoomAsync(h, "101"), null, false), Ct));
        await OkAsync<CheckInResponse>(await admin.PostAsJsonAsync($"{Desk}/{id}/check-in", new CheckInRequest(), Ct));
        // The night audit posts the night and closes the day: the guest is now past the departure date.
        var started = await OkAsync<AuditRunSummary>(await admin.PostAsJsonAsync("/api/v1/night-audit/runs", new StartAuditRequest("Checked by the auditor"), Ct),
            HttpStatusCode.Accepted);
        for (var i = 0; i < 120; i++)
        {
            var run = await OkAsync<AuditRunDetails>(await admin.GetAsync($"/api/v1/night-audit/runs/{started.Id}", Ct));
            if (run.Run.Status is not (AuditRunStatus.Pending or AuditRunStatus.Running)) { run.Run.Status.ShouldBe(AuditRunStatus.Completed); break; }
            await Task.Delay(250, Ct);
        }

        var summary = await OkAsync<CheckOutSummary>(await admin.GetAsync($"{Desk}/{id}/check-out", Ct));
        var fee = summary.SuggestedFee.ShouldNotBeNull();
        var target = summary.SuggestedFeeTarget.ShouldNotBeNull();
        target.TotalWithTax.ShouldBeGreaterThanOrEqualTo(Math.Round(Math.Round(fee.Amount * 1.10m, 2) * 1.08m, 2, MidpointRounding.AwayFromZero));
        (fee.Amount * target.TaxFactor + target.TaxFixed).ShouldBe(target.TotalWithTax);
        var window = summary.Windows.Single(w => w.FolioId == target.FolioId && w.WindowNumber == target.WindowNumber);

        // The Web check-out page prefills that window's payment with the balance plus the fee with tax.
        var web = app.WebClient();
        await WebForms.LoginAsync(web, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/");
        (await web.PostAsync("/Account/SwitchProperty", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["propertyId"] = h.PropertyId.ToString(), ["__RequestVerificationToken"] = token }), Ct)).StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.OK);
        var page = await web.GetStringAsync($"/FrontDesk/CheckOut/Index/{id}", Ct);
        page.ShouldContain($"value=\"{window.Balance + target.TotalWithTax:0.00}\"");
        page.ShouldContain("data-pms-fee-window=\"true\"");
        page.ShouldContain($"with tax: <span class=\"fw-semibold\" data-pms-fee-gross>{summary.CurrencyCode} {target.TotalWithTax:#,##0.00}</span>");

        // Paying only the balance, or only the fee with tax, leaves the window short (what the desk did).
        await ErrorAsync(await admin.PostAsJsonAsync($"{Desk}/{id}/check-out", new CheckOutRequest
        {
            Settlements = [new SettlementRequest(window.FolioId, window.WindowNumber, PaymentMethod.Cash, target.TotalWithTax)],
        }, Ct), HttpStatusCode.Conflict, "balance_due");
        // The balance plus the fee with tax settles it.
        await OkAsync<CheckOutResponse>(await admin.PostAsJsonAsync($"{Desk}/{id}/check-out", new CheckOutRequest
        {
            Settlements = [new SettlementRequest(window.FolioId, window.WindowNumber, PaymentMethod.Cash, window.Balance + target.TotalWithTax)],
        }, Ct));
    }

    [Fact]
    public async Task An_early_check_in_posts_its_fee_and_waiving_it_needs_folio_adjust_and_a_reason()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        // Check-in time just before midnight, so "now" is early on the arrival date (the business date of a new property is today, local).
        await h.WithDbAsync(app, async db =>
        {
            var p = await db.Properties.SingleAsync(x => x.Id == h.PropertyId, Ct);
            p.SetTimes(new TimeOnly(23, 59), p.CheckOutTime, p.NightAuditCutoffTime);
            p.SetHousekeepingSettings(p.HousekeepingTaskTime, false, p.TurndownTime, 0, false, 30, p.LateCheckOutFullNightAfter, 50m,
                earlyFeeEnabled: true, earlyGraceMinutes: 0, earlyFullNightBefore: new TimeOnly(23, 58), earlyHalfPercent: 50m, lateFeeEnabled: false);
            return await db.SaveChangesAsync(Ct);
        });
        var (desk, _) = await As(SystemRoles.FrontOffice, h);

        async Task<Guid> AssignedAsync(string room)
        {
            var booking = h.Booking(h.Today, 1);
            booking.Guarantee = GuaranteeType.CardOnFile;
            var id = await BookAsync(admin, booking);
            await OkAsync<AssignRoomResponse>(await admin.PostAsJsonAsync($"{Desk}/{id}/rooms/{await LineAsync(h, id)}/assign",
                new AssignRoomRequest(await RoomAsync(h, room), null, false), Ct));
            return id;
        }

        // The pre-check page shows the suggested fee: the first night (200) in full before 23:58, half in the last minute.
        var id = await AssignedAsync("101");
        var report = await OkAsync<CheckInReport>(await desk.GetAsync($"{Desk}/{id}/check-in", Ct));
        if (report.BusinessDate != h.Today) return; // ran across local midnight: the arrival is no longer today
        var suggested = report.SuggestedFee.ShouldNotBeNull();
        suggested.Amount.ShouldBeOneOf(200m, 100m);

        await OkAsync<CheckInResponse>(await desk.PostAsJsonAsync($"{Desk}/{id}/check-in", new CheckInRequest(), Ct));
        await h.WithDbAsync(app, async db =>
        {
            var fees = await (from e in db.FolioEntries
                              join c in db.TransactionCodes on e.TransactionCodeId equals c.Id
                              where e.ReservationId == id && c.SystemKey == D.SystemCodeKeys.EarlyCheckInFee
                              select e.Debit).ToListAsync(Ct);
            fees.ShouldHaveSingleItem().ShouldBeOneOf(200m, 100m);
            var record = await db.CheckInRecords.SingleAsync(r => r.ReservationId == id, Ct);
            record.EarlyCheckIn.ShouldBeTrue();
            record.FeeAmount.ShouldBe(fees[0]);
            record.FeeWaiverReason.ShouldBeNull();
            return 0;
        });

        // Waiving it: the front office lacks folio.adjust; a manager needs a reason; then nothing is posted and the reason is kept.
        var other = await AssignedAsync("102");
        (await desk.PostAsJsonAsync($"{Desk}/{other}/check-in", new CheckInRequest { Fee = 0m, FeeWaiverReason = "Room was ready" }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await ErrorAsync(await admin.PostAsJsonAsync($"{Desk}/{other}/check-in", new CheckInRequest { Fee = 0m }, Ct), HttpStatusCode.BadRequest);
        await OkAsync<CheckInResponse>(await admin.PostAsJsonAsync($"{Desk}/{other}/check-in",
            new CheckInRequest { Fee = 0m, FeeWaiverReason = "Room was ready" }, Ct));
        await h.WithDbAsync(app, async db =>
        {
            (await (from e in db.FolioEntries
                    join c in db.TransactionCodes on e.TransactionCodeId equals c.Id
                    where e.ReservationId == other && c.SystemKey == D.SystemCodeKeys.EarlyCheckInFee
                    select e.Id).AnyAsync(Ct)).ShouldBeFalse();
            var record = await db.CheckInRecords.SingleAsync(r => r.ReservationId == other, Ct);
            record.FeeAmount.ShouldBe(0m);
            record.FeeWaiverReason.ShouldBe("Room was ready");
            return 0;
        });
    }

    // ---------- Realtime (3a) ----------

    [Fact]
    public async Task The_hub_pushes_status_changes_to_the_property_group_and_only_the_web_origin_passes_cors()
    {
        var h = await HotelAsync();
        var admin = await Admin(h);
        var token = admin.DefaultRequestHeaders.Authorization!.Parameter!;
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(app.Api.Server.BaseAddress, RealtimeHub.Path.TrimStart('/')), o =>
            {
                o.HttpMessageHandlerFactory = _ => app.Api.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        var pushed = new TaskCompletionSource<RoomStatusRealtimeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<RoomStatusRealtimeMessage>(RealtimeHub.RoomStatus, m =>
        {
            if (m.Rooms.Any(r => r.RoomNumber == "101" && r.Code == "VD")) pushed.TrySetResult(m);
        });
        var stays = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<object>(RealtimeHub.StaysChanged, _ => stays.TrySetResult());
        await hub.StartAsync(Ct);
        await hub.InvokeAsync(RealtimeHub.Join, h.PropertyId, Ct);

        // A property the user cannot open is refused.
        var (other, _) = await As(SystemRoles.Housekeeping, h);
        var otherToken = other.DefaultRequestHeaders.Authorization!.Parameter!;
        await using (var refused = new HubConnectionBuilder()
            .WithUrl(new Uri(app.Api.Server.BaseAddress, RealtimeHub.Path.TrimStart('/')), o =>
            {
                o.HttpMessageHandlerFactory = _ => app.Api.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
                o.AccessTokenProvider = () => Task.FromResult<string?>(otherToken);
            }).Build())
        {
            await refused.StartAsync(Ct);
            await Should.ThrowAsync<Microsoft.AspNetCore.SignalR.HubException>(() => refused.InvokeAsync(RealtimeHub.Join, Guid.NewGuid(), Ct));
        }

        await OkAsync(await admin.PostAsJsonAsync($"/api/v1/rooms/{await RoomAsync(h, "101")}/housekeeping-state",
            new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct));
        var message = await pushed.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        message.PropertyId.ShouldBe(h.PropertyId);

        // A hold takes rooms off sale without being a booking; open calendars hear about it too.
        (await admin.PostAsJsonAsync("/api/v1/holds", new HoldRequest(h.Std, h.Today.AddDays(1), h.Today.AddDays(2), 1, null, "Live update"), Ct)).EnsureSuccessStatusCode();
        await stays.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        // CORS: the configured Web origin may negotiate with the hub; any other origin, and the REST API, get no CORS headers.
        async Task<string?> AllowedOrigin(string path, string origin)
        {
            using var preflight = new HttpRequestMessage(HttpMethod.Options, path);
            preflight.Headers.Add("Origin", origin);
            preflight.Headers.Add("Access-Control-Request-Method", "POST");
            preflight.Headers.Add("Access-Control-Request-Headers", "authorization");
            var r = await app.ApiClient().SendAsync(preflight, Ct);
            return r.Headers.TryGetValues("Access-Control-Allow-Origin", out var v) ? v.Single() : null;
        }
        (await AllowedOrigin($"{RealtimeHub.Path}/negotiate", PmsAppFixture.WebOrigin)).ShouldBe(PmsAppFixture.WebOrigin);
        (await AllowedOrigin($"{RealtimeHub.Path}/negotiate", "https://evil.example")).ShouldBeNull();
        (await AllowedOrigin($"{Hk}/rooms", PmsAppFixture.WebOrigin)).ShouldBeNull();
    }
}
