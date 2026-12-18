using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Integrations;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.FrontDesk.Models;

// Concierge (doc 9(f)): guest service requests with a vendor, a status and an optional charge to the room folio.

public static class ConciergeFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string When(DateTime local) => local.ToString("ddd d MMM HH:mm", Inv);
    public static string Css(ConciergeRequestStatus s) => s switch
    {
        ConciergeRequestStatus.Confirmed => "text-bg-primary",
        ConciergeRequestStatus.Completed => "text-bg-success",
        ConciergeRequestStatus.Cancelled => "text-bg-secondary",
        _ => "text-bg-warning",
    };
    public static List<SelectListItem> Options<T>(T? selected, string? any) where T : struct, Enum
    {
        var items = Enum.GetValues<T>().Select(v => new SelectListItem(v.ToString(), v.ToString(), selected is { } s && s.Equals(v))).ToList();
        if (any is not null) items.Insert(0, new SelectListItem(any, "", selected is null));
        return items;
    }
}

public sealed record ConciergeIndexViewModel(PagedViewModel<ConciergeRequestDto> List, ConciergeRequestStatus? Status, DateOnly? From, DateOnly? To, bool CanManage);

public sealed class ConciergeFormViewModel
{
    public Guid? Id { get; set; }
    public uint? Version { get; set; }
    [Required(ErrorMessage = "Choose the reservation."), Display(Name = "Reservation")] public Guid? ReservationId { get; set; }
    public string? ReservationText { get; set; }
    [Display(Name = "Service")] public ConciergeServiceType Type { get; set; } = ConciergeServiceType.Transport;
    [Display(Name = "Vendor")] public Guid? VendorId { get; set; }
    [Required, Display(Name = "When (hotel time)")] public DateTime? ServiceAtLocal { get; set; }
    [Range(1, 99), Display(Name = "Persons")] public int Persons { get; set; } = 1;
    [Required, StringLength(1000), Display(Name = "Details")] public string Details { get; set; } = "";
    [Range(0, 999999), Display(Name = "Price")] public decimal? Price { get; set; }
    [Display(Name = "Charge to the room folio when completed")] public bool PostToFolio { get; set; }
    public List<SelectListItem> TypeOptions { get; set; } = [];
    public List<SelectListItem> VendorOptions { get; set; } = [];
}

public sealed class ConciergeActionViewModel
{
    public Guid Id { get; set; }
    public string Action { get; set; } = "";
    public string Title { get; set; } = "";
    [StringLength(500), Display(Name = "Vendor confirmation")] public string? VendorConfirmation { get; set; }
    [StringLength(500), Display(Name = "Reason")] public string? Reason { get; set; }
}

public sealed record VendorsViewModel(IReadOnlyList<ConciergeVendorDto> Vendors, bool CanManage);

public sealed class VendorFormViewModel
{
    public Guid? Id { get; set; }
    public uint? Version { get; set; }
    [Required, StringLength(128), Display(Name = "Name")] public string Name { get; set; } = "";
    [Display(Name = "Service")] public ConciergeServiceType Type { get; set; } = ConciergeServiceType.Transport;
    [StringLength(256), Display(Name = "Contact")] public string? Contact { get; set; }
    [Display(Name = "Folio transaction code")] public Guid? TransactionCodeId { get; set; }
    [StringLength(1000), Display(Name = "Notes")] public string? Notes { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public List<SelectListItem> TypeOptions { get; set; } = [];
    public List<SelectListItem> CodeOptions { get; set; } = [];
}
