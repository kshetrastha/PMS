using Pms.Domain.Common;

namespace Pms.Domain.Rates;

public enum DepositType { None, FixedAmount, PercentOfStay, FirstNights }

public enum DepositDue { AtBooking, DaysBeforeArrival }

/// <summary>Required deposit (doc 2(f), 8(c)(5)): how much and when. Applied to reservations from the next phase.</summary>
public class DepositPolicy : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private DepositPolicy() { }

    public DepositPolicy(Guid propertyId, string code, string name) { PropertyId = propertyId; SetIdentity(code, name, null); }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public DepositType Type { get; private set; }
    /// <summary>Fixed amount (property currency) or percent of the stay total.</summary>
    public decimal Value { get; private set; }
    /// <summary>Number of nights for <see cref="DepositType.FirstNights"/>.</summary>
    public int Nights { get; private set; }
    public DepositDue Due { get; private set; }
    public int DueDaysBeforeArrival { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void SetIdentity(string code, string name, string? description)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Description = Text.Clean(description);
    }

    public void SetRule(DepositType type, decimal value, int nights, DepositDue due, int dueDays)
    {
        switch (type)
        {
            case DepositType.FixedAmount when value <= 0:
                throw new DomainException("A fixed deposit needs an amount.");
            case DepositType.PercentOfStay when value is <= 0 or > 100:
                throw new DomainException("A percentage deposit needs a value between 0 and 100.");
            case DepositType.FirstNights when nights < 1:
                throw new DomainException("Choose at least one night.");
        }
        if (due == DepositDue.DaysBeforeArrival && dueDays < 1) throw new DomainException("Days before arrival must be at least 1.");
        Type = type;
        Value = type is DepositType.FixedAmount ? Math.Round(value, 2, MidpointRounding.AwayFromZero) : type == DepositType.PercentOfStay ? value : 0;
        Nights = type == DepositType.FirstNights ? nights : 0;
        Due = due;
        DueDaysBeforeArrival = due == DepositDue.DaysBeforeArrival ? dueDays : 0;
    }

    public void SetActive(bool active) => IsActive = active;
}

public enum PenaltyType { None, FirstNight, PercentOfStay, FixedAmount }

/// <summary>
/// Cancellation and no-show terms (doc 2(f)). Free cancellation ends <see cref="FreeCancellationHours"/> before the check-in
/// time on the arrival date, in the property's time zone.
/// </summary>
public class CancellationPolicy : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private CancellationPolicy() { }

    public CancellationPolicy(Guid propertyId, string code, string name) { PropertyId = propertyId; SetIdentity(code, name, null); }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public int FreeCancellationHours { get; private set; }
    public PenaltyType PenaltyType { get; private set; }
    public decimal PenaltyValue { get; private set; }
    public PenaltyType NoShowPenaltyType { get; private set; }
    public decimal NoShowPenaltyValue { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void SetIdentity(string code, string name, string? description)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Description = Text.Clean(description);
    }

    public void SetRule(int freeCancellationHours, PenaltyType penalty, decimal penaltyValue, PenaltyType noShow, decimal noShowValue)
    {
        if (freeCancellationHours is < 0 or > 24 * 365) throw new DomainException("The free-cancellation window must be between 0 and 8760 hours.");
        Check(penalty, penaltyValue);
        Check(noShow, noShowValue);
        FreeCancellationHours = freeCancellationHours;
        PenaltyType = penalty;
        PenaltyValue = Normalise(penalty, penaltyValue);
        NoShowPenaltyType = noShow;
        NoShowPenaltyValue = Normalise(noShow, noShowValue);
    }

    private static void Check(PenaltyType type, decimal value)
    {
        if (type == PenaltyType.PercentOfStay && value is <= 0 or > 100) throw new DomainException("A percentage penalty needs a value between 0 and 100.");
        if (type == PenaltyType.FixedAmount && value <= 0) throw new DomainException("A fixed penalty needs an amount.");
    }

    private static decimal Normalise(PenaltyType type, decimal value) => type switch
    {
        PenaltyType.FixedAmount => Math.Round(value, 2, MidpointRounding.AwayFromZero),
        PenaltyType.PercentOfStay => value,
        _ => 0,
    };

    public void SetActive(bool active) => IsActive = active;
}

public enum ChannelType { Ota, Gds, Direct, Wholesale }

/// <summary>A distribution channel (e.g. Booking.com) that OTA rate plans are sold on (doc 2(e)(3)).</summary>
public class Channel : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private Channel() { }

    public Channel(Guid propertyId, string code, string name, ChannelType type)
    {
        PropertyId = propertyId;
        Update(code, name, type);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public ChannelType Type { get; private set; }
    /// <summary>Free sell: the channel may sell any available room, not only its allocation (doc 2(g)).</summary>
    public bool FreeSell { get; private set; }

    public void SetFreeSell(bool freeSell) => FreeSell = freeSell;

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string code, string name, ChannelType type)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Type = type;
    }

    public void SetActive(bool active) => IsActive = active;
}
