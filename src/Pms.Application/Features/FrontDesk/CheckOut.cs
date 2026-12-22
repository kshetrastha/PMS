using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using B = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

/// <summary>
/// Check-out (doc 1(b)): post any missed night, settle each window (payment, pre-authorisation capture or city ledger), require zero on every
/// window, invoice what is not yet invoiced, close the folios, set the rooms dirty. One transaction; card captures and charges made before a
/// later failure are refunded (compensation).
/// </summary>
internal sealed class CheckOutService(
    IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, IBusinessDateProvider businessDates, IPermissionService permissions,
    FolioService folios, InvoiceSelection selection, IPaymentGateway gateway, IRoomChargePoster roomCharges, IRoomStatusHook roomHook, StayFees fees,
    IRequestHandler<IssueInvoiceCommand, IssueInvoiceResponse> issueInvoice)
{
    private sealed record WindowState(B.Folio Folio, B.FolioWindow Window, decimal Balance, int Uninvoiced, PaymentAuthorization? Auth, string PayeeName);

    private async Task<List<WindowState>> WindowsAsync(R.Reservation res, CancellationToken ct)
    {
        var list = await db.Folios.Include(f => f.Windows).Where(f => f.ReservationId == res.Id).OrderBy(f => f.Number).ToListAsync(ct);
        var now = clock.UtcNow;
        var auths = await db.PaymentAuthorizations.Where(a => a.ReservationId == res.Id && a.Status == AuthorizationStatus.Authorized).ToListAsync(ct);
        var guestIds = list.SelectMany(f => f.Windows).Where(w => w.PayeeGuestId != null).Select(w => w.PayeeGuestId!.Value).ToList();
        var companyIds = list.SelectMany(f => f.Windows).Where(w => w.PayeeCompanyId != null).Select(w => w.PayeeCompanyId!.Value).ToList();
        var guests = await db.Guests.Where(g => guestIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => (g.FirstName + " " + g.LastName).Trim(), ct);
        var companies = await db.CompanyProfiles.Where(c => companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var result = new List<WindowState>();
        foreach (var f in list)
            foreach (var w in f.Windows.OrderBy(w => w.Number))
            {
                var sel = await selection.ForWindowAsync(w.Id, ct);
                result.Add(new WindowState(f, w, sel.Balance, sel.Charges.Count,
                    auths.FirstOrDefault(a => a.FolioId == f.Id && a.WindowNumber == w.Number && a.IsLive(now)),
                    w.PayeeGuestId is { } g ? guests.GetValueOrDefault(g, "?") : w.PayeeCompanyId is { } c ? companies.GetValueOrDefault(c, "?") : "?"));
            }
        return result;
    }

    private async Task<string?> ExpressBlockedAsync(IReadOnlyList<WindowState> windows, CancellationToken ct)
    {
        var cityLedger = await permissions.HasPermissionAsync(Permissions.Billing.CityLedger, ct);
        var blocked = windows.Where(w => w.Balance > 0m && !(w.Auth is { } a && a.Amount >= w.Balance)
                                         && !(w.Window.PayeeType == B.PayeeType.Company && cityLedger)).ToList();
        if (windows.Any(w => w.Balance < 0m)) return "A window is in credit: refund it at the desk.";
        return blocked.Count == 0 ? null
            : $"Folio {string.Join(", ", blocked.Select(b => $"{b.Folio.Number} window {b.Window.Number}"))} has a balance with no pre-authorisation or city ledger account to cover it.";
    }

    private async Task<Contracts.Housekeeping.FeeSuggestionDto?> LateFeeAsync(R.Reservation res, CancellationToken ct)
    {
        if (res.Status != R.ReservationStatus.CheckedIn) return null;
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == res.PropertyId, ct);
        return StayFees.Dto(await fees.LateCheckOutAsync(property, res, null, ct), res.CurrencyCode);
    }

    public async Task<CheckOutSummary> SummaryAsync(R.Reservation res, CancellationToken ct)
    {
        var businessDate = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var windows = await WindowsAsync(res, ct);
        var roomIds = res.ActiveRooms.Where(l => l.AssignedRoomId != null).Select(l => l.AssignedRoomId!.Value).ToList();
        var rooms = await db.Rooms.Where(r => roomIds.Contains(r.Id)).Select(r => r.RoomNumber).ToListAsync(ct);
        var guest = await db.Guests.Where(g => g.Id == res.BookerGuestId).Select(g => (g.FirstName + " " + g.LastName).Trim()).SingleAsync(ct);
        var blocked = res.Status != R.ReservationStatus.CheckedIn ? $"A {res.Status} reservation cannot be checked out." : await ExpressBlockedAsync(windows, ct);
        var lateFee = await LateFeeAsync(res, ct);
        var target = lateFee is { Amount: > 0m } && await fees.PreviewAsync(res, B.SystemCodeKeys.LateCheckOutFee, lateFee.Amount, ct) is { } p
            ? new StayFeeTarget(p.FolioId, p.WindowNumber, p.Total, p.TaxFactor, p.TaxFixed)
            : null;
        return new CheckOutSummary(res.Id, res.ConfirmationNumber, res.Status.Map<ReservationStatus>(), guest, rooms.Count == 0 ? null : string.Join(", ", rooms),
            res.Arrival, res.Departure, businessDate, res.Departure > businessDate, res.CurrencyCode, windows.Sum(w => w.Balance),
            windows.Select(w => new CheckOutWindowDto(w.Folio.Id, w.Folio.Number, w.Window.Number, w.Window.PayeeType.Map<PayeeType>(), w.PayeeName,
                w.Window.IsOpen, w.Balance, w.Uninvoiced, w.Auth?.Id, w.Auth?.Amount,
                w.Auth is { } a ? $"{a.CardBrand} •••• {a.CardLast4}" : null)).ToList(),
            blocked is null, blocked, lateFee, res.ActiveRooms.Select(l => l.LateCheckOutUntil).Max(), target);
    }

    private async Task<decimal> OwedAsync(IEnumerable<WindowState> windows, CancellationToken ct)
    {
        var sum = 0m;
        foreach (var w in windows) sum += Math.Max(0m, await folios.WindowBalanceAsync(w.Window.Id, ct));
        return sum;
    }

    private async Task<bool> AnyCreditAsync(IEnumerable<WindowState> windows, CancellationToken ct)
    {
        foreach (var w in windows)
            if (await folios.WindowBalanceAsync(w.Window.Id, ct) < 0m) return true;
        return false;
    }

    public async Task<CheckOutResponse> CheckOutAsync(R.Reservation res, CheckOutRequest request, bool express, CancellationToken ct)
    {
        var gatewayRefs = new List<(string Reference, decimal Amount)>();
        try
        {
            return await RunAsync(res, request, express, gatewayRefs, ct);
        }
        catch
        {
            // Compensation: money taken from cards in this attempt goes back; the ledger rows roll back with the transaction.
            foreach (var (reference, amount) in gatewayRefs)
                await gateway.RefundAsync(reference, amount, res.CurrencyCode, CancellationToken.None);
            throw;
        }
    }

    private async Task<CheckOutResponse> RunAsync(R.Reservation res, CheckOutRequest request, bool express, List<(string Reference, decimal Amount)> gatewayRefs, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(res.Id, ct);
        if (res.Status != R.ReservationStatus.CheckedIn) throw new R.InvalidStatusTransitionException(res.Status, R.ReservationStatus.CheckedOut);
        var businessDate = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var early = res.Departure > businessDate;
        if (early && string.IsNullOrWhiteSpace(request.EarlyDepartureReason))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(CheckOutRequest.EarlyDepartureReason),
                $"The departure date is {res.Departure:yyyy-MM-dd}: give the reason for leaving early.")]);
        var now = clock.UtcNow;

        // 1. Nights the nightly run missed (never tonight's: the stay ends today).
        await roomCharges.PostMissingNightsAsync(res.Id, res.Departure < businessDate ? res.Departure : businessDate, ct);
        await db.SaveChangesAsync(ct);

        // 1b. A late check-out fee (approved default 9), before settlement so it is paid with the rest.
        var property = await db.Properties.SingleAsync(p => p.Id == res.PropertyId, ct);
        var lateSuggestion = await fees.LateCheckOutAsync(property, res, null, ct);
        var lateFee = lateSuggestion is null && request.Fee is null ? 0m
            : await fees.DecideAsync(lateSuggestion, request.Fee, request.FeeWaiverReason, nameof(CheckOutRequest.Fee), nameof(CheckOutRequest.FeeWaiverReason), ct);
        await fees.PostAsync(res, B.SystemCodeKeys.LateCheckOutFee, lateFee, "Late check-out", ct);
        await db.SaveChangesAsync(ct);

        var windows = await WindowsAsync(res, ct);
        await folios.Locks.LockWindowsAsync(windows.Select(w => w.Window.Id), ct);
        var ctx = await folios.ContextAsync(ct);
        decimal captured = 0m, released = 0m;

        WindowState Find(Guid folioId, int number) =>
            windows.SingleOrDefault(w => w.Folio.Id == folioId && w.Window.Number == number)
            ?? throw new DomainException($"Window {number} of that folio is not part of this stay.");

        async Task PostAsync(WindowState w, B.PaymentMethod method, decimal amount, B.PaymentDetails details, string? reference)
        {
            w.Window.EnsureOpen();
            var code = await folios.Codes.SystemAsync(B.SystemCodeKeys.Payment(method), ct);
            db.FolioEntries.Add(B.FolioEntry.Create(new B.EntrySpec
            {
                Folio = w.Folio, Window = w.Window, Code = code, Kind = B.EntryKind.Payment, Amount = amount, Reference = reference ?? res.ConfirmationNumber,
                Payment = details, Description = express ? "Express check-out" : null,
            }, ctx));
        }

        async Task CaptureAsync(WindowState w, decimal amount)
        {
            var auth = w.Auth ?? throw new DomainException($"Window {w.Window.Number} of folio {w.Folio.Number} has no active pre-authorisation.");
            if (amount > auth.Amount) throw new DomainException($"The pre-authorisation covers {auth.Amount:0.00}; take the rest another way.");
            var result = await gateway.CaptureAsync(auth.GatewayReference, amount, res.CurrencyCode, ct);
            if (!result.Approved) throw new PaymentDeclinedException(result.DeclineReason ?? "The capture was declined.");
            gatewayRefs.Add((result.Reference!, amount));
            auth.Capture(amount, now);
            captured += amount;
            released += auth.Amount - amount;
            await PostAsync(w, B.PaymentMethod.Card, amount, new B.PaymentDetails(B.PaymentMethod.Card, result.Reference, null, auth.CardBrand, auth.CardLast4),
                "Pre-authorisation capture");
        }

        var cityLedgerAllowed = await permissions.HasPermissionAsync(Permissions.Billing.CityLedger, ct);
        async Task CityLedgerAsync(WindowState w, decimal amount)
        {
            if (!cityLedgerAllowed) throw new ForbiddenAccessException(Permissions.Billing.CityLedger);
            if (w.Window.PayeeType != B.PayeeType.Company)
                throw new DomainException($"City ledger needs a company or travel agent payee; window {w.Window.Number} of folio {w.Folio.Number} is paid by a guest.");
            if (amount > 0m) await PostAsync(w, B.PaymentMethod.CityLedger, amount, new B.PaymentDetails(B.PaymentMethod.CityLedger), "City ledger");
        }

        // 2. Settlement.
        if (express)
        {
            foreach (var w in windows.Where(w => w.Balance > 0m))
            {
                if (w.Auth is { } a && a.Amount >= w.Balance) await CaptureAsync(w, w.Balance);
                else if (w.Window.PayeeType == B.PayeeType.Company && cityLedgerAllowed) await CityLedgerAsync(w, w.Balance);
                else throw new PreCheckFailedException(409, FrontDeskErrorCodes.BalanceDue, await ExpressBlockedAsync(windows, ct) ?? "A balance is due.",
                    new Dictionary<string, string[]> { [FrontDeskErrorCodes.BalanceDue] = [$"Folio {w.Folio.Number} window {w.Window.Number}: {w.Balance:0.00} {res.CurrencyCode} due."] });
            }
        }
        else
        {
            foreach (var s in request.Settlements)
            {
                var w = Find(s.FolioId, s.WindowNumber);
                var method = s.Method.Map<B.PaymentMethod>();
                if (s.UsePreAuthorization) await CaptureAsync(w, s.Amount);
                else if (method == B.PaymentMethod.CityLedger) await CityLedgerAsync(w, s.Amount);
                else
                {
                    var details = await BillingPayments.ChargeAsync(gateway, method, s.Amount, res.CurrencyCode, s.CardToken, s.Reference ?? res.ConfirmationNumber, ct);
                    if (details.GatewayReference is { } gref) gatewayRefs.Add((gref, s.Amount));
                    await PostAsync(w, method, s.Amount, details, s.Reference);
                }
            }
            foreach (var c in request.CityLedger)
            {
                var w = Find(c.FolioId, c.WindowNumber);
                await db.SaveChangesAsync(ct);
                await CityLedgerAsync(w, await folios.WindowBalanceAsync(w.Window.Id, ct));
            }
        }
        await db.SaveChangesAsync(ct);

        // 3. Zero on every window.
        var due = new List<string>();
        foreach (var w in windows)
        {
            var balance = await folios.WindowBalanceAsync(w.Window.Id, ct);
            if (balance != 0m) due.Add($"Folio {w.Folio.Number} window {w.Window.Number} ({w.PayeeName}): {balance:0.00} {res.CurrencyCode} {(balance > 0 ? "due" : "in credit")}.");
        }
        var owed = windows.Count == 0 ? 0m : await OwedAsync(windows, ct);
        // Credits are refunded, never overridden; so an override only covers windows that owe.
        var overriding = due.Count > 0 && !express && !string.IsNullOrWhiteSpace(request.BalanceOverrideReason) && !await AnyCreditAsync(windows, ct);
        if (overriding && !await permissions.HasPermissionAsync(Permissions.FrontDesk.Override, ct))
            throw new ForbiddenAccessException(Permissions.FrontDesk.Override);
        if (due.Count > 0 && !overriding)
            throw new PreCheckFailedException(409, FrontDeskErrorCodes.BalanceDue, "Every window must be at zero before check-out. " + string.Join(" ", due),
                new Dictionary<string, string[]> { [FrontDeskErrorCodes.BalanceDue] = due.ToArray() });

        // 4. Invoices for whatever is not yet invoiced, then close windows and folios, and let unused holds go.
        var invoices = new List<IssueInvoiceResponse>();
        foreach (var w in windows)
        {
            // An overridden window stays open, uninvoiced, so the debt can still be paid; the night audit lists it.
            if (overriding && await folios.WindowBalanceAsync(w.Window.Id, ct) != 0m) continue;
            if ((await selection.ForWindowAsync(w.Window.Id, ct)).Charges.Count > 0)
                invoices.Add(await issueInvoice.Handle(new IssueInvoiceCommand(w.Folio.Id, w.Window.Number), ct));
            if (w.Window.IsOpen) w.Window.Close(0m, now);
        }
        foreach (var f in windows.Select(w => w.Folio).Distinct()) f.CloseIfAllWindowsClosed(now);
        foreach (var a in await db.PaymentAuthorizations.Where(a => a.ReservationId == res.Id && a.Status == AuthorizationStatus.Authorized).ToListAsync(ct))
        {
            await gateway.ReleaseAsync(a.GatewayReference, ct);
            released += a.Amount;
            a.Release(now);
        }

        // 5. The stay ends.
        res.CheckOut(businessDate);
        foreach (var roomId in res.ActiveRooms.Where(l => l.AssignedRoomId != null).Select(l => l.AssignedRoomId!.Value).Distinct())
            await roomHook.OnCheckedOutAsync(roomId, ct);
        var record = new CheckOutRecord(res.PropertyId, res.Id, now, user.ActorId, express, early ? request.EarlyDepartureReason : null,
            invoices.Select(i => i.Number));
        record.SetFee(lateFee, lateFee < (lateSuggestion?.Amount ?? 0m) ? request.FeeWaiverReason : null);
        if (overriding) record.SetBalanceOverride(owed, request.BalanceOverrideReason!);
        db.CheckOutRecords.Add(record);
        await db.SaveChangesAsync(ct);
        return new CheckOutResponse(res.Id, invoices, windows.Select(w => w.Folio).Distinct().Where(f => f.Status == B.FolioStatus.Closed).Select(f => f.Id).ToList(), captured, released);
    }
}

// ---------- Endpoints ----------

public sealed record GetCheckOutSummaryQuery(Guid ReservationId) : IRequest<CheckOutSummary>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.CheckOut;
}

public sealed record CheckOutCommand(Guid ReservationId, CheckOutRequest Data) : IRequest<CheckOutResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.CheckOut;
}

public sealed record ExpressCheckOutCommand(Guid ReservationId, ExpressCheckOutRequest Data) : IRequest<CheckOutResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.CheckOut;
}

internal sealed class CheckOutCommandValidator : AbstractValidator<CheckOutCommand>
{
    public CheckOutCommandValidator()
    {
        RuleFor(x => x.Data.EarlyDepartureReason).MaximumLength(500).OverridePropertyName(nameof(CheckOutRequest.EarlyDepartureReason));
        RuleFor(x => x.Data.BalanceOverrideReason).MaximumLength(500).OverridePropertyName(nameof(CheckOutRequest.BalanceOverrideReason));
        RuleFor(x => x.Data.Settlements).Must(s => s.Count <= 20).OverridePropertyName(nameof(CheckOutRequest.Settlements));
        RuleForEach(x => x.Data.Settlements).ChildRules(s =>
        {
            s.RuleFor(x => x.Method).IsInEnum();
            s.RuleFor(x => x.Amount).GreaterThan(0m).LessThanOrEqualTo(10_000_000m);
            s.RuleFor(x => x.CardToken).NotEmpty().MaximumLength(128)
                .When(x => !x.UsePreAuthorization && x.Method is PaymentMethod.Card or PaymentMethod.OtaVirtualCard)
                .WithMessage("Card payments need a card token from the payment terminal.");
            s.RuleFor(x => x.Reference).MaximumLength(B.FolioEntry.MaxReferenceLength);
        }).OverridePropertyName(nameof(CheckOutRequest.Settlements));
    }
}

internal sealed class ExpressCheckOutCommandValidator : AbstractValidator<ExpressCheckOutCommand>
{
    public ExpressCheckOutCommandValidator() =>
        RuleFor(x => x.Data.EarlyDepartureReason).MaximumLength(500).OverridePropertyName(nameof(ExpressCheckOutRequest.EarlyDepartureReason));
}

internal sealed class CheckOutHandlers(IPmsDbContext db, CheckOutService service, ITransactionRunner tx)
    : IRequestHandler<GetCheckOutSummaryQuery, CheckOutSummary>, IRequestHandler<CheckOutCommand, CheckOutResponse>,
      IRequestHandler<ExpressCheckOutCommand, CheckOutResponse>
{
    public async Task<CheckOutSummary> Handle(GetCheckOutSummaryQuery request, CancellationToken cancellationToken) =>
        await service.SummaryAsync(await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken, tracking: false), cancellationToken);

    public Task<CheckOutResponse> Handle(CheckOutCommand request, CancellationToken cancellationToken) =>
        Run(request.ReservationId, request.Data, false, cancellationToken);

    public Task<CheckOutResponse> Handle(ExpressCheckOutCommand request, CancellationToken cancellationToken) =>
        Run(request.ReservationId, new CheckOutRequest { EarlyDepartureReason = request.Data.EarlyDepartureReason, Fee = request.Data.Fee, FeeWaiverReason = request.Data.FeeWaiverReason }, true, cancellationToken);

    private Task<CheckOutResponse> Run(Guid reservationId, CheckOutRequest data, bool express, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct => await service.CheckOutAsync(await ReservationLoader.LoadAsync(db, reservationId, ct), data, express, ct), cancellationToken);
}
