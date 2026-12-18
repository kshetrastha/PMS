using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Domain.Taxes;
using D = Pms.Domain.Billing;

namespace Pms.Application.Features.Billing;

/// <summary>
/// The property's transaction code chart (Phase 5 plan, section 2). Seeded the first time a property needs it, and the codes the system posts
/// by itself (room, packages, taxes, payments...) are looked up by their system key. A tax added later gets its code on first use.
/// </summary>
public sealed class TransactionCodeCatalog(IPmsDbContext db, ITransactionRunner tx, IFolioLock locks, ICurrentUser currentUser)
{
    internal static readonly (string Code, string Name, D.TransactionCategory Category, D.EntrySide Side, ChargeCategory Tax, string? Key, string Gl, bool Manual)[] Chart =
    [
        ("1000", "Room charge", D.TransactionCategory.Room, D.EntrySide.Debit, ChargeCategory.Room, D.SystemCodeKeys.RoomCharge, "4000-ROOM", true),
        ("1010", "No-show charge", D.TransactionCategory.Room, D.EntrySide.Debit, ChargeCategory.Room, D.SystemCodeKeys.NoShowPenalty, "4010-NOSHOW", false),
        ("1020", "Cancellation fee", D.TransactionCategory.Room, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.CancellationPenalty, "4020-CXL", false),
        ("1030", "Late check-out fee", D.TransactionCategory.Room, D.EntrySide.Debit, ChargeCategory.Room, D.SystemCodeKeys.LateCheckOutFee, "4030-LATECO", false),
        ("1040", "Early check-in fee", D.TransactionCategory.Room, D.EntrySide.Debit, ChargeCategory.Room, D.SystemCodeKeys.EarlyCheckInFee, "4040-EARLYCI", false),
        ("2000", "Food and beverage", D.TransactionCategory.FoodAndBeverage, D.EntrySide.Debit, ChargeCategory.FoodAndBeverage, null, "4100-FB", true),
        ("2010", "Package food and beverage", D.TransactionCategory.FoodAndBeverage, D.EntrySide.Debit, ChargeCategory.FoodAndBeverage, D.SystemCodeKeys.PackageFoodAndBeverage, "4110-FBPKG", false),
        ("3000", "Minibar", D.TransactionCategory.Minibar, D.EntrySide.Debit, ChargeCategory.Minibar, null, "4200-MB", true),
        ("3010", "Package minibar", D.TransactionCategory.Minibar, D.EntrySide.Debit, ChargeCategory.Minibar, D.SystemCodeKeys.PackageMinibar, "4210-MBPKG", false),
        ("4000", "Merchandise", D.TransactionCategory.Merchandise, D.EntrySide.Debit, ChargeCategory.Other, null, "4300-MERCH", true),
        ("5000", "Miscellaneous", D.TransactionCategory.Misc, D.EntrySide.Debit, ChargeCategory.Other, null, "4400-MISC", true),
        ("5010", "Laundry", D.TransactionCategory.Misc, D.EntrySide.Debit, ChargeCategory.Other, null, "4410-LAUNDRY", true),
        ("5020", "Package other", D.TransactionCategory.Misc, D.EntrySide.Debit, ChargeCategory.Other, D.SystemCodeKeys.PackageOther, "4420-PKGOTH", false),
        ("5090", "Paid out", D.TransactionCategory.Misc, D.EntrySide.Debit, ChargeCategory.None, null, "1190-PAIDOUT", true),
        ("7000", "Service charge", D.TransactionCategory.ServiceCharge, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Tax("SERVICE_CHARGE"), "2100-SVC", false),
        ("7010", "Sales and service tax", D.TransactionCategory.Tax, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Tax("SST"), "2200-SST", false),
        ("7020", "Tourism tax", D.TransactionCategory.Tax, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Tax("TOURISM_TAX"), "2300-TTX", false),
        ("6000", "Allowance", D.TransactionCategory.Adjustment, D.EntrySide.Credit, ChargeCategory.None, D.SystemCodeKeys.Allowance, "4900-ALLOW", true),
        ("6090", "Balance transfer", D.TransactionCategory.Adjustment, D.EntrySide.Either, ChargeCategory.None, D.SystemCodeKeys.BalanceTransfer, "1200-GUESTLEDGER", false),
        ("8000", "Deposit applied", D.TransactionCategory.Deposit, D.EntrySide.Credit, ChargeCategory.None, D.SystemCodeKeys.DepositApplied, "2400-DEPOSITS", false),
        ("9000", "Cash", D.TransactionCategory.Payment, D.EntrySide.Credit, ChargeCategory.None, D.SystemCodeKeys.Payment(D.PaymentMethod.Cash), "1000-CASH", false),
        ("9010", "Card", D.TransactionCategory.Payment, D.EntrySide.Credit, ChargeCategory.None, D.SystemCodeKeys.Payment(D.PaymentMethod.Card), "1010-CARD", false),
        ("9020", "Bank transfer", D.TransactionCategory.Payment, D.EntrySide.Credit, ChargeCategory.None, D.SystemCodeKeys.Payment(D.PaymentMethod.BankTransfer), "1020-BANK", false),
        ("9030", "City ledger", D.TransactionCategory.Payment, D.EntrySide.Credit, ChargeCategory.None, D.SystemCodeKeys.Payment(D.PaymentMethod.CityLedger), "1100-AR", false),
        ("9040", "OTA virtual card", D.TransactionCategory.Payment, D.EntrySide.Credit, ChargeCategory.None, D.SystemCodeKeys.Payment(D.PaymentMethod.OtaVirtualCard), "1030-VCC", false),
        ("9100", "Refund cash", D.TransactionCategory.Refund, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Refund(D.PaymentMethod.Cash), "1000-CASH", false),
        ("9110", "Refund card", D.TransactionCategory.Refund, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Refund(D.PaymentMethod.Card), "1010-CARD", false),
        ("9120", "Refund bank transfer", D.TransactionCategory.Refund, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Refund(D.PaymentMethod.BankTransfer), "1020-BANK", false),
        ("9130", "Refund city ledger", D.TransactionCategory.Refund, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Refund(D.PaymentMethod.CityLedger), "1100-AR", false),
        ("9140", "Refund OTA virtual card", D.TransactionCategory.Refund, D.EntrySide.Debit, ChargeCategory.None, D.SystemCodeKeys.Refund(D.PaymentMethod.OtaVirtualCard), "1030-VCC", false),
    ];

    private readonly Dictionary<string, D.TransactionCode> _byKey = new(StringComparer.Ordinal);

    /// <summary>Seeds the chart for the selected property if it has no codes yet (once, under an advisory lock).</summary>
    public async Task EnsureChartAsync(Guid propertyId, CancellationToken ct)
    {
        if (await db.TransactionCodes.AnyAsync(c => c.PropertyId == propertyId, ct)) return;
        await tx.RunAsync(async c =>
        {
            await locks.LockKeyAsync("txcodes:" + propertyId, c);
            if (await db.TransactionCodes.AnyAsync(x => x.PropertyId == propertyId, c)) return 0;
            foreach (var r in Chart)
                db.TransactionCodes.Add(new D.TransactionCode(propertyId, r.Code, r.Name, r.Category, r.Side, r.Tax, r.Gl, r.Key, r.Manual));
            await db.SaveChangesAsync(c);
            return 0;
        }, ct);
    }

    /// <summary>The code with a system key (seeding the chart first if needed).</summary>
    public async Task<D.TransactionCode> SystemAsync(string key, CancellationToken ct)
    {
        if (_byKey.TryGetValue(key, out var cached)) return cached;
        var propertyId = currentUser.RequireProperty();
        await EnsureChartAsync(propertyId, ct);
        var code = await db.TransactionCodes.SingleOrDefaultAsync(c => c.SystemKey == key, ct)
                   ?? await AddLaterCodeAsync(propertyId, key, ct);
        if (!code.IsActive) code.SetActive(true);
        return _byKey[key] = code;
    }

    /// <summary>A system code added to the chart in a later phase (e.g. 1030/1040 in Phase 7) for a property seeded before it.</summary>
    private async Task<D.TransactionCode> AddLaterCodeAsync(Guid propertyId, string key, CancellationToken ct)
    {
        var r = Chart.SingleOrDefault(x => x.Key == key);
        if (r.Key is null) throw new InvalidOperationException($"System transaction code '{key}' is missing.");
        var code = db.TransactionCodes.Local.SingleOrDefault(c => c.SystemKey == key);
        if (code is not null) return code;
        if (await db.TransactionCodes.AnyAsync(c => c.Code == r.Code, ct))
            throw new InvalidOperationException($"Code {r.Code} is taken: system transaction code '{key}' cannot be added.");
        code = new D.TransactionCode(propertyId, r.Code, r.Name, r.Category, r.Side, r.Tax, r.Gl, r.Key, r.Manual);
        db.TransactionCodes.Add(code);
        return code;
    }

    /// <summary>The code for a Phase 2 tax definition, created on first use (7xxx) when a property adds a new tax.</summary>
    public async Task<D.TransactionCode> ForTaxAsync(string taxCode, string taxName, string? revenueAccount, CancellationToken ct)
    {
        var key = D.SystemCodeKeys.Tax(taxCode);
        if (_byKey.TryGetValue(key, out var cached)) return cached;
        var propertyId = currentUser.RequireProperty();
        await EnsureChartAsync(propertyId, ct);
        var code = await db.TransactionCodes.SingleOrDefaultAsync(c => c.SystemKey == key, ct)
                   ?? db.TransactionCodes.Local.SingleOrDefault(c => c.SystemKey == key);
        if (code is null)
        {
            var used = await db.TransactionCodes.Where(c => c.Code.StartsWith("7")).Select(c => c.Code).ToListAsync(ct);
            var next = Enumerable.Range(7030, 960).Select(n => n.ToString()).First(n => !used.Contains(n) && n.Length == 4);
            var category = taxCode.Contains("SERVICE", StringComparison.OrdinalIgnoreCase) || taxCode.Contains("SVC", StringComparison.OrdinalIgnoreCase)
                ? D.TransactionCategory.ServiceCharge : D.TransactionCategory.Tax;
            code = new D.TransactionCode(propertyId, next, taxName, category, D.EntrySide.Debit, ChargeCategory.None, revenueAccount, key, false);
            db.TransactionCodes.Add(code);
        }
        return _byKey[key] = code;
    }

    internal void Forget() => _byKey.Clear();
}

internal static class TransactionCodeMapping
{
    public static TaxCategory ToContract(this ChargeCategory c) => c switch
    {
        ChargeCategory.Room => TaxCategory.Room,
        ChargeCategory.FoodAndBeverage => TaxCategory.FoodAndBeverage,
        ChargeCategory.Minibar => TaxCategory.Minibar,
        ChargeCategory.Other => TaxCategory.Other,
        _ => TaxCategory.None,
    };

    public static ChargeCategory ToDomain(this TaxCategory c) => c switch
    {
        TaxCategory.Room => ChargeCategory.Room,
        TaxCategory.FoodAndBeverage => ChargeCategory.FoodAndBeverage,
        TaxCategory.Minibar => ChargeCategory.Minibar,
        TaxCategory.Other => ChargeCategory.Other,
        _ => ChargeCategory.None,
    };

    public static TransactionCodeDto ToDto(this D.TransactionCode c, IReadOnlyList<TaxDefinition> taxes, DateOnly date) => new(
        c.Id, c.Code, c.Name, c.Category.Map<TransactionCategory>(), c.Side.Map<EntrySide>(), c.TaxCategory.ToContract(), c.RevenueAccountCode,
        c.SystemKey, c.ManualPosting, c.PriceIncludesTax, c.IsActive,
        c.TaxCategory == ChargeCategory.None ? []
            : taxes.Where(t => t.AppliesTo.HasFlag(c.TaxCategory) && t.IsEffectiveOn(date)
                               && (t.Type == TaxType.Percentage || c.Category == D.TransactionCategory.Room))
                .OrderBy(t => t.CalculationOrder).Select(t => t.Code).ToList());
}

// ---------- List / get ----------

public sealed record GetTransactionCodesQuery : PagedQuery, IRequest<PagedResponse<TransactionCodeDto>>, IRequirePermission
{
    public TransactionCategory? Category { get; init; }
    public bool? ManualOnly { get; init; }
    public bool IncludeInactive { get; init; }
    public string RequiredPermission => Permissions.Billing.FolioRead;

    public static readonly SortMap<D.TransactionCode> Sorts = new("code",
        SortMap<D.TransactionCode>.Key("code", c => c.Code),
        SortMap<D.TransactionCode>.Key("name", c => c.Name),
        SortMap<D.TransactionCode>.Key("category", c => c.Category).Then(c => c.Code));
}

internal sealed class GetTransactionCodesQueryHandler(IPmsDbContext db, ICurrentUser currentUser, TransactionCodeCatalog catalog,
    IBusinessDateProvider businessDates) : IRequestHandler<GetTransactionCodesQuery, PagedResponse<TransactionCodeDto>>
{
    public async Task<PagedResponse<TransactionCodeDto>> Handle(GetTransactionCodesQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        await catalog.EnsureChartAsync(propertyId, cancellationToken);
        var q = db.TransactionCodes.AsNoTracking();
        if (!request.IncludeInactive) q = q.Where(c => c.IsActive);
        if (request.Category is { } cat) q = q.Where(c => c.Category == cat.Map<D.TransactionCategory>());
        if (request.ManualOnly == true) q = q.Where(c => c.ManualPosting);
        if (request.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(c => c.Code.ToLower().Contains(lower) || c.Name.ToLower().Contains(lower));
        }
        var page = await GetTransactionCodesQuery.Sorts.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        var taxes = await db.TaxDefinitions.AsNoTracking().Where(t => t.IsActive).ToListAsync(cancellationToken);
        var date = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        return page.Map(c => c.ToDto(taxes, date));
    }
}

public sealed record GetTransactionCodeQuery(Guid Id) : IRequest<TransactionCodeDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetTransactionCodeQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDates)
    : IRequestHandler<GetTransactionCodeQuery, TransactionCodeDto>
{
    public async Task<TransactionCodeDto> Handle(GetTransactionCodeQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var code = await db.TransactionCodes.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Transaction code", request.Id);
        var taxes = await db.TaxDefinitions.AsNoTracking().Where(t => t.IsActive).ToListAsync(cancellationToken);
        return code.ToDto(taxes, await businessDates.GetBusinessDateAsync(propertyId, cancellationToken));
    }
}

// ---------- Create / update / deactivate ----------

public sealed record SaveTransactionCodeCommand(Guid? Id, TransactionCodeRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.Setup;
}

internal sealed class SaveTransactionCodeCommandValidator : AbstractValidator<SaveTransactionCodeCommand>
{
    public SaveTransactionCodeCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).NotEmpty().MaximumLength(16).Matches("^[A-Za-z0-9_-]+$")
            .WithMessage("Use letters, digits, - or _ (at most 16).").OverridePropertyName(nameof(TransactionCodeRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(TransactionCodeRequest.Name));
        RuleFor(x => x.Data.Category).IsInEnum().OverridePropertyName(nameof(TransactionCodeRequest.Category));
        RuleFor(x => x.Data.Side).IsInEnum().OverridePropertyName(nameof(TransactionCodeRequest.Side));
        RuleFor(x => x.Data.TaxCategory).IsInEnum().OverridePropertyName(nameof(TransactionCodeRequest.TaxCategory));
        RuleFor(x => x.Data.RevenueAccountCode).MaximumLength(32).OverridePropertyName(nameof(TransactionCodeRequest.RevenueAccountCode));
        RuleFor(x => x).CustomAsync(async (x, ctx, ct) =>
        {
            var code = x.Data.Code?.Trim().ToUpperInvariant() ?? "";
            if (await db.TransactionCodes.AnyAsync(c => c.Code == code && c.Id != x.Id, ct))
                ctx.AddFailure(nameof(TransactionCodeRequest.Code), "Another transaction code already uses this code.");
        });
    }
}

internal sealed class SaveTransactionCodeCommandHandler(IPmsDbContext db, ICurrentUser currentUser, TransactionCodeCatalog catalog)
    : IRequestHandler<SaveTransactionCodeCommand, Guid>
{
    public async Task<Guid> Handle(SaveTransactionCodeCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        await catalog.EnsureChartAsync(propertyId, cancellationToken);
        var d = request.Data;
        D.TransactionCode code;
        if (request.Id is { } id)
        {
            code = await db.TransactionCodes.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("Transaction code", id);
            code.Update(d.Code, d.Name, d.Category.Map<D.TransactionCategory>(), d.Side.Map<D.EntrySide>(), d.TaxCategory.ToDomain(), d.RevenueAccountCode,
                d.ManualPosting, d.PriceIncludesTax);
        }
        else
        {
            code = new D.TransactionCode(propertyId, d.Code, d.Name, d.Category.Map<D.TransactionCategory>(), d.Side.Map<D.EntrySide>(),
                d.TaxCategory.ToDomain(), d.RevenueAccountCode, null, d.ManualPosting, d.PriceIncludesTax);
            if (code.Side == D.EntrySide.Either) throw new Domain.Common.DomainException("Only the system balance-transfer code posts both ways.");
            db.TransactionCodes.Add(code);
        }
        await db.SaveChangesAsync(cancellationToken);
        return code.Id;
    }
}

public sealed record SetTransactionCodeActiveCommand(Guid Id, bool Active) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.Setup;
}

internal sealed class SetTransactionCodeActiveCommandHandler(IPmsDbContext db) : IRequestHandler<SetTransactionCodeActiveCommand, Unit>
{
    public async Task<Unit> Handle(SetTransactionCodeActiveCommand request, CancellationToken cancellationToken)
    {
        var code = await db.TransactionCodes.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Transaction code", request.Id);
        code.SetActive(request.Active);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
