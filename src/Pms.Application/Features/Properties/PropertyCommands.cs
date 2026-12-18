using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.Properties;
using Pms.Contracts.Security;
using Pms.Domain.Properties;

namespace Pms.Application.Features.Properties;

/// <summary>Settings of one property. Only the property selected with X-Property-Id can be read or edited.</summary>
public sealed record GetPropertyQuery(Guid Id) : IRequest<PropertyDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

public sealed record UpdatePropertyCommand : PropertySettings, IRequest, IRequirePermission
{
    public UpdatePropertyCommand(Guid id, UpdatePropertyRequest request) : base(request)
    {
        Id = id;
        Version = request.Version;
    }

    public Guid Id { get; init; }
    public uint Version { get; init; }
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

/// <summary>Creates another property. Only users with access to all properties may do this.</summary>
public sealed record CreatePropertyCommand : PropertySettings, IRequest<Guid>, IRequirePermission
{
    public CreatePropertyCommand(CreatePropertyRequest request) : base(request) => Code = request.Code;

    public string Code { get; init; }
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

internal static class PropertyRules
{
    private static readonly HashSet<string> Currencies = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
        .Select(c =>
        {
            try { return new RegionInfo(c.Name).ISOCurrencySymbol; }
            catch (ArgumentException) { return null; }
        })
        .Where(c => c is { Length: 3 })
        .Select(c => c!)
        .ToHashSet(StringComparer.Ordinal);

    public static bool IsIsoCurrency(string? code) => code is not null && Currencies.Contains(code.Trim().ToUpperInvariant());

    public static bool IsIanaTimeZone(string? id) =>
        !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out var tz) && tz.HasIanaId;

    public static Guid RequireProperty(this ICurrentUser user) => user.PropertyId ?? throw new PropertyRequiredException();

    public static ValidationException Invalid(string field, string message) => new([new ValidationFailure(field, message)]);
}

internal abstract class PropertySettingsValidator<T> : AbstractValidator<T> where T : PropertySettings
{
    public PropertySettingsValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.LegalName).MaximumLength(200);
        RuleFor(x => x.AddressLine1).MaximumLength(200);
        RuleFor(x => x.AddressLine2).MaximumLength(200);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.State).MaximumLength(100);
        RuleFor(x => x.Postcode).MaximumLength(20);
        RuleFor(x => x.CountryCode).Matches("^[A-Za-z]{2}$").When(x => !string.IsNullOrWhiteSpace(x.CountryCode))
            .WithMessage("Use a two-letter ISO country code, e.g. MY.");
        RuleFor(x => x.Phone).MaximumLength(40);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Website).MaximumLength(256)
            .Must(w => Uri.TryCreate(w, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
            .When(x => !string.IsNullOrWhiteSpace(x.Website)).WithMessage("Enter a full web address starting with https://.");
        RuleFor(x => x.TimeZoneId).Must(PropertyRules.IsIanaTimeZone)
            .WithMessage("Enter an IANA time zone, e.g. Asia/Kuala_Lumpur.");
        RuleFor(x => x.CurrencyCode).Must(PropertyRules.IsIsoCurrency).WithMessage("Enter an ISO 4217 currency code, e.g. MYR.");
        RuleFor(x => x.SstRegistrationNo).MaximumLength(64);
        RuleFor(x => x.TourismTaxRegistrationNo).MaximumLength(64);
        RuleFor(x => x.CompanyRegistrationNo).MaximumLength(64);
    }
}

internal sealed class UpdatePropertyCommandValidator : PropertySettingsValidator<UpdatePropertyCommand>;

internal sealed class CreatePropertyCommandValidator : PropertySettingsValidator<CreatePropertyCommand>
{
    public CreatePropertyCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Code).NotEmpty().Matches("^[A-Za-z0-9_-]{2,16}$").WithMessage("Code must be 2–16 letters, digits, _ or -.")
            .MustAsync(async (code, ct) => !await db.Properties.AnyAsync(p => p.Code == code.Trim().ToUpper(), ct))
            .WithMessage("That property code is already used.");
    }
}

internal sealed class GetPropertyQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetPropertyQuery, PropertyDetail>
{
    public async Task<PropertyDetail> Handle(GetPropertyQuery request, CancellationToken cancellationToken)
    {
        if (request.Id != currentUser.RequireProperty())
            throw ForbiddenAccessException.Because("Select this property (X-Property-Id) to view its settings.");

        var p = await db.Properties.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Property", request.Id);
        var locked = await db.RoomTypes.AnyAsync(cancellationToken); // query filter: this property only

        return new PropertyDetail
        {
            Id = p.Id, Code = p.Code, IsActive = p.IsActive, CurrencyLocked = locked, Version = p.Version,
            Name = p.Name, LegalName = p.LegalName,
            AddressLine1 = p.AddressLine1, AddressLine2 = p.AddressLine2, City = p.City, State = p.State, Postcode = p.Postcode, CountryCode = p.CountryCode,
            Phone = p.Phone, Email = p.Email, Website = p.Website,
            TimeZoneId = p.TimeZoneId, CurrencyCode = p.CurrencyCode,
            CheckInTime = p.CheckInTime, CheckOutTime = p.CheckOutTime, NightAuditCutoffTime = p.NightAuditCutoffTime,
            SstRegistrationNo = p.SstRegistrationNo, TourismTaxRegistrationNo = p.TourismTaxRegistrationNo, CompanyRegistrationNo = p.CompanyRegistrationNo,
        };
    }
}

internal sealed class UpdatePropertyCommandHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDate)
    : IRequestHandler<UpdatePropertyCommand>
{
    public async Task Handle(UpdatePropertyCommand request, CancellationToken cancellationToken)
    {
        if (request.Id != currentUser.RequireProperty())
            throw ForbiddenAccessException.Because("Select this property (X-Property-Id) to edit its settings.");

        var property = await db.Properties.SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                       ?? throw new NotFoundException("Property", request.Id);
        if (property.Version != request.Version)
            throw new ConflictException("These settings were changed by someone else. Reload and try again.");

        var currency = request.CurrencyCode.Trim().ToUpperInvariant();
        if (currency != property.CurrencyCode && await db.RoomTypes.AnyAsync(cancellationToken))
            throw PropertyRules.Invalid(nameof(request.CurrencyCode), "The currency cannot change once room types have rates in it.");

        var timeZoneChanged = property.TimeZoneId != request.TimeZoneId.Trim();
        PropertyMapping.Apply(property, request);
        property.ChangeCurrency(currency);

        await db.SaveChangesAsync(cancellationToken);
        if (timeZoneChanged) businessDate.Invalidate(property.Id);
    }
}

internal sealed class CreatePropertyCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<CreatePropertyCommand, Guid>
{
    public async Task<Guid> Handle(CreatePropertyCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId ?? throw ForbiddenAccessException.Because("Only users can create properties.");
        var allProperties = await db.Users.Where(u => u.Id == userId).Select(u => u.HasAllProperties).SingleOrDefaultAsync(cancellationToken);
        if (!allProperties) throw ForbiddenAccessException.Because("Only users with access to all properties can create a property.");

        var property = new Property(request.Code, request.Name, request.TimeZoneId.Trim(), request.CurrencyCode.Trim());
        PropertyMapping.Apply(property, request);
        db.Properties.Add(property);
        await db.SaveChangesAsync(cancellationToken);
        return property.Id;
    }
}

internal static class PropertyMapping
{
    public static void Apply(Property property, PropertySettings s)
    {
        property.UpdateDetails(s.Name, s.LegalName, s.AddressLine1, s.AddressLine2, s.City, s.State, s.Postcode, s.CountryCode,
            s.Phone, s.Email, s.Website, s.SstRegistrationNo, s.TourismTaxRegistrationNo, s.CompanyRegistrationNo);
        property.SetTimes(s.CheckInTime, s.CheckOutTime, s.NightAuditCutoffTime);
        property.SetTimeZone(s.TimeZoneId);
    }
}
