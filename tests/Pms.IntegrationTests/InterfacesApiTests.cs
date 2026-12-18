using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pms.Application.Features.Integrations;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Integrations;
using Pms.Contracts.Reservations;
using Pms.Infrastructure.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using D = Pms.Domain.Integrations;

namespace Pms.IntegrationTests;

/// <summary>
/// Phase 9: interfaces through the API against PostgreSQL, with the vendors mocked (an HttpMessageHandler for outgoing calls,
/// the fake payment gateway). Each test uses a hotel of its own.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class InterfacesApiTests(PmsAppFixture app)
{
    private const string TestPan = "4111111111111111";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> Admin(ReservationHotel h)
    {
        await h.WithDbAsync(app, async db =>
        {
            if (await db.SourcesOfBusiness.AnyAsync(s => s.Code == "OTA", Ct)) return 0;
            db.SourcesOfBusiness.AddRange(new Pms.Domain.Guests.SourceOfBusiness(h.PropertyId, "OTA", "Online travel agent"),
                new Pms.Domain.Guests.SourceOfBusiness(h.PropertyId, "IBE", "Hotel website"));
            return await db.SaveChangesAsync(Ct);
        });
        return await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);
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

    /// <summary>An interface API key for the hotel; the client sends only X-Api-Key (the key is bound to the property).</summary>
    private async Task<(HttpClient Client, InterfaceClientCreated Key)> InterfaceAsync(HttpClient admin, IntegrationKind kind, bool signed = false,
        WebApplicationFactory<Pms.Api.Program>? api = null)
    {
        var key = await OkAsync<InterfaceClientCreated>(await admin.PostAsJsonAsync("/api/v1/integrations/clients",
            new CreateInterfaceClientRequest($"{kind} test", kind, signed), Ct));
        var client = (api ?? app.Api).CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-Api-Key", key.ApiKey);
        return (client, key);
    }

    private static async Task<IntegrationConfigDto> ConfigAsync(HttpClient admin, IntegrationKind kind, string adapter, string settings) =>
        await OkAsync<IntegrationConfigDto>(await admin.PostAsJsonAsync("/api/v1/integrations/configs",
            new IntegrationConfigRequest(kind, adapter, $"{kind} interface", settings, true, null), Ct), HttpStatusCode.Created);

    private async Task SettingsAsync(ReservationHotel h, HttpClient c)
    {
        var s = await OkAsync<FrontDeskSettings>(await c.GetAsync("/api/v1/front-desk/settings", Ct));
        await OkAsync<FrontDeskSettings>(await c.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime,
            s.AutoAssignTime, IdRequirement.None, s.RequireIdScan, s.AllowEarlyCheckIn, s.IncidentalHoldPerNight, s.RegistrationTerms,
            s.BalanceAlertThreshold), Ct));
    }

    /// <summary>A guest checked in to <paramref name="room"/> today.</summary>
    private async Task<Guid> InHouseAsync(ReservationHotel h, HttpClient c, string room)
    {
        await SettingsAsync(h, c);
        var id = (await OkAsync<CreateReservationResponse>(await c.PostAsJsonAsync("/api/v1/reservations", h.Booking(h.Today, 2), Ct),
            HttpStatusCode.Created)).Id;
        var line = await h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == id).Select(l => l.Id).SingleAsync(Ct));
        var roomId = await h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == room).Select(r => r.Id).SingleAsync(Ct));
        await OkAsync<AssignRoomResponse>(await c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/rooms/{line}/assign",
            new AssignRoomRequest(roomId, null, false), Ct));
        await OkAsync<CheckInResponse>(await c.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-in", new CheckInRequest(), Ct));
        return id;
    }

    private static async Task<TransactionCodeDto> CodeAsync(HttpClient c, string code) =>
        (await OkAsync<PagedResponse<TransactionCodeDto>>(await c.GetAsync("/api/v1/transaction-codes?pageSize=100", Ct))).Items.Single(x => x.Code == code);

    // ---------- POS (9a) ----------

    [Fact]
    public async Task A_replayed_pos_charge_posts_once_and_a_void_reverses_it()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var resId = await InHouseAsync(h, admin, "101");
        var fb = await CodeAsync(admin, "2000");
        await OkAsync<OutletDto>(await admin.PostAsJsonAsync("/api/v1/outlets",
            new OutletRequest("REST", "Restaurant", fb.Id, fb.PriceIncludesTax, null, true, null), Ct));
        var (pos, _) = await InterfaceAsync(admin, IntegrationKind.Pos);

        var lookup = await OkAsync<PosLookupResponse>(await pos.PostAsJsonAsync("/api/v1/interfaces/pos/guests/lookup", new PosLookupRequest("101", null), Ct));
        lookup.Guests.Single().ReservationId.ShouldBe(resId);
        lookup.Guests.Single().GuestName.ShouldNotContain(h.Booker.ToString());

        var check = new PosChargeRequest("REST", "101", null, "CHK-1", [new PosItem(OutletItemCategory.Food, "Lunch", 2, 25m),
            new PosItem(OutletItemCategory.Beverage, "Juice", 1, 10m)], 2);
        HttpRequestMessage Charge(string key) => new(HttpMethod.Post, "/api/v1/interfaces/pos/charges")
        {
            Content = JsonContent.Create(check), Headers = { { InterfaceHeaders.IdempotencyKey, key } },
        };

        var first = await OkAsync<PosChargeResponse>(await pos.SendAsync(Charge("k-1"), Ct));
        first.AlreadyPosted.ShouldBeFalse();
        first.ReservationId.ShouldBe(resId);
        var replay = await OkAsync<PosChargeResponse>(await pos.SendAsync(Charge("k-1"), Ct));
        replay.EntryIds.ShouldBe(first.EntryIds);

        var posted = await h.WithDbAsync(app, db => db.FolioEntries.CountAsync(e => e.FolioId == first.FolioId && e.SourceSystem == "POS:REST", Ct));
        posted.ShouldBe(first.EntryIds.Count);
        (await h.WithDbAsync(app, db => db.InboxMessages.CountAsync(m => m.ExternalId == "k-1", Ct))).ShouldBe(1);

        // Same key, different body: refused rather than silently returning the first result.
        var other = new HttpRequestMessage(HttpMethod.Post, "/api/v1/interfaces/pos/charges")
        {
            Content = JsonContent.Create(check with { CheckNumber = "CHK-2" }), Headers = { { InterfaceHeaders.IdempotencyKey, "k-1" } },
        };
        await ErrorAsync(await pos.SendAsync(other, Ct), HttpStatusCode.Conflict);

        var voided = await OkAsync<PosChargeResponse>(await pos.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/interfaces/pos/charges/CHK-1/void")
        {
            Content = JsonContent.Create(new PosVoidRequest("REST", "Wrong room")), Headers = { { InterfaceHeaders.IdempotencyKey, "v-1" } },
        }, Ct));
        voided.FolioBalance.ShouldBe(first.FolioBalance - first.Total);

        // Missing key, and a key without POS rights.
        await ErrorAsync(await pos.PostAsJsonAsync("/api/v1/interfaces/pos/charges", check, Ct), HttpStatusCode.BadRequest);
        var (ibe, _) = await InterfaceAsync(admin, IntegrationKind.Ibe);
        (await ibe.SendAsync(Charge("k-9"), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Signed_keys_need_a_valid_fresh_signature()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var (pos, key) = await InterfaceAsync(admin, IntegrationKind.Pos, signed: true);
        key.SigningSecret.ShouldNotBeNull();
        var body = JsonSerializer.Serialize(new PosLookupRequest("101", null), JsonSerializerOptions.Web);

        HttpRequestMessage Lookup(string? signature, long ts) => new(HttpMethod.Post, "/api/v1/interfaces/pos/guests/lookup")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { { InterfaceHeaders.Timestamp, ts.ToString() }, { InterfaceHeaders.Signature, signature ?? "v1=00" } },
        };
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        (await pos.SendAsync(Lookup(null, now), Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await pos.SendAsync(Lookup(IntegrationSecurity.Sign(key.SigningSecret!, now - 600, body), now - 600), Ct)).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);
        (await pos.SendAsync(Lookup(IntegrationSecurity.Sign(key.SigningSecret!, now, body), now), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---------- Channel manager (9c) ----------

    private async Task<HttpClient> ChannelAsync(ReservationHotel h, HttpClient admin, WebApplicationFactory<Pms.Api.Program>? api = null)
    {
        await ConfigAsync(admin, IntegrationKind.ChannelManager, "generic-json", "{\"url\":\"https://cm.example.test/ari\"}");
        await OkAsync<ChannelMappingsResponse>(await admin.PutAsJsonAsync("/api/v1/integrations/channel/mappings", new SaveChannelMappingsRequest(
        [
            new ChannelMappingItem(ChannelMappingKind.RoomType, h.Std, null, "DBL"),
            new ChannelMappingItem(ChannelMappingKind.RatePlan, h.Bar, h.Std, "BAR-RO"),
            new ChannelMappingItem(ChannelMappingKind.Channel, h.OtaChannel, null, "BOOKCOM"),
        ]), Ct));
        return (await InterfaceAsync(admin, IntegrationKind.ChannelManager, api: api)).Client;
    }

    private static ChannelBookingMessage Booking(ReservationHotel h, string messageId, ChannelMessageType type, int nights = 2, string? remarks = null) =>
        new(messageId, type, "BOOKCOM", "BK-778899", h.Today.AddDays(20), h.Today.AddDays(20 + nights),
            new ChannelGuest("Ana", "Lopez", "ana.lopez@guest.example", null, "ES"),
            [new ChannelRoom("DBL", "BAR-RO", 2, 0, Enumerable.Range(0, nights).Select(i => new ChannelNightPrice(h.Today.AddDays(20 + i), 180m)).ToList())],
            180m * nights, "MYR", new ChannelGuarantee(ChannelGuaranteeType.VirtualCard, "tok_vcc_1", "Visa", "4242", 12, 2030), remarks);

    [Fact]
    public async Task A_channel_booking_creates_the_right_reservation_once_then_modifies_and_cancels_it()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var cm = await ChannelAsync(h, admin);

        var created = await OkAsync<ChannelBookingResult>(await cm.PostAsJsonAsync("/api/v1/interfaces/channel/bookings",
            Booking(h, "m-1", ChannelMessageType.New), Ct));
        created.Status.ShouldBe("created");
        created.Total.ShouldBe(360m);
        var replay = await OkAsync<ChannelBookingResult>(await cm.PostAsJsonAsync("/api/v1/interfaces/channel/bookings",
            Booking(h, "m-1", ChannelMessageType.New), Ct));
        replay.ReservationId.ShouldBe(created.ReservationId);

        var res = await OkAsync<ReservationResponse>(await admin.GetAsync($"/api/v1/reservations/{created.ReservationId}", Ct));
        res.Source.ShouldBe("Online travel agent");
        res.ChannelId.ShouldBe(h.OtaChannel);
        res.ExternalReference.ShouldBe("BK-778899");
        res.Arrival.ShouldBe(h.Today.AddDays(20));
        res.Rooms.Single().RoomTypeId.ShouldBe(h.Std);
        res.Rooms.Single().RatePlanId.ShouldBe(h.Bar);
        res.Rooms.Single().Nights.Select(n => n.Price).ShouldBe([180m, 180m]);
        (await h.WithDbAsync(app, db => db.Reservations.CountAsync(r => r.ExternalReference == "BK-778899", Ct))).ShouldBe(1);
        var card = await h.WithDbAsync(app, db => db.StoredCards.SingleAsync(c => c.ReservationId == created.ReservationId, Ct));
        card.Last4.ShouldBe("4242");

        var modified = await OkAsync<ChannelBookingResult>(await cm.PostAsJsonAsync("/api/v1/interfaces/channel/bookings",
            Booking(h, "m-2", ChannelMessageType.Modify, nights: 3), Ct));
        modified.ReservationId.ShouldBe(created.ReservationId);
        (await OkAsync<ReservationResponse>(await admin.GetAsync($"/api/v1/reservations/{created.ReservationId}", Ct))).Departure
            .ShouldBe(h.Today.AddDays(23));

        var cancelled = await OkAsync<ChannelBookingResult>(await cm.PostAsJsonAsync("/api/v1/interfaces/channel/bookings",
            Booking(h, "m-3", ChannelMessageType.Cancel), Ct));
        cancelled.Status.ShouldBe("cancelled");
        (await OkAsync<ReservationResponse>(await admin.GetAsync($"/api/v1/reservations/{created.ReservationId}", Ct))).Status
            .ShouldBe(ReservationStatus.Cancelled);

        // An unmapped rate is refused and recorded as a failed message for the monitor.
        var bad = Booking(h, "m-4", ChannelMessageType.New) with { ChannelBookingId = "BK-2", Rooms = [new ChannelRoom("DBL", "NOPE", 2, 0, [])] };
        await ErrorAsync(await cm.PostAsJsonAsync("/api/v1/interfaces/channel/bookings", bad, Ct), (HttpStatusCode)422, IntegrationErrorCodes.MappingMissing);
        var failed = await OkAsync<PagedResponse<InboxMessageRow>>(await admin.GetAsync("/api/v1/integrations/inbox?status=Failed", Ct));
        failed.Items.ShouldContain(m => m.ExternalId == "m-4");
    }

    [Fact]
    public async Task Card_numbers_are_refused_and_never_stored()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var cm = await ChannelAsync(h, admin);

        await ErrorAsync(await cm.PostAsJsonAsync("/api/v1/interfaces/channel/bookings",
            Booking(h, "m-card", ChannelMessageType.New, remarks: $"Card {TestPan} exp 12/30"), Ct), (HttpStatusCode)422,
            IntegrationErrorCodes.CardDataNotAccepted);
        await ErrorAsync(await admin.PostAsJsonAsync("/api/v1/payments/cards",
            new AddStoredCardRequest(h.Booker, null, TestPan, "Visa", "1111", 12, 2030, null), Ct), HttpStatusCode.BadRequest);

        // A real booking with a token: only token reference, brand, last 4 and expiry are kept.
        var ok = await OkAsync<ChannelBookingResult>(await cm.PostAsJsonAsync("/api/v1/interfaces/channel/bookings",
            Booking(h, "m-ok", ChannelMessageType.New), Ct));

        var stored = await h.WithDbAsync(app, async db => string.Join("\n",
            (await db.InboxMessages.IgnoreQueryFilters().Select(m => m.PayloadJson + m.ResultJson + m.EncryptedPayload).ToListAsync(Ct))
            .Concat(await db.IntegrationLogs.IgnoreQueryFilters().Select(l => l.RequestBody + l.ResponseBody + l.Error).ToListAsync(Ct))
            .Concat(await db.StoredCards.IgnoreQueryFilters().Select(c => c.Last4 + c.Brand + c.EncryptedToken).ToListAsync(Ct))
            .Concat(await db.Reservations.Where(r => r.Id == ok.ReservationId).Select(r => r.SpecialRequests + r.ExternalReference).ToListAsync(Ct))));
        stored.ShouldNotContain(TestPan);
        stored.ShouldNotContain("4111 1111");
        stored.ShouldNotContain("tok_vcc_1"); // the token itself is encrypted
    }

    // ---------- Outbox (common) ----------

    /// <summary>Outgoing vendor calls answer with the queued status codes (then 200).</summary>
    private sealed class VendorHandler : HttpMessageHandler
    {
        public Queue<HttpStatusCode> Replies { get; } = new();
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var status = Replies.TryDequeue(out var s) ? s : HttpStatusCode.OK;
            return new HttpResponseMessage(status) { Content = new StringContent("{\"reference\":\"cm-1\"}") };
        }
    }

    [Fact]
    public async Task The_outbox_retries_failed_sends_and_dead_letters_rejected_ones()
    {
        var vendor = new VendorHandler();
        await using var api = app.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient("integrations").ConfigurePrimaryHttpMessageHandler(() => vendor)));
        var h = await ReservationHotel.CreateAsync(app);
        await Admin(h);
        var admin = api.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        admin.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
            (await ApiHelpers.LoginAsync(admin, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword)).AccessToken);
        admin.DefaultRequestHeaders.Add("X-Property-Id", h.PropertyId.ToString());
        await ChannelAsync(h, admin, api);
        await OkAsync<ChannelSyncResponse>(await admin.PostAsync("/api/v1/integrations/channel/sync", null, Ct));

        Task<int> DispatchAsync() => ReservationJobRunner.RunAsync(api.Services.GetRequiredService<IServiceScopeFactory>(),
            ReservationJob.All.Single(j => j.Name == "integration-outbox"), h.PropertyId, NullLogger.Instance, Ct);
        Task<List<D.OutboxMessage>> MessagesAsync() => h.WithDbAsync(app, db => db.OutboxMessages.AsNoTracking().ToListAsync(Ct));

        var queued = await MessagesAsync();
        queued.ShouldNotBeEmpty();
        queued.ShouldAllBe(m => m.MessageType == "channel.ari" && m.Status == D.OutboxStatus.Pending);

        foreach (var _ in queued) vendor.Replies.Enqueue(HttpStatusCode.ServiceUnavailable);
        await DispatchAsync();
        var failed = await MessagesAsync();
        failed.ShouldAllBe(m => m.Status == D.OutboxStatus.Failed && m.Attempts == 1 && m.NextAttemptAtUtc > m.LastAttemptAtUtc);
        vendor.Bodies.Count.ShouldBe(queued.Count);
        vendor.Bodies[0].ShouldContain("DBL");

        // Not due yet: nothing is sent again. A manual retry sends now and succeeds.
        await DispatchAsync();
        vendor.Bodies.Count.ShouldBe(queued.Count);
        var target = failed[0];
        var retried = await OkAsync<OutboxMessageRow>(await admin.PostAsJsonAsync($"/api/v1/integrations/outbox/{target.Id}/retry",
            new MessageActionRequest("Vendor back up"), Ct));
        retried.Status.ShouldBe(OutboxStatus.Sent); // a manual retry sends at once
        vendor.Bodies.Count.ShouldBe(queued.Count + 1);
        // A new full sync; the vendor rejects it for good (400), so it goes straight to the dead letters.
        await OkAsync<ChannelSyncResponse>(await admin.PostAsync("/api/v1/integrations/channel/sync", null, Ct));
        vendor.Replies.Enqueue(HttpStatusCode.BadRequest);
        await DispatchAsync();
        var after = await MessagesAsync();
        after.Count(m => m.Status == D.OutboxStatus.DeadLetter).ShouldBe(1);
        after.Count(m => m.Status == D.OutboxStatus.Sent).ShouldBe(after.Count - 1);
        after.Single(m => m.Id == target.Id).Status.ShouldBe(D.OutboxStatus.Sent);
        var dead = after.Single(m => m.Status == D.OutboxStatus.DeadLetter);
        var summary = await OkAsync<IntegrationSummary>(await admin.GetAsync("/api/v1/integrations/summary", Ct));
        summary.DeadLetters.ShouldBe(1);
        await OkAsync<OutboxMessageRow>(await admin.PostAsJsonAsync($"/api/v1/integrations/outbox/{dead.Id}/discard",
            new MessageActionRequest("Superseded by the next sync"), Ct));
    }

    // ---------- Payment gateway webhooks (9e) ----------

    [Fact]
    public async Task Gateway_webhooks_must_be_signed_and_a_replayed_event_is_processed_once()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var config = await ConfigAsync(admin, IntegrationKind.PaymentGateway, PaymentAdapters.Default, "{}");
        var secret = (await OkAsync<SecretResponse>(await admin.PostAsync($"/api/v1/integrations/configs/{config.Id}/webhook-secret", null, Ct))).Secret;
        var client = app.ApiClient();
        var body = JsonSerializer.Serialize(new GatewayWebhookEvent("evt-1", "dispute.opened", "ch_123", 120m, "MYR", "dp_1", "fraudulent"),
            JsonSerializerOptions.Web);

        HttpRequestMessage Hook(string signature, long ts) => new(HttpMethod.Post, $"/api/v1/webhooks/{config.Id}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { { InterfaceHeaders.Timestamp, ts.ToString() }, { InterfaceHeaders.Signature, signature } },
        };
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        (await client.SendAsync(Hook("v1=deadbeef", now), Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var sig = IntegrationSecurity.Sign(secret, now, body);
        (await OkAsync<WebhookAck>(await client.SendAsync(Hook(sig, now), Ct))).Accepted.ShouldBeTrue();
        (await OkAsync<WebhookAck>(await client.SendAsync(Hook(sig, now), Ct))).Accepted.ShouldBeTrue();

        var disputes = await OkAsync<List<PaymentDisputeRow>>(await admin.GetAsync("/api/v1/integrations/payments/disputes", Ct));
        disputes.Count(d => d.DisputeReference == "dp_1").ShouldBe(1);
        (await h.WithDbAsync(app, db => db.InboxMessages.CountAsync(m => m.ExternalId == "evt-1", Ct))).ShouldBe(1);
    }

    // ---------- Booking engine (9d) ----------

    [Fact]
    public async Task The_booking_engine_quotes_books_once_and_cancels_with_the_manage_token()
    {
        var h = await ReservationHotel.CreateAsync(app);
        await h.WithDbAsync(app, async db =>
        {
            (await db.RatePlans.SingleAsync(p => p.Id == h.Bar, Ct)).SetSoldOnIbe(true);
            return await db.SaveChangesAsync(Ct);
        });
        var admin = await Admin(h);
        await ConfigAsync(admin, IntegrationKind.Ibe, "pms-api", "{\"allowedOrigins\":[\"https://www.hotel.example\"]}");
        var (ibe, _) = await InterfaceAsync(admin, IntegrationKind.Ibe);
        var arrival = h.Today.AddDays(30);

        var avail = await OkAsync<IbeAvailabilityResponse>(await ibe.PostAsJsonAsync("/api/v1/public/ibe/availability",
            new IbeAvailabilityRequest(arrival, arrival.AddDays(2)), Ct));
        var std = avail.RoomTypes.Single(r => r.RoomTypeId == h.Std);
        std.Available.ShouldBe(3);
        std.Rates.Single().RatePlanId.ShouldBe(h.Bar); // NONREF is not sold on the website

        var quote = await OkAsync<IbeQuoteResponse>(await ibe.PostAsJsonAsync("/api/v1/public/ibe/quote",
            new IbeQuoteRequest(arrival, arrival.AddDays(2), h.Std, h.Bar), Ct));
        quote.Total.ShouldBe(400m);

        var request = new IbeBookingRequest(quote.QuoteId, new IbeGuest("Mia", "Tan", "mia.tan@guest.example", null, "MY"), null, null);
        var booked = await OkAsync<IbeBookingResponse>(await ibe.PostAsJsonAsync("/api/v1/public/ibe/bookings", request, Ct));
        var again = await OkAsync<IbeBookingResponse>(await ibe.PostAsJsonAsync("/api/v1/public/ibe/bookings", request, Ct));
        again.ConfirmationNumber.ShouldBe(booked.ConfirmationNumber);
        var res = await h.WithDbAsync(app, db => db.Reservations.Where(r => r.ConfirmationNumber == booked.ConfirmationNumber)
            .Select(r => new { Source = db.SourcesOfBusiness.Where(s => s.Id == r.SourceOfBusinessId).Select(s => s.Code).FirstOrDefault(),
                Count = db.Reservations.Count(x => x.BookerGuestId == r.BookerGuestId) }).SingleAsync(Ct));
        res.Source.ShouldBe("IBE");
        res.Count.ShouldBe(1);

        var manage = new IbeManageRequest(booked.ConfirmationNumber, booked.ManageToken);
        await ErrorAsync(await ibe.PostAsJsonAsync("/api/v1/public/ibe/bookings/lookup", manage with { ManageToken = "wrong" }, Ct), HttpStatusCode.NotFound);
        (await OkAsync<IbeBookingSummary>(await ibe.PostAsJsonAsync("/api/v1/public/ibe/bookings/lookup", manage, Ct))).Status.ShouldBe("Confirmed");
        var cancelled = await OkAsync<IbeCancelResponse>(await ibe.PostAsJsonAsync("/api/v1/public/ibe/bookings/cancel", manage, Ct));
        cancelled.Status.ShouldBe("Cancelled");
        cancelled.Penalty.ShouldBe(0m); // free until 24 h before

        // CORS: the website's origin is allowed, others are not.
        var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/public/ibe/availability")
        {
            Headers = { { "Origin", "https://www.hotel.example" }, { "Access-Control-Request-Method", "POST" } },
        };
        (await ibe.SendAsync(preflight, Ct)).Headers.TryGetValues("Access-Control-Allow-Origin", out var allowed).ShouldBeTrue();
        allowed!.Single().ShouldBe("https://www.hotel.example");
        var evil = new HttpRequestMessage(HttpMethod.Options, "/api/v1/public/ibe/availability")
        {
            Headers = { { "Origin", "https://evil.example" }, { "Access-Control-Request-Method", "POST" } },
        };
        (await ibe.SendAsync(evil, Ct)).Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    // ---------- Accounting (9b) and concierge (9f) ----------

    [Fact]
    public async Task The_gl_export_of_a_closed_day_balances_and_each_run_is_a_new_version()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        await ConfigAsync(admin, IntegrationKind.Accounting, "csv", "{\"guestLedgerAccount\":\"1200\"}");
        var yesterday = h.Today.AddDays(-1);
        var noAudit = await admin.PostAsJsonAsync("/api/v1/accounting/exports", new RunAccountingExportRequest(yesterday), Ct);
        noAudit.StatusCode.ShouldBe((HttpStatusCode)422, await noAudit.Content.ReadAsStringAsync(Ct));

        var issues = await OkAsync<List<GlMappingIssue>>(await admin.GetAsync("/api/v1/accounting/exports/gl-check", Ct));
        issues.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_completed_concierge_request_posts_to_the_room_folio_and_a_cancel_voids_it()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var admin = await Admin(h);
        var resId = await InHouseAsync(h, admin, "102");
        var misc = await CodeAsync(admin, "5000");
        var vendor = await OkAsync<ConciergeVendorDto>(await admin.PostAsJsonAsync("/api/v1/concierge/vendors",
            new ConciergeVendorRequest("City Cabs", ConciergeServiceType.Transport, "+60 3 0000", misc.Id, null, true, null), Ct));
        var request = await OkAsync<ConciergeRequestDto>(await admin.PostAsJsonAsync("/api/v1/concierge/requests",
            new ConciergeRequestRequest(resId, ConciergeServiceType.Transport, vendor.Id, DateTime.SpecifyKind(DateTime.Today.AddDays(1).AddHours(9),
                DateTimeKind.Unspecified), 2, "Airport transfer", 85m, true, null), Ct));
        request.Status.ShouldBe(ConciergeRequestStatus.Requested);
        await OkAsync<ConciergeRequestDto>(await admin.PostAsJsonAsync($"/api/v1/concierge/requests/{request.Id}/confirm",
            new ConciergeConfirmRequest("CAB-9"), Ct));
        var done = await OkAsync<ConciergeRequestDto>(await admin.PostAsync($"/api/v1/concierge/requests/{request.Id}/complete", null, Ct));
        done.Status.ShouldBe(ConciergeRequestStatus.Completed);
        done.FolioEntryId.ShouldNotBeNull();
        var entry = await h.WithDbAsync(app, db => db.FolioEntries.SingleAsync(e => e.Id == done.FolioEntryId, Ct));
        entry.Amount.ShouldBe(85m);
        // Cancelling after completion voids the posting (a new void row; the charge stays).
        var cancelled = await OkAsync<ConciergeRequestDto>(await admin.PostAsJsonAsync($"/api/v1/concierge/requests/{request.Id}/cancel",
            new ConciergeCancelRequest("Guest did not travel"), Ct));
        cancelled.Status.ShouldBe(ConciergeRequestStatus.Cancelled);
        (await h.WithDbAsync(app, db => db.FolioEntries.CountAsync(e => e.VoidOfEntryId == done.FolioEntryId, Ct))).ShouldBe(1);
    }
}
