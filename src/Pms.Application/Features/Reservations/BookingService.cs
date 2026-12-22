using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Rates.Pricing;
using D = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reservations;

/// <summary>One room of a booking as requested: <see cref="Id"/> is the existing line when modifying.</summary>
internal sealed record RoomPlan(Guid? Id, Guid RoomTypeId, Guid RatePlanId, int Adults, int Children, IReadOnlyList<Guid> GuestIds,
    IReadOnlyDictionary<DateOnly, decimal> ManualPrices)
{
    public static RoomPlan From(ReservationRoomRequest r) => new(r.Id, r.RoomTypeId, r.RatePlanId, r.Adults, r.Children, r.GuestIds ?? [],
        (r.NightPrices ?? []).ToDictionary(n => n.Date, n => n.Price));
}

/// <summary>Who may get past the usual checks, and with what reason.</summary>
internal sealed record BookingOverrides(string? Overbook, string? Restriction, string? Price, decimal? ExpectedTotal);

/// <summary>
/// The booking core shared by create, modify, reinstate, hold conversion and the rooming list:
/// quote → restriction check → lock the nights → availability under the locks → snapshot prices and terms.
/// Callers run it inside <see cref="ITransactionRunner"/>.
/// </summary>
internal sealed class BookingService(
    IPmsDbContext db, IRateQuoteService quotes, IAvailabilityService availability, IInventoryLock locks,
    IPermissionService permissions, IDateTimeProvider clock)
{
    private static readonly JsonSerializerOptions BreakdownJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public async Task<RateQuote> QuoteAsync(Guid propertyId, RoomPlan room, DateOnly arrival, DateOnly departure, string? nationality,
        DateOnly? leadTimeFrom, CancellationToken ct) =>
        await quotes.QuoteAsync(propertyId, room.RoomTypeId, room.RatePlanId,
            new QuoteInput(arrival, departure, room.Adults, room.Children, nationality)
            {
                LeadTimeFrom = leadTimeFrom,
                ManualPrices = room.ManualPrices.Count == 0 ? null : room.ManualPrices,
            }, ct);

    /// <summary>Restrictions block unless overridden (rates.override + reason); hand-set prices need rates.override + reason.</summary>
    public async Task<bool> CheckPricingRulesAsync(IReadOnlyList<(RoomPlan Plan, RateQuote Quote)> priced, BookingOverrides overrides, CancellationToken ct)
    {
        var restrictionOverridden = false;
        var violations = priced.SelectMany(p => p.Quote.Violations).DistinctBy(v => (v.Code, v.Date)).ToList();
        if (violations.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(overrides.Restriction))
                throw new DomainException("The stay breaks a rate restriction: " + string.Join(" ", violations.Select(v => v.Message).Distinct())
                    + " Someone with rates.override can book it anyway with a reason.", ReservationErrorCodes.RestrictionViolated);
            if (!await permissions.HasPermissionAsync(Permissions.Rates.Override, ct))
                throw new ForbiddenAccessException(Permissions.Rates.Override);
            restrictionOverridden = true;
        }

        if (priced.Any(p => p.Plan.ManualPrices.Count > 0))
        {
            if (!await permissions.HasPermissionAsync(Permissions.Rates.Override, ct))
                throw new ForbiddenAccessException(Permissions.Rates.Override);
            if (string.IsNullOrWhiteSpace(overrides.Price))
                throw new DomainException("A reason is required to set a night's price by hand.");
        }

        await RequireComplimentaryAsync(priced.Select(p => p.Plan.RatePlanId), ct);

        var currencies = priced.Select(p => p.Quote.CurrencyCode).Distinct().ToList();
        if (currencies.Count > 1) throw new DomainException("All rooms of a reservation must use rate plans in the same currency.");
        return restrictionOverridden;
    }

    /// <summary>Giving nights away on a complimentary plan needs rates.override, like any price set by hand.</summary>
    public async Task RequireComplimentaryAsync(IEnumerable<Guid> ratePlanIds, CancellationToken ct)
    {
        var ids = ratePlanIds.Distinct().ToList();
        if (ids.Count == 0 || !await db.RatePlans.AnyAsync(p => ids.Contains(p.Id) && p.RoomUse == Domain.Rates.RoomUse.Complimentary, ct)) return;
        if (!await permissions.HasPermissionAsync(Permissions.Rates.Override, ct))
            throw new ForbiddenAccessException(Permissions.Rates.Override);
    }

    /// <summary>
    /// Locks the nights, then checks that every night has enough rooms for <paramref name="needed"/> (rooms per type, this booking's total).
    /// Short nights need reservations.overbook and a reason. Returns true when the booking was accepted as an overbooking.
    /// </summary>
    public async Task<bool> LockAndCheckAsync(Guid propertyId, DateOnly arrival, DateOnly departure, IReadOnlyDictionary<Guid, int> needed,
        D.SellContext sell, AvailabilityExclusions exclude, string? overbookReason, CancellationToken ct)
    {
        if (needed.Count == 0 || departure <= arrival) return false;
        await locks.LockAsync(propertyId, needed.Keys.SelectMany(t => InventoryChanges.Nights(t, arrival, departure)), ct);
        var calc = await availability.LoadAsync(propertyId, arrival, departure.AddDays(-1), needed.Keys.ToList(), exclude, ct);

        var shortages = new List<string>();
        var codes = await db.RoomTypes.Where(t => needed.Keys.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        foreach (var (type, rooms) in needed)
            for (var d = arrival; d < departure; d = d.AddDays(1))
            {
                var free = calc.Sellable(type, d, sell);
                if (free < rooms) shortages.Add($"{codes.GetValueOrDefault(type, "?")} on {d:yyyy-MM-dd}: {Math.Max(0, free)} left, {rooms} needed.");
            }
        if (shortages.Count == 0) return false;

        if (string.IsNullOrWhiteSpace(overbookReason))
            throw new ConflictException("Not enough rooms. " + string.Join(" ", shortages.Take(5)) + (shortages.Count > 5 ? " …" : ""),
                ReservationErrorCodes.NoAvailability);
        if (!await permissions.HasPermissionAsync(Permissions.Reservations.Overbook, ct))
            throw new ForbiddenAccessException(Permissions.Reservations.Overbook);
        return true;
    }

    public async Task<D.SellContext> SellContextAsync(Guid? groupId, Guid? channelId, CancellationToken ct)
    {
        var freeSell = channelId is { } c && await db.Channels.Where(x => x.Id == c).Select(x => x.FreeSell).SingleOrDefaultAsync(ct);
        return new D.SellContext(groupId, channelId, freeSell);
    }

    /// <summary>Copies the quote's nights and terms into the room. Nights already stored keep their price when <paramref name="keepStored"/>.</summary>
    public void Snapshot(D.ReservationRoom room, RateQuote quote, bool keepStored, string? manualReason, IReadOnlySet<DateOnly> manualDates)
    {
        var nights = NightsFrom(room.PropertyId, quote, manualReason, manualDates);
        room.SetNights(nights, stored => keepStored && !manualDates.Contains(stored.Date));
        room.SetTerms(quote.Deposit?.PolicyName, quote.Deposit?.Amount, quote.Deposit?.DueDate,
            quote.Cancellation?.PolicyName, quote.Cancellation?.FreeUntilUtc, quote.Cancellation?.Penalty, quote.Cancellation?.NoShowPenalty);
    }

    /// <summary>Price snapshots for the quote's nights (also used by mid-stay extensions and split rates).</summary>
    public static List<D.ReservationNight> NightsFrom(Guid propertyId, RateQuote quote, string? manualReason, IReadOnlySet<DateOnly> manualDates) =>
        quote.Nights.Select(n => new D.ReservationNight(
            propertyId, n.Date,
            new Money(n.Price, quote.CurrencyCode), new Money(n.RoomRevenue, quote.CurrencyCode),
            new Money(n.Taxes.Sum(t => t.Amount), quote.CurrencyCode), new Money(n.Total, quote.CurrencyCode),
            JsonSerializer.Serialize(new { n.BasePrice, n.SeasonName, n.Adjustments, n.ParentPrice, n.OverridePrice, n.FloorApplied, n.Components, n.Taxes }, BreakdownJson),
            manualDates.Contains(n.Date) ? manualReason : null)).ToList();

    public static void CheckExpectedTotal(decimal? expected, Money total)
    {
        if (expected is { } e && e != total.Amount)
            throw new ConflictException($"The price changed: the total is now {total}. Show the new price to the guest and confirm again.",
                ReservationErrorCodes.PriceChanged);
    }

    /// <summary>Header defaults: geographic segment from nationality, source and segment from the company (or group).</summary>
    public async Task<(Guid? Source, Guid? Segment, Guid? Geo)> DefaultsAsync(Guid? companyId, Guid? groupId, string? nationality,
        Guid? source, Guid? segment, Guid? geo, CancellationToken ct)
    {
        if ((source is null || segment is null) && groupId is { } g)
        {
            var grp = await db.Groups.Where(x => x.Id == g).Select(x => new { x.SourceOfBusinessId, x.BusinessSegmentId }).SingleOrDefaultAsync(ct);
            source ??= grp?.SourceOfBusinessId;
            segment ??= grp?.BusinessSegmentId;
        }
        if ((source is null || segment is null) && companyId is { } c)
        {
            var co = await db.CompanyProfiles.Where(x => x.Id == c).Select(x => new { x.DefaultSourceOfBusinessId, x.DefaultBusinessSegmentId }).SingleOrDefaultAsync(ct);
            source ??= co?.DefaultSourceOfBusinessId;
            segment ??= co?.DefaultBusinessSegmentId;
        }
        if (geo is null && !string.IsNullOrWhiteSpace(nationality))
        {
            var code = nationality.Trim().ToUpperInvariant();
            geo = await db.GeographicalSegmentCountries.Where(x => x.CountryCode == code).Select(x => (Guid?)x.SegmentId).FirstOrDefaultAsync(ct);
        }
        return (source, segment, geo);
    }

    public DateTime Now => clock.UtcNow;

    public Task LockAsync(Guid propertyId, IEnumerable<(Guid RoomTypeId, DateOnly Date)> nights, CancellationToken ct) => locks.LockAsync(propertyId, nights, ct);

    public Task<D.AvailabilityCalculator> LoadAvailabilityAsync(Guid propertyId, DateOnly first, DateOnly last, Guid roomTypeId, CancellationToken ct) =>
        availability.LoadAsync(propertyId, first, last, [roomTypeId], null, ct);
}
