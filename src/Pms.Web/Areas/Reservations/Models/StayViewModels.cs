using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.Housekeeping;

namespace Pms.Web.Areas.Reservations.Models;

// Mid-stay changes on the reservation page (Phase 7): the panel with the change log and rate segments, and the four dialogs.

public sealed record StayLine(Guid LineId, int Line, string? Room);

public sealed record StayChangeRow(string Kind, string Icon, string Text, string? Amount, string Reason, string? User, string AtIso, string AtText);

public sealed record RateSegmentRow(int Line, string Nights, string RatePlan, string Total);

public sealed class StayPanelViewModel
{
    public Guid Id { get; init; }
    public bool CanMove { get; init; }
    public bool CanExtend { get; init; }
    public bool CanRates { get; init; }
    public bool CanLateCheckOut { get; init; }
    public IReadOnlyList<StayLine> Lines { get; init; } = [];
    public IReadOnlyList<StayChangeRow> Changes { get; init; } = [];
    public IReadOnlyList<RateSegmentRow> Segments { get; init; } = [];
    public bool Split => Segments.GroupBy(s => s.Line).Any(g => g.Count() > 1);
    public bool Any => CanMove || CanExtend || CanRates || CanLateCheckOut || Changes.Count > 0 || Split;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static StayChangeRow Row(StayChangeDto c, string currency)
    {
        string D(DateOnly? d) => d?.ToString("d MMM", Inv) ?? "";
        var (icon, text) = c.Kind switch
        {
            StayChangeKind.Move => ("bi-arrow-left-right", $"Line {c.LineNumber}: room {c.FromRoom} → {c.ToRoom}"
                                                           + (c.FromRoomType != c.ToRoomType ? $" ({c.FromRoomType} → {c.ToRoomType})" : "")),
            StayChangeKind.Extend => ("bi-calendar-plus", $"Extended: departure {D(c.FromDate)} → {D(c.ToDate)}"),
            StayChangeKind.RateSplit => ("bi-scissors", $"Line {c.LineNumber}: nights {D(c.FromDate)}–{D(c.ToDate?.AddDays(-1))} repriced"),
            StayChangeKind.LateCheckOut => ("bi-clock-history", "Late check-out"),
            _ => ("bi-clock", c.Kind.ToString()),
        };
        return new StayChangeRow(c.Kind.ToString(), icon, text, c.Amount is { } a && a != 0m ? $"{currency} {a.ToString("+#,##0.00;-#,##0.00", Inv)}" : null,
            c.Reason, c.User, c.AtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", Inv), c.AtUtc.ToString("yyyy-MM-dd HH:mm", Inv));
    }

    public static RateSegmentRow Segment(NightRateSegmentDto s, string currency) =>
        new(s.LineNumber, $"{s.From.ToString("d MMM", Inv)}–{s.To.AddDays(-1).ToString("d MMM", Inv)}", s.RatePlanCode, $"{currency} {s.Total.ToString("#,##0.00", Inv)}");
}

public sealed class MoveFormViewModel
{
    public Guid Id { get; set; }
    public Guid LineId { get; set; }
    public int Line { get; set; }
    public string? CurrentRoom { get; set; }
    [Required(ErrorMessage = "Choose the new room."), Display(Name = "New room")] public Guid? RoomId { get; set; }
    [Required(ErrorMessage = "Give a reason."), StringLength(500), Display(Name = "Reason")] public string Reason { get; set; } = "";
    [Display(Name = "Price")] public MoveRateOption Rate { get; set; } = MoveRateOption.Keep;
    [Display(Name = "Rate plan")] public Guid? RatePlanId { get; set; }
    [Display(Name = "Move even if the room is not ready")] public bool Force { get; set; }
    public IReadOnlyList<SelectListItem> Rooms { get; set; } = [];
    public IReadOnlyList<SelectListItem> RatePlans { get; set; } = [];
}

public sealed record ExtensionPreview(string Nights, string Extra, string NewTotal, string? TopUp, bool Available, IReadOnlyList<string> Problems,
    IReadOnlyList<string> Lines);

public sealed class ExtendFormViewModel
{
    public Guid Id { get; set; }
    public string CurrentDeparture { get; set; } = "";
    [Required, Display(Name = "New departure")] public DateOnly? NewDeparture { get; set; }
    [Display(Name = "Rate plan for the new nights")] public Guid? RatePlanId { get; set; }
    [Required(ErrorMessage = "Give a reason."), StringLength(500), Display(Name = "Reason")] public string Reason { get; set; } = "";
    [Display(Name = "Overbook if a night is short")] public bool Overbook { get; set; }
    [Display(Name = "Take a payment")] public PaymentMethod? PaymentMethod { get; set; }
    [Range(0.01, 1_000_000), Display(Name = "Amount")] public decimal? PaymentAmount { get; set; }
    [StringLength(100), Display(Name = "Reference")] public string? PaymentReference { get; set; }
    public bool Preview { get; set; }
    public ExtensionPreview? Quote { get; set; }
    public IReadOnlyList<SelectListItem> RatePlans { get; set; } = [];
    public bool CanOverbook { get; set; }
}

public sealed class RatesFormViewModel
{
    public Guid Id { get; set; }
    public Guid LineId { get; set; }
    public int Line { get; set; }
    [Required, Display(Name = "First night")] public DateOnly? From { get; set; }
    [Required, Display(Name = "Last night")] public DateOnly? LastNight { get; set; }
    [Required(ErrorMessage = "Choose a rate plan."), Display(Name = "Rate plan")] public Guid? RatePlanId { get; set; }
    [Required(ErrorMessage = "Give a reason."), StringLength(500), Display(Name = "Reason")] public string Reason { get; set; } = "";
    public IReadOnlyList<SelectListItem> RatePlans { get; set; } = [];
}

public sealed class LateCheckOutFormViewModel
{
    public Guid Id { get; set; }
    public string Departure { get; set; } = "";
    [Display(Name = "Leave by")] public TimeOnly? Until { get; set; }
    [Range(0, 1_000_000), Display(Name = "Fee (empty: suggested)")] public decimal? Fee { get; set; }
    [StringLength(500), Display(Name = "Reason for a lower fee")] public string? WaiverReason { get; set; }
    public bool Remove { get; set; }
}
