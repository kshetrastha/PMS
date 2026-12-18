using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reporting;
using Pms.Contracts.Reservations;
using Pms.Domain.Common;
using Pms.Domain.Properties;
using Pms.Domain.Rates;
using Pms.Domain.Rooms;
using Pms.Domain.Taxes;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Web;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using D = Pms.Domain.Reporting;

namespace Pms.IntegrationTests.Performance;

/// <summary>
/// Phase 10 performance audit; skipped unless PMS_PERF=1. It builds a 300-room property with about two years of history and
/// times the availability search, the night audit and the main read screens through the real API.
///
/// History is made by cloning: one stay is booked, checked in, audited for three nights and checked out through the API, then
/// its rows (reservation, lines, nights, folios, entries, invoice, tasks, status history, audit log rows) are copied in SQL about
/// 54,600 times with fresh ids, dates moved back across two years and rooms spread over all 300. The first audit's day rows
/// (statistics, revenue summaries, run and steps) are copied for every past day. The current day (about 225 in-house stays,
/// 20 arrivals that will not show, 600 future bookings) goes through the API, so the timed audit does real work.
/// Results are written to PMS_PERF_OUT (default: %TEMP%/pms-perf.md).
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class PerformanceAuditTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Desk = "/api/v1/front-desk/reservations";
    private const int RoomCount = 300;
    private const int HistoryDays = 745;

    private readonly StringBuilder _out = new();
    private readonly SqlCounter _sql = SqlCounter.Start();

    [Fact]
    public async Task A_300_room_property_with_two_years_of_history()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PMS_PERF") == "1", "Set PMS_PERF=1 to run the Phase 10 performance audit.");
        File.WriteAllText(OutPath, "");
        var total = Stopwatch.StartNew();

        var hotel = await PerfHotel.CreateAsync(app, RoomCount);
        var c = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, hotel.PropertyId);
        var s = await OkAsync<FrontDeskSettings>(await c.GetAsync("/api/v1/front-desk/settings", Ct));
        await OkAsync<FrontDeskSettings>(await c.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime,
            s.AutoAssignTime, Pms.Contracts.FrontDesk.IdRequirement.None, false, s.AllowEarlyCheckIn, s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold), Ct));

        // 1. The template stay, worked through the API: book, assign, check in, three audits, settle, check out.
        var step = Stopwatch.StartNew();
        var start = hotel.Today.AddDays(-HistoryDays);
        await hotel.SetBusinessDateAsync(app, start);
        var template = await InHouseAsync(c, hotel, hotel.Booker, start, 3, 0);
        var firstRun = (await RunAuditAsync(c)).Run.Id;
        await RunAuditAsync(c);
        await RunAuditAsync(c);
        var summary = await OkAsync<CheckOutSummary>(await c.GetAsync($"{Desk}/{template}/check-out", Ct));
        await OkAsync<CheckOutResponse>(await c.PostAsJsonAsync($"{Desk}/{template}/check-out", new CheckOutRequest
        {
            Settlements = summary.Windows.Where(w => w.Balance != 0).Select(w => new SettlementRequest(w.FolioId, w.WindowNumber, PaymentMethod.Cash, w.Balance)).ToList(),
        }, Ct));
        Line($"Template stay through the API: {step.Elapsed.TotalSeconds:N1} s");

        // 2. Clone it across two years, then the first audit's day rows across every past day.
        step.Restart();
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var cs = scope.ServiceProvider.GetRequiredService<PmsDbContext>().Database.GetConnectionString()!;
            await using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync(Ct);
            var cloner = await Cloner.LoadAsync(conn);

            var stays = await cloner.ClosureAsync([template, hotel.Booker], exclude: []);
            Line($"Stay tables cloned: {string.Join(", ", stays.Tables)}");
            var perRoom = (HistoryDays - 12) / 4;
            var n = RoomCount * perRoom;
            var offset = $"(9 + ((g - 1) / {RoomCount}) * 4 + ((g - 1) % {RoomCount}) % 4)";
            var roomIndex = $"(((g - 1) % {RoomCount}) + 1)";
            var rows = await cloner.CloneAsync(stays, n, offset, roomIndex, hotel.Rooms[0], hotel.RoomIds, hotel.RoomTypeOfRoom, includeAuditLogs: true);
            Line($"History: {n:N0} stays cloned ({rows:N0} rows) in {step.Elapsed.TotalSeconds:N1} s");

            step.Restart();
            var days = await cloner.ClosureAsync([firstRun], exclude: stays.Tables);
            var dayRows = await cloner.CloneAsync(days, HistoryDays - 5, "(2 + g)", null, Guid.Empty, [], [], includeAuditLogs: false);
            Line($"Day history: {HistoryDays - 5} days ({dayRows:N0} rows; tables {string.Join(", ", days.Tables)}) in {step.Elapsed.TotalSeconds:N1} s");

            step.Restart();
            await using (var analyze = new NpgsqlCommand("ANALYZE", conn) { CommandTimeout = 0 }) await analyze.ExecuteNonQueryAsync(Ct);
            Line($"ANALYZE: {step.Elapsed.TotalSeconds:N1} s");
            Line("");
            Line("| Table | Rows |");
            Line("|---|---:|");
            await using var count = new NpgsqlCommand("SELECT relname, n_live_tup FROM pg_stat_user_tables ORDER BY n_live_tup DESC LIMIT 15", conn);
            await using var r = await count.ExecuteReaderAsync(Ct);
            while (await r.ReadAsync(Ct)) Line($"| {r.GetString(0)} | {r.GetInt64(1):N0} |");
            Line("");
        }

        // 3. Today through the API: yesterday is the business date; 225 stays in house, 20 arrivals that never come, 600 bookings ahead.
        step.Restart();
        var day = hotel.Today.AddDays(-1);
        await hotel.SetBusinessDateAsync(app, day);
        var guest = await hotel.NewGuestAsync(app, "Current");
        for (var i = 1; i <= 225; i++) await InHouseAsync(c, hotel, guest, day, 1 + i % 4, i);
        for (var i = 0; i < 20; i++) await BookAsync(c, hotel.Booking(guest, day, 2, hotel.RoomTypeOfRoom[260 + i]));
        var future = 0;
        for (var i = 0; i < 600; i++)
        {
            var type = hotel.RoomTypeOfRoom[(i * 7) % RoomCount];
            var res = await c.PostAsJsonAsync("/api/v1/reservations", hotel.Booking(guest, day.AddDays(1 + i % 60), 1 + i % 4, type), Ct);
            if (res.StatusCode == HttpStatusCode.Created) future++;
        }
        Line($"Current day through the API: 225 in house, 20 no-shows to be, {future} future bookings, in {step.Elapsed.TotalSeconds:N1} s");
        Line("");

        // 4. Timings: warm once, then five runs each. SQL = database commands for one request (N+1 shows as a count that grows with data).
        Line("| Operation | Median ms | Max ms | SQL commands |");
        Line("|---|---:|---:|---:|");
        var std = hotel.RoomTypeIds[0];
        await TimeAsync("Availability search, 1 night, all room types", () => c.PostAsJsonAsync("/api/v1/availability/search", new AvailabilitySearchRequest(day, day.AddDays(1), 2), Ct));
        await TimeAsync("Availability search, 7 nights, all room types", () => c.PostAsJsonAsync("/api/v1/availability/search", new AvailabilitySearchRequest(day.AddDays(3), day.AddDays(10), 2), Ct));
        await TimeAsync("Availability grid, 31 nights, all room types", () => c.GetAsync($"/api/v1/availability?from={day:yyyy-MM-dd}&to={day.AddDays(30):yyyy-MM-dd}", Ct));
        await TimeAsync("Rate quote, 3 nights", () => c.PostAsJsonAsync("/api/v1/rates/quote", new Pms.Contracts.Rates.RateQuoteRequest { RoomTypeId = std, RatePlanId = hotel.Bar, Arrival = day.AddDays(5), Departure = day.AddDays(8), Adults = 2 }, Ct));
        await TimeAsync("Front desk dashboard", () => c.GetAsync("/api/v1/front-desk/dashboard", Ct));
        await TimeAsync("In-house list, page 1", () => c.GetAsync($"/api/v1/front-desk/lists?kind={FrontDeskListKind.InHouse}", Ct));
        await TimeAsync("Arrivals list, page 1", () => c.GetAsync($"/api/v1/front-desk/lists?kind={FrontDeskListKind.Arrivals}", Ct));
        await TimeAsync("Reservations list, search by name", () => c.GetAsync("/api/v1/reservations?search=Current", Ct));
        await TimeAsync("Reservations list, arrivals in one past month", () => c.GetAsync($"/api/v1/reservations?arrivalFrom={day.AddDays(-200):yyyy-MM-dd}&arrivalTo={day.AddDays(-170):yyyy-MM-dd}", Ct));
        await TimeAsync("Guest search by last name", () => c.GetAsync("/api/v1/guests?search=Booker", Ct));
        await TimeAsync("Housekeeping board", () => c.GetAsync("/api/v1/housekeeping/board", Ct));
        await TimeAsync("Rooms list, page 1", () => c.GetAsync("/api/v1/rooms", Ct));
        await TimeAsync("KPI dashboard", () => c.GetAsync("/api/v1/kpis/dashboard", Ct));
        await TimeAsync("KPIs for one year by month", () => c.GetAsync($"/api/v1/kpis?from={day.AddDays(-365):yyyy-MM-dd}&to={day.AddDays(-1):yyyy-MM-dd}&groupBy=month", Ct));
        await TimeAsync("Report: manager flash", () => c.GetAsync($"/api/v1/reports/manager-flash?date={day.AddDays(-1):yyyy-MM-dd}", Ct));
        await TimeAsync("Report: revenue by source, one year", () => c.GetAsync($"/api/v1/reports/revenue-by-source?from={day.AddDays(-365):yyyy-MM-dd}&to={day.AddDays(-1):yyyy-MM-dd}", Ct));
        await TimeAsync("Report: arrivals, one day", () => c.GetAsync($"/api/v1/reports/arrivals?date={day.AddDays(-100):yyyy-MM-dd}", Ct));
        await TimeAsync("Report: rate discrepancies, one month", () => c.GetAsync($"/api/v1/reports/rate-discrepancies?from={day.AddDays(-30):yyyy-MM-dd}&to={day.AddDays(-1):yyyy-MM-dd}", Ct));
        await TimeAsync("Report: arrivals CSV export, one month", () => c.GetAsync($"/api/v1/reports/arrivals/export?format=csv&from={day.AddDays(-30):yyyy-MM-dd}&to={day.AddDays(-1):yyyy-MM-dd}", Ct));

        // 5. The night audit for the current day.
        Line("");
        var before = _sql.Count;
        var audit = Stopwatch.StartNew();
        var run = await RunAuditAsync(c);
        audit.Stop();
        Line($"Night audit of {day:yyyy-MM-dd}: {run.Run.Status}, {audit.Elapsed.TotalSeconds:N2} s wall time, {_sql.Count - before:N0} SQL commands");
        Line("");
        Line("| Step | ms |");
        Line("|---|---:|");
        foreach (var st in run.Steps.OrderBy(x => x.Sequence))
            Line($"| {st.Title} | {(st.FinishedAtUtc - st.StartedAtUtc)?.TotalMilliseconds ?? 0:N0} |");
        Line("");
        Line($"Total harness time: {total.Elapsed.TotalMinutes:N1} min");

        run.Run.Status.ShouldBe(AuditRunStatus.Completed);
    }

    private static readonly string OutPath = Environment.GetEnvironmentVariable("PMS_PERF_OUT") is { Length: > 0 } p ? p : Path.Combine(Path.GetTempPath(), "pms-perf.md");

    private void Line(string text) { _out.AppendLine(text); File.AppendAllText(OutPath, text + Environment.NewLine); }

    private async Task TimeAsync(string name, Func<Task<HttpResponseMessage>> call)
    {
        var warm = await call();
        if (!warm.IsSuccessStatusCode)
        {
            Line($"| {name} | failed {(int)warm.StatusCode} | | {(await warm.Content.ReadAsStringAsync(Ct)).Replace('|', '/')[..Math.Min(200, (int)(warm.Content.Headers.ContentLength ?? 200))]} |");
            return;
        }
        var times = new List<double>();
        var commands = 0;
        for (var i = 0; i < 5; i++)
        {
            var before = _sql.Count;
            var sw = Stopwatch.StartNew();
            var res = await call();
            await res.Content.ReadAsByteArrayAsync(Ct);
            sw.Stop();
            commands = _sql.Count - before;
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Line($"| {name} | {times[2]:N0} | {times[^1]:N0} | {commands} |");
    }

    private async Task<Guid> InHouseAsync(HttpClient c, PerfHotel h, Guid booker, DateOnly arrival, int nights, int roomIndex)
    {
        var id = await BookAsync(c, h.Booking(booker, arrival, nights, h.RoomTypeOfRoom[roomIndex]));
        var line = await h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == id).Select(l => l.Id).FirstAsync(Ct));
        await OkAsync<AssignRoomResponse>(await c.PostAsJsonAsync($"{Desk}/{id}/rooms/{line}/assign", new AssignRoomRequest(h.RoomIds[roomIndex], null, false), Ct));
        await OkAsync<CheckInResponse>(await c.PostAsJsonAsync($"{Desk}/{id}/check-in", new CheckInRequest(), Ct));
        return id;
    }

    private static async Task<Guid> BookAsync(HttpClient c, CreateReservationRequest r) =>
        (await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync("/api/v1/reservations", r, Ct), HttpStatusCode.Created)).Id;

    private static async Task<AuditRunDetails> RunAuditAsync(HttpClient c)
    {
        var started = await OkAsync<AuditRunSummary>(await c.PostAsJsonAsync("/api/v1/night-audit/runs", new StartAuditRequest("Performance audit"), Ct), HttpStatusCode.Accepted);
        for (var i = 0; i < 6000; i++)
        {
            var run = await OkAsync<AuditRunDetails>(await c.GetAsync($"/api/v1/night-audit/runs/{started.Id}", Ct));
            if (run.Run.Status is not (AuditRunStatus.Pending or AuditRunStatus.Running)) return run;
            await Task.Delay(50, Ct);
        }
        throw new TimeoutException("The audit run did not finish.");
    }

    private static async Task<T> OkAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    /// <summary>Counts EF database commands through EF's DiagnosticListener (requests are timed one at a time; jobs are off in tests).</summary>
    private sealed class SqlCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public static SqlCounter Start() { var c = new SqlCounter(); DiagnosticListener.AllListeners.Subscribe(c); return c; }
        public void OnNext(DiagnosticListener value) { if (value.Name == DbLoggerCategory.Name) value.Subscribe(this); }
        public void OnNext(KeyValuePair<string, object?> value) { if (value.Key == RelationalEventId.CommandExecuted.Name) Interlocked.Increment(ref _count); }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}

/// <summary>300 rooms on 10 floors: STD 150, DLX 100, FAM 40, STE 10; BAR with service charge, SST and tourism tax.</summary>
internal sealed class PerfHotel
{
    public required Guid PropertyId { get; init; }
    public required Guid Bar { get; init; }
    public required Guid Booker { get; init; }
    public required DateOnly Today { get; init; }
    public required Guid[] Rooms { get; init; }
    public Guid[] RoomIds => Rooms;
    public required Guid[] RoomTypeOfRoom { get; init; }
    public required Guid[] RoomTypeIds { get; init; }

    public static async Task<PerfHotel> CreateAsync(PmsAppFixture app, int roomCount)
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var property = new Property($"P{tag}", $"Performance {tag}", "Asia/Kuala_Lumpur", "MYR");
        property.SetHousekeepingSettings(Property.DefaultHousekeepingTaskTime, false, Property.DefaultTurndownTime, 0, false, 30,
            Property.DefaultLateCheckOutFullNightAfter, 50m, false, 60, Property.DefaultEarlyCheckInFullNightBefore, 50m, lateFeeEnabled: false);
        db.Properties.Add(property);
        await db.SaveChangesAsync();

        var pid = property.Id;
        scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = pid;
        Money M(decimal v) => new(v, "MYR");
        var types = new[] { ("STD", "Standard", 150, 220m), ("DLX", "Deluxe", 100, 300m), ("FAM", "Family", 40, 380m), ("STE", "Suite", 10, 650m) }
            .Select((t, i) => (Type: new RoomType(pid, t.Item1, t.Item2, new RoomCapacity(2, 1, 3, 2), M(t.Item4), M(100)), Count: t.Item3)).ToList();
        db.RoomTypes.AddRange(types.Select(t => t.Type));
        var rooms = new List<Room>();
        foreach (var (type, count) in types)
            for (var i = 0; i < count; i++)
            {
                var n = rooms.Count;
                rooms.Add(new Room(pid, $"{n / 30 + 1}{n % 30 + 1:00}", n / 30 + 1, type.Id));
            }
        db.Rooms.AddRange(rooms);

        var sc = new TaxDefinition(pid, "SERVICE_CHARGE", "Service charge", TaxType.Percentage, 10m, null, new DateOnly(2020, 1, 1), null, ChargeCategory.Room, 10);
        var sst = new TaxDefinition(pid, "SST", "Sales and service tax", TaxType.Percentage, 8m, null, new DateOnly(2020, 1, 1), null, ChargeCategory.Room, 20);
        var ttx = new TaxDefinition(pid, "TOURISM_TAX", "Tourism tax", TaxType.FixedPerRoomPerNight, null, M(10m), new DateOnly(2020, 1, 1), null, ChargeCategory.Room, 30);
        db.TaxDefinitions.AddRange(sc, sst, ttx);

        var flex = new CancellationPolicy(pid, "FLEX24", "Free until 24 h before");
        flex.SetRule(24, PenaltyType.FirstNight, 0, PenaltyType.FirstNight, 0);
        db.CancellationPolicies.Add(flex);
        var bar = new RatePlan(pid, "BAR", "Best available rate", RatePlanType.Bar, "MYR");
        bar.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk | SalesChannels.Website | SalesChannels.Ota, false, false, flex.Id, null, 10);
        bar.SetPrices(types.Select(t => (t.Type.Id, t.Type.BaseRate, M(50), M(25))).ToList());
        db.RatePlans.Add(bar);

        var guest = new Pms.Domain.Guests.Guest(pid, "Booker", $"Perf{tag}");
        guest.SetContact($"booker.{tag.ToLowerInvariant()}@example.com", [], false);
        db.Guests.Add(guest);
        await db.SaveChangesAsync();

        var today = await scope.ServiceProvider.GetRequiredService<Pms.Application.Common.Interfaces.IBusinessDateProvider>().GetBusinessDateAsync(pid);
        return new PerfHotel
        {
            PropertyId = pid, Bar = bar.Id, Booker = guest.Id, Today = today,
            Rooms = rooms.Select(r => r.Id).ToArray(), RoomTypeOfRoom = rooms.Select(r => r.RoomTypeId).ToArray(),
            RoomTypeIds = types.Select(t => t.Type.Id).ToArray(),
        };
    }

    public CreateReservationRequest Booking(Guid booker, DateOnly arrival, int nights, Guid roomType) => new()
    {
        BookerGuestId = booker,
        Arrival = arrival,
        Departure = arrival.AddDays(nights),
        Rooms = [new ReservationRoomRequest(null, roomType, Bar, 2, 0)],
        Guarantee = GuaranteeType.CardOnFile,
    };

    public Task SetBusinessDateAsync(PmsAppFixture app, DateOnly day) => WithDbAsync(app, async db =>
    {
        // One row per property: add it the first time, then move its date (test setup only; the audit moves it in production).
        var row = await db.BusinessDays.SingleOrDefaultAsync(b => b.PropertyId == PropertyId);
        if (row is null) db.BusinessDays.Add(new D.BusinessDay(PropertyId, day, DateTime.UtcNow));
        else db.Entry(row).Property(b => b.Date).CurrentValue = day;
        return await db.SaveChangesAsync();
    });

    public Task<Guid> NewGuestAsync(PmsAppFixture app, string lastName) => WithDbAsync(app, async db =>
    {
        var g = new Pms.Domain.Guests.Guest(PropertyId, "Guest", lastName);
        g.SetContact($"{lastName.ToLowerInvariant()}.{Guid.NewGuid():N}@example.com", [], false);
        db.Guests.Add(g);
        await db.SaveChangesAsync();
        return g.Id;
    });

    public async Task<T> WithDbAsync<T>(PmsAppFixture app, Func<PmsDbContext, Task<T>> work)
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = PropertyId;
        return await work(scope.ServiceProvider.GetRequiredService<PmsDbContext>());
    }
}

/// <summary>
/// Copies a set of rows many times in SQL. Every uuid in the set (and every row id) gets a new, repeatable id per copy
/// (md5 of the old id and the copy number), so references between copied rows stay consistent; dates move by an offset per copy;
/// one column of each unique index that would otherwise repeat gets a suffix.
/// </summary>
internal sealed class Cloner
{
    private readonly NpgsqlConnection _conn;
    private readonly Dictionary<string, List<(string Name, string Type, bool Generated)>> _columns;
    private readonly List<(string Child, string Parent)> _fks;
    private readonly Dictionary<string, List<string[]>> _unique;

    private Cloner(NpgsqlConnection conn, Dictionary<string, List<(string, string, bool)>> columns, List<(string, string)> fks, Dictionary<string, List<string[]>> unique) =>
        (_conn, _columns, _fks, _unique) = (conn, columns, fks, unique);

    public sealed record RowSet(List<string> Tables, Guid[] Ids);

    public static async Task<Cloner> LoadAsync(NpgsqlConnection conn)
    {
        var columns = new Dictionary<string, List<(string, string, bool)>>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT c.table_name, c.column_name, c.data_type, (c.is_generated = 'ALWAYS' OR COALESCE(c.identity_generation, '') = 'ALWAYS')
            FROM information_schema.columns c JOIN information_schema.tables t ON t.table_name = c.table_name AND t.table_schema = c.table_schema
            WHERE c.table_schema = 'public' AND t.table_type = 'BASE TABLE' ORDER BY c.table_name, c.ordinal_position
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                if (!columns.TryGetValue(r.GetString(0), out var list)) columns[r.GetString(0)] = list = [];
                list.Add((r.GetString(1), r.GetString(2), r.GetBoolean(3)));
            }

        var fks = new List<(string, string)>();
        await using (var cmd = new NpgsqlCommand("SELECT conrelid::regclass::text, confrelid::regclass::text FROM pg_constraint WHERE contype = 'f' AND connamespace = 'public'::regnamespace", conn))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) fks.Add((r.GetString(0), r.GetString(1)));

        var unique = new Dictionary<string, List<string[]>>();
        var onePerProperty = new HashSet<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT t.relname, array_agg(a.attname::text ORDER BY k.ord), bool_and(i.indpred IS NULL)
            FROM pg_index i JOIN pg_class t ON t.oid = i.indrelid JOIN pg_namespace n ON n.oid = t.relnamespace
            CROSS JOIN LATERAL unnest(i.indkey) WITH ORDINALITY k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            WHERE n.nspname = 'public' AND i.indisunique AND NOT i.indisprimary GROUP BY t.relname, i.indexrelid, i.indpred
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                if (!unique.TryGetValue(r.GetString(0), out var list)) unique[r.GetString(0)] = list = [];
                list.Add(r.GetFieldValue<string[]>(1));
                if (r.GetBoolean(2) && r.GetFieldValue<string[]>(1).All(c => c == "property_id")) onePerProperty.Add(r.GetString(0));
            }
        return new Cloner(conn, columns, fks, unique) { _onePerProperty = onePerProperty };
    }

    private IEnumerable<string> UuidColumns(string table) => _columns[table].Where(c => c.Type == "uuid").Select(c => c.Name);

    /// <summary>Tables with one row per property (a unique index on property_id alone, or on property_id and only non-varying columns): never copied.</summary>
    private HashSet<string> _onePerProperty = [];
    private bool OnePerProperty(string table) => _onePerProperty.Contains(table);

    /// <summary>Every row that is, or refers to, one of the roots, then rows referring to those, until nothing new appears.</summary>
    public async Task<RowSet> ClosureAsync(Guid[] roots, List<string> exclude)
    {
        var ids = new HashSet<Guid>(roots);
        var tables = new HashSet<string>();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var table in _columns.Keys.Where(t => t != "audit_logs" && !exclude.Contains(t) && !OnePerProperty(t) && UuidColumns(t).Any()))
            {
                var hasId = UuidColumns(table).Contains("id");
                var where = string.Join(" OR ", UuidColumns(table).Select(c => $"\"{c}\" = ANY(@s)"));
                await using var cmd = new NpgsqlCommand($"SELECT {(hasId ? "id" : "NULL::uuid")} FROM \"{table}\" WHERE {where}", _conn) { CommandTimeout = 0 };
                cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = ids.ToArray() });
                await using var r = await cmd.ExecuteReaderAsync();
                var any = false;
                while (await r.ReadAsync())
                {
                    any = true;
                    if (!r.IsDBNull(0) && ids.Add(r.GetGuid(0))) changed = true;
                }
                if (any && tables.Add(table)) changed = true;
            }
        }
        // Parents first.
        var ordered = new List<string>();
        var pending = tables.ToHashSet();
        while (pending.Count > 0)
        {
            var ready = pending.Where(t => !_fks.Any(f => f.Child == t && f.Parent != t && pending.Contains(f.Parent))).OrderBy(t => t).ToList();
            if (ready.Count == 0) throw new InvalidOperationException("Foreign keys form a cycle among: " + string.Join(", ", pending));
            ordered.AddRange(ready);
            pending.ExceptWith(ready);
        }
        return new RowSet(ordered, ids.ToArray());
    }

    /// <summary>Inserts <paramref name="copies"/> copies of the set; returns the number of rows written.</summary>
    public async Task<long> CloneAsync(RowSet set, int copies, string offsetDays, string? roomIndex, Guid templateRoom, Guid[] rooms, Guid[] roomTypes, bool includeAuditLogs)
    {
        long written = 0;
        Guid? templateType = null;
        if (roomIndex is not null)
        {
            await using var t = new NpgsqlCommand("SELECT room_type_id FROM rooms WHERE id = @r", _conn);
            t.Parameters.AddWithValue("r", templateRoom);
            templateType = (Guid)(await t.ExecuteScalarAsync())!;
        }

        foreach (var table in includeAuditLogs ? set.Tables.Append("audit_logs") : set.Tables)
        {
            var uniqueSuffix = UniqueColumnsToSuffix(table);
            var names = new List<string>();
            var exprs = new List<string>();
            foreach (var (name, type, generated) in _columns[table])
            {
                if (generated) continue;
                var q = $"\"{name}\"";
                string e;
                if (type == "uuid")
                {
                    var rooms_ = roomIndex is null ? "" : $" WHEN {q} = @room0 THEN (@rooms)[{roomIndex}] WHEN {q} = @type0 THEN (@types)[{roomIndex}]";
                    e = name == "id"
                        ? $"md5({q}::text || ':' || g)::uuid"
                        : $"CASE WHEN {q} = ANY(@s) THEN md5({q}::text || ':' || g)::uuid{rooms_} ELSE {q} END";
                }
                else if (table == "audit_logs" && name == "entity_id")
                    e = $"CASE WHEN {q} = ANY(@stext) THEN md5({q} || ':' || g)::uuid::text ELSE {q} END";
                else if (type == "date") e = $"{q} + {offsetDays}";
                else if (type.StartsWith("timestamp", StringComparison.Ordinal)) e = $"{q} + {offsetDays} * interval '1 day'";
                else if (uniqueSuffix.Contains(name))
                    e = type is "integer" or "bigint" or "smallint" ? $"{q} + g * 1000" : $"{q} || '-' || g";
                else if (table == "guests" && type is "text" or "character varying" && (name.Contains("name") || name.Contains("email")))
                    e = $"CASE WHEN {q} IS NULL THEN NULL ELSE {q} || g END";
                else e = q;
                names.Add(q);
                exprs.Add(e);
            }

            var where = table == "audit_logs"
                ? "\"entity_id\" = ANY(@stext)"
                : string.Join(" OR ", UuidColumns(table).Select(c => $"\"{c}\" = ANY(@s)"));
            var sql = $"INSERT INTO \"{table}\" ({string.Join(", ", names)}) SELECT {string.Join(", ", exprs)} FROM \"{table}\", generate_series(1, @n) AS g WHERE {where}";
            await using var cmd = new NpgsqlCommand(sql, _conn) { CommandTimeout = 0 };
            cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = set.Ids });
            cmd.Parameters.Add(new NpgsqlParameter("stext", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = set.Ids.Select(i => i.ToString()).ToArray() });
            cmd.Parameters.AddWithValue("n", copies);
            if (roomIndex is not null)
            {
                cmd.Parameters.AddWithValue("room0", templateRoom);
                cmd.Parameters.AddWithValue("type0", templateType!.Value);
                cmd.Parameters.Add(new NpgsqlParameter("rooms", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = rooms });
                cmd.Parameters.Add(new NpgsqlParameter("types", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = roomTypes });
            }
            try { written += await cmd.ExecuteNonQueryAsync(); }
            catch (PostgresException ex) { throw new InvalidOperationException($"Cloning {table} failed: {ex.MessageText} ({ex.ConstraintName})", ex); }
        }
        return written;
    }

    /// <summary>For each unique index whose key would repeat across copies (no uuid, no date in it), the column to make distinct.</summary>
    private HashSet<string> UniqueColumnsToSuffix(string table)
    {
        var result = new HashSet<string>();
        if (!_unique.TryGetValue(table, out var indexes)) return result;
        var types = _columns[table].ToDictionary(c => c.Name, c => c.Type);
        foreach (var cols in indexes)
        {
            if (cols.Any(c => types[c] is "uuid" or "date" && c != "property_id") ) continue;
            if (cols.All(c => c == "property_id")) continue; // partial one-per-property index (e.g. one running audit): copied rows fall outside it
            var pick = cols.FirstOrDefault(c => types[c] is "text" or "character varying")
                       ?? cols.FirstOrDefault(c => c.Contains("number") || c.Contains("sequence"))
                       ?? cols.First(c => c != "property_id");
            result.Add(pick);
        }
        return result;
    }
}
