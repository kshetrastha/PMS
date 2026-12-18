using Pms.Contracts.Common;
using Pms.Contracts.Guests;

namespace Pms.Application.Features.Guests;

/// <summary>
/// Field and file encryption for identity documents. AES-256-GCM with keys from secrets (never appsettings);
/// the associated data binds each ciphertext to its document id, so a value copied to another row does not decrypt.
/// </summary>
public interface ISensitiveDataProtector
{
    byte[] Encrypt(string plaintext, Guid associatedId);
    string Decrypt(byte[] ciphertext, Guid associatedId);
    /// <summary>HMAC-SHA256 (separate key) of an already-normalised value, as lower-case hex.</summary>
    string Hash(string normalisedValue);

    /// <summary>Encrypts a file with a fresh random key; returns the ciphertext and that key wrapped by the master key.</summary>
    (byte[] Ciphertext, byte[] WrappedKey) EncryptFile(ReadOnlySpan<byte> content, Guid associatedId);
    byte[] DecryptFile(byte[] ciphertext, byte[] wrappedKey, Guid associatedId);
}

/// <summary>Storage for encrypted identity-document scans. Names are random; content is already encrypted by the caller.</summary>
public interface IDocumentBlobStore
{
    Task SaveAsync(string name, byte[] content, CancellationToken cancellationToken);
    Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken);
}

/// <summary>The duplicate queue (doc 5(e)), computed in the database for the selected property.</summary>
public interface IGuestDuplicateFinder
{
    Task<PagedResponse<DuplicatePairRow>> FindAsync(Guid propertyId, int minScore, int page, int pageSize, CancellationToken cancellationToken);
}

public sealed record DuplicatePairRow(Guid GuestAId, Guid GuestBId, int Score, IReadOnlyList<string> Rules);

/// <summary>Stay history (doc 5(b)). The reservations module supplies the real implementation; until then it is empty.</summary>
public interface IGuestStayHistoryProvider
{
    Task<PagedResponse<GuestStayItem>> GetStaysAsync(Guid guestId, int page, int pageSize, CancellationToken cancellationToken);
}


/// <summary>
/// Later modules (reservations, folios…) implement this so a merge re-points their rows to the survivor, inside the same
/// transaction, through EF (so every moved row is audited). Return how many rows were moved.
/// </summary>
public interface IGuestMergeParticipant
{
    string Name { get; }
    Task<int> MoveAsync(Guid fromGuestId, Guid toGuestId, CancellationToken cancellationToken);
}
