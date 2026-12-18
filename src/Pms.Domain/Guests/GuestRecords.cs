using Pms.Domain.Common;

namespace Pms.Domain.Guests;

public enum IdentityDocumentType { Passport, NationalId, DrivingLicence, Other }

/// <summary>
/// An identity document (doc 8(d)(1); captured at check-in later). The number is stored three ways and never in clear:
/// AES-256-GCM ciphertext, an HMAC hash for matching and search, and a masked form for display. The optional scan lives
/// in encrypted blob storage under a random name; its per-file key is stored here wrapped by the master key.
/// </summary>
public class GuestIdentityDocument : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private GuestIdentityDocument() { }

    public GuestIdentityDocument(Guid propertyId, Guid guestId, IdentityDocumentType type, string issuingCountryCode, DateOnly? expiryDate)
    {
        PropertyId = propertyId;
        GuestId = guestId;
        SetDetails(type, issuingCountryCode, expiryDate);
    }

    public Guid PropertyId { get; private set; }
    public Guid GuestId { get; private set; }
    public IdentityDocumentType Type { get; private set; }
    public string IssuingCountryCode { get; private set; } = default!;
    public DateOnly? ExpiryDate { get; private set; }

    [AuditIgnore] public byte[] NumberCiphertext { get; private set; } = [];
    [AuditIgnore] public string NumberHash { get; private set; } = default!;
    /// <summary>Safe to show and to audit: "•••••1234".</summary>
    public string MaskedNumber { get; private set; } = default!;

    /// <summary>Random blob name (no personal data). Null when no scan.</summary>
    public string? ImageBlobName { get; private set; }
    public string? ImageContentType { get; private set; }
    public int? ImageSizeBytes { get; private set; }
    [AuditIgnore] public byte[]? ImageWrappedKey { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public bool HasImage => ImageBlobName is not null;

    public void SetDetails(IdentityDocumentType type, string issuingCountryCode, DateOnly? expiryDate)
    {
        if (string.IsNullOrWhiteSpace(issuingCountryCode) || issuingCountryCode.Trim().Length != 2)
            throw new DomainException("Choose the issuing country.");
        Type = type;
        IssuingCountryCode = issuingCountryCode.Trim().ToUpperInvariant();
        ExpiryDate = expiryDate;
    }

    /// <summary>Stores the protected forms of the number. The caller encrypts and hashes; the domain never sees keys.</summary>
    public void SetNumber(byte[] ciphertext, string hash, string masked)
    {
        if (ciphertext.Length == 0 || string.IsNullOrEmpty(hash)) throw new DomainException("The document number is missing.");
        NumberCiphertext = ciphertext;
        NumberHash = hash;
        MaskedNumber = masked;
    }

    public void AttachImage(string blobName, string contentType, int sizeBytes, byte[] wrappedKey)
    {
        ImageBlobName = blobName;
        ImageContentType = contentType;
        ImageSizeBytes = sizeBytes;
        ImageWrappedKey = wrappedKey;
    }

    public void MoveTo(Guid guestId) => GuestId = guestId;

    public void SetActive(bool active) => IsActive = active;
}

public enum PreferenceCategory { Room, Bed, Pillow, Floor, View, Smoking, Diet, Allergy, Newspaper, Amenity, Other }

/// <summary>A guest preference (doc 5(c), 8(d)(2)): a category and a free-text value. Deactivated, never deleted.</summary>
public class GuestPreference : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxValueLength = 200;

    private GuestPreference() { }

    public GuestPreference(Guid propertyId, Guid guestId, PreferenceCategory category, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainException("Enter the preference.");
        PropertyId = propertyId;
        GuestId = guestId;
        Category = category;
        Value = value.Trim();
    }

    public Guid PropertyId { get; private set; }
    public Guid GuestId { get; private set; }
    public PreferenceCategory Category { get; private set; }
    public string Value { get; private set; } = default!;

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public bool SameAs(PreferenceCategory category, string value) =>
        Category == category && string.Equals(Value, value.Trim(), StringComparison.OrdinalIgnoreCase);

    public void MoveTo(Guid guestId) => GuestId = guestId;

    public void SetActive(bool active) => IsActive = active;
}

public enum CommunicationChannel { Email, Sms, Phone, WhatsApp, InPerson }

public enum CommunicationDirection { Inbound, Outbound }

/// <summary>
/// One contact with the guest (doc 8(d)(3)). Append-only: there is no edit or delete; a correction is a new entry.
/// The only change allowed is moving it to the surviving profile in a merge.
/// </summary>
public class CommunicationLogEntry : BaseEntity, IPropertyScoped
{
    public const int MaxSubjectLength = 200;
    public const int MaxBodyLength = 4000;

    private CommunicationLogEntry() { }

    public CommunicationLogEntry(Guid propertyId, Guid guestId, CommunicationChannel channel, CommunicationDirection direction,
        string subject, string? body, DateTime occurredAtUtc, Guid? loggedBy, Guid? reservationId = null)
    {
        if (string.IsNullOrWhiteSpace(subject)) throw new DomainException("Enter a subject.");
        PropertyId = propertyId;
        GuestId = guestId;
        Channel = channel;
        Direction = direction;
        Subject = subject.Trim();
        Body = Text.Clean(body);
        OccurredAtUtc = occurredAtUtc;
        LoggedBy = loggedBy;
        ReservationId = reservationId;
    }

    public Guid PropertyId { get; private set; }
    public Guid GuestId { get; private set; }
    public CommunicationChannel Channel { get; private set; }
    public CommunicationDirection Direction { get; private set; }
    public string Subject { get; private set; } = default!;
    public string? Body { get; private set; }
    /// <summary>Set by the server (the time the entry was logged).</summary>
    public DateTime OccurredAtUtc { get; private set; }
    public Guid? LoggedBy { get; private set; }
    /// <summary>For the reservations module; not used yet.</summary>
    public Guid? ReservationId { get; private set; }

    public void MoveTo(Guid guestId) => GuestId = guestId;
}

/// <summary>A free-text loyalty note (doc 5(d)). Added, or deactivated; never edited or deleted.</summary>
public class LoyaltyNote : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxTextLength = 2000;

    private LoyaltyNote() { }

    public LoyaltyNote(Guid propertyId, Guid guestId, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("Enter the note.");
        PropertyId = propertyId;
        GuestId = guestId;
        Text = text.Trim();
    }

    public Guid PropertyId { get; private set; }
    public Guid GuestId { get; private set; }
    public string Text { get; private set; } = default!;

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void MoveTo(Guid guestId) => GuestId = guestId;

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>A pair someone marked "not a duplicate". Stored with the lower id first so each pair has one row.</summary>
public class GuestDuplicateDismissal : BaseEntity, IPropertyScoped
{
    private GuestDuplicateDismissal() { }

    public GuestDuplicateDismissal(Guid propertyId, Guid guestA, Guid guestB)
    {
        if (guestA == guestB) throw new DomainException("Choose two different guests.");
        PropertyId = propertyId;
        (GuestAId, GuestBId) = Order(guestA, guestB);
    }

    public Guid PropertyId { get; private set; }
    public Guid GuestAId { get; private set; }
    public Guid GuestBId { get; private set; }

    /// <summary>The same order PostgreSQL uses for uuid (byte order), so SQL "a &lt; b" agrees.</summary>
    public static (Guid A, Guid B) Order(Guid x, Guid y) =>
        CompareUuid(x, y) <= 0 ? (x, y) : (y, x);

    public static int CompareUuid(Guid x, Guid y)
    {
        Span<byte> a = stackalloc byte[16];
        Span<byte> b = stackalloc byte[16];
        x.TryWriteBytes(a, bigEndian: true, out _);
        y.TryWriteBytes(b, bigEndian: true, out _);
        return a.SequenceCompareTo(b);
    }
}
