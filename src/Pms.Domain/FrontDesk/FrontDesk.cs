using Pms.Domain.Common;
using Pms.Domain.Guests;
using Pms.Domain.Properties;
using Pms.Domain.Reservations;

namespace Pms.Domain.FrontDesk;

/// <summary>Who checked a reservation in, when, which identity documents were checked and which pre-checks were overridden (doc 1(a)(d)).</summary>
public class CheckInRecord : BaseEntity, IPropertyScoped
{
    private CheckInRecord() { }

    public CheckInRecord(Guid propertyId, Guid reservationId, DateTime atUtc, Guid? by, string verifiedDocumentsJson, string? overridesJson, bool early,
        bool walkIn)
    {
        PropertyId = propertyId;
        ReservationId = reservationId;
        CheckedInAtUtc = atUtc;
        CheckedInBy = by;
        VerifiedDocumentsJson = verifiedDocumentsJson;
        OverridesJson = overridesJson;
        EarlyCheckIn = early;
        WalkIn = walkIn;
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public DateTime CheckedInAtUtc { get; private set; }
    public Guid? CheckedInBy { get; private set; }
    /// <summary>[{guestId, documentId}] — ids only, never document numbers.</summary>
    public string VerifiedDocumentsJson { get; private set; } = "[]";
    /// <summary>Pre-checks overridden with <c>force</c> and their reasons.</summary>
    public string? OverridesJson { get; private set; }
    public bool EarlyCheckIn { get; private set; }
    public bool WalkIn { get; private set; }
    /// <summary>Early check-in fee posted (Phase 7), and why a suggested fee was lowered or waived.</summary>
    public decimal? FeeAmount { get; private set; }
    public string? FeeWaiverReason { get; private set; }

    public void SetFee(decimal? amount, string? waiverReason)
    {
        FeeAmount = amount;
        FeeWaiverReason = Text.Clean(waiverReason);
    }
}

/// <summary>Who checked a reservation out, when, how, and which invoices it issued (doc 1(b)).</summary>
public class CheckOutRecord : BaseEntity, IPropertyScoped
{
    private CheckOutRecord() { }

    public CheckOutRecord(Guid propertyId, Guid reservationId, DateTime atUtc, Guid? by, bool express, string? earlyDepartureReason,
        IEnumerable<string> invoiceNumbers)
    {
        PropertyId = propertyId;
        ReservationId = reservationId;
        CheckedOutAtUtc = atUtc;
        CheckedOutBy = by;
        Express = express;
        EarlyDepartureReason = Text.Clean(earlyDepartureReason);
        InvoiceNumbers = string.Join(",", invoiceNumbers);
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public DateTime CheckedOutAtUtc { get; private set; }
    public Guid? CheckedOutBy { get; private set; }
    public bool Express { get; private set; }
    public string? EarlyDepartureReason { get; private set; }
    public string InvoiceNumbers { get; private set; } = "";
    /// <summary>Late check-out fee posted (Phase 7), and why a suggested fee was lowered or waived.</summary>
    public decimal? FeeAmount { get; private set; }
    public string? FeeWaiverReason { get; private set; }

    public void SetFee(decimal? amount, string? waiverReason)
    {
        FeeAmount = amount;
        FeeWaiverReason = Text.Clean(waiverReason);
    }

    /// <summary>Stay View: what the guest still owed when a manager let them leave, and why. The manager is <see cref="CheckedOutBy"/>.</summary>
    public decimal? OverriddenBalance { get; private set; }
    public string? BalanceOverrideReason { get; private set; }

    public void SetBalanceOverride(decimal balance, string reason)
    {
        OverriddenBalance = balance;
        BalanceOverrideReason = Text.Clean(reason) ?? throw new DomainException("A reason is required to check out with a balance.");
    }
}

public enum AuthorizationStatus { Authorized = 0, Captured = 1, Released = 2 }

/// <summary>
/// A card pre-authorisation held against a folio window (Phase 6, approved default 10). It moves no money, so it is not a ledger row:
/// its status changes are audited, and a capture posts an ordinary card payment entry to the folio.
/// </summary>
public class PaymentAuthorization : BaseEntity, IPropertyScoped
{
    public const int DefaultValidityDays = 30;

    private PaymentAuthorization() { }

    public PaymentAuthorization(Guid propertyId, Guid reservationId, Guid folioId, int windowNumber, string gatewayReference, string? cardBrand,
        string? cardLast4, decimal amount, string currencyCode, DateTime expiresAtUtc)
    {
        if (amount <= 0m) throw new DomainException("A pre-authorisation needs a positive amount.");
        PropertyId = propertyId;
        ReservationId = reservationId;
        FolioId = folioId;
        WindowNumber = windowNumber;
        GatewayReference = gatewayReference;
        CardBrand = cardBrand;
        CardLast4 = cardLast4;
        Amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        CurrencyCode = currencyCode;
        ExpiresAtUtc = expiresAtUtc;
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public Guid FolioId { get; private set; }
    public int WindowNumber { get; private set; }
    public string GatewayReference { get; private set; } = default!;
    public string? CardBrand { get; private set; }
    public string? CardLast4 { get; private set; }
    public decimal Amount { get; private set; }
    public decimal CapturedAmount { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public AuthorizationStatus Status { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    public bool IsLive(DateTime nowUtc) => Status == AuthorizationStatus.Authorized && ExpiresAtUtc > nowUtc;

    public void Capture(decimal amount, DateTime nowUtc)
    {
        if (!IsLive(nowUtc)) throw new DomainException("The pre-authorisation is no longer active.");
        if (amount <= 0m || amount > Amount) throw new DomainException($"A capture must be between 0.01 and the authorised {Amount:0.00}.");
        CapturedAmount = amount;
        Status = AuthorizationStatus.Captured;
        ClosedAtUtc = nowUtc;
    }

    public void Release(DateTime nowUtc)
    {
        if (Status != AuthorizationStatus.Authorized) return;
        Status = AuthorizationStatus.Released;
        ClosedAtUtc = nowUtc;
    }
}

// ---------- Pure rules (unit tested) ----------

/// <summary>A room that could be given to a reservation line, with what the suggestion score needs to know.</summary>
public sealed record RoomCandidate(Guid RoomId, string RoomNumber, int Floor, Guid RoomTypeId, string RoomTypeCode, int TypeRank, bool Ready,
    bool OutOfService, string? OutOfServiceReason, IReadOnlyCollection<Guid> AttributeIds, IReadOnlyCollection<string> AttributeNames);

public sealed record RoomSuggestion(RoomCandidate Room, int Score, bool IsUpgrade, IReadOnlyList<string> Reasons);

public sealed record GuestPreferenceHint(PreferenceCategory Category, string Value);

public static class RoomSuggestionRules
{
    public const int ReadyPoints = 50;
    public const int PreferencePoints = 20;
    public const int AttributePoints = 15;
    public const int OutOfServicePenalty = 30;
    public const int UpgradeStepPenalty = 10;

    private static readonly PreferenceCategory[] RoomCategories =
        [PreferenceCategory.Floor, PreferenceCategory.View, PreferenceCategory.Smoking, PreferenceCategory.Room];

    /// <summary>Scores and orders candidates: highest score first, ties to the lower room number (numeric where possible).</summary>
    public static IReadOnlyList<RoomSuggestion> Rank(IEnumerable<RoomCandidate> candidates, Guid bookedTypeId, int bookedTypeRank, bool arrivalToday,
        IReadOnlyCollection<GuestPreferenceHint> preferences, IReadOnlyCollection<Guid> requestedAttributes, int maxFloor) =>
        candidates.Select(c => Score(c, bookedTypeId, bookedTypeRank, arrivalToday, preferences, requestedAttributes, maxFloor))
            .OrderByDescending(s => s.Score).ThenBy(s => s.Room.RoomNumber, RoomNumberComparer.Instance).ToList();

    public static RoomSuggestion Score(RoomCandidate c, Guid bookedTypeId, int bookedTypeRank, bool arrivalToday,
        IReadOnlyCollection<GuestPreferenceHint> preferences, IReadOnlyCollection<Guid> requestedAttributes, int maxFloor)
    {
        var score = 0;
        var reasons = new List<string>();
        if (arrivalToday && c.Ready) { score += ReadyPoints; reasons.Add("Ready"); }
        else if (arrivalToday) reasons.Add("Not ready (dirty)");
        foreach (var p in preferences.Where(p => RoomCategories.Contains(p.Category)))
        {
            if (!Matches(c, p, maxFloor)) continue;
            score += PreferencePoints;
            reasons.Add($"{p.Value} (preference)");
        }
        foreach (var a in requestedAttributes.Where(c.AttributeIds.Contains))
        {
            score += AttributePoints;
            reasons.Add("Requested attribute");
        }
        if (c.OutOfService)
        {
            score -= OutOfServicePenalty;
            reasons.Add($"Out of service{(c.OutOfServiceReason is null ? "" : $": {c.OutOfServiceReason}")}");
        }
        var upgrade = c.RoomTypeId != bookedTypeId;
        if (upgrade)
        {
            score -= UpgradeStepPenalty * Math.Max(1, Math.Abs(c.TypeRank - bookedTypeRank));
            reasons.Add(c.TypeRank >= bookedTypeRank ? $"Upgrade to {c.RoomTypeCode}" : $"Different type: {c.RoomTypeCode}");
        }
        return new RoomSuggestion(c, score, upgrade, reasons);
    }

    /// <summary>Floor preferences understand "high", "low" and a floor number; the other room preferences match attribute names.</summary>
    public static bool Matches(RoomCandidate c, GuestPreferenceHint p, int maxFloor)
    {
        var v = p.Value.Trim().ToLowerInvariant();
        if (p.Category == PreferenceCategory.Floor)
        {
            var digits = new string(v.Where(char.IsDigit).ToArray());
            if (digits.Length > 0 && int.TryParse(digits, out var floor)) return c.Floor == floor;
            if (v.Contains("high")) return c.Floor > 0 && c.Floor * 2 >= maxFloor;
            if (v.Contains("low")) return c.Floor * 2 < maxFloor;
            return false;
        }
        return c.AttributeNames.Any(a =>
        {
            var n = a.ToLowerInvariant();
            return n.Contains(v) || v.Contains(n);
        });
    }
}

/// <summary>Orders room numbers numerically when both are numbers ("9" before "10"), otherwise ordinally.</summary>
public sealed class RoomNumberComparer : IComparer<string>
{
    public static readonly RoomNumberComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (int.TryParse(x, out var a) && int.TryParse(y, out var b)) return a.CompareTo(b);
        return string.CompareOrdinal(x, y);
    }
}

public static class NoShowRules
{
    /// <summary>
    /// The no-show cut-off of an arrival date, in UTC: the property-local <paramref name="cutoff"/> on the arrival date, or on the next morning
    /// when it is earlier than the check-in time (02:00 means 02:00 the day after arrival). A local time skipped by a DST change moves forward by the gap (see LocalTime).
    /// </summary>
    public static DateTime CutoffUtc(DateOnly arrival, TimeOnly cutoff, TimeOnly checkInTime, TimeZoneInfo zone)
    {
        var day = cutoff < checkInTime ? arrival.AddDays(1) : arrival;
        return Common.LocalTime.ToUtc(day, cutoff, zone);
    }

    public static bool IsPast(DateOnly arrival, TimeOnly cutoff, TimeOnly checkInTime, TimeZoneInfo zone, DateTime nowUtc) =>
        nowUtc >= CutoffUtc(arrival, cutoff, checkInTime, zone);

    /// <summary>Anything but no guarantee carries the no-show penalty (approved default 12).</summary>
    public static bool IsGuaranteed(GuaranteeType guarantee) => guarantee != GuaranteeType.None;

    /// <summary>The property-local date and time of a UTC instant.</summary>
    public static DateTime Local(DateTime nowUtc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone);
}

public static class GuaranteeRules
{
    /// <summary>
    /// Check-in is guaranteed by any one of: the required deposit held or applied; a company or travel agent guarantee with a company on the
    /// booking; a live card pre-authorisation (approved default 9). When the booking requires no deposit and is not company-guaranteed,
    /// its own guarantee (card on file at booking, or none) stands.
    /// </summary>
    public static bool IsSatisfied(GuaranteeType guarantee, decimal depositRequired, decimal depositHeldOrApplied, bool hasCompany, bool hasPreAuthorization)
    {
        if (hasPreAuthorization) return true;
        var company = guarantee is GuaranteeType.Company or GuaranteeType.TravelAgent;
        if (depositRequired > 0m) return depositHeldOrApplied >= depositRequired || (company && hasCompany);
        return !company || hasCompany;
    }

    /// <summary>Default pre-authorisation: the stay's open balance plus the incidental hold for each night.</summary>
    public static decimal DefaultPreAuthorization(decimal stayBalance, decimal incidentalPerNight, int nights) =>
        Math.Round(Math.Max(0m, stayBalance) + incidentalPerNight * Math.Max(1, nights), 2, MidpointRounding.AwayFromZero);
}

public static class IdRules
{
    /// <summary>
    /// The guests of one room line who must show a document. Named guests come primary first. With AllAdults the first <paramref name="adults"/>
    /// named guests need one (children are never asked); adults not yet named are returned as <c>Unnamed</c> so the desk names them first.
    /// </summary>
    public static (IReadOnlyList<Guid> Required, int Unnamed) RequiredFor(IdRequirement requirement, int adults, IReadOnlyList<Guid> namedPrimaryFirst) =>
        requirement switch
        {
            IdRequirement.None => ([], 0),
            IdRequirement.PrimaryGuest => namedPrimaryFirst.Count > 0 ? ([namedPrimaryFirst[0]], 0) : ([], 1),
            _ => (namedPrimaryFirst.Take(adults).ToList(), Math.Max(0, adults - namedPrimaryFirst.Count)),
        };

    /// <summary>A document counts when it is active, not expired on the business date, and scanned if the property requires scans.</summary>
    public static bool Counts(bool isActive, DateOnly? expiry, bool hasScan, bool requireScan, DateOnly businessDate) =>
        isActive && (expiry is null || expiry >= businessDate) && (!requireScan || hasScan);
}
