using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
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

// ---------- Shared validation ----------

internal static class ReservationValidation
{
    public const int MaxReasonLength = D.ReservationStatusChange.MaxReasonLength;

    /// <summary>Field rules shared by create and modify. References are checked against the selected property (EF filter).</summary>
    public static void Details<T>(AbstractValidator<T> v, Func<T, ReservationDetailsRequest> get, IPmsDbContext db)
    {
        v.RuleFor(x => get(x).BookerGuestId).NotEmpty().OverridePropertyName(nameof(ReservationDetailsRequest.BookerGuestId));
        v.RuleFor(x => get(x).Departure).GreaterThan(x => get(x).Arrival).WithMessage("Departure must be after arrival.")
            .Must((x, dep) => dep.DayNumber - get(x).Arrival.DayNumber <= D.Reservation.MaxNights)
            .WithMessage($"A stay can be at most {D.Reservation.MaxNights} nights.").OverridePropertyName(nameof(ReservationDetailsRequest.Departure));
        v.RuleFor(x => get(x).Rooms).NotEmpty().WithMessage("Add at least one room.")
            .Must(r => r.Count <= D.Reservation.MaxRooms).WithMessage($"A reservation can hold at most {D.Reservation.MaxRooms} rooms.")
            .OverridePropertyName(nameof(ReservationDetailsRequest.Rooms));
        v.RuleForEach(x => get(x).Rooms).ChildRules(r =>
        {
            r.RuleFor(x => x.RoomTypeId).NotEmpty();
            r.RuleFor(x => x.RatePlanId).NotEmpty();
            r.RuleFor(x => x.Adults).InclusiveBetween(1, 20);
            r.RuleFor(x => x.Children).InclusiveBetween(0, 20);
            r.RuleFor(x => x.GuestIds).Must(g => g is null || g.Count <= D.ReservationRoom.MaxGuestsPerRoom)
                .WithMessage($"At most {D.ReservationRoom.MaxGuestsPerRoom} named guests per room.");
            r.RuleForEach(x => x.NightPrices).ChildRules(n => n.RuleFor(x => x.Price).InclusiveBetween(0m, 1_000_000m));
        }).OverridePropertyName(nameof(ReservationDetailsRequest.Rooms));
        v.RuleFor(x => get(x).Guarantee).IsInEnum().OverridePropertyName(nameof(ReservationDetailsRequest.Guarantee));
        v.RuleFor(x => get(x).SpecialRequests).MaximumLength(D.Reservation.MaxRequestsLength).OverridePropertyName(nameof(ReservationDetailsRequest.SpecialRequests));
        v.RuleFor(x => get(x).ExternalReference).MaximumLength(64).OverridePropertyName(nameof(ReservationDetailsRequest.ExternalReference));
        v.RuleFor(x => get(x).Nationality).Matches("^[A-Za-z]{2}$").When(x => !string.IsNullOrWhiteSpace(get(x).Nationality))
            .WithMessage("Use a two-letter ISO country code, e.g. MY.").OverridePropertyName(nameof(ReservationDetailsRequest.Nationality));
        v.RuleFor(x => get(x).OverbookReason).MaximumLength(500).OverridePropertyName(nameof(ReservationDetailsRequest.OverbookReason));
        v.RuleFor(x => get(x).RestrictionOverrideReason).MaximumLength(500).OverridePropertyName(nameof(ReservationDetailsRequest.RestrictionOverrideReason));
        v.RuleFor(x => get(x).PriceOverrideReason).MaximumLength(500).OverridePropertyName(nameof(ReservationDetailsRequest.PriceOverrideReason));

        v.RuleFor(x => x).CustomAsync(async (x, ctx, ct) =>
        {
            var d = get(x);
            if (d.BookerGuestId != Guid.Empty && !await db.Guests.AnyAsync(g => g.Id == d.BookerGuestId && g.IsActive, ct))
                ctx.AddFailure(nameof(d.BookerGuestId), "The booker must be an active guest profile.");
            if (d.CompanyId is { } c && !await db.CompanyProfiles.AnyAsync(x => x.Id == c && x.IsActive, ct))
                ctx.AddFailure(nameof(d.CompanyId), "Company or agent not found.");
            if (d.SourceOfBusinessId is { } s && !await db.SourcesOfBusiness.AnyAsync(x => x.Id == s && x.IsActive, ct))
                ctx.AddFailure(nameof(d.SourceOfBusinessId), "Source of business not found.");
            if (d.BusinessSegmentId is { } bs && !await db.BusinessSegments.AnyAsync(x => x.Id == bs && x.IsActive, ct))
                ctx.AddFailure(nameof(d.BusinessSegmentId), "Business segment not found.");
            if (d.GeographicalSegmentId is { } gs && !await db.GeographicalSegments.AnyAsync(x => x.Id == gs && x.IsActive, ct))
                ctx.AddFailure(nameof(d.GeographicalSegmentId), "Geographic segment not found.");
            if (d.ChannelId is { } ch && !await db.Channels.AnyAsync(x => x.Id == ch && x.IsActive, ct))
                ctx.AddFailure(nameof(d.ChannelId), "Channel not found.");

            var typeIds = d.Rooms.Select(r => r.RoomTypeId).Distinct().ToList();
            var planIds = d.Rooms.Select(r => r.RatePlanId).Distinct().ToList();
            var links = await db.RatePlanRoomTypes.Where(l => planIds.Contains(l.RatePlanId) && typeIds.Contains(l.RoomTypeId))
                .Select(l => new { l.RatePlanId, l.RoomTypeId }).ToListAsync(ct);
            var activeTypes = await db.RoomTypes.Where(t => typeIds.Contains(t.Id) && t.IsActive).Select(t => t.Id).ToListAsync(ct);
            var activePlans = await db.RatePlans.Where(p => planIds.Contains(p.Id) && p.IsActive).Select(p => p.Id).ToListAsync(ct);
            for (var i = 0; i < d.Rooms.Count; i++)
            {
                var r = d.Rooms[i];
                if (r.RoomTypeId != Guid.Empty && !activeTypes.Contains(r.RoomTypeId))
                    ctx.AddFailure($"Rooms[{i}].RoomTypeId", "Room type not found or inactive.");
                else if (r.RatePlanId != Guid.Empty && !activePlans.Contains(r.RatePlanId))
                    ctx.AddFailure($"Rooms[{i}].RatePlanId", "Rate plan not found or inactive.");
                else if (!links.Any(l => l.RatePlanId == r.RatePlanId && l.RoomTypeId == r.RoomTypeId))
                    ctx.AddFailure($"Rooms[{i}].RatePlanId", "This rate plan is not sold for this room type.");
                if (r.NightPrices?.Any(n => n.Date < d.Arrival || n.Date >= d.Departure) == true)
                    ctx.AddFailure($"Rooms[{i}].NightPrices", "A night price is outside the stay.");
            }
            var guestIds = d.Rooms.SelectMany(r => r.GuestIds ?? []).Distinct().ToList();
            if (guestIds.Count > 0)
            {
                var found = await db.Guests.CountAsync(g => guestIds.Contains(g.Id) && g.IsActive, ct);
                if (found != guestIds.Count) ctx.AddFailure(nameof(d.Rooms), "A room guest was not found or is no longer active.");
            }
        });
    }
}

// ---------- Create ----------

public sealed record CreateReservationCommand(CreateReservationRequest Data) : IRequest<CreateReservationResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Create;
}

internal sealed class CreateReservationCommandValidator : AbstractValidator<CreateReservationCommand>
{
    public CreateReservationCommandValidator(IPmsDbContext db)
    {
        ReservationValidation.Details(this, x => x.Data, db);
        RuleFor(x => x.Data.Status).Must(s => s is ReservationStatus.Tentative or ReservationStatus.OnHold or ReservationStatus.Confirmed)
            .WithMessage("A new reservation is Tentative, OnHold or Confirmed.").OverridePropertyName(nameof(CreateReservationRequest.Status));
        RuleFor(x => x.Data.OptionUntilUtc).Null().When(x => x.Data.Status != ReservationStatus.OnHold)
            .WithMessage("Only an OnHold reservation has an option date.").OverridePropertyName(nameof(CreateReservationRequest.OptionUntilUtc));
        RuleFor(x => x).CustomAsync(async (x, ctx, ct) =>
        {
            if (x.Data.GroupId is { } g && !await db.Groups.AnyAsync(y => y.Id == g && y.Status != D.GroupStatus.Cancelled, ct))
                ctx.AddFailure(nameof(CreateReservationRequest.GroupId), "Group not found or cancelled.");
            if (x.Data.HoldId is { } h && !await db.InventoryHolds.AnyAsync(y => y.Id == h, ct))
                ctx.AddFailure(nameof(CreateReservationRequest.HoldId), "Hold not found.");
            if (x.Data.WaitlistEntryId is { } w && !await db.WaitlistEntries.AnyAsync(y => y.Id == w, ct))
                ctx.AddFailure(nameof(CreateReservationRequest.WaitlistEntryId), "Waitlist entry not found.");
        });
    }
}

internal sealed class CreateReservationCommandHandler(
    IPmsDbContext db, ReservationCreator creator, ITransactionRunner tx, IConfirmationNumberGenerator numbers,
    ICurrentUser currentUser, IPermissionService permissions)
    : IRequestHandler<CreateReservationCommand, CreateReservationResponse>
{

    public async Task<CreateReservationResponse> Handle(CreateReservationCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        if (d.HoldId is not null && !await permissions.HasPermissionAsync(Permissions.Reservations.Holds, cancellationToken))
            throw new ForbiddenAccessException(Permissions.Reservations.Holds);
        if (d.GroupId is not null && !await permissions.HasPermissionAsync(Permissions.Reservations.Groups, cancellationToken))
            throw new ForbiddenAccessException(Permissions.Reservations.Groups);

        var number = await numbers.NextAsync(propertyId, cancellationToken);
        return await tx.RunAsync(async ct =>
        {
            var res = await creator.CreateAsync(propertyId, number, d, ct);
            await db.SaveChangesAsync(ct);
            return new CreateReservationResponse(res.Id, res.ConfirmationNumber, res.Status.Map<ReservationStatus>(), res.Total.Amount, res.CurrencyCode);
        }, cancellationToken);
    }

}

/// <summary>Builds and adds a new reservation (no SaveChanges): create, hold conversion and the rooming list import.</summary>
internal sealed class ReservationCreator(IPmsDbContext db, BookingService booking, IBusinessDateProvider businessDates)
{
    public const int DefaultOptionHours = 48;

    /// <summary>Builds and adds the reservation (no SaveChanges). Shared with the rooming list import.</summary>
    public async Task<D.Reservation> CreateAsync(Guid propertyId, string number, CreateReservationRequest d, CancellationToken ct)
    {
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var now = booking.Now;
        var booker = await db.Guests.AsNoTracking().Where(g => g.Id == d.BookerGuestId).Select(g => new { g.NationalityCode }).SingleAsync(ct);
        var nationality = string.IsNullOrWhiteSpace(d.Nationality) ? booker.NationalityCode : d.Nationality.Trim().ToUpperInvariant();

        var plans = d.Rooms.Select(RoomPlan.From).ToList();
        var priced = new List<(RoomPlan Plan, RateQuote Quote)>();
        foreach (var plan in plans)
            priced.Add((plan, await booking.QuoteAsync(propertyId, plan, d.Arrival, d.Departure, nationality, null, ct)));
        var restrictionOverridden = await booking.CheckPricingRulesAsync(priced, new(d.OverbookReason, d.RestrictionOverrideReason, d.PriceOverrideReason, d.ExpectedTotal), ct);

        D.InventoryHold? hold = null;
        if (d.HoldId is { } holdId)
        {
            hold = await db.InventoryHolds.SingleAsync(h => h.Id == holdId, ct);
            if (!hold.IsLive(now)) throw new DomainException("This hold is no longer active.");
        }

        var needed = plans.GroupBy(p => p.RoomTypeId).ToDictionary(g => g.Key, g => g.Count());
        var sell = await booking.SellContextAsync(d.GroupId, d.ChannelId, ct);
        var overbooked = await booking.LockAndCheckAsync(propertyId, d.Arrival, d.Departure, needed, sell,
            new AvailabilityExclusions(HoldId: hold?.Id), d.OverbookReason, ct);

        var status = d.Status.Map<D.ReservationStatus>();
        DateTime? option = status == D.ReservationStatus.OnHold ? d.OptionUntilUtc ?? now.AddHours(DefaultOptionHours) : null;
        var res = new D.Reservation(propertyId, number, d.BookerGuestId, d.Arrival, d.Departure, priced[0].Quote.CurrencyCode,
            businessDate, status, option, now, hold is null ? "Created" : "Created from a hold");
        var (source, segment, geo) = await booking.DefaultsAsync(d.CompanyId, d.GroupId, nationality, d.SourceOfBusinessId, d.BusinessSegmentId,
            d.GeographicalSegmentId, ct);
        res.SetDetails(d.BookerGuestId, d.CompanyId, source, d.ChannelId, segment, geo, d.Eta, d.SpecialRequests, d.Guarantee.Map<D.GuaranteeType>(),
            d.ExternalReference);
        res.SetGroup(d.GroupId);
        if (overbooked) res.SetOverbookReason(d.OverbookReason);
        if (restrictionOverridden) res.SetRestrictionOverrideReason(d.RestrictionOverrideReason);

        foreach (var (plan, quote) in priced)
        {
            var room = res.AddRoom(plan.RoomTypeId, plan.RatePlanId, plan.Adults, plan.Children);
            booking.Snapshot(room, quote, keepStored: false, d.PriceOverrideReason, plan.ManualPrices.Keys.ToHashSet());
            room.SetGuests(plan.GuestIds.Count > 0 ? plan.GuestIds : [d.BookerGuestId]);
        }
        BookingService.CheckExpectedTotal(d.ExpectedTotal, res.Total);

        hold?.Convert(res.Id, now);
        if (d.WaitlistEntryId is { } w)
            (await db.WaitlistEntries.SingleAsync(x => x.Id == w, ct)).MarkBooked(res.Id);

        db.Reservations.Add(res);
        foreach (var type in needed.Keys) InventoryChanges.Record(db, propertyId, type, d.Arrival, d.Departure, "Reservation created", now);
        return res;
    }
}

// ---------- Modify ----------

public sealed record UpdateReservationCommand(Guid Id, UpdateReservationRequest Data) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Update;
}

internal sealed class UpdateReservationCommandValidator : AbstractValidator<UpdateReservationCommand>
{
    public UpdateReservationCommandValidator(IPmsDbContext db)
    {
        ReservationValidation.Details(this, x => x.Data, db);
        RuleFor(x => x.Data.Reason).MaximumLength(ReservationValidation.MaxReasonLength).OverridePropertyName(nameof(UpdateReservationRequest.Reason));
        RuleFor(x => x.Data.Rooms).Must(r => r.Where(x => x.Id is not null).Select(x => x.Id).Distinct().Count() == r.Count(x => x.Id is not null))
            .WithMessage("A room line appears twice.").OverridePropertyName(nameof(UpdateReservationRequest.Rooms));
    }
}

internal sealed class UpdateReservationCommandHandler(ReservationUpdater updater,
    IPmsDbContext db, ITransactionRunner tx, ICurrentUser currentUser)
    : IRequestHandler<UpdateReservationCommand, Unit>
{
    public async Task<Unit> Handle(UpdateReservationCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        return await tx.RunAsync(async ct =>
        {
            var res = await ReservationLoader.LoadAsync(db, request.Id, ct);
            if (res.Version != d.Version) throw new ConflictException("This reservation was changed by someone else. Reload and try again.");
            if (!res.IsModifiable) throw new DomainException($"A {res.Status} reservation cannot be changed.", ReservationErrorCodes.NotModifiable);

            await updater.ApplyAsync(propertyId, res, d, keepRooms: true, ct);
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, cancellationToken);
    }
}

/// <summary>Applies a modification to a loaded reservation (no SaveChanges). Shared with the channel manager interface.</summary>
internal sealed class ReservationUpdater(IPmsDbContext db, BookingService booking, IBusinessDateProvider businessDates, ICurrentUser currentUser,
    FrontDesk.AssignedRooms assignedRooms)
{
    /// <param name="keepRooms">True (the desk): refuse when an assigned room is taken on the new dates. False (a channel): unassign it instead.</param>
    public async Task ApplyAsync(Guid propertyId, D.Reservation res, UpdateReservationRequest d, bool keepRooms, CancellationToken ct)
    {
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var now = booking.Now;
        var nationality = string.IsNullOrWhiteSpace(d.Nationality)
            ? await db.Guests.Where(g => g.Id == d.BookerGuestId).Select(g => g.NationalityCode).SingleAsync(ct)
            : d.Nationality.Trim().ToUpperInvariant();
        var oldArrival = res.Arrival;
        var oldDeparture = res.Departure;
        var oldTypes = res.ActiveRooms.Select(r => r.RoomTypeId).ToHashSet();
        var datesChanged = d.Arrival != res.Arrival || d.Departure != res.Departure;
    
        var plans = d.Rooms.Select(RoomPlan.From).ToList();
        var active = res.ActiveRooms.ToDictionary(r => r.Id);
        if (plans.Any(p => p.Id is { } id && !active.ContainsKey(id))) throw new DomainException("A room line is not on this reservation.");
    
        // Work out what changes.
        var removed = active.Values.Where(r => plans.All(p => p.Id != r.Id)).ToList();
        var changes = plans.Select(p => (Plan: p, Room: p.Id is { } id ? active[id] : null)).ToList();
        var repriced = changes.Where(c => datesChanged || c.Room is null || c.Plan.ManualPrices.Count > 0
            || !c.Room.SameConfiguration(c.Plan.RoomTypeId, c.Plan.RatePlanId, c.Plan.Adults, c.Plan.Children)).ToList();
        var takesMore = datesChanged || changes.Any(c => c.Room is null || c.Room.RoomTypeId != c.Plan.RoomTypeId);
        var structural = datesChanged || removed.Count > 0 || repriced.Count > 0;
        if (structural && string.IsNullOrWhiteSpace(d.Reason))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(UpdateReservationRequest.Reason),
                "Give a reason when dates, rooms or prices change.")]);
    
        var priced = new List<(RoomPlan Plan, RateQuote Quote)>();
        foreach (var c in repriced)
            priced.Add((c.Plan, await booking.QuoteAsync(propertyId, c.Plan, d.Arrival, d.Departure, nationality, res.BookedOn, ct)));
        var restrictionOverridden = await booking.CheckPricingRulesAsync(priced, new(d.OverbookReason, d.RestrictionOverrideReason, d.PriceOverrideReason, d.ExpectedTotal), ct);
        if (priced.Any(p => p.Quote.CurrencyCode != res.CurrencyCode)) throw new DomainException("All rooms of a reservation must use rate plans in the same currency.");
    
        // Rooms before inventory nights: the same lock order as assignment and room moves.
        if (res.Status == D.ReservationStatus.Confirmed)
        {
            foreach (var c in changes.Where(c => c.Room?.AssignedRoomId is not null && c.Room.RoomTypeId != c.Plan.RoomTypeId))
                res.AssignRoom(c.Room!.Id, null); // another type was booked: the old room no longer fits
            foreach (var room in removed.Where(r => r.AssignedRoomId is not null)) res.AssignRoom(room.Id, null);
            if (datesChanged && keepRooms) await assignedRooms.EnsureFreeAsync(res, d.Arrival, d.Departure, ct);
            else if (datesChanged) await assignedRooms.UnassignTakenAsync(res, d.Arrival, d.Departure, ct);
        }

        var overbooked = false;
        if (takesMore)
        {
            var needed = plans.GroupBy(p => p.RoomTypeId).ToDictionary(g => g.Key, g => g.Count());
            var sell = await booking.SellContextAsync(res.GroupId, d.ChannelId, ct);
            overbooked = await booking.LockAndCheckAsync(propertyId, d.Arrival, d.Departure, needed, sell,
                new AvailabilityExclusions(ReservationId: res.Id), d.OverbookReason, ct);
        }
    
        if (datesChanged) res.ChangeDates(d.Arrival, d.Departure, businessDate);
        foreach (var room in removed) res.CancelRoom(room.Id, now);
        var roomFor = new Dictionary<RoomPlan, D.ReservationRoom>(ReferenceEqualityComparer.Instance);
        foreach (var c in changes.Where(c => c.Room is not null)) roomFor[c.Plan] = c.Room!;
        foreach (var (plan, quote) in priced)
        {
            var room = plan.Id is { } id ? active[id] : res.AddRoom(plan.RoomTypeId, plan.RatePlanId, plan.Adults, plan.Children);
            var keep = room.SameConfiguration(plan.RoomTypeId, plan.RatePlanId, plan.Adults, plan.Children);
            room.Configure(plan.RoomTypeId, plan.RatePlanId, plan.Adults, plan.Children);
            booking.Snapshot(room, quote, keepStored: keep, d.PriceOverrideReason, plan.ManualPrices.Keys.ToHashSet());
            roomFor[plan] = room;
        }
        foreach (var (plan, room) in roomFor) room.SetGuests(plan.GuestIds.Count > 0 ? plan.GuestIds : [d.BookerGuestId]);
    
        var (source, segment, geo) = await booking.DefaultsAsync(d.CompanyId, res.GroupId, nationality, d.SourceOfBusinessId, d.BusinessSegmentId,
            d.GeographicalSegmentId, ct);
        res.SetDetails(d.BookerGuestId, d.CompanyId, source, d.ChannelId, segment, geo, d.Eta, d.SpecialRequests, d.Guarantee.Map<D.GuaranteeType>(),
            d.ExternalReference);
        if (overbooked) res.SetOverbookReason(d.OverbookReason);
        if (restrictionOverridden) res.SetRestrictionOverrideReason(d.RestrictionOverrideReason);
        BookingService.CheckExpectedTotal(d.ExpectedTotal, res.Total);
    
        if (structural)
        {
            var types = oldTypes.Union(res.ActiveRooms.Select(r => r.RoomTypeId));
            foreach (var t in types)
            {
                InventoryChanges.Record(db, propertyId, t, oldArrival, oldDeparture, "Reservation modified", now);
                if (datesChanged) InventoryChanges.Record(db, propertyId, t, d.Arrival, d.Departure, "Reservation modified", now);
            }
            ReservationAudit.Note(db, currentUser, booking.Now, res.Id, d.Reason!.Trim());
        }
    }
}

// ---------- Status transitions ----------

public sealed record ConfirmReservationCommand(Guid Id, string? Reason) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Update;
}

public sealed record CancelReservationCommand(Guid Id, string Reason) : IRequest<CancellationQuoteResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Cancel;
}

public sealed record MarkNoShowCommand(Guid Id, string Reason) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.NoShow;
}

public sealed record ReinstateReservationCommand(Guid Id, string Reason) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Update;
}

internal sealed class ReasonValidators :
    AbstractValidator<CancelReservationCommand>
{
    public ReasonValidators()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReservationValidation.MaxReasonLength);
    }
}

internal sealed class MarkNoShowCommandValidator : AbstractValidator<MarkNoShowCommand>
{
    public MarkNoShowCommandValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReservationValidation.MaxReasonLength);
}

internal sealed class ReinstateReservationCommandValidator : AbstractValidator<ReinstateReservationCommand>
{
    public ReinstateReservationCommandValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReservationValidation.MaxReasonLength);
}

internal sealed class ConfirmReservationCommandValidator : AbstractValidator<ConfirmReservationCommand>
{
    public ConfirmReservationCommandValidator() => RuleFor(x => x.Reason).MaximumLength(ReservationValidation.MaxReasonLength);
}

internal sealed class ReservationStatusHandlers(
    IPmsDbContext db, BookingService booking, ITransactionRunner tx, IBusinessDateProvider businessDates, ICurrentUser currentUser,
    WaitlistMatcher waitlist, Billing.IReservationBilling billing, FrontDesk.AssignedRooms assignedRooms)
    : IRequestHandler<ConfirmReservationCommand, Unit>, IRequestHandler<CancelReservationCommand, CancellationQuoteResponse>,
      IRequestHandler<MarkNoShowCommand, Unit>, IRequestHandler<ReinstateReservationCommand, Unit>
{
    public async Task<Unit> Handle(ConfirmReservationCommand request, CancellationToken cancellationToken)
    {
        var res = await ReservationLoader.LoadAsync(db, request.Id, cancellationToken);
        res.Confirm(string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }

    public async Task<CancellationQuoteResponse> Handle(CancelReservationCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var (res, rooms, wasConfirmed, now, penalty) = await tx.RunAsync(async ct =>
        {
            var res = await ReservationLoader.LoadAsync(db, request.Id, ct);
            var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
            var now = booking.Now;
            var rooms = res.ActiveRooms.ToList();
            var wasConfirmed = res.Status == D.ReservationStatus.Confirmed;
            var penalty = res.Cancel(request.Reason, now, businessDate);
            foreach (var t in rooms.Select(r => r.RoomTypeId).Distinct())
                InventoryChanges.Record(db, propertyId, t, res.Arrival, res.Departure, "Reservation cancelled", now);
            // Phase 5, approved default 9: the penalty is posted to the folio and the held deposit applied, in the same transaction.
            if (wasConfirmed && penalty.Amount > 0m)
                await billing.PostPenaltiesAsync(res, rooms.ToDictionary(r => r.Id, r => r.CancellationPenaltyAt(now).Amount), noShow: false, ct);
            await db.SaveChangesAsync(ct);
            return (res, rooms, wasConfirmed, now, penalty);
        }, cancellationToken);
        await waitlist.MatchAsync(propertyId, cancellationToken);

        var types = await RoomTypeCodes(rooms.Select(r => r.RoomTypeId), cancellationToken);
        return new CancellationQuoteResponse(ReservationStatus.Cancelled, penalty.Amount, res.CurrencyCode, penalty.Amount == 0, false, null,
            rooms.Select(r => new RoomPenaltyDto(r.Id, r.LineNumber, types.GetValueOrDefault(r.RoomTypeId, "?"),
                wasConfirmed ? r.CancellationPenaltyAt(now).Amount : 0m, r.FreeCancellationUntilUtc)).ToList());
    }

    public async Task<Unit> Handle(MarkNoShowCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        await tx.RunAsync(async ct =>
        {
            var res = await ReservationLoader.LoadAsync(db, request.Id, ct);
            res.MarkNoShow(request.Reason, await businessDates.GetBusinessDateAsync(propertyId, ct));
            foreach (var t in res.ActiveRooms.Select(r => r.RoomTypeId).Distinct())
                InventoryChanges.Record(db, propertyId, t, res.Arrival, res.Departure, "No-show", booking.Now);
            if (res.PenaltyAmount is > 0m)
                await billing.PostPenaltiesAsync(res, res.ActiveRooms.ToDictionary(r => r.Id, r => r.NoShowPenalty ?? 0m), noShow: true, ct);
            await db.SaveChangesAsync(ct);
            return 0;
        }, cancellationToken);
        await waitlist.MatchAsync(propertyId, cancellationToken);
        return Unit.Value;
    }

    public async Task<Unit> Handle(ReinstateReservationCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        return await tx.RunAsync(async ct =>
        {
            var res = await ReservationLoader.LoadAsync(db, request.Id, ct);
            var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
            if (res.Status != D.ReservationStatus.Cancelled) throw new D.InvalidStatusTransitionException(res.Status, D.ReservationStatus.Confirmed);
            if (res.Arrival < businessDate) throw new DomainException("A cancelled booking can be reinstated only up to its arrival date.");
            var needed = res.ActiveRooms.GroupBy(r => r.RoomTypeId).ToDictionary(g => g.Key, g => g.Count());
            var sell = await booking.SellContextAsync(res.GroupId, res.ChannelId, ct);
            await booking.LockAndCheckAsync(propertyId, res.Arrival, res.Departure, needed, sell, new AvailabilityExclusions(ReservationId: res.Id), null, ct);
            res.Reinstate(request.Reason, businessDate);
            await assignedRooms.UnassignTakenAsync(res, res.Arrival, res.Departure, ct);
            foreach (var t in needed.Keys) InventoryChanges.Record(db, propertyId, t, res.Arrival, res.Departure, "Reservation reinstated", booking.Now);
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, cancellationToken);
    }

    private Task<Dictionary<Guid, string>> RoomTypeCodes(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.RoomTypes.Where(t => list.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
    }
}

/// <summary>Penalty preview for cancelling now (no change is made).</summary>
public sealed record GetCancellationQuoteQuery(Guid Id) : IRequest<CancellationQuoteResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class GetCancellationQuoteQueryHandler(IPmsDbContext db, IDateTimeProvider clock, IBusinessDateProvider businessDates, ICurrentUser currentUser)
    : IRequestHandler<GetCancellationQuoteQuery, CancellationQuoteResponse>
{
    public async Task<CancellationQuoteResponse> Handle(GetCancellationQuoteQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var res = await ReservationLoader.LoadAsync(db, request.Id, cancellationToken, tracking: false);
        var now = clock.UtcNow;
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var rooms = res.ActiveRooms.ToList();
        var typeIds = rooms.Select(r => r.RoomTypeId).Distinct().ToList();
        var codes = await db.RoomTypes.Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, cancellationToken);

        string? why = null;
        if (!D.ReservationStatusRules.CanMove(res.Status, D.ReservationStatus.Cancelled)) why = $"A {res.Status} reservation cannot be cancelled.";
        else if (res.Status == D.ReservationStatus.Confirmed && businessDate > res.Arrival) why = "The arrival date has passed. Mark it as a no-show instead.";

        var confirmed = res.Status == D.ReservationStatus.Confirmed;
        var lines = rooms.Select(r => new RoomPenaltyDto(r.Id, r.LineNumber, codes.GetValueOrDefault(r.RoomTypeId, "?"),
            confirmed ? r.CancellationPenaltyAt(now).Amount : 0m, r.FreeCancellationUntilUtc)).ToList();
        var total = lines.Sum(l => l.Penalty);
        return new CancellationQuoteResponse(res.Status.Map<ReservationStatus>(), total, res.CurrencyCode, total == 0, why is null, why, lines);
    }
}

internal static class ReservationLoader
{
    public static async Task<D.Reservation> LoadAsync(IPmsDbContext db, Guid id, CancellationToken ct, bool tracking = true)
    {
        var q = db.Reservations.Include(r => r.Rooms).ThenInclude(r => r.Nights).Include(r => r.Rooms).ThenInclude(r => r.Guests)
            .Include(r => r.History).AsQueryable();
        if (!tracking) q = q.AsNoTracking();
        return await q.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Reservation", id);
    }
}

/// <summary>Writes a free-text reason for a modification into the audit log (the change itself is audited by the interceptor).</summary>
internal static class ReservationAudit
{
    public static void Note(IPmsDbContext db, ICurrentUser user, DateTime now, Guid reservationId, string reason) =>
        db.AuditLogs.Add(new Domain.Auditing.AuditLog(nameof(D.Reservation), reservationId.ToString(), AuditAction.Update, null,
            System.Text.Json.JsonSerializer.Serialize(new { ModifyReason = reason }), user.ActorId, user.ActorType, user.PropertyId, now,
            user.CorrelationId, user.IpAddress));
}
