using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pms.Contracts.Common;
using Pms.Contracts.Properties;
using Pms.Contracts.Rooms;
using Pms.Domain.Common;
using Pms.Domain.Rooms;
using RoomOperationalStatus = Pms.Contracts.Rooms.RoomOperationalStatus;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 1: property settings, room types, amenities, attributes, rooms and operational status through the API.</summary>
[Collection(PmsCollection.Name)]
public sealed class RoomsApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Tag() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private Task<HttpClient> Admin(Guid? property = null) =>
        app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, property ?? app.MainPropertyId);

    private static async Task<Guid> CreateTypeAsync(HttpClient client, string code, decimal rate = 200m)
    {
        var response = await client.PostAsJsonAsync("/api/v1/room-types", new CreateRoomTypeRequest
        {
            Code = code, Name = $"Type {code}", MaxAdults = 2, MaxChildren = 1, MaxOccupancy = 3, BaseOccupancy = 2,
            BaseRate = rate, MinimumRate = rate / 2,
        }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RoomTypeDetail>(Ct))!.Id;
    }

    private static Task<HttpResponseMessage> CreateRoomAsync(HttpClient client, string number, Guid typeId, int floor = 9) =>
        client.PostAsJsonAsync("/api/v1/rooms", new CreateRoomRequest { RoomNumber = number, Floor = floor, RoomTypeId = typeId }, Ct);

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    [Fact]
    public async Task Demo_data_is_seeded_and_the_rooms_list_is_ordered_by_floor_then_number()
    {
        var client = await Admin();
        var types = await client.GetFromJsonAsync<PagedResponse<RoomTypeListItem>>("/api/v1/room-types?search=&isActive=true", Ct);
        types!.Items.Select(t => t.Code).ShouldContain("STD");
        types.Items.Select(t => t.Code).ShouldContain("DLX");
        types.Items.Select(t => t.Code).ShouldContain("STE");
        var std = types.Items.Single(t => t.Code == "STD");
        std.CurrencyCode.ShouldBe("MYR");
        std.Amenities.ShouldContain("Free Wi-Fi");
        std.MinimumRate.ShouldBeLessThanOrEqualTo(std.BaseRate);

        var rooms = await client.GetFromJsonAsync<PagedResponse<RoomListItem>>("/api/v1/rooms?floor=1&pageSize=100", Ct);
        rooms!.TotalCount.ShouldBe(10);
        rooms.Items.Select(r => r.RoomNumber).ShouldBe(Enumerable.Range(1, 10).Select(n => $"1{n:00}"));
        rooms.Items.First(r => r.RoomNumber == "101").Attributes.ShouldContain("Accessible");

        var all = await client.GetFromJsonAsync<PagedResponse<RoomListItem>>("/api/v1/rooms?search=0&pageSize=100&isActive=true", Ct);
        all!.Items.Count(r => r.Floor is >= 1 and <= 3 && r.RoomNumber.Length == 3).ShouldBe(30);

        var bad = await client.GetAsync("/api/v1/rooms?sortBy=notes", Ct);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Room_numbers_are_unique_per_property_but_may_repeat_in_another_property()
    {
        var tag = Tag();
        var main = await Admin();
        var typeId = await CreateTypeAsync(main, $"U{tag}");
        (await CreateRoomAsync(main, $"R{tag}", typeId)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var duplicate = await CreateRoomAsync(main, $"r{tag.ToLowerInvariant()}", typeId);
        duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemAsync(duplicate)).GetProperty("errors").GetProperty("RoomNumber")[0].GetString()!.ShouldContain("already exists");

        var side = await Admin(app.OtherPropertyId);
        var sideType = await CreateTypeAsync(side, $"U{tag}"); // codes are per property too
        var sideRoom = await CreateRoomAsync(side, $"R{tag}", sideType);
        sideRoom.StatusCode.ShouldBe(HttpStatusCode.Created);
        var sideRoomId = (await sideRoom.Content.ReadFromJsonAsync<RoomDetail>(Ct))!.Id;

        // Property isolation: MAIN cannot see SIDE's room, and cannot use SIDE's room type.
        (await main.GetAsync($"/api/v1/rooms/{sideRoomId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CreateRoomAsync(main, $"Q{tag}", sideType)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // The database enforces it too, whatever the application does.
        var actor = new TestCurrentUser { PropertyId = app.MainPropertyId };
        await using var db = app.CreateAppContext(actor);
        db.Rooms.Add(new Room(app.MainPropertyId, $"R{tag}", 1, typeId));
        var ex = await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        ex.InnerException.ShouldBeOfType<Npgsql.PostgresException>().SqlState.ShouldBe("23505");
    }

    [Fact]
    public async Task A_room_type_with_active_rooms_cannot_be_deactivated()
    {
        var tag = Tag();
        var client = await Admin();
        var typeId = await CreateTypeAsync(client, $"D{tag}");
        var room = await (await CreateRoomAsync(client, $"D{tag}", typeId)).Content.ReadFromJsonAsync<RoomDetail>(Ct);

        var type = await client.GetFromJsonAsync<RoomTypeDetail>($"/api/v1/room-types/{typeId}", Ct);
        type!.ActiveRoomCount.ShouldBe(1);
        var deactivate = await client.PutAsJsonAsync($"/api/v1/room-types/{typeId}", ToUpdate(type) with { IsActive = false }, Ct);
        deactivate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ProblemAsync(deactivate)).GetProperty("detail").GetString()!.ShouldContain("1 active room");

        // Deactivate the room, then the type can go.
        var roomUpdate = await client.PutAsJsonAsync($"/api/v1/rooms/{room!.Id}", new UpdateRoomRequest
        {
            RoomNumber = room.RoomNumber, Floor = room.Floor, RoomTypeId = typeId, IsActive = false, Version = room.Version,
        }, Ct);
        roomUpdate.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        type = await client.GetFromJsonAsync<RoomTypeDetail>($"/api/v1/room-types/{typeId}", Ct);
        (await client.PutAsJsonAsync($"/api/v1/room-types/{typeId}", ToUpdate(type!) with { IsActive = false }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // An inactive type cannot receive new rooms.
        (await CreateRoomAsync(client, $"E{tag}", typeId)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Room_type_rules_are_validated()
    {
        var client = await Admin();
        var response = await client.PostAsJsonAsync("/api/v1/room-types", new CreateRoomTypeRequest
        {
            Code = $"V{Tag()}", Name = "Invalid", MaxAdults = 2, MaxChildren = 0, MaxOccupancy = 3, BaseOccupancy = 4,
            BaseRate = 100m, MinimumRate = 150m,
        }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await ProblemAsync(response)).GetProperty("errors");
        errors.TryGetProperty("MinimumRate", out _).ShouldBeTrue();
        errors.TryGetProperty("MaxOccupancy", out _).ShouldBeTrue();
        errors.TryGetProperty("BaseOccupancy", out _).ShouldBeTrue();

        var dup = await client.PostAsJsonAsync("/api/v1/room-types", new CreateRoomTypeRequest
        {
            Code = "std", Name = "Dup", MaxAdults = 1, MaxOccupancy = 1, BaseOccupancy = 1, BaseRate = 10m, MinimumRate = 5m,
        }, Ct);
        (await ProblemAsync(dup)).GetProperty("errors").GetProperty("Code")[0].GetString()!.ShouldContain("already uses");
    }

    [Fact]
    public async Task Out_of_order_change_needs_a_reason_and_dates_changes_status_and_is_audited()
    {
        var tag = Tag();
        var client = await Admin();
        var typeId = await CreateTypeAsync(client, $"O{tag}");
        var room = (await (await CreateRoomAsync(client, $"O{tag}", typeId, floor: 7)).Content.ReadFromJsonAsync<RoomDetail>(Ct))!;
        var today = room.BusinessDate;

        var noReason = await client.PostAsJsonAsync($"/api/v1/rooms/{room.Id}/status-periods",
            new SetRoomStatusRequest(RoomOperationalStatus.OutOfOrder, today, today.AddDays(2), " "), Ct);
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemAsync(noReason)).GetProperty("errors").TryGetProperty("Reason", out _).ShouldBeTrue();

        var past = await client.PostAsJsonAsync($"/api/v1/rooms/{room.Id}/status-periods",
            new SetRoomStatusRequest(RoomOperationalStatus.OutOfOrder, today.AddDays(-1), today, "Leak"), Ct);
        (await ProblemAsync(past)).GetProperty("errors").TryGetProperty("StartDate", out _).ShouldBeTrue();

        var set = await client.PostAsJsonAsync($"/api/v1/rooms/{room.Id}/status-periods",
            new SetRoomStatusRequest(RoomOperationalStatus.OutOfOrder, today, today.AddDays(2), "Bathroom leak"), Ct);
        set.StatusCode.ShouldBe(HttpStatusCode.Created);
        var periodId = (await set.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        (await client.GetFromJsonAsync<RoomDetail>($"/api/v1/rooms/{room.Id}", Ct))!.Status.ShouldBe(RoomOperationalStatus.OutOfOrder);
        var ooo = await client.GetFromJsonAsync<PagedResponse<RoomListItem>>($"/api/v1/rooms?status=OutOfOrder&search=O{tag}", Ct);
        var item = ooo!.Items.ShouldHaveSingleItem();
        item.StatusReason.ShouldBe("Bathroom leak");
        item.StatusUntil.ShouldBe(today.AddDays(2));
        (await client.GetFromJsonAsync<PagedResponse<RoomListItem>>($"/api/v1/rooms?status=InService&search=O{tag}", Ct))!.TotalCount.ShouldBe(0);

        var overlap = await client.PostAsJsonAsync($"/api/v1/rooms/{room.Id}/status-periods",
            new SetRoomStatusRequest(RoomOperationalStatus.OutOfService, today.AddDays(1), today.AddDays(5), "Paint"), Ct);
        overlap.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // A user without rooms.outoforder (Front Office) can read rooms but not change their status.
        var frontOffice = await app.CreateUserAsync("FrontOffice");
        var fo = await app.SignedInAsync(frontOffice.UserName, PmsAppFixture.DefaultPassword, app.MainPropertyId);
        (await fo.GetAsync($"/api/v1/rooms/{room.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fo.PostAsJsonAsync($"/api/v1/rooms/{room.Id}/status-periods/{periodId}/release", new ReleaseRoomStatusRequest(null), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await fo.PostAsJsonAsync("/api/v1/rooms", new CreateRoomRequest { RoomNumber = "X1", RoomTypeId = typeId }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var release = await client.PostAsJsonAsync($"/api/v1/rooms/{room.Id}/status-periods/{periodId}/release", new ReleaseRoomStatusRequest("Fixed early"), Ct);
        release.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<RoomDetail>($"/api/v1/rooms/{room.Id}", Ct))!.Status.ShouldBe(RoomOperationalStatus.InService);
        var history = await client.GetFromJsonAsync<List<RoomStatusPeriodDto>>($"/api/v1/rooms/{room.Id}/status-periods", Ct);
        var period = history!.ShouldHaveSingleItem();
        period.IsCancelled.ShouldBeTrue(); // started today, so releasing today withdraws it entirely
        period.CreatedByName.ShouldBe("Administrator");
        period.ReleaseNote.ShouldBe("Fixed early");

        await using var db = app.CreateAppContext(new TestCurrentUser());
        var audits = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityName == nameof(RoomStatusPeriod) && a.EntityId == periodId.ToString())
            .OrderBy(a => a.TimestampUtc).ToListAsync(Ct);
        audits.Count.ShouldBe(2);
        audits.ShouldAllBe(a => a.Action == AuditAction.StatusChange && a.UserId != null && a.PropertyId == app.MainPropertyId);
        audits[0].NewValues!.ShouldContain("Bathroom leak");
        audits[0].NewValues!.ShouldContain("OutOfOrder");
        audits[1].NewValues!.ShouldContain("IsCancelled");
    }

    [Fact]
    public async Task Bulk_create_previews_creates_all_or_nothing_and_rejects_duplicates()
    {
        var client = await Admin();
        var typeId = await CreateTypeAsync(client, $"B{Tag()}");
        var request = new BulkCreateRoomsRequest { FloorFrom = 150, FloorTo = 151, NumberFrom = 1, NumberTo = 3, RoomTypeId = typeId, DryRun = true };

        var preview = await (await client.PostAsJsonAsync("/api/v1/rooms/bulk", request, Ct)).Content.ReadFromJsonAsync<BulkCreateRoomsResponse>(Ct);
        preview!.DryRun.ShouldBeTrue();
        preview.CreatedCount.ShouldBe(0);
        preview.Rooms.Select(r => r.RoomNumber).ShouldBe(["15001", "15002", "15003", "15101", "15102", "15103"]);
        (await client.GetFromJsonAsync<PagedResponse<RoomListItem>>("/api/v1/rooms?floor=150", Ct))!.TotalCount.ShouldBe(0);

        var created = await (await client.PostAsJsonAsync("/api/v1/rooms/bulk", request with { DryRun = false }, Ct)).Content.ReadFromJsonAsync<BulkCreateRoomsResponse>(Ct);
        created!.CreatedCount.ShouldBe(6);
        (await client.GetFromJsonAsync<PagedResponse<RoomListItem>>("/api/v1/rooms?floor=151", Ct))!.TotalCount.ShouldBe(3);

        // Overlapping batch: preview flags the clash, and the real run creates nothing.
        var overlapping = request with { NumberTo = 4 };
        var flagged = await (await client.PostAsJsonAsync("/api/v1/rooms/bulk", overlapping, Ct)).Content.ReadFromJsonAsync<BulkCreateRoomsResponse>(Ct);
        flagged!.Rooms.Count(r => r.AlreadyExists).ShouldBe(6);
        var conflict = await client.PostAsJsonAsync("/api/v1/rooms/bulk", overlapping with { DryRun = false }, Ct);
        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.GetFromJsonAsync<PagedResponse<RoomListItem>>("/api/v1/rooms?floor=150", Ct))!.TotalCount.ShouldBe(3);

        var duplicates = await client.PostAsJsonAsync("/api/v1/rooms/bulk", request with { Pattern = "{nn}" }, Ct);
        duplicates.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemAsync(duplicates)).GetProperty("errors").TryGetProperty("Pattern", out _).ShouldBeTrue();

        var tooMany = await client.PostAsJsonAsync("/api/v1/rooms/bulk", request with { FloorTo = 160, NumberTo = 99 }, Ct);
        tooMany.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Amenities_and_attributes_are_managed_per_property()
    {
        var tag = Tag();
        var client = await Admin();
        var create = await client.PostAsJsonAsync("/api/v1/amenities", new AmenityRequest($"A{tag}", "Rain shower", "droplet", 5), Ct);
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        var amenity = (await create.Content.ReadFromJsonAsync<AmenityItem>(Ct))!;

        var update = await client.PutAsJsonAsync($"/api/v1/amenities/{amenity.Id}",
            new AmenityRequest($"A{tag}", "Rain shower (new)", "droplet", 5, IsActive: false, Version: amenity.Version), Ct);
        update.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var stale = await client.PutAsJsonAsync($"/api/v1/amenities/{amenity.Id}",
            new AmenityRequest($"A{tag}", "Stale", null, 5, Version: amenity.Version), Ct);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var inactive = await client.GetFromJsonAsync<PagedResponse<AmenityItem>>($"/api/v1/amenities?isActive=false&search=A{tag}", Ct);
        inactive!.Items.ShouldHaveSingleItem().Name.ShouldBe("Rain shower (new)");

        var side = await Admin(app.OtherPropertyId);
        (await side.GetFromJsonAsync<PagedResponse<AmenityItem>>($"/api/v1/amenities?search=A{tag}", Ct))!.TotalCount.ShouldBe(0);

        var attr = await client.PostAsJsonAsync("/api/v1/room-attributes", new RoomAttributeRequest($"T{tag}", "Garden view", 1), Ct);
        attr.StatusCode.ShouldBe(HttpStatusCode.Created);
        var again = await client.PostAsJsonAsync("/api/v1/room-attributes", new RoomAttributeRequest($"t{tag}", "Dup", 1), Ct);
        (await ProblemAsync(again)).GetProperty("errors").TryGetProperty("Code", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Property_settings_are_edited_for_the_selected_property_only()
    {
        var client = await Admin();
        var settings = await client.GetFromJsonAsync<PropertyDetail>($"/api/v1/properties/{app.MainPropertyId}", Ct);
        settings!.TimeZoneId.ShouldBe("Asia/Kuala_Lumpur");
        settings.CheckInTime.ShouldBe(new TimeOnly(15, 0));
        settings.CurrencyLocked.ShouldBeTrue(); // demo room types exist

        var update = ToUpdate(settings) with
        {
            LegalName = "Main Hotel Sdn Bhd", City = "Kuala Lumpur", CountryCode = "my", SstRegistrationNo = "W10-1808-32000001",
            CheckOutTime = new TimeOnly(11, 0), NightAuditCutoffTime = new TimeOnly(2, 30),
        };
        (await client.PutAsJsonAsync($"/api/v1/properties/{app.MainPropertyId}", update, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var saved = await client.GetFromJsonAsync<PropertyDetail>($"/api/v1/properties/{app.MainPropertyId}", Ct);
        saved!.CountryCode.ShouldBe("MY");
        saved.CheckOutTime.ShouldBe(new TimeOnly(11, 0));

        var currency = await client.PutAsJsonAsync($"/api/v1/properties/{app.MainPropertyId}", ToUpdate(saved) with { CurrencyCode = "USD" }, Ct);
        (await ProblemAsync(currency)).GetProperty("errors").TryGetProperty("CurrencyCode", out _).ShouldBeTrue();

        var badZone = await client.PutAsJsonAsync($"/api/v1/properties/{app.MainPropertyId}", ToUpdate(saved) with { TimeZoneId = "Mars/Olympus" }, Ct);
        (await ProblemAsync(badZone)).GetProperty("errors").TryGetProperty("TimeZoneId", out _).ShouldBeTrue();

        // Another property's settings need that property selected.
        (await client.GetAsync($"/api/v1/properties/{app.OtherPropertyId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Only_users_with_all_properties_create_properties()
    {
        var code = $"P{Tag()}";
        var request = new CreatePropertyRequest
        {
            // "Riverside" sorts after "Main Hotel": Web sign-in defaults to the first property by name.
            Code = code, Name = "Riverside Resort", TimeZoneId = "Asia/Kuala_Lumpur", CurrencyCode = "MYR",
            CheckInTime = new TimeOnly(14, 0), CheckOutTime = new TimeOnly(12, 0), NightAuditCutoffTime = new TimeOnly(3, 0),
        };

        var manager = await app.CreateUserAsync("Manager");
        var mgr = await app.SignedInAsync(manager.UserName, PmsAppFixture.DefaultPassword);
        (await mgr.PostAsJsonAsync("/api/v1/properties", request, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var admin = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var created = await admin.PostAsJsonAsync("/api/v1/properties", request, Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<PropertySummary>(Ct))!.Id;

        // No room types yet, so its currency may still change.
        var scoped = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, id);
        var detail = await scoped.GetFromJsonAsync<PropertyDetail>($"/api/v1/properties/{id}", Ct);
        detail!.CurrencyLocked.ShouldBeFalse();
        (await scoped.PutAsJsonAsync($"/api/v1/properties/{id}", ToUpdate(detail) with { CurrencyCode = "SGD" }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.PostAsJsonAsync("/api/v1/properties", request, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // code taken
    }

    [Fact]
    public async Task Room_endpoints_need_a_selected_property()
    {
        var client = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var response = await client.GetAsync("/api/v1/rooms", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ApiHelpers.ErrorCodeAsync(response)).ShouldBe("property_required");
    }

    private static UpdateRoomTypeRequest ToUpdate(RoomTypeDetail t) => new()
    {
        Code = t.Code, Name = t.Name, Description = t.Description, MaxAdults = t.MaxAdults, MaxChildren = t.MaxChildren,
        MaxOccupancy = t.MaxOccupancy, BaseOccupancy = t.BaseOccupancy, BaseRate = t.BaseRate, MinimumRate = t.MinimumRate,
        BedConfiguration = t.BedConfiguration, SizeSqm = t.SizeSqm, SortOrder = t.SortOrder, AmenityIds = t.AmenityIds,
        IsActive = t.IsActive, Version = t.Version,
    };

    private static UpdatePropertyRequest ToUpdate(PropertyDetail p) => new()
    {
        Name = p.Name, LegalName = p.LegalName, AddressLine1 = p.AddressLine1, AddressLine2 = p.AddressLine2, City = p.City,
        State = p.State, Postcode = p.Postcode, CountryCode = p.CountryCode, Phone = p.Phone, Email = p.Email, Website = p.Website,
        TimeZoneId = p.TimeZoneId, CurrencyCode = p.CurrencyCode, CheckInTime = p.CheckInTime, CheckOutTime = p.CheckOutTime,
        NightAuditCutoffTime = p.NightAuditCutoffTime, SstRegistrationNo = p.SstRegistrationNo,
        TourismTaxRegistrationNo = p.TourismTaxRegistrationNo, CompanyRegistrationNo = p.CompanyRegistrationNo, Version = p.Version,
    };
}
