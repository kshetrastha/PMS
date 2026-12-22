using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Integrations;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using D = Pms.Domain.Integrations;
using G = Pms.Domain.Guests;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Integrations;

// Channel manager (doc 9(c)). Outbound: availability, rates and restrictions (ARI) per mapped room type, through the outbox.
// Inbound: bookings, modifications and cancellations, idempotent by message id, mapped to reservations with source OTA.

public sealed record AriRate(string RateCode, decimal? Price, int? MinStay, int? MaxStay, bool ClosedToArrival, bool ClosedToDeparture, bool StopSell);

public sealed record AriDay(DateOnly Date, int Available, IReadOnlyList<AriRate> Rates);

/// <summary>The payload of a "channel.ari" message: the full state of one room type over a date range (a snapshot, not a delta).</summary>
public sealed record AriMessage(string RoomTypeCode, Guid RoomTypeId, DateOnly From, DateOnly To, string CurrencyCode, IReadOnlyList<AriDay> Days);

internal static class ChannelRules
{
    public const string AriType = "channel.ari";
    public const int HorizonDays = 365;
    public const string SoldByChannel = "Sold by the channel manager";
    public const string PriceByChannel = "Price agreed by the channel";

    public static string OrderingKey(Guid roomTypeId) => $"roomType:{roomTypeId:N}";
}

/// <summary>Builds ARI snapshots and queues them (coalesced per room type).</summary>
internal sealed class ChannelAriBuilder(IPmsDbContext db, IAvailabilityService availability, PricingDataLoader loader, IBusinessDateProvider businessDates,
    IDateTimeProvider clock)
{
    public async Task<int> QueueAsync(D.IntegrationConfig config, Guid roomTypeId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var mappings = await db.ChannelMappings.AsNoTracking().Where(m => m.ConfigId == config.Id).ToListAsync(ct);
        var typeMap = mappings.FirstOrDefault(m => m.Kind == D.ChannelMappingKind.RoomType && m.LocalId == roomTypeId);
        if (typeMap is null) return 0; // not sold through the channel manager

        var today = await businessDates.GetBusinessDateAsync(config.PropertyId, ct);
        var horizon = today.AddDays(ChannelRules.HorizonDays - 1);
        var key = ChannelRules.OrderingKey(roomTypeId);

        // Coalesce with a queued snapshot of the same room type that has not been tried yet: one message, the union of the ranges.
        var pending = await db.OutboxMessages.Where(m => m.ConfigId == config.Id && m.OrderingKey == key && m.MessageType == ChannelRules.AriType
                && m.Status == D.OutboxStatus.Pending && m.Attempts == 0)
            .OrderByDescending(m => m.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (pending is not null)
        {
            var old = JsonSerializer.Deserialize<AriMessage>(pending.PayloadJson, IntegrationJson.Options);
            if (old is not null) { from = old.From < from ? old.From : from; to = old.To > to ? old.To : to; }
        }
        if (from < today) from = today;
        if (to > horizon) to = horizon;
        if (to < from) return 0;

        var payload = await BuildAsync(config.PropertyId, roomTypeId, typeMap.ExternalCode, mappings, from, to, ct);
        if (pending is not null && pending.TryReplacePayload(IntegrationJson.Serialize(payload))) return 1;
        IntegrationOutbox.Enqueue(db, config, ChannelRules.AriType, key, payload, clock.UtcNow);
        return 1;
    }

    public async Task<AriMessage> BuildAsync(Guid propertyId, Guid roomTypeId, string roomCode, IReadOnlyList<D.ChannelMapping> mappings,
        DateOnly from, DateOnly to, CancellationToken ct)
    {
        var calc = await availability.LoadAsync(propertyId, from, to, [roomTypeId], null, ct);
        var rateMaps = mappings.Where(m => m.Kind == D.ChannelMappingKind.RatePlan && m.RoomTypeId == roomTypeId).ToList();
        var perPlan = new List<(string Code, Dictionary<DateOnly, AriRate> Days)>();
        var currency = "";
        foreach (var map in rateMaps)
        {
            var ctx = await loader.LoadAsync(propertyId, map.LocalId, [roomTypeId], from, to.AddDays(1), withTaxes: false, ct);
            var type = ctx.RoomTypes.FirstOrDefault(t => t.Id == roomTypeId);
            if (type is null) continue;
            var data = ctx.For(type);
            var days = new Dictionary<DateOnly, AriRate>();
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                var rows = ctx.Restrictions.Where(r => r.Date == d && r.AppliesTo(map.LocalId, roomTypeId)).ToList();
                decimal? price = null;
                if (ctx.Plan.IsActive && ctx.Plan.IsValidOn(d))
                {
                    var q = Domain.Rates.Pricing.RateCalculator.Quote(data, new Domain.Rates.Pricing.QuoteInput(d, d.AddDays(1), Math.Max(1, type.BaseOccupancy), 0));
                    price = q.Nights[0].Price;
                    currency = q.CurrencyCode;
                }
                days[d] = new AriRate(map.ExternalCode, price, rows.Max(r => r.MinStay), rows.Min(r => r.MaxStay), rows.Any(r => r.ClosedToArrival),
                    rows.Any(r => r.ClosedToDeparture), rows.Any(r => r.StopSell) || price is null);
            }
            perPlan.Add((map.ExternalCode, days));
        }
        var list = new List<AriDay>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var date = d;
            list.Add(new AriDay(d, Math.Max(0, calc.Sellable(roomTypeId, d, R.SellContext.General)), perPlan.Select(p => p.Days[date]).ToList()));
        }
        if (currency.Length == 0)
            currency = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.CurrencyCode).SingleAsync(ct);
        return new AriMessage(roomCode, roomTypeId, from, to, currency, list);
    }
}

/// <summary>Replaces the Phase 3 no-op: inventory changes become ARI messages for the active channel manager (none: nothing to send).</summary>
internal sealed class ChannelInventoryPublisher(IntegrationConfigs configs, ChannelAriBuilder ari) : IChannelInventoryPublisher
{
    public async Task PublishAsync(IReadOnlyList<ChannelInventoryUpdate> updates, CancellationToken cancellationToken)
    {
        var config = await configs.ActiveAsync(D.IntegrationKind.ChannelManager, cancellationToken);
        if (config is null) return;
        foreach (var g in updates.GroupBy(u => u.RoomTypeId))
        {
            var from = g.Min(u => u.From);
            var to = g.Max(u => u.To > u.From ? u.To.AddDays(-1) : u.From); // inventory changes carry departure dates
            await ari.QueueAsync(config, g.Key, from, to, cancellationToken);
        }
    }
}

internal sealed class ChannelJobs(IntegrationConfigs configs, ChannelSync sync)
{
    /// <summary>Nightly full sync: every mapped room type over the next 365 days.</summary>
    public async Task<int> FullSyncAsync(Guid propertyId, CancellationToken ct)
    {
        var config = await configs.ActiveAsync(D.IntegrationKind.ChannelManager, ct);
        return config is null ? 0 : (await sync.RunAsync(config, ct)).Messages;
    }
}

internal sealed class ChannelSync(IPmsDbContext db, ChannelAriBuilder ari, IBusinessDateProvider businessDates)
{
    public async Task<ChannelSyncResponse> RunAsync(D.IntegrationConfig config, CancellationToken ct)
    {
        var today = await businessDates.GetBusinessDateAsync(config.PropertyId, ct);
        var to = today.AddDays(ChannelRules.HorizonDays - 1);
        var types = await db.ChannelMappings.AsNoTracking().Where(m => m.ConfigId == config.Id && m.Kind == D.ChannelMappingKind.RoomType)
            .Select(m => m.LocalId).ToListAsync(ct);
        var count = 0;
        foreach (var t in types) count += await ari.QueueAsync(config, t, today, to, ct);
        await db.SaveChangesAsync(ct);
        return new ChannelSyncResponse(count, today, to);
    }
}

// ---------- Mappings ----------

public sealed record GetChannelMappingsQuery : IRequest<ChannelMappingsResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class GetChannelMappingsQueryHandler(IPmsDbContext db, IntegrationConfigs configs) : IRequestHandler<GetChannelMappingsQuery, ChannelMappingsResponse>
{
    public async Task<ChannelMappingsResponse> Handle(GetChannelMappingsQuery request, CancellationToken cancellationToken)
    {
        var config = await configs.ActiveAsync(D.IntegrationKind.ChannelManager, cancellationToken)
                     ?? throw new DomainException("Set up and activate a channel manager interface first.", IntegrationErrorCodes.NotConfigured);
        return await ChannelMappingReader.ReadAsync(db, config.Id, cancellationToken);
    }
}

internal static class ChannelMappingReader
{
    public static async Task<ChannelMappingsResponse> ReadAsync(IPmsDbContext db, Guid configId, CancellationToken ct)
    {
        var rows = await db.ChannelMappings.AsNoTracking().Where(m => m.ConfigId == configId).ToListAsync(ct);
        var types = await db.RoomTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => (t.Code, t.Name), ct);
        var plans = await db.RatePlans.AsNoTracking().ToDictionaryAsync(p => p.Id, p => (p.Code, p.Name), ct);
        var channels = await db.Channels.AsNoTracking().ToDictionaryAsync(c => c.Id, c => (c.Code, c.Name), ct);
        return new ChannelMappingsResponse(configId, rows.OrderBy(m => m.Kind).ThenBy(m => m.ExternalCode).Select(m =>
        {
            var (code, name) = m.Kind switch
            {
                D.ChannelMappingKind.RoomType => types.GetValueOrDefault(m.LocalId, ("?", "?")),
                D.ChannelMappingKind.RatePlan => plans.GetValueOrDefault(m.LocalId, ("?", "?")),
                _ => channels.GetValueOrDefault(m.LocalId, ("?", "?")),
            };
            return new ChannelMappingDto(m.Id, m.Kind.Map<ChannelMappingKind>(), m.LocalId, code, name, m.RoomTypeId,
                m.RoomTypeId is { } t ? types.GetValueOrDefault(t, ("?", "?")).Item1 : null, m.ExternalCode);
        }).ToList());
    }
}

public sealed record SaveChannelMappingsCommand(SaveChannelMappingsRequest Data) : IRequest<ChannelMappingsResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class SaveChannelMappingsCommandValidator : AbstractValidator<SaveChannelMappingsCommand>
{
    public SaveChannelMappingsCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Mappings).NotNull().Must(m => m.Count <= 500).WithMessage("At most 500 mappings.");
        RuleForEach(x => x.Data.Mappings).ChildRules(m =>
        {
            m.RuleFor(x => x.Kind).IsInEnum();
            m.RuleFor(x => x.ExternalCode).NotEmpty().MaximumLength(64);
            m.RuleFor(x => x.RoomTypeId).NotNull().When(x => x.Kind == ChannelMappingKind.RatePlan).WithMessage("A rate mapping needs its room type.");
        }).OverridePropertyName(nameof(SaveChannelMappingsRequest.Mappings));
        RuleFor(x => x.Data.Mappings).Must(m => m.GroupBy(x => (x.Kind, x.LocalId, x.RoomTypeId)).All(g => g.Count() == 1))
            .WithMessage("A room type, rate or channel is mapped twice.")
            .Must(m => m.GroupBy(x => (x.Kind, x.RoomTypeId, Code: x.ExternalCode.Trim())).All(g => g.Count() == 1))
            .WithMessage("An external code is used twice.").OverridePropertyName(nameof(SaveChannelMappingsRequest.Mappings));
        RuleFor(x => x.Data.Mappings).CustomAsync(async (list, ctx, ct) =>
        {
            var types = await db.RoomTypes.Select(t => t.Id).ToListAsync(ct);
            var plans = await db.RatePlans.Include(p => p.RoomTypes).ToListAsync(ct);
            var channels = await db.Channels.Select(c => c.Id).ToListAsync(ct);
            foreach (var m in list)
            {
                var ok = m.Kind switch
                {
                    ChannelMappingKind.RoomType => types.Contains(m.LocalId),
                    ChannelMappingKind.RatePlan => plans.FirstOrDefault(p => p.Id == m.LocalId) is { } p && p.RoomTypes.Any(r => r.RoomTypeId == m.RoomTypeId),
                    _ => channels.Contains(m.LocalId),
                };
                if (!ok) ctx.AddFailure(nameof(SaveChannelMappingsRequest.Mappings), $"{m.Kind} {m.ExternalCode}: the PMS item was not found (or the rate plan does not sell that room type).");
                if (m.Kind == ChannelMappingKind.RatePlan && list.All(x => x.Kind != ChannelMappingKind.RoomType || x.LocalId != m.RoomTypeId))
                    ctx.AddFailure(nameof(SaveChannelMappingsRequest.Mappings), $"Rate {m.ExternalCode}: map its room type too.");
            }
        });
    }
}

internal sealed class SaveChannelMappingsCommandHandler(IPmsDbContext db, ICurrentUser user, IntegrationConfigs configs)
    : IRequestHandler<SaveChannelMappingsCommand, ChannelMappingsResponse>
{
    public async Task<ChannelMappingsResponse> Handle(SaveChannelMappingsCommand request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var config = await configs.ActiveAsync(D.IntegrationKind.ChannelManager, cancellationToken)
                     ?? throw new DomainException("Set up and activate a channel manager interface first.", IntegrationErrorCodes.NotConfigured);
        // Link rows: replaced as a whole (global rule 3 allows deleting link rows); the audit log records both sides.
        var existing = await db.ChannelMappings.Where(m => m.ConfigId == config.Id).ToListAsync(cancellationToken);
        db.ChannelMappings.RemoveRange(existing);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var m in request.Data.Mappings)
            db.ChannelMappings.Add(new D.ChannelMapping(propertyId, config.Id, m.Kind.Map<D.ChannelMappingKind>(), m.LocalId,
                m.Kind == ChannelMappingKind.RatePlan ? m.RoomTypeId : null, m.ExternalCode));
        await db.SaveChangesAsync(cancellationToken);
        return await ChannelMappingReader.ReadAsync(db, config.Id, cancellationToken);
    }
}

public sealed record RunChannelSyncCommand : IRequest<ChannelSyncResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Manage;
}

internal sealed class RunChannelSyncCommandHandler(IntegrationConfigs configs, ChannelSync sync) : IRequestHandler<RunChannelSyncCommand, ChannelSyncResponse>
{
    public async Task<ChannelSyncResponse> Handle(RunChannelSyncCommand request, CancellationToken cancellationToken)
    {
        var config = await configs.ActiveAsync(D.IntegrationKind.ChannelManager, cancellationToken)
                     ?? throw new DomainException("Set up and activate a channel manager interface first.", IntegrationErrorCodes.NotConfigured);
        return await sync.RunAsync(config, cancellationToken);
    }
}

// ---------- Inbound bookings ----------

public sealed record ReceiveChannelBookingCommand(ChannelBookingMessage Data) : IRequest<ChannelBookingResult>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Channel;
}

internal sealed class ReceiveChannelBookingCommandValidator : AbstractValidator<ReceiveChannelBookingCommand>
{
    public ReceiveChannelBookingCommandValidator()
    {
        RuleFor(x => x.Data.MessageId).NotEmpty().MaximumLength(100).OverridePropertyName(nameof(ChannelBookingMessage.MessageId));
        RuleFor(x => x.Data.Type).IsInEnum().OverridePropertyName(nameof(ChannelBookingMessage.Type));
        RuleFor(x => x.Data.ChannelCode).NotEmpty().MaximumLength(64).OverridePropertyName(nameof(ChannelBookingMessage.ChannelCode));
        RuleFor(x => x.Data.ChannelBookingId).NotEmpty().MaximumLength(64).OverridePropertyName(nameof(ChannelBookingMessage.ChannelBookingId));
        When(x => x.Data.Type != ChannelMessageType.Cancel, () =>
        {
            RuleFor(x => x.Data.Departure).GreaterThan(x => x.Data.Arrival).WithMessage("Departure must be after arrival.")
                .Must((x, dep) => dep.DayNumber - x.Data.Arrival.DayNumber <= 90).WithMessage("At most 90 nights.")
                .OverridePropertyName(nameof(ChannelBookingMessage.Departure));
            RuleFor(x => x.Data.Guest).NotNull().OverridePropertyName(nameof(ChannelBookingMessage.Guest));
            RuleFor(x => x.Data.Guest!.LastName).NotEmpty().MaximumLength(100).When(x => x.Data.Guest is not null).OverridePropertyName("Guest.LastName");
            RuleFor(x => x.Data.Guest!.FirstName).MaximumLength(100).When(x => x.Data.Guest is not null).OverridePropertyName("Guest.FirstName");
            RuleFor(x => x.Data.Guest!.Email).MaximumLength(254).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.Data.Guest?.Email))
                .OverridePropertyName("Guest.Email");
            RuleFor(x => x.Data.Rooms).NotEmpty().Must(r => r is null || r.Count <= 10).WithMessage("1 to 10 rooms.")
                .OverridePropertyName(nameof(ChannelBookingMessage.Rooms));
            RuleForEach(x => x.Data.Rooms).ChildRules(r =>
            {
                r.RuleFor(x => x.RoomCode).NotEmpty().MaximumLength(64);
                r.RuleFor(x => x.RateCode).NotEmpty().MaximumLength(64);
                r.RuleFor(x => x.Adults).InclusiveBetween(1, 20);
                r.RuleFor(x => x.Children).InclusiveBetween(0, 20);
                r.RuleForEach(x => x.NightlyPrices).ChildRules(n => n.RuleFor(x => x.Price).GreaterThanOrEqualTo(0m).LessThanOrEqualTo(1_000_000m)
                    .PrecisionScale(18, 2, true));
            }).OverridePropertyName(nameof(ChannelBookingMessage.Rooms));
        });
        RuleFor(x => x.Data.Remarks).MaximumLength(1000).OverridePropertyName(nameof(ChannelBookingMessage.Remarks));
    }
}

internal sealed class ReceiveChannelBookingCommandHandler(IPmsDbContext db, ICurrentUser user, InboxGate inbox, IntegrationConfigs configs,
    ReservationCreator creator, ReservationUpdater updater, IConfirmationNumberGenerator numbers, BookingService booking,
    IBusinessDateProvider businessDates, IntegrationSecrets secrets, WaitlistMatcher waitlist)
    : IRequestHandler<ReceiveChannelBookingCommand, ChannelBookingResult>
{
    public async Task<ChannelBookingResult> Handle(ReceiveChannelBookingCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        CardDataGuard.EnsureNone(d);
        var propertyId = user.RequireProperty();
        var config = await configs.ActiveAsync(D.IntegrationKind.ChannelManager, cancellationToken)
                     ?? throw new DomainException("No channel manager interface is active.", IntegrationErrorCodes.NotConfigured);
        await GuestLookups.EnsureDefaultsAsync(db, propertyId, cancellationToken);
        // Numbers are taken before the transaction (a failed booking leaves a gap, never a duplicate).
        var number = d.Type == ChannelMessageType.Cancel ? null : await numbers.NextAsync(propertyId, cancellationToken);
        var message = new InboundMessage(D.IntegrationKind.ChannelManager, $"channel:{config.Id:N}", config.Id, user.ActorId, d.MessageId.Trim(),
            $"channel.booking.{d.Type.ToString().ToLowerInvariant()}", d);
        var result = await inbox.RunAsync(message, (_, ct) => ApplyAsync(propertyId, config, d, number, ct), cancellationToken);
        if (d.Type != ChannelMessageType.New) await waitlist.MatchAsync(propertyId, cancellationToken);
        return result;
    }

    private async Task<ChannelBookingResult> ApplyAsync(Guid propertyId, D.IntegrationConfig config, ChannelBookingMessage d, string? number, CancellationToken ct)
    {
        var mappings = await db.ChannelMappings.AsNoTracking().Where(m => m.ConfigId == config.Id).ToListAsync(ct);
        var channelId = await ChannelIdAsync(mappings, d.ChannelCode.Trim(), ct);
        var bookingId = d.ChannelBookingId.Trim();
        var existingId = await db.Reservations.Where(r => r.ChannelId == channelId && r.ExternalReference == bookingId)
            .OrderByDescending(r => r.CreatedAtUtc).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);

        if (d.Type == ChannelMessageType.Cancel)
        {
            if (existingId is null) throw new NotFoundException("Channel booking", bookingId);
            var res = await ReservationLoader.LoadAsync(db, existingId.Value, ct);
            if (res.Status == R.ReservationStatus.Cancelled) return Result("cancelled", res);
            var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
            var rooms = res.ActiveRooms.Select(r => r.RoomTypeId).Distinct().ToList();
            // Approved default: the channel has charged any penalty already; the PMS posts none.
            res.Cancel("Cancelled by the channel", booking.Now, businessDate);
            foreach (var t in rooms) InventoryChanges.Record(db, propertyId, t, res.Arrival, res.Departure, "Reservation cancelled", booking.Now);
            await db.SaveChangesAsync(ct);
            return Result("cancelled", res);
        }

        var lines = new List<ReservationRoomRequest>();
        var anyPrice = false;
        foreach (var room in d.Rooms!)
        {
            var type = mappings.FirstOrDefault(m => m.Kind == D.ChannelMappingKind.RoomType && m.ExternalCode == room.RoomCode.Trim())
                       ?? throw new DomainException($"Room code {room.RoomCode} is not mapped.", IntegrationErrorCodes.MappingMissing);
            var plan = mappings.FirstOrDefault(m => m.Kind == D.ChannelMappingKind.RatePlan && m.RoomTypeId == type.LocalId && m.ExternalCode == room.RateCode.Trim())
                       ?? throw new DomainException($"Rate code {room.RateCode} is not mapped for room {room.RoomCode}.", IntegrationErrorCodes.MappingMissing);
            var prices = room.NightlyPrices?.Where(p => p.Date >= d.Arrival && p.Date < d.Departure)
                .GroupBy(p => p.Date).Select(g => new NightPriceRequest(g.Key, g.Last().Price)).ToList();
            if (prices is { Count: > 0 } && prices.Count != d.Departure.DayNumber - d.Arrival.DayNumber)
                throw new DomainException("Send a price for every night, or none.", "night_prices_incomplete");
            anyPrice |= prices is { Count: > 0 };
            lines.Add(new ReservationRoomRequest(null, type.LocalId, plan.LocalId, room.Adults, room.Children, null, prices is { Count: > 0 } ? prices : null));
        }
        var guarantee = d.Guarantee?.Type switch
        {
            ChannelGuaranteeType.VirtualCard or ChannelGuaranteeType.CardOnFile => GuaranteeType.CardOnFile,
            ChannelGuaranteeType.Prepaid => GuaranteeType.TravelAgent,
            _ => GuaranteeType.None,
        };
        var source = await db.SourcesOfBusiness.Where(s => s.Code == "OTA").Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);

        R.Reservation reservation;
        string status;
        var cancelled = existingId is { } prior && await IsCancelledAsync(prior, ct);
        if (d.Type == ChannelMessageType.New && existingId is { } dup && !cancelled)
            return Result("exists", await ReservationLoader.LoadAsync(db, dup, ct, tracking: false));
        if (existingId is null || cancelled && d.Type == ChannelMessageType.New)
        {
            var guestId = await GuestAsync(propertyId, d.Guest!, ct);
            var create = new CreateReservationRequest
            {
                BookerGuestId = guestId, Arrival = d.Arrival, Departure = d.Departure, Rooms = lines, SourceOfBusinessId = source, ChannelId = channelId,
                Guarantee = guarantee, ExternalReference = bookingId, SpecialRequests = Clean(d.Remarks), Status = ReservationStatus.Confirmed,
                OverbookReason = ChannelRules.SoldByChannel, RestrictionOverrideReason = ChannelRules.SoldByChannel,
                PriceOverrideReason = anyPrice ? ChannelRules.PriceByChannel : null,
            };
            reservation = await creator.CreateAsync(propertyId, number!, create, ct);
            status = "created";
        }
        else
        {
            reservation = await ReservationLoader.LoadAsync(db, existingId!.Value, ct);
            if (!reservation.IsModifiable) throw new DomainException($"A {reservation.Status} reservation cannot be changed by the channel.", "reservation_not_modifiable");
            var active = reservation.ActiveRooms.OrderBy(r => r.LineNumber).ToList();
            var update = new UpdateReservationRequest
            {
                BookerGuestId = reservation.BookerGuestId, Arrival = d.Arrival, Departure = d.Departure,
                Rooms = lines.Select((l, i) => l with { Id = i < active.Count ? active[i].Id : null }).ToList(),
                CompanyId = reservation.CompanyId, SourceOfBusinessId = reservation.SourceOfBusinessId, ChannelId = channelId,
                BusinessSegmentId = reservation.BusinessSegmentId, GeographicalSegmentId = reservation.GeographicalSegmentId, Eta = reservation.Eta,
                SpecialRequests = Clean(d.Remarks) ?? reservation.SpecialRequests, Guarantee = guarantee, ExternalReference = bookingId,
                OverbookReason = ChannelRules.SoldByChannel, RestrictionOverrideReason = ChannelRules.SoldByChannel,
                PriceOverrideReason = anyPrice ? ChannelRules.PriceByChannel : null, Reason = "Modified by the channel", Version = reservation.Version,
            };
            await updater.ApplyAsync(propertyId, reservation, update, keepRooms: false, ct);
            status = "modified";
        }

        if (reservation.OverbookReason is not null && !reservation.OverbookedByChannel)
        {
            reservation.MarkOverbookedByChannel();
            IntegrationAlerts.Raise(db, propertyId, D.IntegrationKind.ChannelManager, D.AlertSeverity.Critical, "channel_overbooking",
                $"Channel booking {bookingId} ({reservation.ConfirmationNumber}) was accepted beyond availability.", bookingId, reservation.Id);
        }
        if (d.Guarantee is { PaymentToken: { Length: > 0 } token } g)
        {
            await db.SaveChangesAsync(ct); // the reservation first: it and its guarantee card reference each other
            var card = new D.StoredCard(propertyId, reservation.BookerGuestId, reservation.Id, "channel", secrets.Encrypt(token.Trim(), propertyId),
                g.CardBrand, g.CardLast4, g.ExpMonth, g.ExpYear, null);
            db.StoredCards.Add(card);
            reservation.SetGuaranteeCard(card.Id);
        }
        await db.SaveChangesAsync(ct);
        return Result(status, reservation);
    }

    private async Task<bool> IsCancelledAsync(Guid id, CancellationToken ct) =>
        await db.Reservations.AnyAsync(r => r.Id == id && r.Status == R.ReservationStatus.Cancelled, ct);

    private async Task<Guid> ChannelIdAsync(IReadOnlyList<D.ChannelMapping> mappings, string code, CancellationToken ct)
    {
        if (mappings.FirstOrDefault(m => m.Kind == D.ChannelMappingKind.Channel && m.ExternalCode == code) is { } map) return map.LocalId;
        var upper = code.ToUpperInvariant();
        return await db.Channels.Where(c => c.Code == upper && c.IsActive).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct)
               ?? throw new DomainException($"Channel {code} is not mapped.", IntegrationErrorCodes.MappingMissing);
    }

    /// <summary>The guest with that e-mail, or a new profile. OTA e-mails are often relay addresses; staff merge duplicates later.</summary>
    private async Task<Guid> GuestAsync(Guid propertyId, ChannelGuest g, CancellationToken ct)
    {
        var email = string.IsNullOrWhiteSpace(g.Email) ? null : g.Email.Trim().ToLowerInvariant();
        if (email is not null && await db.Guests.Where(x => x.Email == email && x.IsActive).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct) is { } found)
            return found;
        var guest = new G.Guest(propertyId, string.IsNullOrWhiteSpace(g.FirstName) ? "Guest" : g.FirstName.Trim(), g.LastName.Trim());
        var phones = string.IsNullOrWhiteSpace(g.Phone) ? [] : new[] { (G.PhoneType.Mobile, g.Phone.Trim(), true) };
        guest.SetContact(email, phones, email is null && phones.Length == 0);
        if (g.CountryCode is { Length: 2 } cc)
            guest.SetPersonal(cc.ToUpperInvariant(), null, null, await businessDates.GetBusinessDateAsync(propertyId, ct));
        db.Guests.Add(guest);
        await db.SaveChangesAsync(ct); // the reservation builder reads the booker from the database (same transaction)
        return guest.Id;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static ChannelBookingResult Result(string status, R.Reservation r) =>
        new(status, r.Id, r.ConfirmationNumber, r.OverbookedByChannel, r.Total.Amount);
}
