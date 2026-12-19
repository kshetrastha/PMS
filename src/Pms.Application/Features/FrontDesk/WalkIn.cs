using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Guests;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using B = Pms.Domain.Billing;

namespace Pms.Application.Features.FrontDesk;

public sealed record WalkInCommand(WalkInRequest Data) : IRequest<WalkInResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.WalkIn;
}

internal sealed class WalkInCommandValidator : AbstractValidator<WalkInCommand>
{
    public WalkInCommandValidator()
    {
        RuleFor(x => x.Data.RoomTypeId).NotEmpty().OverridePropertyName(nameof(WalkInRequest.RoomTypeId));
        RuleFor(x => x.Data.RatePlanId).NotEmpty().OverridePropertyName(nameof(WalkInRequest.RatePlanId));
        RuleFor(x => x.Data.Nights).InclusiveBetween(1, 30).OverridePropertyName(nameof(WalkInRequest.Nights));
        RuleFor(x => x.Data.Adults).InclusiveBetween(1, 10).OverridePropertyName(nameof(WalkInRequest.Adults));
        RuleFor(x => x.Data.Children).InclusiveBetween(0, 10).OverridePropertyName(nameof(WalkInRequest.Children));
        RuleFor(x => x.Data).Must(d => (d.GuestId is null) != (d.NewGuest is null))
            .WithMessage("Pick an existing guest or enter a new one.").OverridePropertyName(nameof(WalkInRequest.GuestId));
        RuleFor(x => x.Data.NewGuest!.FirstName).NotEmpty().MaximumLength(100).When(x => x.Data.NewGuest is not null).OverridePropertyName("NewGuest.FirstName");
        RuleFor(x => x.Data.NewGuest!.LastName).NotEmpty().MaximumLength(100).When(x => x.Data.NewGuest is not null).OverridePropertyName("NewGuest.LastName");
        RuleFor(x => x.Data.Companions)
            .Must((cmd, c) => c.Count <= cmd.Data.Adults + cmd.Data.Children - 1)
            .WithMessage("There are more other guests than the adults and children of the stay.")
            .Must(c => c.Count < Domain.Reservations.ReservationRoom.MaxGuestsPerRoom)
            .WithMessage($"A room holds at most {Domain.Reservations.ReservationRoom.MaxGuestsPerRoom} guests.")
            .Must((cmd, c) => c.Where(g => g.GuestId is not null).Select(g => g.GuestId).Append(cmd.Data.GuestId).Where(id => id is not null)
                .GroupBy(id => id).All(g => g.Count() == 1))
            .WithMessage("The same guest is listed twice.")
            .OverridePropertyName(nameof(WalkInRequest.Companions));
        RuleForEach(x => x.Data.Companions).ChildRules(c =>
        {
            c.RuleFor(x => x.FirstName).NotEmpty().WithMessage("Enter the first name, or pick an existing guest.").MaximumLength(100).When(x => x.GuestId is null);
            c.RuleFor(x => x.LastName).NotEmpty().WithMessage("Enter the last name, or pick an existing guest.").MaximumLength(100).When(x => x.GuestId is null);
            c.RuleFor(x => x.NationalityCode).Length(2).When(x => !string.IsNullOrWhiteSpace(x.NationalityCode));
            c.RuleFor(x => x.Document!.Type).IsInEnum().When(x => x.Document is not null);
            c.RuleFor(x => x.Document!.IssuingCountryCode).NotEmpty().Length(2).When(x => x.Document is not null);
            c.RuleFor(x => x.Document!.Number).NotEmpty().MaximumLength(50).When(x => x.Document is not null);
        }).OverridePropertyName(nameof(WalkInRequest.Companions));
        RuleFor(x => x.Data.Documents).Must(d => d.Count <= 10).OverridePropertyName(nameof(WalkInRequest.Documents));
        RuleForEach(x => x.Data.Documents).ChildRules(d =>
        {
            d.RuleFor(x => x.Type).IsInEnum();
            d.RuleFor(x => x.IssuingCountryCode).NotEmpty().Length(2);
            d.RuleFor(x => x.Number).NotEmpty().MaximumLength(50);
        }).OverridePropertyName(nameof(WalkInRequest.Documents));
        RuleFor(x => x.Data.PaymentMethod).Must(m => m is null or PaymentMethod.Cash or PaymentMethod.Card or PaymentMethod.BankTransfer)
            .WithMessage("Take a cash, card or bank transfer payment.").OverridePropertyName(nameof(WalkInRequest.PaymentMethod));
        RuleFor(x => x.Data.PaymentAmount).NotNull().GreaterThan(0m).LessThanOrEqualTo(10_000_000m).When(x => x.Data.PaymentMethod is not null)
            .OverridePropertyName(nameof(WalkInRequest.PaymentAmount));
        RuleFor(x => x.Data.CardToken).NotEmpty().MaximumLength(128).When(x => x.Data.PaymentMethod == PaymentMethod.Card || x.Data.PreAuthorize)
            .WithMessage("Card payments and pre-authorisations need a card token from the payment terminal.").OverridePropertyName(nameof(WalkInRequest.CardToken));
        RuleFor(x => x.Data).Must(d => !(d.PreAuthorize && d.PaymentMethod is not null))
            .WithMessage("Take a payment or a pre-authorisation, not both.").OverridePropertyName(nameof(WalkInRequest.PreAuthorize));
        RuleFor(x => x.Data.Reference).MaximumLength(B.FolioEntry.MaxReferenceLength).OverridePropertyName(nameof(WalkInRequest.Reference));
    }
}

/// <summary>
/// A walk-in in one transaction (doc 1(e)): guest, booking for tonight, identity documents, room, payment or pre-authorisation, check-in.
/// Any failure rolls it all back; a card already charged is voided at the gateway.
/// </summary>
internal sealed class WalkInCommandHandler(
    IPmsDbContext db, ITransactionRunner tx, ISender sender, ICurrentUser user, IBusinessDateProvider businessDates, IConfirmationNumberGenerator numbers,
    ReservationCreator creator, RoomAssigner assigner, CheckInService checkIn, FolioService folios, IPaymentGateway gateway)
    : IRequestHandler<WalkInCommand, WalkInResponse>
{
    public async Task<WalkInResponse> Handle(WalkInCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = user.RequireProperty();
        string? charged = null;
        try
        {
            return await tx.RunAsync(async ct =>
            {
                var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);

                // 1. Guest.
                var guestId = d.GuestId ?? (await sender.Send(new SaveGuestCommand(null, new GuestRequest
                {
                    FirstName = d.NewGuest!.FirstName.Trim(), LastName = d.NewGuest.LastName.Trim(), Email = d.NewGuest.Email,
                    Phones = string.IsNullOrWhiteSpace(d.NewGuest.Phone) ? [] : [new PhoneDto(PhoneType.Mobile, d.NewGuest.Phone.Trim(), true)],
                    NoContactDetails = string.IsNullOrWhiteSpace(d.NewGuest.Email) && string.IsNullOrWhiteSpace(d.NewGuest.Phone),
                    NationalityCode = d.NewGuest.NationalityCode,
                }), ct)).Id;
                if (!await db.Guests.AnyAsync(g => g.Id == guestId && g.IsActive, ct)) throw new NotFoundException("Guest", guestId);

                // The other guests in the room, in the order given (adults first, so the ID rule asks the right people).
                var companionIds = new List<Guid>();
                foreach (var c in d.Companions)
                {
                    var id = c.GuestId ?? (await sender.Send(new SaveGuestCommand(null, new GuestRequest
                    {
                        FirstName = c.FirstName!.Trim(), LastName = c.LastName!.Trim(), NoContactDetails = true,
                        NationalityCode = string.IsNullOrWhiteSpace(c.NationalityCode) ? null : c.NationalityCode.Trim().ToUpperInvariant(),
                    }), ct)).Id;
                    if (c.GuestId is { } existing && !await db.Guests.AnyAsync(g => g.Id == existing && g.IsActive, ct))
                        throw new NotFoundException("Guest", existing);
                    if (id == guestId || companionIds.Contains(id))
                        throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(WalkInRequest.Companions), "The same guest is listed twice.")]);
                    companionIds.Add(id);
                }

                // 2. Booking for tonight.
                var source = await db.SourcesOfBusiness.Where(s => s.IsActive && (s.Code == "WALKIN" || s.Code == "WALK-IN" || s.Name == "Walk-in"))
                    .Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
                var res = await creator.CreateAsync(propertyId, await numbers.NextAsync(propertyId, ct), new CreateReservationRequest
                {
                    BookerGuestId = guestId, Arrival = businessDate, Departure = businessDate.AddDays(d.Nights),
                    Rooms = [new ReservationRoomRequest(null, d.RoomTypeId, d.RatePlanId, d.Adults, d.Children, [guestId, .. companionIds])],
                    SourceOfBusinessId = source, Status = ReservationStatus.Confirmed, ExpectedTotal = d.ExpectedTotal,
                    Guarantee = d.PreAuthorize ? GuaranteeType.CardOnFile : d.PaymentMethod is not null ? GuaranteeType.Deposit : GuaranteeType.None,
                    SpecialRequests = "Walk-in",
                }, ct);
                await db.SaveChangesAsync(ct);

                // 3. Identity documents.
                foreach (var doc in d.Documents)
                    await sender.Send(new SaveIdentityDocumentCommand(doc.GuestId ?? guestId, null, new IdentityDocumentRequest
                    {
                        Type = doc.Type, IssuingCountryCode = doc.IssuingCountryCode.Trim().ToUpperInvariant(), Number = doc.Number.Trim(),
                        ExpiryDate = doc.ExpiryDate,
                    }, null), ct);
                foreach (var (c, id) in d.Companions.Zip(companionIds))
                {
                    if (c.Document is not { } doc) continue;
                    await sender.Send(new SaveIdentityDocumentCommand(id, null, new IdentityDocumentRequest
                    {
                        Type = doc.Type, IssuingCountryCode = doc.IssuingCountryCode.Trim().ToUpperInvariant(), Number = doc.Number.Trim(),
                        ExpiryDate = doc.ExpiryDate,
                    }, null), ct);
                }

                // 4. Room.
                var line = res.ActiveRooms.Single();
                var roomId = d.RoomId ?? (await assigner.SuggestAsync(res, line, includeUpgrades: false, ct)).Ranked
                    .FirstOrDefault(s => s.Room.Ready && !s.Room.OutOfService)?.Room.RoomId
                    ?? throw new ConflictException("No clean room of this type is free; pick one by hand.", FrontDeskErrorCodes.RoomUnavailable);
                var assigned = await assigner.AssignAsync(res, line, roomId, null, force: false, ct);
                await db.SaveChangesAsync(ct);

                // 5. Payment, held as a deposit until check-in applies it.
                if (d.PaymentMethod is { } method)
                {
                    var m = method.Map<B.PaymentMethod>();
                    var details = await BillingPayments.ChargeAsync(gateway, m, d.PaymentAmount!.Value, res.CurrencyCode, d.CardToken,
                        d.Reference ?? res.ConfirmationNumber, ct);
                    charged = details.GatewayReference;
                    db.AdvanceDepositEntries.Add(B.AdvanceDepositEntry.Received(res.Id, d.PaymentAmount.Value, res.CurrencyCode, details, d.Reference,
                        await folios.ContextAsync(ct)));
                    await db.SaveChangesAsync(ct);
                }

                // 6. Check-in, with the documents on file for the stay's guests.
                var guestIds = line.Guests.Select(g => g.GuestId).ToList();
                var docs = await db.GuestIdentityDocuments.Where(x => guestIds.Contains(x.GuestId) && x.IsActive)
                    .Select(x => new { x.GuestId, x.Id, x.ExpiryDate }).ToListAsync(ct);
                var verified = docs.Where(x => x.ExpiryDate is null || x.ExpiryDate >= businessDate)
                    .Select(x => new VerifiedDocument(x.GuestId, x.Id)).ToList();
                var result = await checkIn.CheckInAsync(res, new CheckInRequest
                {
                    VerifiedDocuments = verified,
                    PreAuthorization = d.PreAuthorize ? new PreAuthorizationRequest(d.CardToken!, null) : null,
                }, walkIn: true, ct);
                return new WalkInResponse(res.Id, res.ConfirmationNumber, guestId, result.FolioIds, roomId, assigned.RoomNumber, res.Total.Amount,
                    res.CurrencyCode);
            }, cancellationToken);
        }
        catch when (charged is not null)
        {
            await gateway.VoidAsync(charged, CancellationToken.None);
            throw;
        }
    }
}
