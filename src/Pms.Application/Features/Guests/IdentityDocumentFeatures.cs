using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Guests;
using D = Pms.Domain.Guests;
using W = Pms.Contracts.Guests;

namespace Pms.Application.Features.Guests;

// Identity documents (doc 8(d)(1)). Numbers are encrypted (AES-256-GCM), hashed (HMAC) for matching and masked for display.
// The full number and the scan are only returned by their own endpoints, which need guests.identity.read and are logged.

/// <summary>Recognises an upload by its leading bytes, never by its name or the declared content type.</summary>
public static class FileSniffer
{
    public static string? DetectContentType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "image/jpeg";
        if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (data.Length >= 5 && data[..5].SequenceEqual("%PDF-"u8)) return "application/pdf";
        return null;
    }

    public static string Extension(string contentType) => contentType switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "application/pdf" => ".pdf",
        _ => ".bin",
    };
}

/// <summary>An uploaded scan as the API received it.</summary>
public sealed record UploadedFile(byte[] Content);

internal static class IdentityDocumentMapping
{
    public static IdentityDocumentItem ToItem(this GuestIdentityDocument d) => new(
        d.Id, d.Type.Map<W.IdentityDocumentType>(), d.IssuingCountryCode, d.ExpiryDate, d.MaskedNumber, d.HasImage, d.ImageContentType,
        d.IsActive, d.CreatedAtUtc, d.Version);
}

internal sealed class IdentityDocumentRequestValidator : AbstractValidator<IdentityDocumentRequest>
{
    public IdentityDocumentRequestValidator(bool numberRequired)
    {
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.IssuingCountryCode).NotEmpty().Must(Countries.IsValid).WithMessage("Choose the issuing country.");
        RuleFor(x => x.Number).NotEmpty().When(_ => numberRequired).WithMessage("Enter the document number.");
        RuleFor(x => x.Number!)
            .Must(n => GuestMatching.DocumentNumberKey(n).Length is >= 4 and <= 32)
            .When(x => !string.IsNullOrWhiteSpace(x.Number))
            .WithMessage("A document number has 4–32 letters or digits.");
    }
}

internal static class UploadRules
{
    public static IRuleBuilderOptionsConditions<T, UploadedFile?> ValidScan<T>(this IRuleBuilder<T, UploadedFile?> rule) =>
        rule.Custom((file, ctx) =>
        {
            if (file is null) return;
            if (file.Content.Length == 0) ctx.AddFailure("Image", "The file is empty.");
            else if (file.Content.Length > IdentityDocumentLimits.MaxImageBytes) ctx.AddFailure("Image", "The scan must be 5 MB or smaller.");
            else if (FileSniffer.DetectContentType(file.Content) is null) ctx.AddFailure("Image", "Upload a JPEG, PNG or PDF file.");
        });
}

// ---------- List ----------

public sealed record GetIdentityDocumentsQuery(Guid GuestId, bool IncludeInactive = false) : IRequest<IReadOnlyList<IdentityDocumentItem>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetIdentityDocumentsQueryHandler(IPmsDbContext db) : IRequestHandler<GetIdentityDocumentsQuery, IReadOnlyList<IdentityDocumentItem>>
{
    public async Task<IReadOnlyList<IdentityDocumentItem>> Handle(GetIdentityDocumentsQuery request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: false, cancellationToken);
        var docs = await db.GuestIdentityDocuments.AsNoTracking()
            .Where(d => d.GuestId == request.GuestId && (request.IncludeInactive || d.IsActive))
            .OrderByDescending(d => d.IsActive).ThenByDescending(d => d.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        return docs.Select(d => d.ToItem()).ToList();
    }
}

// ---------- Add / update ----------

public sealed record SaveIdentityDocumentCommand(Guid GuestId, Guid? DocumentId, IdentityDocumentRequest Data, UploadedFile? Image)
    : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class SaveIdentityDocumentCommandValidator : AbstractValidator<SaveIdentityDocumentCommand>
{
    public SaveIdentityDocumentCommandValidator()
    {
        RuleFor(x => x.Data).Flat(new IdentityDocumentRequestValidator(numberRequired: true)).When(x => x.DocumentId is null);
        RuleFor(x => x.Data).Flat(new IdentityDocumentRequestValidator(numberRequired: false)).When(x => x.DocumentId is not null);
        RuleFor(x => x.Image).ValidScan();
    }
}

internal sealed class SaveIdentityDocumentCommandHandler(
    IPmsDbContext db, ICurrentUser currentUser, ISensitiveDataProtector protector, IDocumentBlobStore blobs)
    : IRequestHandler<SaveIdentityDocumentCommand, Guid>
{
    public async Task<Guid> Handle(SaveIdentityDocumentCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var guest = await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken);
        GuestIdentityDocument doc;
        if (request.DocumentId is { } docId)
        {
            doc = await db.GuestIdentityDocuments.SingleOrDefaultAsync(x => x.Id == docId && x.GuestId == guest.Id, cancellationToken)
                  ?? throw new NotFoundException("Identity document", docId);
            if (doc.Version != d.Version) throw new ConflictException("This document was changed by someone else. Reload and try again.");
            if (!doc.IsActive) throw new ConflictException("This document has been removed. Add it again instead.");
            doc.SetDetails(d.Type.Map<D.IdentityDocumentType>(), d.IssuingCountryCode, d.ExpiryDate);
        }
        else
        {
            doc = new GuestIdentityDocument(currentUser.RequireProperty(), guest.Id, d.Type.Map<D.IdentityDocumentType>(), d.IssuingCountryCode, d.ExpiryDate);
            db.GuestIdentityDocuments.Add(doc);
        }

        if (!string.IsNullOrWhiteSpace(d.Number))
        {
            var key = GuestMatching.DocumentNumberKey(d.Number);
            var hash = protector.Hash(key);
            if (await db.GuestIdentityDocuments.AnyAsync(x => x.GuestId == guest.Id && x.IsActive && x.NumberHash == hash && x.Id != doc.Id, cancellationToken))
                throw new ConflictException("This guest already has this document.");
            doc.SetNumber(protector.Encrypt(key, doc.Id), hash, GuestMatching.Mask(key));
        }

        if (request.Image is { } image)
        {
            // Encrypt with a fresh key, store under a random name, then record the name and the wrapped key on the row.
            // If the database save fails the orphaned blob is still encrypted and unreferenced.
            var contentType = FileSniffer.DetectContentType(image.Content)!;
            var (ciphertext, wrappedKey) = protector.EncryptFile(image.Content, doc.Id);
            var blobName = Guid.NewGuid().ToString("N");
            await blobs.SaveAsync(blobName, ciphertext, cancellationToken);
            doc.AttachImage(blobName, contentType, image.Content.Length, wrappedKey);
        }

        await db.SaveChangesAsync(cancellationToken);
        return doc.Id;
    }
}

public sealed record DeactivateIdentityDocumentCommand(Guid GuestId, Guid DocumentId) : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Update;
}

internal sealed class DeactivateIdentityDocumentCommandHandler(IPmsDbContext db) : IRequestHandler<DeactivateIdentityDocumentCommand>
{
    public async Task Handle(DeactivateIdentityDocumentCommand request, CancellationToken cancellationToken)
    {
        await db.RequireGuestAsync(request.GuestId, forChange: true, cancellationToken);
        var doc = await db.GuestIdentityDocuments.SingleOrDefaultAsync(x => x.Id == request.DocumentId && x.GuestId == request.GuestId, cancellationToken)
                  ?? throw new NotFoundException("Identity document", request.DocumentId);
        doc.SetActive(false);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---------- Sensitive reads (logged) ----------

public sealed record RevealIdentityDocumentNumberCommand(Guid GuestId, Guid DocumentId) : IRequest<RevealedDocumentNumber>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.IdentityRead;
}

internal sealed class RevealIdentityDocumentNumberCommandHandler(
    IPmsDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, ISensitiveDataProtector protector)
    : IRequestHandler<RevealIdentityDocumentNumberCommand, RevealedDocumentNumber>
{
    public async Task<RevealedDocumentNumber> Handle(RevealIdentityDocumentNumberCommand request, CancellationToken cancellationToken)
    {
        var doc = await db.GuestIdentityDocuments.AsNoTracking()
                      .SingleOrDefaultAsync(x => x.Id == request.DocumentId && x.GuestId == request.GuestId, cancellationToken)
                  ?? throw new NotFoundException("Identity document", request.DocumentId);
        var number = protector.Decrypt(doc.NumberCiphertext, doc.Id);
        GuestAudit.Add(db, currentUser, clock, nameof(GuestIdentityDocument), doc.Id, AuditAction.SensitiveRead,
            new { What = "DocumentNumber", doc.GuestId, doc.MaskedNumber });
        await db.SaveChangesAsync(cancellationToken);
        return new RevealedDocumentNumber(doc.Id, number);
    }
}

public sealed record IdentityDocumentImage(byte[] Content, string ContentType, string FileName);

public sealed record GetIdentityDocumentImageCommand(Guid GuestId, Guid DocumentId, bool Download) : IRequest<IdentityDocumentImage>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.IdentityRead;
}

internal sealed class GetIdentityDocumentImageCommandHandler(
    IPmsDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, ISensitiveDataProtector protector, IDocumentBlobStore blobs)
    : IRequestHandler<GetIdentityDocumentImageCommand, IdentityDocumentImage>
{
    public async Task<IdentityDocumentImage> Handle(GetIdentityDocumentImageCommand request, CancellationToken cancellationToken)
    {
        var doc = await db.GuestIdentityDocuments.AsNoTracking()
                      .SingleOrDefaultAsync(x => x.Id == request.DocumentId && x.GuestId == request.GuestId, cancellationToken)
                  ?? throw new NotFoundException("Identity document", request.DocumentId);
        if (doc.ImageBlobName is null || doc.ImageWrappedKey is null) throw new NotFoundException("Scan of identity document", request.DocumentId);
        var stored = await blobs.ReadAsync(doc.ImageBlobName, cancellationToken)
                     ?? throw new NotFoundException("Scan of identity document", request.DocumentId);
        var content = protector.DecryptFile(stored, doc.ImageWrappedKey, doc.Id);
        GuestAudit.Add(db, currentUser, clock, nameof(GuestIdentityDocument), doc.Id, AuditAction.SensitiveRead,
            new { What = request.Download ? "ScanDownload" : "ScanView", doc.GuestId, doc.MaskedNumber });
        await db.SaveChangesAsync(cancellationToken);
        var type = doc.ImageContentType ?? "application/octet-stream";
        return new IdentityDocumentImage(content, type, $"id-document-{doc.Id:N}{FileSniffer.Extension(type)}");
    }
}
