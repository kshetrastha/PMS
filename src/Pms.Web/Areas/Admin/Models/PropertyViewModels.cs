using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Properties;

namespace Pms.Web.Areas.Admin.Models;

/// <summary>
/// Property settings form, used by the full-page settings screen (edit) and the "New property" modal (create).
/// DataAnnotations are client hints only; the API validates.
/// </summary>
public sealed class PropertyFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    public bool CurrencyLocked { get; set; }

    [StringLength(16, MinimumLength = 2), RegularExpression("^[A-Za-z0-9_-]+$", ErrorMessage = "Letters, digits, _ or - only.")]
    public string? Code { get; set; }

    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [StringLength(200), Display(Name = "Legal name")] public string? LegalName { get; set; }

    [StringLength(200), Display(Name = "Address line 1")] public string? AddressLine1 { get; set; }
    [StringLength(200), Display(Name = "Address line 2")] public string? AddressLine2 { get; set; }
    [StringLength(100)] public string? City { get; set; }
    [StringLength(100), Display(Name = "State")] public string? State { get; set; }
    [StringLength(20)] public string? Postcode { get; set; }
    // A dropdown: no length hint, since jQuery Validate counts the selected options of a <select>. The API validates the code.
    [Display(Name = "Country")] public string? CountryCode { get; set; }

    [StringLength(40), Phone] public string? Phone { get; set; }
    [StringLength(256), EmailAddress] public string? Email { get; set; }
    [StringLength(256), Url] public string? Website { get; set; }

    [Required, Display(Name = "Time zone")] public string TimeZoneId { get; set; } = "Asia/Kuala_Lumpur";
    [Required, StringLength(3, MinimumLength = 3), Display(Name = "Currency")] public string CurrencyCode { get; set; } = "MYR";

    [Display(Name = "Check-in time")] public TimeOnly CheckInTime { get; set; } = new(15, 0);
    [Display(Name = "Check-out time")] public TimeOnly CheckOutTime { get; set; } = new(12, 0);
    [Display(Name = "Night audit cut-off")] public TimeOnly NightAuditCutoffTime { get; set; } = new(3, 0);

    [StringLength(64), Display(Name = "SST registration no.")] public string? SstRegistrationNo { get; set; }
    [StringLength(64), Display(Name = "Tourism tax registration no.")] public string? TourismTaxRegistrationNo { get; set; }
    [StringLength(64), Display(Name = "Company registration no.")] public string? CompanyRegistrationNo { get; set; }

    /// <summary>Choices for the time zone dropdown, from the API (GET api/v1/properties/time-zones). Not posted back.</summary>
    public IReadOnlyList<SelectListItem> TimeZoneOptions { get; private set; } = [];

    /// <summary>Choices for the country dropdown, from the API (GET api/v1/properties/countries), with an empty first choice.</summary>
    public IReadOnlyList<SelectListItem> CountryOptions { get; private set; } = [];

    /// <summary>Fills the dropdowns; keeps the current values selectable even if the API no longer lists them.</summary>
    public PropertyFormViewModel WithOptions(IEnumerable<TimeZoneOption> zones, IEnumerable<CountryOption> countries)
    {
        var items = zones.Select(z => new SelectListItem(z.Label, z.Id)).ToList();
        if (!string.IsNullOrWhiteSpace(TimeZoneId) && items.All(i => i.Value != TimeZoneId))
            items.Insert(0, new SelectListItem(TimeZoneId, TimeZoneId));
        TimeZoneOptions = items;

        var code = CountryCode?.Trim().ToUpperInvariant();
        var list = countries.Select(c => new SelectListItem($"{c.Name} ({c.Code})", c.Code)).ToList();
        if (!string.IsNullOrEmpty(code) && list.All(i => i.Value != code)) list.Insert(0, new SelectListItem(code, code));
        list.Insert(0, new SelectListItem("— Not set —", string.Empty));
        CountryCode = code;
        CountryOptions = list;
        return this;
    }

    public static PropertyFormViewModel From(PropertyDetail p) => new()
    {
        Id = p.Id, Version = p.Version, Code = p.Code, CurrencyLocked = p.CurrencyLocked,
        Name = p.Name, LegalName = p.LegalName, AddressLine1 = p.AddressLine1, AddressLine2 = p.AddressLine2, City = p.City,
        State = p.State, Postcode = p.Postcode, CountryCode = p.CountryCode, Phone = p.Phone, Email = p.Email, Website = p.Website,
        TimeZoneId = p.TimeZoneId, CurrencyCode = p.CurrencyCode,
        CheckInTime = p.CheckInTime, CheckOutTime = p.CheckOutTime, NightAuditCutoffTime = p.NightAuditCutoffTime,
        SstRegistrationNo = p.SstRegistrationNo, TourismTaxRegistrationNo = p.TourismTaxRegistrationNo, CompanyRegistrationNo = p.CompanyRegistrationNo,
    };

    public UpdatePropertyRequest ToUpdate() => Fill(new UpdatePropertyRequest()) with { Version = Version };

    public CreatePropertyRequest ToCreate() => Fill(new CreatePropertyRequest()) with { Code = Code ?? string.Empty };

    private T Fill<T>(T r) where T : PropertySettings => r with
    {
        Name = Name, LegalName = LegalName, AddressLine1 = AddressLine1, AddressLine2 = AddressLine2, City = City, State = State,
        Postcode = Postcode, CountryCode = CountryCode, Phone = Phone, Email = Email, Website = Website,
        TimeZoneId = TimeZoneId, CurrencyCode = CurrencyCode,
        CheckInTime = CheckInTime, CheckOutTime = CheckOutTime, NightAuditCutoffTime = NightAuditCutoffTime,
        SstRegistrationNo = SstRegistrationNo, TourismTaxRegistrationNo = TourismTaxRegistrationNo, CompanyRegistrationNo = CompanyRegistrationNo,
    };
}

public sealed record PropertiesIndexViewModel(IReadOnlyList<PropertyRowViewModel> Properties, Guid? SelectedPropertyId);

public sealed record PropertyRowViewModel(Guid Id, string Code, string Name);
