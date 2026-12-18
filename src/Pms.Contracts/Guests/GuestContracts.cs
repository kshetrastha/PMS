using System.Text.Json.Serialization;
using Pms.Contracts.Common;

namespace Pms.Contracts.Guests;

// Guest profiles (doc 5(a)–(h), 8(d)). Wire enums mirror the domain values.

[JsonConverter(typeof(JsonStringEnumConverter<PhoneType>))]
public enum PhoneType { Mobile, Home, Work, Other }

[JsonConverter(typeof(JsonStringEnumConverter<LoyaltyTier>))]
public enum LoyaltyTier { None, Silver, Gold, Platinum }

[JsonConverter(typeof(JsonStringEnumConverter<IdentityDocumentType>))]
public enum IdentityDocumentType { Passport, NationalId, DrivingLicence, Other }

[JsonConverter(typeof(JsonStringEnumConverter<PreferenceCategory>))]
public enum PreferenceCategory { Room, Bed, Pillow, Floor, View, Smoking, Diet, Allergy, Newspaper, Amenity, Other }

[JsonConverter(typeof(JsonStringEnumConverter<CommunicationChannel>))]
public enum CommunicationChannel { Email, Sms, Phone, WhatsApp, InPerson }

[JsonConverter(typeof(JsonStringEnumConverter<CommunicationDirection>))]
public enum CommunicationDirection { Inbound, Outbound }

[JsonConverter(typeof(JsonStringEnumConverter<CompanyType>))]
public enum CompanyType { Company, TravelAgent }

[JsonConverter(typeof(JsonStringEnumConverter<DuplicateRule>))]
public enum DuplicateRule { IdDocument, NameAndDateOfBirth, SwappedNameAndDateOfBirth, Email, Phone, NameOnly }

[JsonConverter(typeof(JsonStringEnumConverter<DuplicateBand>))]
public enum DuplicateBand { None, Possible, Likely }

/// <summary>Fields a merge can take from the merged profile instead of the survivor.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MergeField>))]
public enum MergeField { Name, Email, Address, Nationality, DateOfBirth, Language, VipLevel, Company, MarketingConsent }

// ---------- Guests ----------

/// <summary>GET /api/v1/guests. search matches name, email and phone. Search by document number is a POST (find-by-document) so the number never appears in a URL.</summary>
public class GuestListQuery : ListQuery
{
    public Guid? CompanyId { get; set; }
    public int? VipLevel { get; set; }
    public bool? IsActive { get; set; }
}

public sealed record GuestListItem(
    Guid Id, string? Title, string FirstName, string LastName, string? Email, string? PrimaryPhone, string? NationalityCode,
    string? CompanyName, int VipLevel, LoyaltyTier LoyaltyTier, bool IsActive, Guid? MergedIntoGuestId);

/// <summary>POST /api/v1/guests/find-by-document: exact document number, matched by its hash.</summary>
public sealed record FindByDocumentRequest(string Number);

public sealed record PhoneDto(PhoneType Type, string Number, bool IsPrimary);

public sealed record GuestRequest
{
    public string? Title { get; init; }
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string? Email { get; init; }
    public IReadOnlyList<PhoneDto> Phones { get; init; } = [];
    /// <summary>A walk-in with no email or phone.</summary>
    public bool NoContactDetails { get; init; }
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? City { get; init; }
    public string? State { get; init; }
    public string? Postcode { get; init; }
    public string? CountryCode { get; init; }
    public string? NationalityCode { get; init; }
    public DateOnly? DateOfBirth { get; init; }
    public string? LanguageCode { get; init; }
    public int VipLevel { get; init; }
    public Guid? CompanyId { get; init; }
    public bool MarketingConsent { get; init; }
    public string? MarketingConsentSource { get; init; }
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record GuestDetail(
    Guid Id, string? Title, string FirstName, string LastName, string? Email, IReadOnlyList<PhoneDto> Phones, bool NoContactDetails,
    string? AddressLine1, string? AddressLine2, string? City, string? State, string? Postcode, string? CountryCode,
    string? NationalityCode, DateOnly? DateOfBirth, string? LanguageCode, int VipLevel, Guid? CompanyId, string? CompanyName,
    bool MarketingConsent, DateTime? MarketingConsentAtUtc, string? MarketingConsentSource,
    LoyaltyTier LoyaltyTier, string? LoyaltyNumber, int LoyaltyPoints,
    bool IsActive, Guid? MergedIntoGuestId, DateTime? MergedAtUtc, DateTime CreatedAtUtc, uint Version);

/// <summary>Result of creating or updating a guest: never blocked by duplicates, but they are reported.</summary>
public sealed record GuestSaveResult(Guid Id, IReadOnlyList<PossibleDuplicate> PossibleDuplicates);

public sealed record PossibleDuplicate(
    Guid GuestId, string FullName, string? Email, string? Phone, DateOnly? DateOfBirth, int Score, DuplicateBand Band, IReadOnlyList<DuplicateRule> Rules);

/// <summary>A summary used in the duplicate queue and the merge screen.</summary>
public sealed record GuestSummary(
    Guid Id, string FullName, string? Email, string? Phone, DateOnly? DateOfBirth, string? NationalityCode, int DocumentCount, DateTime CreatedAtUtc);

// ---------- Identity documents ----------

/// <summary>Never contains the number: only the masked form. The full number and the scan have their own logged endpoints.</summary>
public sealed record IdentityDocumentItem(
    Guid Id, IdentityDocumentType Type, string IssuingCountryCode, DateOnly? ExpiryDate, string MaskedNumber,
    bool HasImage, string? ImageContentType, bool IsActive, DateTime CreatedAtUtc, uint Version);

/// <summary>Number is required when adding; on update leave it empty to keep the stored number.</summary>
public sealed record IdentityDocumentRequest
{
    public IdentityDocumentType Type { get; init; }
    public string IssuingCountryCode { get; init; } = string.Empty;
    public DateOnly? ExpiryDate { get; init; }
    public string? Number { get; init; }
    public uint Version { get; init; }
}

public sealed record RevealedDocumentNumber(Guid DocumentId, string Number);

// ---------- Preferences, communication, loyalty ----------

public sealed record PreferenceItem(Guid Id, PreferenceCategory Category, string Value, bool IsActive, DateTime CreatedAtUtc);

public sealed record PreferenceRequest(PreferenceCategory Category, string Value);

public sealed record CommunicationItem(
    Guid Id, CommunicationChannel Channel, CommunicationDirection Direction, string Subject, string? Body, DateTime OccurredAtUtc, string? LoggedBy);

public sealed record CommunicationRequest(CommunicationChannel Channel, CommunicationDirection Direction, string Subject, string? Body);

public sealed record LoyaltyRequest(LoyaltyTier Tier, string? Number, int Points, uint Version);

public sealed record LoyaltyNoteItem(Guid Id, string Text, DateTime CreatedAtUtc, string? CreatedBy, bool IsActive);

public sealed record LoyaltyNoteRequest(string Text);

/// <summary>Stay history (doc 5(b)). Empty until reservations exist; the shape is final.</summary>
public sealed record GuestStayItem(
    Guid ReservationId, string ConfirmationNumber, DateOnly Arrival, DateOnly Departure, int Nights,
    string RoomType, string? RoomNumber, string RatePlan, decimal Total, string CurrencyCode, string Status);

// ---------- Duplicates and merge ----------

public class DuplicateListQuery : ListQuery
{
    /// <summary>Lowest score to list; default and minimum 40.</summary>
    public int? MinScore { get; set; }
}

public sealed record DuplicatePairItem(GuestSummary GuestA, GuestSummary GuestB, int Score, DuplicateBand Band, IReadOnlyList<DuplicateRule> Rules);

public sealed record DismissDuplicateRequest(Guid GuestAId, Guid GuestBId);

/// <summary>
/// Merge <see cref="MergedGuestId"/> into the guest in the URL (the survivor). The survivor's values win except the fields in
/// <see cref="TakeFromMerged"/>. Versions guard against concurrent edits.
/// </summary>
public sealed record MergeGuestsRequest(Guid MergedGuestId, IReadOnlyList<MergeField> TakeFromMerged, uint SurvivorVersion, uint MergedVersion);

public sealed record MergeGuestsResult(
    Guid SurvivorId, Guid MergedGuestId, int DocumentsMoved, int PreferencesMoved, int CommunicationsMoved, int LoyaltyNotesMoved,
    int PhonesAdded, int OtherRecordsMoved);

// ---------- Setup: sources, segments, companies ----------

public class GuestSetupListQuery : ListQuery
{
    public bool? IsActive { get; set; }
}

public sealed record LookupItem(Guid Id, string Code, string Name, string? Description, int SortOrder, bool IsActive, uint Version);

public sealed record LookupRequest(string Code, string Name, string? Description, int SortOrder, bool IsActive = true, uint Version = 0);

public sealed record GeographicalSegmentItem(
    Guid Id, string Code, string Name, string? Description, int SortOrder, IReadOnlyList<string> Countries, bool IsActive, uint Version);

public sealed record GeographicalSegmentRequest(
    string Code, string Name, string? Description, int SortOrder, IReadOnlyList<string> Countries, bool IsActive = true, uint Version = 0);

public class CompanyListQuery : GuestSetupListQuery
{
    public CompanyType? Type { get; set; }
}

public sealed record CompanyItem(Guid Id, string Code, string Name, CompanyType Type, string? ContactName, string? ContactEmail,
    string? CountryCode, int GuestCount, bool IsActive, uint Version);

public sealed record CompanyDetail(
    Guid Id, string Code, string Name, CompanyType Type, string? RegistrationNo, string? SstRegistrationNo, string? IataNumber,
    string? AddressLine1, string? AddressLine2, string? City, string? State, string? Postcode, string? CountryCode,
    string? ContactName, string? ContactEmail, string? ContactPhone, decimal? CommissionPercent,
    Guid? DefaultSourceOfBusinessId, Guid? DefaultBusinessSegmentId, string? Notes, bool IsActive, uint Version);

public sealed record CompanyRequest
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public CompanyType Type { get; init; }
    public string? RegistrationNo { get; init; }
    public string? SstRegistrationNo { get; init; }
    public string? IataNumber { get; init; }
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? City { get; init; }
    public string? State { get; init; }
    public string? Postcode { get; init; }
    public string? CountryCode { get; init; }
    public string? ContactName { get; init; }
    public string? ContactEmail { get; init; }
    public string? ContactPhone { get; init; }
    public decimal? CommissionPercent { get; init; }
    public Guid? DefaultSourceOfBusinessId { get; init; }
    public Guid? DefaultBusinessSegmentId { get; init; }
    public string? Notes { get; init; }
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public static class IdentityDocumentLimits
{
    public const int MaxImageBytes = 5 * 1024 * 1024;
    public static readonly IReadOnlyList<string> ImageContentTypes = ["image/jpeg", "image/png", "application/pdf"];
}
