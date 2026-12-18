using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Properties;
using Pms.Contracts.Common;
using Pms.Contracts.Reporting;
using Pms.Contracts.Security;
using B = Pms.Domain.Billing;
using D = Pms.Domain.Reporting;
using K = Pms.Contracts.Reporting.ReportColumnKind;

namespace Pms.Application.Features.Reporting;

/// <summary>Shift totals from the user's own postings between open and close (plan section 6).</summary>
public sealed class ShiftCalculator(IPmsDbContext db, IDateTimeProvider clock)
{
    public async Task<ShiftTotals> TotalsAsync(D.CashierShift shift, CancellationToken ct)
    {
        var until = shift.ClosedAtUtc ?? clock.UtcNow;
        var entries = await db.FolioEntries.AsNoTracking()
            .Where(e => e.PostedBy == shift.UserId && e.PostedAtUtc >= shift.OpenedAtUtc && e.PostedAtUtc <= until
                        && (e.Kind == B.EntryKind.Payment || e.Kind == B.EntryKind.Refund) && e.PaymentMethod != null)
            .Select(e => new { e.Kind, Method = e.PaymentMethod!.Value, Amount = e.Kind == B.EntryKind.Payment ? e.Credit - e.Debit : e.Debit - e.Credit })
            .ToListAsync(ct);
        var deposits = await db.AdvanceDepositEntries.AsNoTracking()
            .Where(e => e.PostedBy == shift.UserId && e.PostedAtUtc >= shift.OpenedAtUtc && e.PostedAtUtc <= until && e.Method != null
                        && (e.Kind == B.DepositEntryKind.Received || e.Kind == B.DepositEntryKind.Refunded))
            .Select(e => new { e.Kind, Method = e.Method!.Value, e.Amount }).ToListAsync(ct);

        // Money in is positive, money out (refunds) negative, whatever the source.
        var moves = entries.Select(e => (e.Method, In: e.Kind == B.EntryKind.Payment ? e.Amount : -e.Amount))
            .Concat(deposits.Select(d => (d.Method, In: d.Kind == B.DepositEntryKind.Received ? Math.Abs(d.Amount) : -Math.Abs(d.Amount))))
            .ToList();
        var cashIn = moves.Where(m => m.Method == B.PaymentMethod.Cash && m.In > 0).Sum(m => m.In);
        var cashOut = -moves.Where(m => m.Method == B.PaymentMethod.Cash && m.In < 0).Sum(m => m.In);
        decimal Net(B.PaymentMethod method) => moves.Where(m => m.Method == method).Sum(m => m.In);
        return new ShiftTotals(cashIn, cashOut, Net(B.PaymentMethod.Card), Net(B.PaymentMethod.BankTransfer), Net(B.PaymentMethod.CityLedger),
            Net(B.PaymentMethod.OtaVirtualCard), moves.Count, D.ShiftRules.Expected(shift.OpeningFloat, cashIn, cashOut));
    }
}

internal static class ShiftMapping
{
    public static async Task<Dictionary<Guid, string>> NamesAsync(IPmsDbContext db, IEnumerable<D.CashierShift> shifts, CancellationToken ct) =>
        await AuditMapping.UserNamesAsync(db, shifts.SelectMany(s => new[] { s.UserId, s.HandedToUserId, s.SignedOffBy, s.AcknowledgedBy }), ct);

    public static ShiftDto Dto(D.CashierShift s, IReadOnlyDictionary<Guid, string> n) =>
        new(s.Id, s.UserId, n.GetValueOrDefault(s.UserId, "?"), s.Kind.Map<ShiftKind>(), s.Status.Map<ShiftStatus>(), s.BusinessDate, s.OpenedAtUtc, s.ClosedAtUtc,
            s.CurrencyCode, s.OpeningFloat, s.CountedCash, s.ExpectedCash, s.Variance, s.VarianceReason, s.HandoverNotes, s.HandedToUserId,
            s.HandedToUserId is { } h ? n.GetValueOrDefault(h) : null, s.NeedsSignOff, s.SignedOffBy is { } so ? n.GetValueOrDefault(so) : null, s.SignedOffAtUtc,
            s.AcknowledgedBy is { } a ? n.GetValueOrDefault(a) : null, s.AcknowledgedAtUtc);

    public static async Task<ShiftDetails> DetailsAsync(IPmsDbContext db, ShiftCalculator calc, D.CashierShift s, CancellationToken ct)
    {
        var notes = await (from x in db.CashierShiftNotes
                           join u in db.Users on x.UserId equals (Guid?)u.Id into uj
                           from u in uj.DefaultIfEmpty()
                           where x.ShiftId == s.Id
                           orderby x.AtUtc
                           select new ShiftNoteDto(x.Id, x.Note, u == null ? null : u.UserName, x.AtUtc)).ToListAsync(ct);
        return new ShiftDetails(Dto(s, await NamesAsync(db, [s], ct)), await calc.TotalsAsync(s, ct), notes);
    }
}

public static class ShiftErrorCodes
{
    public const string AlreadyOpen = "shift_already_open";
}

public sealed record GetCurrentShiftQuery : IRequest<CurrentShift>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.ShiftsOperate;
}

public sealed record OpenShiftCommand(OpenShiftRequest Data) : IRequest<ShiftDetails>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.ShiftsOperate;
}

internal sealed class OpenShiftCommandValidator : AbstractValidator<OpenShiftCommand>
{
    public OpenShiftCommandValidator() =>
        RuleFor(x => x.Data.OpeningFloat).InclusiveBetween(0m, 1_000_000m).OverridePropertyName(nameof(OpenShiftRequest.OpeningFloat));
}

public sealed record CloseShiftCommand(Guid ShiftId, CloseShiftRequest Data) : IRequest<ShiftDetails>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.ShiftsOperate;
}

internal sealed class CloseShiftCommandValidator : AbstractValidator<CloseShiftCommand>
{
    public CloseShiftCommandValidator()
    {
        RuleFor(x => x.Data.CountedCash).InclusiveBetween(0m, 10_000_000m).OverridePropertyName(nameof(CloseShiftRequest.CountedCash));
        RuleFor(x => x.Data.VarianceReason).MaximumLength(500).OverridePropertyName(nameof(CloseShiftRequest.VarianceReason));
        RuleFor(x => x.Data.HandoverNotes).MaximumLength(2000).OverridePropertyName(nameof(CloseShiftRequest.HandoverNotes));
    }
}

public sealed record SignOffShiftCommand(Guid ShiftId) : IRequest<ShiftDetails>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.Financial;
}

public sealed record AcknowledgeShiftCommand(Guid ShiftId) : IRequest<ShiftDetails>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.ShiftsOperate;
}

public sealed record AddShiftNoteCommand(Guid ShiftId, ShiftNoteRequest Data) : IRequest<ShiftDetails>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.ShiftsOperate;
}

internal sealed class AddShiftNoteCommandValidator : AbstractValidator<AddShiftNoteCommand>
{
    public AddShiftNoteCommandValidator() => RuleFor(x => x.Data.Note).NotEmpty().MaximumLength(2000).OverridePropertyName(nameof(ShiftNoteRequest.Note));
}

public sealed record GetShiftQuery(Guid ShiftId) : IRequest<ShiftDetails>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.ShiftsOperate;
}

/// <summary>Colleagues a shift can be handed to: active users with access to the property, except me.</summary>
public sealed record GetShiftColleaguesQuery : IRequest<IReadOnlyList<OptionDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.ShiftsOperate;
}

public sealed record GetShiftsQuery : PagedQuery, IRequest<PagedResponse<ShiftDto>>, IRequirePermission
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public ShiftStatus? Status { get; init; }
    public string RequiredPermission => Permissions.Reports.Financial;

    internal static readonly SortMap<D.CashierShift> Sort = new("openedAt",
        SortMap<D.CashierShift>.Key("openedAt", s => s.OpenedAtUtc),
        SortMap<D.CashierShift>.Key("variance", s => s.Variance),
        SortMap<D.CashierShift>.Key("status", s => s.Status));
}

internal sealed class ShiftHandlers(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates, IDateTimeProvider clock, ShiftCalculator calc,
    IPermissionService permissions) :
    IRequestHandler<GetCurrentShiftQuery, CurrentShift>,
    IRequestHandler<OpenShiftCommand, ShiftDetails>,
    IRequestHandler<CloseShiftCommand, ShiftDetails>,
    IRequestHandler<SignOffShiftCommand, ShiftDetails>,
    IRequestHandler<AcknowledgeShiftCommand, ShiftDetails>,
    IRequestHandler<AddShiftNoteCommand, ShiftDetails>,
    IRequestHandler<GetShiftQuery, ShiftDetails>,
    IRequestHandler<GetShiftColleaguesQuery, IReadOnlyList<OptionDto>>,
    IRequestHandler<GetShiftsQuery, PagedResponse<ShiftDto>>
{
    private Guid Me => user.UserId ?? throw ForbiddenAccessException.Because("Only users work shifts.");

    public async Task<CurrentShift> Handle(GetCurrentShiftQuery request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var open = await db.CashierShifts.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == Me && s.Status == D.ShiftStatus.Open, cancellationToken);
        var handed = await db.CashierShifts.AsNoTracking()
            .Where(s => s.HandedToUserId == Me && s.Status != D.ShiftStatus.Open && s.AcknowledgedBy == null)
            .OrderByDescending(s => s.ClosedAtUtc).Take(10).ToListAsync(cancellationToken);
        var names = await ShiftMapping.NamesAsync(db, handed, cancellationToken);
        var threshold = await db.Properties.Where(p => p.Id == id).Select(p => p.ShiftVarianceThreshold).SingleAsync(cancellationToken);
        return new CurrentShift(open is null ? null : await ShiftMapping.DetailsAsync(db, calc, open, cancellationToken),
            handed.Select(s => ShiftMapping.Dto(s, names)).ToList(), threshold);
    }

    public async Task<ShiftDetails> Handle(OpenShiftCommand request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        // One open shift per user (any property): checked here for this property, and by the unique index for all of them.
        if (await db.CashierShifts.AnyAsync(s => s.UserId == Me && s.Status == D.ShiftStatus.Open, cancellationToken))
            throw new ConflictException("You already have an open shift. Close it first.", ShiftErrorCodes.AlreadyOpen);
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == id, cancellationToken);
        var shift = new D.CashierShift(id, Me, request.Data.Kind.Map<D.ShiftKind>(), await businessDates.GetBusinessDateAsync(id, cancellationToken),
            request.Data.OpeningFloat, property.CurrencyCode, clock.UtcNow);
        db.CashierShifts.Add(shift);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("23505") == true)
        {
            throw new ConflictException("You already have an open shift. Close it first.", ShiftErrorCodes.AlreadyOpen);
        }
        return await ShiftMapping.DetailsAsync(db, calc, shift, cancellationToken);
    }

    public async Task<ShiftDetails> Handle(CloseShiftCommand request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var shift = await LoadAsync(request.ShiftId, cancellationToken);
        if (shift.UserId != Me) throw ForbiddenAccessException.Because("You can close only your own shift.");
        if (request.Data.HandToUserId is { } to)
        {
            if (to == Me) throw new Domain.Common.DomainException("Hand the shift to someone else.");
            var ok = await db.Users.AnyAsync(u => u.Id == to && u.IsActive
                && (u.HasAllProperties || db.UserPropertyAccess.Any(a => a.UserId == u.Id && a.PropertyId == id)), cancellationToken);
            if (!ok) throw new NotFoundException("User", to);
        }
        var threshold = await db.Properties.Where(p => p.Id == id).Select(p => p.ShiftVarianceThreshold).SingleAsync(cancellationToken);
        var now = clock.UtcNow;
        var expected = (await calc.TotalsAsync(shift, cancellationToken)).ExpectedCash;
        shift.Close(request.Data.CountedCash, expected, request.Data.VarianceReason, request.Data.HandoverNotes, request.Data.HandToUserId, threshold, now);
        await db.SaveChangesAsync(cancellationToken);
        return await ShiftMapping.DetailsAsync(db, calc, shift, cancellationToken);
    }

    public async Task<ShiftDetails> Handle(SignOffShiftCommand request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var shift = await LoadAsync(request.ShiftId, cancellationToken);
        shift.SignOff(Me, clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return await ShiftMapping.DetailsAsync(db, calc, shift, cancellationToken);
    }

    public async Task<ShiftDetails> Handle(AcknowledgeShiftCommand request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var shift = await LoadAsync(request.ShiftId, cancellationToken);
        shift.Acknowledge(Me, clock.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        return await ShiftMapping.DetailsAsync(db, calc, shift, cancellationToken);
    }

    public async Task<ShiftDetails> Handle(AddShiftNoteCommand request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var shift = await LoadAsync(request.ShiftId, cancellationToken);
        await RequireInvolvedAsync(shift, cancellationToken);
        db.CashierShiftNotes.Add(new D.CashierShiftNote(id, shift.Id, request.Data.Note, Me, clock.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        return await ShiftMapping.DetailsAsync(db, calc, shift, cancellationToken);
    }

    public async Task<ShiftDetails> Handle(GetShiftQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var shift = await LoadAsync(request.ShiftId, cancellationToken);
        await RequireInvolvedAsync(shift, cancellationToken);
        return await ShiftMapping.DetailsAsync(db, calc, shift, cancellationToken);
    }

    public async Task<IReadOnlyList<OptionDto>> Handle(GetShiftColleaguesQuery request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var me = Me;
        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.Id != me && (u.HasAllProperties || db.UserPropertyAccess.Any(a => a.UserId == u.Id && a.PropertyId == id)))
            .OrderBy(u => u.DisplayName).Select(u => new OptionDto(u.Id, u.DisplayName + " (" + u.UserName + ")")).Take(200).ToListAsync(cancellationToken);
    }

    public async Task<PagedResponse<ShiftDto>> Handle(GetShiftsQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var q = db.CashierShifts.AsNoTracking();
        if (request.From is { } f) q = q.Where(s => s.BusinessDate >= f);
        if (request.To is { } t) q = q.Where(s => s.BusinessDate <= t);
        if (request.Status is { } st) { var s2 = st.Map<D.ShiftStatus>(); q = q.Where(s => s.Status == s2); }
        var page = await GetShiftsQuery.Sort.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        var names = await ShiftMapping.NamesAsync(db, page.Items, cancellationToken);
        return page.Map(s => ShiftMapping.Dto(s, names));
    }

    private async Task<D.CashierShift> LoadAsync(Guid id, CancellationToken ct) =>
        await db.CashierShifts.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Shift", id);

    /// <summary>The shift's own user, the user it was handed to, or a supervisor (reports.financial).</summary>
    private async Task RequireInvolvedAsync(D.CashierShift shift, CancellationToken ct)
    {
        if (shift.UserId == Me || shift.HandedToUserId == Me) return;
        if (!await permissions.HasPermissionAsync(Permissions.Reports.Financial, ct)) throw new ForbiddenAccessException(Permissions.Reports.Financial);
    }
}

// ---------- Shift report (6g) ----------

internal sealed class ShiftsReport : ReportDefinition
{
    internal sealed record ShiftRow(DateTime Opened, DateTime? Closed, string User, D.ShiftKind Kind, decimal Float, decimal? Expected, decimal? Counted,
        decimal? Variance, string? Reason, D.ShiftStatus Status, string? SignedOffBy, string? HandedTo, DateOnly BusinessDate);

    private static readonly SortMap<ShiftRow> Sort = new("opened",
        SortMap<ShiftRow>.Key("opened", r => r.Opened),
        SortMap<ShiftRow>.Key("user", r => r.User).Then(r => r.Opened),
        SortMap<ShiftRow>.Key("variance", r => r.Variance));

    public override ReportInfo Info => Info_(ReportNames.Shifts, "Shift handovers", "Audit",
        "Cashier and front-desk shifts: float, expected and counted cash, variance and sign-off (6g).", Permissions.Reports.Financial,
        ReportFilters.DateRange | ReportFilters.Status, "Open", "Closed", "SignedOff");

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-6), businessDate);

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("businessDate", "Business date", K.Date), C("opened", "Opened", K.DateTime, true), C("closed", "Closed", K.DateTime), C("user", "User", K.Text, true),
        C("kind", "Kind"), C("float", "Float", K.Money), C("expected", "Expected cash", K.Money), C("counted", "Counted cash", K.Money),
        C("variance", "Variance", K.Money, true), C("reason", "Reason"), C("status", "Status"), C("signedOffBy", "Signed off by"), C("handedTo", "Handed to"),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from s in db.CashierShifts
                join u in db.Users on s.UserId equals u.Id
                join so in db.Users on s.SignedOffBy equals (Guid?)so.Id into soj
                from so in soj.DefaultIfEmpty()
                join h in db.Users on s.HandedToUserId equals (Guid?)h.Id into hj
                from h in hj.DefaultIfEmpty()
                where s.BusinessDate >= ctx.From && s.BusinessDate <= ctx.To
                select new { s, u.UserName, SignedOff = so == null ? null : so.UserName, Handed = h == null ? null : h.UserName };
        if (ctx.Status is { } st && Enum.TryParse<D.ShiftStatus>(st, true, out var status)) q = q.Where(x => x.s.Status == status);
        var rows = q.Select(x => new ShiftRow(x.s.OpenedAtUtc, x.s.ClosedAtUtc, x.UserName, x.s.Kind, x.s.OpeningFloat, x.s.ExpectedCash, x.s.CountedCash,
            x.s.Variance, x.s.VarianceReason, x.s.Status, x.SignedOff, x.Handed, x.s.BusinessDate));
        return PageAsync(rows, Sort, w, r => Row(Cell.Of(r.BusinessDate), Cell.Local(r.Opened, ctx.Zone), Cell.Local(r.Closed, ctx.Zone), r.User, r.Kind.ToString(),
            Cell.Of(r.Float), Cell.Of(r.Expected), Cell.Of(r.Counted), Cell.Of(r.Variance), r.Reason, r.Status.ToString(), r.SignedOffBy, r.HandedTo), ct);
    }
}
