using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Security;
using Pms.Domain.Guests;
using D = Pms.Domain.Guests;
using W = Pms.Contracts.Guests;

namespace Pms.Application.Features.Guests;

// Per-property master data (doc 5(f)–(h)) and company / travel-agent profiles.
// Reading needs guests.read (the guest form uses them); changing needs guests.setup.

public enum LookupKind { SourceOfBusiness, BusinessSegment, GeographicalSegment }

internal static class GuestLookups
{
    public static string Label(this LookupKind kind) => kind switch
    {
        LookupKind.SourceOfBusiness => "Source of business",
        LookupKind.BusinessSegment => "Business segment",
        _ => "Geographic segment",
    };

    public static IQueryable<GuestLookup> Set(this IPmsDbContext db, LookupKind kind) => kind switch
    {
        LookupKind.SourceOfBusiness => db.SourcesOfBusiness,
        LookupKind.BusinessSegment => db.BusinessSegments,
        _ => db.GeographicalSegments,
    };

    public static LookupItem ToItem(this GuestLookup l) => new(l.Id, l.Code, l.Name, l.Description, l.SortOrder, l.IsActive, l.Version);

    /// <summary>
    /// Gives the selected property its starting lookups the first time they are needed (approved default 2).
    /// Each list is created only when the property has none at all, active or not.
    /// </summary>
    public static async Task EnsureDefaultsAsync(IPmsDbContext db, Guid propertyId, CancellationToken ct)
    {
        var changed = false;
        if (!await db.SourcesOfBusiness.AnyAsync(ct))
        {
            var i = 0;
            foreach (var (code, name) in GuestLookupDefaults.Sources) db.SourcesOfBusiness.Add(new SourceOfBusiness(propertyId, code, name, null, i += 10));
            changed = true;
        }
        if (!await db.BusinessSegments.AnyAsync(ct))
        {
            var i = 0;
            foreach (var (code, name) in GuestLookupDefaults.Segments) db.BusinessSegments.Add(new BusinessSegment(propertyId, code, name, null, i += 10));
            changed = true;
        }
        if (!await db.GeographicalSegments.AnyAsync(ct))
        {
            var i = 0;
            foreach (var (code, name, countries) in GuestLookupDefaults.Regions)
            {
                var seg = new GeographicalSegment(propertyId, code, name, null, i += 10);
                db.GeographicalSegments.Add(seg);
                foreach (var c in countries) db.GeographicalSegmentCountries.Add(new GeographicalSegmentCountry(propertyId, seg.Id, c));
            }
            changed = true;
        }
        if (changed) await db.SaveChangesAsync(ct);
    }
}

// ---------- Sources of business and business segments ----------

public sealed record GetLookupsQuery(LookupKind Kind) : PagedQuery, IRequest<PagedResponse<LookupItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Guests.Read;

    public static readonly SortMap<GuestLookup> Sorts = new("sortOrder",
        SortMap<GuestLookup>.Key("sortOrder", l => l.SortOrder).Then(l => l.Code),
        SortMap<GuestLookup>.Key("code", l => l.Code),
        SortMap<GuestLookup>.Key("name", l => l.Name));
}

internal sealed class GetLookupsQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetLookupsQuery, PagedResponse<LookupItem>>
{
    public async Task<PagedResponse<LookupItem>> Handle(GetLookupsQuery request, CancellationToken cancellationToken)
    {
        await GuestLookups.EnsureDefaultsAsync(db, currentUser.RequireProperty(), cancellationToken);
        var q = db.Set(request.Kind).AsNoTracking();
        if (request.IsActive is { } a) q = q.Where(l => l.IsActive == a);
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            q = q.Where(l => l.Code.ToLower().Contains(t) || l.Name.ToLower().Contains(t));
        }
        var page = await GetLookupsQuery.Sorts.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return page.Map(l => l.ToItem());
    }
}

public sealed record GetLookupQuery(LookupKind Kind, Guid Id) : IRequest<LookupItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetLookupQueryHandler(IPmsDbContext db) : IRequestHandler<GetLookupQuery, LookupItem>
{
    public async Task<LookupItem> Handle(GetLookupQuery request, CancellationToken cancellationToken) =>
        (await db.Set(request.Kind).AsNoTracking().SingleOrDefaultAsync(l => l.Id == request.Id, cancellationToken))?.ToItem()
        ?? throw new NotFoundException(request.Kind.Label(), request.Id);
}

public sealed record SaveLookupCommand(LookupKind Kind, Guid? Id, LookupRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Setup;
}

internal sealed class SaveLookupCommandValidator : AbstractValidator<SaveLookupCommand>
{
    public SaveLookupCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Kind).Must(k => k != LookupKind.GeographicalSegment).WithMessage("Use the geographic segment endpoint.");
        RuleFor(x => x.Data.Code).ValidCode()
            .MustAsync(async (x, code, ct) => !await db.Set(x.Kind).AnyAsync(l => l.Code == code.Trim().ToUpper() && l.Id != x.Id, ct))
            .WithMessage("Another entry already uses this code.").OverridePropertyName(nameof(LookupRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(LookupRequest.Name));
        RuleFor(x => x.Data.Description).MaximumLength(500).OverridePropertyName(nameof(LookupRequest.Description));
        RuleFor(x => x.Data.SortOrder).InclusiveBetween(0, 10_000).OverridePropertyName(nameof(LookupRequest.SortOrder));
    }
}

internal sealed class SaveLookupCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveLookupCommand, Guid>
{
    public async Task<Guid> Handle(SaveLookupCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        GuestLookup lookup;
        if (request.Id is { } id)
        {
            lookup = await db.Set(request.Kind).SingleOrDefaultAsync(l => l.Id == id, cancellationToken)
                     ?? throw new NotFoundException(request.Kind.Label(), id);
            if (lookup.Version != d.Version) throw new ConflictException("This entry was changed by someone else. Reload and try again.");
            lookup.Update(d.Code, d.Name, d.Description, d.SortOrder);
        }
        else
        {
            var propertyId = currentUser.RequireProperty();
            if (request.Kind == LookupKind.SourceOfBusiness)
            {
                var s = new SourceOfBusiness(propertyId, d.Code, d.Name, d.Description, d.SortOrder);
                db.SourcesOfBusiness.Add(s);
                lookup = s;
            }
            else
            {
                var s = new BusinessSegment(propertyId, d.Code, d.Name, d.Description, d.SortOrder);
                db.BusinessSegments.Add(s);
                lookup = s;
            }
        }
        lookup.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return lookup.Id;
    }
}

// ---------- Geographic segments ----------

public sealed record GetGeographicalSegmentsQuery : PagedQuery, IRequest<PagedResponse<GeographicalSegmentItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetGeographicalSegmentsQueryHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetGeographicalSegmentsQuery, PagedResponse<GeographicalSegmentItem>>
{
    public async Task<PagedResponse<GeographicalSegmentItem>> Handle(GetGeographicalSegmentsQuery request, CancellationToken cancellationToken)
    {
        await GuestLookups.EnsureDefaultsAsync(db, currentUser.RequireProperty(), cancellationToken);
        IQueryable<GuestLookup> q = db.GeographicalSegments.AsNoTracking();
        if (request.IsActive is { } a) q = q.Where(l => l.IsActive == a);
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            var code = term.Trim().ToUpperInvariant();
            q = q.Where(l => l.Code.ToLower().Contains(t) || l.Name.ToLower().Contains(t)
                             || db.GeographicalSegmentCountries.Any(c => c.SegmentId == l.Id && c.CountryCode == code));
        }
        var page = await GetLookupsQuery.Sorts.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        var ids = page.Items.Select(l => l.Id).ToList();
        var countries = (await db.GeographicalSegmentCountries.AsNoTracking().Where(c => ids.Contains(c.SegmentId)).ToListAsync(cancellationToken))
            .ToLookup(c => c.SegmentId, c => c.CountryCode);
        return page.Map(l => new GeographicalSegmentItem(l.Id, l.Code, l.Name, l.Description, l.SortOrder,
            countries[l.Id].Order(StringComparer.Ordinal).ToList(), l.IsActive, l.Version));
    }
}

public sealed record GetGeographicalSegmentQuery(Guid Id) : IRequest<GeographicalSegmentItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetGeographicalSegmentQueryHandler(IPmsDbContext db) : IRequestHandler<GetGeographicalSegmentQuery, GeographicalSegmentItem>
{
    public async Task<GeographicalSegmentItem> Handle(GetGeographicalSegmentQuery request, CancellationToken cancellationToken)
    {
        var l = await db.GeographicalSegments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Geographic segment", request.Id);
        var countries = await db.GeographicalSegmentCountries.AsNoTracking().Where(c => c.SegmentId == l.Id)
            .Select(c => c.CountryCode).OrderBy(c => c).ToListAsync(cancellationToken);
        return new GeographicalSegmentItem(l.Id, l.Code, l.Name, l.Description, l.SortOrder, countries, l.IsActive, l.Version);
    }
}

public sealed record SaveGeographicalSegmentCommand(Guid? Id, GeographicalSegmentRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Setup;
}

internal sealed class SaveGeographicalSegmentCommandValidator : AbstractValidator<SaveGeographicalSegmentCommand>
{
    public SaveGeographicalSegmentCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).ValidCode()
            .MustAsync(async (x, code, ct) => !await db.GeographicalSegments.AnyAsync(l => l.Code == code.Trim().ToUpper() && l.Id != x.Id, ct))
            .WithMessage("Another segment already uses this code.").OverridePropertyName(nameof(GeographicalSegmentRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(GeographicalSegmentRequest.Name));
        RuleFor(x => x.Data.Description).MaximumLength(500).OverridePropertyName(nameof(GeographicalSegmentRequest.Description));
        RuleFor(x => x.Data.SortOrder).InclusiveBetween(0, 10_000).OverridePropertyName(nameof(GeographicalSegmentRequest.SortOrder));
        RuleFor(x => x.Data.Countries).Custom((list, ctx) =>
        {
            var bad = list.Where(c => !Countries.IsValid(c)).ToList();
            if (bad.Count > 0) ctx.AddFailure(nameof(GeographicalSegmentRequest.Countries), $"Unknown country code(s): {string.Join(", ", bad)}.");
        });
        RuleFor(x => x.Data.Countries).CustomAsync(async (list, ctx, ct) =>
        {
            var codes = list.Select(c => c.Trim().ToUpperInvariant()).Distinct().ToList();
            var id = ctx.InstanceToValidate.Id;
            var taken = await db.GeographicalSegmentCountries.Where(c => codes.Contains(c.CountryCode) && c.SegmentId != id)
                .Join(db.GeographicalSegments, c => c.SegmentId, s => s.Id, (c, s) => new { c.CountryCode, s.Name })
                .ToListAsync(ct);
            foreach (var t in taken)
                ctx.AddFailure(nameof(GeographicalSegmentRequest.Countries), $"{t.CountryCode} is already in the segment \"{t.Name}\".");
        });
    }
}

internal sealed class SaveGeographicalSegmentCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveGeographicalSegmentCommand, Guid>
{
    public async Task<Guid> Handle(SaveGeographicalSegmentCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        GeographicalSegment seg;
        if (request.Id is { } id)
        {
            seg = await db.GeographicalSegments.SingleOrDefaultAsync(l => l.Id == id, cancellationToken) ?? throw new NotFoundException("Geographic segment", id);
            if (seg.Version != d.Version) throw new ConflictException("This segment was changed by someone else. Reload and try again.");
            seg.Update(d.Code, d.Name, d.Description, d.SortOrder);
        }
        else
        {
            seg = new GeographicalSegment(propertyId, d.Code, d.Name, d.Description, d.SortOrder);
            db.GeographicalSegments.Add(seg);
        }
        seg.SetActive(d.IsActive);

        // Countries are link rows: remove the ones dropped, add the new ones (both audited).
        var wanted = d.Countries.Select(c => c.Trim().ToUpperInvariant()).Distinct().ToHashSet();
        var current = await db.GeographicalSegmentCountries.Where(c => c.SegmentId == seg.Id).ToListAsync(cancellationToken);
        foreach (var c in current.Where(c => !wanted.Contains(c.CountryCode))) db.GeographicalSegmentCountries.Remove(c);
        foreach (var code in wanted.Where(w => current.All(c => c.CountryCode != w)))
            db.GeographicalSegmentCountries.Add(new GeographicalSegmentCountry(propertyId, seg.Id, code));

        await db.SaveChangesAsync(cancellationToken);
        return seg.Id;
    }
}

// ---------- Companies and travel agents ----------

public sealed record GetCompaniesQuery : PagedQuery, IRequest<PagedResponse<CompanyItem>>, IRequirePermission
{
    public W.CompanyType? Type { get; init; }
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Guests.Read;

    public static readonly SortMap<CompanyProfile> Sorts = new("name",
        SortMap<CompanyProfile>.Key("name", c => c.Name),
        SortMap<CompanyProfile>.Key("code", c => c.Code),
        SortMap<CompanyProfile>.Key("type", c => c.Type).Then(c => c.Name));
}

internal sealed record CompanyRow(Guid Id, string Code, string Name, D.CompanyType Type, string? ContactName, string? ContactEmail,
    string? CountryCode, int GuestCount, bool IsActive, uint Version)
{
    public CompanyItem ToItem() => new(Id, Code, Name, Type.Map<W.CompanyType>(), ContactName, ContactEmail, CountryCode, GuestCount, IsActive, Version);
}

internal sealed class GetCompaniesQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetCompaniesQuery, PagedResponse<CompanyItem>>
{
    public async Task<PagedResponse<CompanyItem>> Handle(GetCompaniesQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.CompanyProfiles.AsNoTracking();
        if (request.IsActive is { } a) q = q.Where(c => c.IsActive == a);
        if (request.Type is { } type)
        {
            var t = type.Map<D.CompanyType>();
            q = q.Where(c => c.Type == t);
        }
        if (request.Term is { } term)
        {
            var s = term.ToLower();
            q = q.Where(c => c.Code.ToLower().Contains(s) || c.Name.ToLower().Contains(s)
                             || (c.ContactName != null && c.ContactName.ToLower().Contains(s)) || (c.IataNumber != null && c.IataNumber.Contains(term)));
        }
        var page = await GetCompaniesQuery.Sorts.Apply(q, request)
            .Select(c => new CompanyRow(c.Id, c.Code, c.Name, c.Type, c.ContactName, c.ContactEmail, c.CountryCode,
                db.Guests.Count(g => g.CompanyId == c.Id && g.IsActive), c.IsActive, c.Version))
            .ToPagedResultAsync(request, cancellationToken);
        return page.Map(r => r.ToItem());
    }
}

public sealed record GetCompanyQuery(Guid Id) : IRequest<CompanyDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Read;
}

internal sealed class GetCompanyQueryHandler(IPmsDbContext db) : IRequestHandler<GetCompanyQuery, CompanyDetail>
{
    public async Task<CompanyDetail> Handle(GetCompanyQuery request, CancellationToken cancellationToken)
    {
        var c = await db.CompanyProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Company", request.Id);
        return new CompanyDetail(c.Id, c.Code, c.Name, c.Type.Map<W.CompanyType>(), c.RegistrationNo, c.SstRegistrationNo, c.IataNumber,
            c.AddressLine1, c.AddressLine2, c.City, c.State, c.Postcode, c.CountryCode, c.ContactName, c.ContactEmail, c.ContactPhone,
            c.CommissionPercent, c.DefaultSourceOfBusinessId, c.DefaultBusinessSegmentId, c.Notes, c.IsActive, c.Version);
    }
}

public sealed record SaveCompanyCommand(Guid? Id, CompanyRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Guests.Setup;
}

internal sealed class CompanyRequestValidator : AbstractValidator<CompanyRequest>
{
    public CompanyRequestValidator(IPmsDbContext db, Guid? id)
    {
        RuleFor(x => x.Code).ValidCode()
            .MustAsync(async (code, ct) => !await db.CompanyProfiles.AnyAsync(c => c.Code == code.Trim().ToUpper() && c.Id != id, ct))
            .WithMessage("Another company or agent already uses this code.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.RegistrationNo).MaximumLength(50);
        RuleFor(x => x.SstRegistrationNo).MaximumLength(50);
        RuleFor(x => x.IataNumber).Matches("^[0-9]{7,8}$").When(x => !string.IsNullOrWhiteSpace(x.IataNumber))
            .WithMessage("An IATA number has 7 or 8 digits.");
        RuleFor(x => x.AddressLine1).MaximumLength(200);
        RuleFor(x => x.AddressLine2).MaximumLength(200);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.State).MaximumLength(100);
        RuleFor(x => x.Postcode).MaximumLength(20);
        RuleFor(x => x.CountryCode).Country();
        RuleFor(x => x.ContactName).MaximumLength(200);
        RuleFor(x => x.ContactEmail).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.ContactEmail));
        RuleFor(x => x.ContactPhone).Matches(GuestRules.PhonePattern).When(x => !string.IsNullOrWhiteSpace(x.ContactPhone))
            .WithMessage("Enter a phone number (digits, spaces, + ( ) - .).");
        RuleFor(x => x.CommissionPercent).InclusiveBetween(0, 100).PrecisionScale(5, 2, true).When(x => x.CommissionPercent is not null);
        RuleFor(x => x.DefaultSourceOfBusinessId)
            .MustAsync(async (v, ct) => await db.SourcesOfBusiness.AnyAsync(s => s.Id == v, ct)).When(x => x.DefaultSourceOfBusinessId is not null)
            .WithMessage("Choose a source of business.");
        RuleFor(x => x.DefaultBusinessSegmentId)
            .MustAsync(async (v, ct) => await db.BusinessSegments.AnyAsync(s => s.Id == v, ct)).When(x => x.DefaultBusinessSegmentId is not null)
            .WithMessage("Choose a business segment.");
        RuleFor(x => x.Notes).MaximumLength(2000);
    }
}

internal sealed class SaveCompanyCommandValidator : AbstractValidator<SaveCompanyCommand>
{
    public SaveCompanyCommandValidator(IPmsDbContext db) =>
        RuleFor(x => x.Data).CustomAsync(async (data, ctx, ct) =>
        {
            var result = await new CompanyRequestValidator(db, ctx.InstanceToValidate.Id).ValidateAsync(data, ct);
            foreach (var e in result.Errors) ctx.AddFailure(e.PropertyName, e.ErrorMessage);
        });
}

internal sealed class SaveCompanyCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveCompanyCommand, Guid>
{
    public async Task<Guid> Handle(SaveCompanyCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var type = d.Type.Map<D.CompanyType>();
        CompanyProfile c;
        if (request.Id is { } id)
        {
            c = await db.CompanyProfiles.SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new NotFoundException("Company", id);
            if (c.Version != d.Version) throw new ConflictException("This profile was changed by someone else. Reload and try again.");
            c.SetIdentity(d.Code, d.Name, type);
        }
        else
        {
            c = new CompanyProfile(currentUser.RequireProperty(), d.Code, d.Name, type);
            db.CompanyProfiles.Add(c);
        }
        c.SetRegistration(d.RegistrationNo, d.SstRegistrationNo, d.IataNumber);
        c.SetAddress(d.AddressLine1, d.AddressLine2, d.City, d.State, d.Postcode, d.CountryCode);
        c.SetContact(d.ContactName, d.ContactEmail, d.ContactPhone);
        c.SetCommercial(d.CommissionPercent, d.DefaultSourceOfBusinessId, d.DefaultBusinessSegmentId, d.Notes);
        c.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return c.Id;
    }
}
