using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Integrations;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Billing.Models;

// Phase 9 screens in Billing: POS outlets (9a), the accounting export (9b) and cards on file (9e).

public sealed record OutletRowViewModel(Guid Id, string Code, string Name, string DefaultCode, bool AmountsIncludeTax, string Mappings, bool IsActive);

public sealed record OutletsIndexViewModel(IReadOnlyList<OutletRowViewModel> Outlets, bool CanSetup);

public sealed class OutletCategoryCode
{
    public OutletItemCategory Category { get; set; }
    public Guid? TransactionCodeId { get; set; }
}

public sealed class OutletFormViewModel
{
    public Guid? Id { get; set; }
    public uint? Version { get; set; }
    [Required, StringLength(16), Display(Name = "Outlet code")] public string Code { get; set; } = "";
    [Required, StringLength(128), Display(Name = "Name")] public string Name { get; set; } = "";
    [Required(ErrorMessage = "Choose the default transaction code."), Display(Name = "Default transaction code")] public Guid? DefaultTransactionCodeId { get; set; }
    [Display(Name = "POS amounts include tax")] public bool AmountsIncludeTax { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public List<OutletCategoryCode> Mappings { get; set; } = [];
    public List<SelectListItem> CodeOptions { get; set; } = [];

    public void EnsureCategories()
    {
        foreach (var c in Enum.GetValues<OutletItemCategory>())
            if (Mappings.All(m => m.Category != c)) Mappings.Add(new OutletCategoryCode { Category = c });
        Mappings = Mappings.OrderBy(m => m.Category).ToList();
    }
}

public sealed record ExportsIndexViewModel(PagedViewModel<AccountingExportRow> List, DateOnly? From, DateOnly? To, IReadOnlyList<GlMappingIssue> Issues,
    DateOnly SuggestedDate);

public sealed record CardsViewModel(Guid? ReservationId, Guid? GuestId, IReadOnlyList<StoredCardDto> Cards, bool CanPost);

public sealed class AddCardFormViewModel
{
    public Guid? ReservationId { get; set; }
    public Guid? GuestId { get; set; }
    public string Mode { get; set; } = "test-picker";
    [Display(Name = "Test card")] public string Scenario { get; set; } = "visa-approve";
    [StringLength(128), Display(Name = "Name on card")] public string? HolderName { get; set; }
    [Display(Name = "Use as the booking's guarantee")] public bool UseAsGuarantee { get; set; } = true;
    public List<SelectListItem> ScenarioOptions { get; set; } = [];
}
