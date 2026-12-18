using Pms.Domain.Common;

namespace Pms.Domain.Guests;

public enum PhoneType { Mobile, Home, Work, Other }

public enum LoyaltyTier { None, Silver, Gold, Platinum }

/// <summary>
/// A guest profile (doc 5(a), 8(d)(1)). Belongs to one property. Never deleted: retired with IsActive, and a merged
/// profile stays inactive with <see cref="MergedIntoGuestId"/> so old links still resolve.
/// </summary>
public class Guest : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxVipLevel = 5;

    private readonly List<GuestPhone> _phones = [];

    private Guest() { }

    public Guest(Guid propertyId, string firstName, string lastName)
    {
        PropertyId = propertyId;
        SetName(null, firstName, lastName);
    }

    public Guid PropertyId { get; private set; }
    public string? Title { get; private set; }
    public string FirstName { get; private set; } = default!;
    public string LastName { get; private set; } = default!;
    public string? Email { get; private set; }
    public IReadOnlyList<GuestPhone> Phones => _phones;
    /// <summary>A walk-in who gave no email or phone; lifts the "at least one contact" rule.</summary>
    public bool NoContactDetails { get; private set; }

    public string? AddressLine1 { get; private set; }
    public string? AddressLine2 { get; private set; }
    public string? City { get; private set; }
    public string? State { get; private set; }
    public string? Postcode { get; private set; }
    /// <summary>ISO 3166-1 alpha-2.</summary>
    public string? CountryCode { get; private set; }
    /// <summary>ISO 3166-1 alpha-2. Decides tourism tax (MY guests are exempt).</summary>
    public string? NationalityCode { get; private set; }
    public DateOnly? DateOfBirth { get; private set; }
    /// <summary>BCP 47 tag, e.g. en, ms, zh-CN.</summary>
    public string? LanguageCode { get; private set; }
    /// <summary>0 = not a VIP, 1–5 = VIP level.</summary>
    public int VipLevel { get; private set; }
    public Guid? CompanyId { get; private set; }

    public bool MarketingConsent { get; private set; }
    public DateTime? MarketingConsentAtUtc { get; private set; }
    public string? MarketingConsentSource { get; private set; }

    public LoyaltyTier LoyaltyTier { get; private set; }
    public string? LoyaltyNumber { get; private set; }
    public int LoyaltyPoints { get; private set; }

    // Matching keys (see GuestMatching). Kept in step with the fields above by the setters.
    public string FirstNameKey { get; private set; } = string.Empty;
    public string LastNameKey { get; private set; } = string.Empty;
    public string EmailKey { get; private set; } = string.Empty;

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public Guid? MergedIntoGuestId { get; private set; }
    public DateTime? MergedAtUtc { get; private set; }
    public Guid? MergedBy { get; private set; }

    public string FullName => $"{FirstName} {LastName}";

    public void SetName(string? title, string firstName, string lastName)
    {
        if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName))
            throw new DomainException("A guest needs a first and a last name.");
        Title = Text.Clean(title);
        FirstName = firstName.Trim();
        LastName = lastName.Trim();
        FirstNameKey = GuestMatching.NameKey(FirstName);
        LastNameKey = GuestMatching.NameKey(LastName);
    }

    public void SetContact(string? email, IEnumerable<(PhoneType Type, string Number, bool IsPrimary)> phones, bool noContactDetails)
    {
        var list = phones.Where(p => !string.IsNullOrWhiteSpace(p.Number)).ToList();
        Email = Text.Clean(email)?.ToLowerInvariant();
        EmailKey = GuestMatching.EmailKey(Email);
        if (Email is null && list.Count == 0 && !noContactDetails)
            throw new DomainException("Give an email or a phone number, or mark the guest as having no contact details.");
        NoContactDetails = noContactDetails && Email is null && list.Count == 0;

        // Keep rows whose number is unchanged (so their ids and audit history stay); replace the rest.
        var wanted = list.Select(p => (p.Type, Number: p.Number.Trim(), p.IsPrimary)).ToList();
        if (wanted.Count > 0 && !wanted.Any(p => p.IsPrimary)) wanted[0] = wanted[0] with { IsPrimary = true };
        var firstPrimary = wanted.FindIndex(p => p.IsPrimary);

        var keep = new List<GuestPhone>();
        for (var i = 0; i < wanted.Count; i++)
        {
            var (type, number, _) = wanted[i];
            var existing = _phones.FirstOrDefault(p => p.Number == number && !keep.Contains(p));
            if (existing is null) { existing = new GuestPhone(type, number, false); }
            existing.Set(type, number, i == firstPrimary);
            keep.Add(existing);
        }
        _phones.RemoveAll(p => !keep.Contains(p));
        foreach (var p in keep.Where(p => !_phones.Contains(p))) _phones.Add(p);
    }

    public void SetAddress(string? line1, string? line2, string? city, string? state, string? postcode, string? countryCode)
    {
        AddressLine1 = Text.Clean(line1);
        AddressLine2 = Text.Clean(line2);
        City = Text.Clean(city);
        State = Text.Clean(state);
        Postcode = Text.Clean(postcode);
        CountryCode = Text.Clean(countryCode)?.ToUpperInvariant();
    }

    public void SetPersonal(string? nationalityCode, DateOnly? dateOfBirth, string? languageCode, DateOnly today)
    {
        if (dateOfBirth is { } dob && (dob > today || dob < today.AddYears(-130)))
            throw new DomainException("The date of birth is not plausible.");
        NationalityCode = Text.Clean(nationalityCode)?.ToUpperInvariant();
        DateOfBirth = dateOfBirth;
        LanguageCode = Text.Clean(languageCode);
    }

    public void SetVip(int level)
    {
        if (level is < 0 or > MaxVipLevel) throw new DomainException($"VIP level must be between 0 and {MaxVipLevel}.");
        VipLevel = level;
    }

    public void SetCompany(Guid? companyId) => CompanyId = companyId;

    /// <summary>Marketing consent (PDPA): when it changes, the time and the source are recorded.</summary>
    public void SetMarketingConsent(bool consent, string? source, DateTime nowUtc)
    {
        if (consent == MarketingConsent && (!consent || Text.Clean(source) == MarketingConsentSource)) return;
        MarketingConsent = consent;
        MarketingConsentAtUtc = nowUtc;
        MarketingConsentSource = Text.Clean(source);
    }

    public void SetLoyalty(LoyaltyTier tier, string? number, int points)
    {
        if (points < 0) throw new DomainException("Loyalty points cannot be negative.");
        LoyaltyTier = tier;
        LoyaltyNumber = Text.Clean(number);
        LoyaltyPoints = points;
    }

    public void SetActive(bool active)
    {
        if (active && MergedIntoGuestId is not null) throw new DomainException("A merged profile cannot be reactivated.");
        IsActive = active;
    }

    /// <summary>Marks this profile as merged into <paramref name="survivorId"/>. It becomes inactive for good.</summary>
    public void MarkMergedInto(Guid survivorId, Guid? by, DateTime nowUtc)
    {
        if (survivorId == Id) throw new DomainException("A guest cannot be merged into itself.");
        if (MergedIntoGuestId is not null) throw new DomainException("This guest has already been merged.");
        MergedIntoGuestId = survivorId;
        MergedAtUtc = nowUtc;
        MergedBy = by;
        IsActive = false;
    }

    /// <summary>Adds phones from a merged profile that this guest does not have yet (same last 9 digits = same phone).</summary>
    public int AbsorbPhones(IEnumerable<GuestPhone> phones)
    {
        var added = 0;
        foreach (var p in phones)
        {
            if (_phones.Any(x => x.NumberKey == p.NumberKey && (x.NumberKey.Length > 0 || x.Number == p.Number))) continue;
            _phones.Add(new GuestPhone(p.Type, p.Number, _phones.Count == 0));
            added++;
        }
        return added;
    }
}

/// <summary>One phone number of a guest. A value row owned by the guest (replaced on edit, audited).</summary>
public class GuestPhone
{
    private GuestPhone() { }

    public GuestPhone(PhoneType type, string number, bool isPrimary) => Set(type, number, isPrimary);

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public PhoneType Type { get; private set; }
    public string Number { get; private set; } = default!;
    /// <summary>Last 9 digits, for matching.</summary>
    public string NumberKey { get; private set; } = string.Empty;
    public bool IsPrimary { get; private set; }

    internal void Set(PhoneType type, string number, bool isPrimary)
    {
        Type = type;
        Number = number.Trim();
        NumberKey = GuestMatching.PhoneKey(Number);
        IsPrimary = isPrimary;
    }
}
