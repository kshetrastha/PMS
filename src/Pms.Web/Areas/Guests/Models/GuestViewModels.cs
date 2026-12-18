using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Guests.Models;

// View models for the Guests area. DataAnnotations here are client hints only; the API's validators decide.

public static partial class GuestFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Date(DateOnly? d) => d is { } x ? x.ToString("d MMM yyyy", Inv) : "—";
    public static string DateTime(DateTime utc) => utc.ToString("d MMM yyyy HH:mm", Inv) + " UTC";
    public static string Country(string? code) => code is null ? "—" : $"{Countries.Name(code) ?? code} ({code})";
    public static string Vip(int level) => level == 0 ? "—" : $"VIP {level}";

    public static string Label(Enum value) => value switch
    {
        IdentityDocumentType.NationalId => "National ID / MyKad",
        IdentityDocumentType.DrivingLicence => "Driving licence",
        CommunicationChannel.Sms => "SMS",
        CommunicationChannel.InPerson => "In person",
        CompanyType.TravelAgent => "Travel agent",
        DuplicateRule.IdDocument => "Same ID document",
        DuplicateRule.NameAndDateOfBirth => "Same name and date of birth",
        DuplicateRule.SwappedNameAndDateOfBirth => "Names swapped, same date of birth",
        DuplicateRule.Email => "Same email",
        DuplicateRule.Phone => "Same phone",
        DuplicateRule.NameOnly => "Same name",
        MergeField.DateOfBirth => "Date of birth",
        MergeField.VipLevel => "VIP level",
        MergeField.MarketingConsent => "Marketing consent",
        _ => Humanize(value.ToString()),
    };

    /// <summary>"WhatsApp" stays; "InPerson" → "In person".</summary>
    private static string Humanize(string name)
    {
        if (name == "WhatsApp") return name;
        var spaced = Words().Replace(name, " $1");
        return spaced.Length == 0 ? spaced : char.ToUpperInvariant(spaced[0]) + spaced[1..].ToLowerInvariant();
    }

    [GeneratedRegex("(?<=[a-z])([A-Z])")]
    private static partial Regex Words();

    public static IReadOnlyList<SelectListItem> Options<T>(T? selected, bool includeBlank = false, string blank = "") where T : struct, Enum
    {
        var items = Enum.GetValues<T>().Select(v => new SelectListItem(Label(v), v.ToString(), selected is { } s && s.Equals(v))).ToList();
        if (includeBlank) items.Insert(0, new SelectListItem(blank, "", selected is null));
        return items;
    }

    public static IReadOnlyList<SelectListItem> CountryOptions(string? selected, string blank = "—") =>
        [new SelectListItem(blank, "", string.IsNullOrEmpty(selected)),
         .. Countries.All.Select(c => new SelectListItem($"{c.Name} ({c.Code})", c.Code, string.Equals(c.Code, selected, StringComparison.OrdinalIgnoreCase)))];

    public static IReadOnlyList<SelectListItem> LanguageOptions(string? selected)
    {
        var items = new List<SelectListItem> { new("—", "", string.IsNullOrEmpty(selected)) };
        items.AddRange(Languages.Common.Select(l => new SelectListItem($"{l.Name} ({l.Code})", l.Code, l.Code == selected)));
        if (!string.IsNullOrEmpty(selected) && Languages.Common.All(l => l.Code != selected)) items.Add(new SelectListItem(selected, selected, true));
        return items;
    }

    public static IReadOnlyList<SelectListItem> VipOptions(int selected) =>
        Enumerable.Range(0, 6).Select(i => new SelectListItem(i == 0 ? "Not a VIP" : $"VIP {i}", i.ToString(Inv), i == selected)).ToList();

    public static string BandClass(DuplicateBand band) => band == DuplicateBand.Likely ? "text-bg-danger" : "text-bg-warning";
}

internal static class Paged
{
    public static PagedViewModel<TRow> Of<TItem, TRow>(PagedResponse<TItem> page, Func<TItem, TRow> map, ListQuery query, IDictionary<string, object?> filters) =>
        new(new PagedResponse<TRow>(page.Items.Select(map).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages), query, filters);
}

// ---------- Search ----------

public sealed record GuestRowViewModel(
    Guid Id, string Name, string? Email, string? Phone, string? Nationality, string? Company, int VipLevel, LoyaltyTier Tier, bool IsActive, bool IsMerged)
{
    public static GuestRowViewModel From(GuestListItem g) => new(g.Id, $"{(g.Title is null ? "" : g.Title + " ")}{g.FirstName} {g.LastName}",
        g.Email, g.PrimaryPhone, g.NationalityCode, g.CompanyName, g.VipLevel, g.LoyaltyTier, g.IsActive, g.MergedIntoGuestId is not null);
}

public sealed record GuestIndexViewModel(
    PagedViewModel<GuestRowViewModel> List, bool? IsActive, int? VipLevel, bool CanCreate, bool CanMerge,
    IReadOnlyList<GuestRowViewModel>? DocumentMatches = null, string? DocumentMessage = null);

// ---------- Create / edit ----------

public sealed class PhoneRowViewModel
{
    public PhoneType Type { get; set; }
    [StringLength(32), Display(Name = "Phone")] public string? Number { get; set; }
    public bool IsPrimary { get; set; }
}

public sealed class GuestFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;

    [StringLength(16)] public string? Title { get; set; }
    [Required, StringLength(100), Display(Name = "First name")] public string FirstName { get; set; } = string.Empty;
    [Required, StringLength(100), Display(Name = "Last name")] public string LastName { get; set; } = string.Empty;
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    public List<PhoneRowViewModel> Phones { get; set; } = [];
    [Display(Name = "No contact details (walk-in)")] public bool NoContactDetails { get; set; }

    [StringLength(200), Display(Name = "Address")] public string? AddressLine1 { get; set; }
    [StringLength(200), Display(Name = "Address line 2")] public string? AddressLine2 { get; set; }
    [StringLength(100)] public string? City { get; set; }
    [StringLength(100), Display(Name = "State")] public string? State { get; set; }
    [StringLength(20)] public string? Postcode { get; set; }
    [Display(Name = "Country")] public string? CountryCode { get; set; }

    [Display(Name = "Nationality")] public string? NationalityCode { get; set; }
    [DataType(DataType.Date), Display(Name = "Date of birth")] public DateOnly? DateOfBirth { get; set; }
    [Display(Name = "Language")] public string? LanguageCode { get; set; }
    [Range(0, 5), Display(Name = "VIP level")] public int VipLevel { get; set; }
    [Display(Name = "Company or travel agent")] public Guid? CompanyId { get; set; }
    public string? CompanyName { get; set; }
    [Display(Name = "Agrees to marketing")] public bool MarketingConsent { get; set; }
    [StringLength(100), Display(Name = "Consent recorded from")] public string? MarketingConsentSource { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    public IReadOnlyList<SelectListItem> CountryOptions => GuestFormat.CountryOptions(CountryCode);
    public IReadOnlyList<SelectListItem> NationalityOptions => GuestFormat.CountryOptions(NationalityCode);
    public IReadOnlyList<SelectListItem> LanguageOptions => GuestFormat.LanguageOptions(LanguageCode);
    public IReadOnlyList<SelectListItem> VipOptions => GuestFormat.VipOptions(VipLevel);

    public static GuestFormViewModel From(GuestDetail g) => new()
    {
        Id = g.Id, Version = g.Version, Title = g.Title, FirstName = g.FirstName, LastName = g.LastName, Email = g.Email,
        Phones = g.Phones.Select(p => new PhoneRowViewModel { Type = p.Type, Number = p.Number, IsPrimary = p.IsPrimary }).ToList(),
        NoContactDetails = g.NoContactDetails, AddressLine1 = g.AddressLine1, AddressLine2 = g.AddressLine2, City = g.City, State = g.State,
        Postcode = g.Postcode, CountryCode = g.CountryCode, NationalityCode = g.NationalityCode, DateOfBirth = g.DateOfBirth,
        LanguageCode = g.LanguageCode, VipLevel = g.VipLevel, CompanyId = g.CompanyId, CompanyName = g.CompanyName,
        MarketingConsent = g.MarketingConsent, MarketingConsentSource = g.MarketingConsentSource, IsActive = g.IsActive,
    };

    public GuestRequest ToRequest() => new()
    {
        Title = Title, FirstName = FirstName.Trim(), LastName = LastName.Trim(), Email = Email,
        Phones = Phones.Where(p => !string.IsNullOrWhiteSpace(p.Number)).Select(p => new PhoneDto(p.Type, p.Number!.Trim(), p.IsPrimary)).ToList(),
        NoContactDetails = NoContactDetails, AddressLine1 = AddressLine1, AddressLine2 = AddressLine2, City = City, State = State,
        Postcode = Postcode, CountryCode = CountryCode, NationalityCode = NationalityCode, DateOfBirth = DateOfBirth, LanguageCode = LanguageCode,
        VipLevel = VipLevel, CompanyId = CompanyId, MarketingConsent = MarketingConsent, MarketingConsentSource = MarketingConsentSource,
        IsActive = IsActive, Version = Version,
    };
}

public sealed record DuplicateMatchViewModel(Guid GuestId, string Name, string? Email, string? Phone, string DateOfBirth, int Score, DuplicateBand Band, string Reasons)
{
    public static DuplicateMatchViewModel From(PossibleDuplicate d) => new(d.GuestId, d.FullName, d.Email, d.Phone, GuestFormat.Date(d.DateOfBirth),
        d.Score, d.Band, string.Join(", ", d.Rules.Select(r => GuestFormat.Label(r))));
}

public sealed record DuplicateCheckViewModel(IReadOnlyList<DuplicateMatchViewModel> Matches);

// ---------- Profile ----------

public sealed record GuestRights(bool CanEdit, bool CanSeeIdentity, bool CanMerge);

/// <summary>The profile header and Details tab.</summary>
public sealed record GuestSummaryViewModel(
    Guid Id, string Name, string? Email, IReadOnlyList<(string Type, string Number, bool IsPrimary)> Phones, bool NoContactDetails, string Address,
    string Country, string Nationality, string DateOfBirth, string? Language, int VipLevel, Guid? CompanyId, string? CompanyName,
    string MarketingConsent, LoyaltyTier LoyaltyTier, string? LoyaltyNumber, int LoyaltyPoints, bool IsActive, Guid? MergedIntoGuestId,
    string? MergedAt, string CreatedAt, uint Version)
{
    public static GuestSummaryViewModel From(GuestDetail g) => new(
        g.Id, $"{(g.Title is null ? "" : g.Title + " ")}{g.FirstName} {g.LastName}", g.Email,
        g.Phones.Select(p => (GuestFormat.Label(p.Type), p.Number, p.IsPrimary)).ToList(), g.NoContactDetails,
        string.Join(", ", new[] { g.AddressLine1, g.AddressLine2, g.City, g.State, g.Postcode }.Where(x => !string.IsNullOrWhiteSpace(x))),
        GuestFormat.Country(g.CountryCode), GuestFormat.Country(g.NationalityCode), GuestFormat.Date(g.DateOfBirth), g.LanguageCode, g.VipLevel,
        g.CompanyId, g.CompanyName,
        g.MarketingConsent ? $"Yes{(g.MarketingConsentAtUtc is { } at ? ", recorded " + GuestFormat.DateTime(at) : "")}{(g.MarketingConsentSource is null ? "" : " from " + g.MarketingConsentSource)}" : "No",
        g.LoyaltyTier, g.LoyaltyNumber, g.LoyaltyPoints, g.IsActive, g.MergedIntoGuestId,
        g.MergedAtUtc is { } m ? GuestFormat.DateTime(m) : null, GuestFormat.DateTime(g.CreatedAtUtc), g.Version);
}

public sealed record DocumentRowViewModel(Guid Id, string Type, string Country, string Expiry, bool Expired, string MaskedNumber, bool HasImage, bool IsPdf, bool IsActive)
{
    public static DocumentRowViewModel From(IdentityDocumentItem d, DateOnly today) => new(d.Id, GuestFormat.Label(d.Type), GuestFormat.Country(d.IssuingCountryCode),
        GuestFormat.Date(d.ExpiryDate), d.ExpiryDate is { } e && e < today, d.MaskedNumber, d.HasImage, d.ImageContentType == "application/pdf", d.IsActive);
}

public sealed record PreferenceRowViewModel(Guid Id, string Category, string Value);

public sealed record CommunicationRowViewModel(string When, CommunicationChannel Channel, string ChannelLabel, CommunicationDirection Direction, string Subject, string? Body, string? LoggedBy)
{
    public static CommunicationRowViewModel From(CommunicationItem c) =>
        new(GuestFormat.DateTime(c.OccurredAtUtc), c.Channel, GuestFormat.Label(c.Channel), c.Direction, c.Subject, c.Body, c.LoggedBy);
}

public sealed record NoteRowViewModel(Guid Id, string Text, string When, string? By);

public sealed record StayRowViewModel(string ConfirmationNumber, string Dates, int Nights, string RoomType, string? RoomNumber, string RatePlan, string Total, string Status);

public sealed record GuestProfileViewModel(
    GuestSummaryViewModel Guest, IReadOnlyList<DocumentRowViewModel> Documents, IReadOnlyList<PreferenceRowViewModel> Preferences,
    CommunicationsListViewModel Communications, IReadOnlyList<NoteRowViewModel> LoyaltyNotes, PagedViewModel<StayRowViewModel> Stays,
    GuestRights Rights)
{
    public bool Editable => Guest.IsActive && Guest.MergedIntoGuestId is null && Rights.CanEdit;
}

public sealed record CommunicationsListViewModel(Guid GuestId, PagedViewModel<CommunicationRowViewModel> List);

public sealed class DocumentFormViewModel
{
    public Guid GuestId { get; set; }
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Display(Name = "Document type")] public IdentityDocumentType Type { get; set; }
    [Required, Display(Name = "Issuing country")] public string IssuingCountryCode { get; set; } = "MY";
    [DataType(DataType.Date), Display(Name = "Expiry date")] public DateOnly? ExpiryDate { get; set; }
    [StringLength(40), Display(Name = "Document number")] public string? Number { get; set; }
    public string? MaskedNumber { get; set; }
    [Display(Name = "Scan (JPEG, PNG or PDF, up to 5 MB)")] public IFormFile? Image { get; set; }
    public bool HasImage { get; set; }

    public IReadOnlyList<SelectListItem> TypeOptions => GuestFormat.Options<IdentityDocumentType>(Type);
    public IReadOnlyList<SelectListItem> CountryOptions => GuestFormat.CountryOptions(IssuingCountryCode, "Choose…");

    public IdentityDocumentRequest ToRequest() => new()
    {
        Type = Type, IssuingCountryCode = IssuingCountryCode, ExpiryDate = ExpiryDate, Number = Number, Version = Version,
    };
}

public sealed class PreferenceFormViewModel
{
    public Guid GuestId { get; set; }
    public PreferenceCategory Category { get; set; }
    [Required, StringLength(200)] public string Value { get; set; } = string.Empty;
    public IReadOnlyList<SelectListItem> CategoryOptions => GuestFormat.Options<PreferenceCategory>(Category);
}

public sealed class CommunicationFormViewModel
{
    public Guid GuestId { get; set; }
    public CommunicationChannel Channel { get; set; } = CommunicationChannel.Phone;
    public CommunicationDirection Direction { get; set; }
    [Required, StringLength(200)] public string Subject { get; set; } = string.Empty;
    [StringLength(4000), Display(Name = "Details")] public string? Body { get; set; }
    public IReadOnlyList<SelectListItem> ChannelOptions => GuestFormat.Options<CommunicationChannel>(Channel);
    public IReadOnlyList<SelectListItem> DirectionOptions => GuestFormat.Options<CommunicationDirection>(Direction);
}

public sealed class LoyaltyFormViewModel
{
    public Guid GuestId { get; set; }
    public uint Version { get; set; }
    public LoyaltyTier Tier { get; set; }
    [StringLength(32), Display(Name = "Membership number")] public string? Number { get; set; }
    [Range(0, 100_000_000)] public int Points { get; set; }
    public IReadOnlyList<SelectListItem> TierOptions => GuestFormat.Options<LoyaltyTier>(Tier);
}

public sealed class LoyaltyNoteFormViewModel
{
    public Guid GuestId { get; set; }
    [Required, StringLength(2000), Display(Name = "Note")] public string Text { get; set; } = string.Empty;
}

// ---------- Duplicates and merge ----------

public sealed record DuplicateSideViewModel(Guid Id, string Name, string? Email, string? Phone, string DateOfBirth, string? Nationality, int Documents, string Created)
{
    public static DuplicateSideViewModel From(GuestSummary s) => new(s.Id, s.FullName, s.Email, s.Phone, GuestFormat.Date(s.DateOfBirth),
        s.NationalityCode, s.DocumentCount, GuestFormat.DateTime(s.CreatedAtUtc));
}

public sealed record DuplicatePairRowViewModel(DuplicateSideViewModel A, DuplicateSideViewModel B, int Score, DuplicateBand Band, IReadOnlyList<string> Reasons)
{
    public static DuplicatePairRowViewModel From(DuplicatePairItem p) => new(DuplicateSideViewModel.From(p.GuestA), DuplicateSideViewModel.From(p.GuestB),
        p.Score, p.Band, p.Rules.Select(r => GuestFormat.Label(r)).ToList());
}

public sealed record DuplicatesIndexViewModel(PagedViewModel<DuplicatePairRowViewModel> List, int MinScore);

public sealed record MergeFieldRow(MergeField Field, string Label, string SurvivorValue, string MergedValue, bool TakeMerged)
{
    public bool Differs => SurvivorValue != MergedValue;
}

public sealed record MergeSideViewModel(Guid Id, string Name, string? Email, string? Phone, DateTime CreatedAtUtc, uint Version, int Documents)
{
    public static MergeSideViewModel From(GuestDetail g, int documents) => new(g.Id, $"{g.FirstName} {g.LastName}", g.Email,
        g.Phones.FirstOrDefault(p => p.IsPrimary)?.Number, g.CreatedAtUtc, g.Version, documents);
}

public sealed record MergeViewModel(MergeSideViewModel Survivor, MergeSideViewModel Merged, IReadOnlyList<MergeFieldRow> Fields)
{
    public static IReadOnlyList<MergeFieldRow> BuildFields(GuestDetail s, GuestDetail m)
    {
        static string Name(GuestDetail g) => $"{(g.Title is null ? "" : g.Title + " ")}{g.FirstName} {g.LastName}";
        static string Address(GuestDetail g) => string.Join(", ", new[] { g.AddressLine1, g.AddressLine2, g.City, g.State, g.Postcode, g.CountryCode }
            .Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } a ? a : "—";
        static string Consent(GuestDetail g) => g.MarketingConsent ? $"Yes{(g.MarketingConsentSource is null ? "" : $" ({g.MarketingConsentSource})")}" : "No";

        var rows = new (MergeField Field, string S, string M)[]
        {
            (MergeField.Name, Name(s), Name(m)),
            (MergeField.Email, s.Email ?? "—", m.Email ?? "—"),
            (MergeField.Address, Address(s), Address(m)),
            (MergeField.Nationality, GuestFormat.Country(s.NationalityCode), GuestFormat.Country(m.NationalityCode)),
            (MergeField.DateOfBirth, GuestFormat.Date(s.DateOfBirth), GuestFormat.Date(m.DateOfBirth)),
            (MergeField.Language, s.LanguageCode ?? "—", m.LanguageCode ?? "—"),
            (MergeField.VipLevel, GuestFormat.Vip(s.VipLevel), GuestFormat.Vip(m.VipLevel)),
            (MergeField.Company, s.CompanyName ?? "—", m.CompanyName ?? "—"),
            (MergeField.MarketingConsent, Consent(s), Consent(m)),
        };
        // Pre-select the other profile's value where the survivor has nothing.
        return rows.Select(r => new MergeFieldRow(r.Field, GuestFormat.Label(r.Field), r.S, r.M, r.S == "—" && r.M != "—")).ToList();
    }
}

public sealed class MergePostModel
{
    public Guid SurvivorId { get; set; }
    public Guid MergedId { get; set; }
    public uint SurvivorVersion { get; set; }
    public uint MergedVersion { get; set; }
    public List<MergeField> TakeFromMerged { get; set; } = [];
}

// ---------- Setup ----------

public sealed record SetupRowViewModel(Guid Id, string Code, string Name, IReadOnlyList<string> Cells, bool IsActive);

public sealed record SetupIndexViewModel(
    string Title, string Icon, string ListId, string NewLabel, PagedViewModel<SetupRowViewModel> List, bool? IsActive, bool CanManage,
    IReadOnlyList<string> Columns, string? Intro = null);

public sealed class LookupFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    public string Noun { get; set; } = "entry";
    [Required, StringLength(32)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [StringLength(500)] public string? Description { get; set; }
    [Range(0, 10000), Display(Name = "Sort order")] public int SortOrder { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    /// <summary>Geographic segments only.</summary>
    public bool HasCountries { get; set; }
    public List<string> Countries { get; set; } = [];

    public IReadOnlyList<SelectListItem> CountryOptions =>
        Contracts.Common.Countries.All.Select(c => new SelectListItem($"{c.Name} ({c.Code})", c.Code, Countries.Contains(c.Code))).ToList();
}

public sealed class CompanyFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Required, StringLength(32)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(200)] public string Name { get; set; } = string.Empty;
    public CompanyType Type { get; set; }
    [StringLength(50), Display(Name = "Registration no.")] public string? RegistrationNo { get; set; }
    [StringLength(50), Display(Name = "SST no.")] public string? SstRegistrationNo { get; set; }
    [StringLength(8), Display(Name = "IATA number")] public string? IataNumber { get; set; }
    [StringLength(200), Display(Name = "Address")] public string? AddressLine1 { get; set; }
    [StringLength(200), Display(Name = "Address line 2")] public string? AddressLine2 { get; set; }
    [StringLength(100)] public string? City { get; set; }
    [StringLength(100)] public string? State { get; set; }
    [StringLength(20)] public string? Postcode { get; set; }
    [Display(Name = "Country")] public string? CountryCode { get; set; }
    [StringLength(200), Display(Name = "Contact name")] public string? ContactName { get; set; }
    [EmailAddress, StringLength(256), Display(Name = "Contact email")] public string? ContactEmail { get; set; }
    [StringLength(32), Display(Name = "Contact phone")] public string? ContactPhone { get; set; }
    [Range(0, 100), Display(Name = "Commission %")] public decimal? CommissionPercent { get; set; }
    [Display(Name = "Default source")] public Guid? DefaultSourceOfBusinessId { get; set; }
    [Display(Name = "Default segment")] public Guid? DefaultBusinessSegmentId { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    public IReadOnlyList<SelectListItem> TypeOptions => GuestFormat.Options<CompanyType>(Type);
    public IReadOnlyList<SelectListItem> CountryOptions => GuestFormat.CountryOptions(CountryCode);
    public IReadOnlyList<SelectListItem> SourceOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> SegmentOptions { get; set; } = [];

    public static CompanyFormViewModel From(CompanyDetail c) => new()
    {
        Id = c.Id, Version = c.Version, Code = c.Code, Name = c.Name, Type = c.Type, RegistrationNo = c.RegistrationNo,
        SstRegistrationNo = c.SstRegistrationNo, IataNumber = c.IataNumber, AddressLine1 = c.AddressLine1, AddressLine2 = c.AddressLine2,
        City = c.City, State = c.State, Postcode = c.Postcode, CountryCode = c.CountryCode, ContactName = c.ContactName,
        ContactEmail = c.ContactEmail, ContactPhone = c.ContactPhone, CommissionPercent = c.CommissionPercent,
        DefaultSourceOfBusinessId = c.DefaultSourceOfBusinessId, DefaultBusinessSegmentId = c.DefaultBusinessSegmentId, Notes = c.Notes,
        IsActive = c.IsActive,
    };

    public CompanyRequest ToRequest() => new()
    {
        Code = Code.Trim(), Name = Name.Trim(), Type = Type, RegistrationNo = RegistrationNo, SstRegistrationNo = SstRegistrationNo,
        IataNumber = IataNumber, AddressLine1 = AddressLine1, AddressLine2 = AddressLine2, City = City, State = State, Postcode = Postcode,
        CountryCode = CountryCode, ContactName = ContactName, ContactEmail = ContactEmail, ContactPhone = ContactPhone,
        CommissionPercent = CommissionPercent, DefaultSourceOfBusinessId = DefaultSourceOfBusinessId,
        DefaultBusinessSegmentId = DefaultBusinessSegmentId, Notes = Notes, IsActive = IsActive, Version = Version,
    };
}
