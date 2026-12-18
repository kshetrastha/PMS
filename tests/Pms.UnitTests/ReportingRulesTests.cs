using System.Text;
using Pms.Application.Features.Reporting;
using Pms.Contracts.Reporting;
using Pms.Domain.Common;
using Pms.Domain.Reporting;
using Shouldly;
using AuditRunStatus = Pms.Domain.Reporting.AuditRunStatus;
using AuditStepStatus = Pms.Domain.Reporting.AuditStepStatus;
using AuditTrigger = Pms.Domain.Reporting.AuditTrigger;
using ObservedOccupancy = Pms.Domain.Reporting.ObservedOccupancy;
using ShiftKind = Pms.Domain.Reporting.ShiftKind;
using ShiftStatus = Pms.Domain.Reporting.ShiftStatus;

namespace Pms.UnitTests;

/// <summary>Phase 8 rules: KPI formulas, the business date, the audit run's state machine, shifts, discrepancies, timing and CSV safety.</summary>
public sealed class ReportingRulesTests
{
    private static readonly DateOnly D = new(2027, 3, 1);
    private static readonly DateTime Now = new(2027, 3, 1, 2, 0, 0, DateTimeKind.Utc);
    private static readonly Guid P = Guid.NewGuid();

    // ---------- KPIs (plan section 4) ----------

    [Fact]
    public void Occupancy_adr_and_revpar_follow_the_plan_formulas()
    {
        // 100 rooms, 5 out of order (left out), 80 occupied of which 2 complimentary and 1 house use => 77 sold, revenue 15,400.
        var counts = new DayCounts(100, 5, 1, 80, 2, 1, 15_400m, 18_000m, 10, 8, 1, 1, 2, 140, 10, OccupancyExcludesOutOfOrder: true);
        counts.AvailableRooms.ShouldBe(95);
        counts.RoomsSold.ShouldBe(77);
        var t = new KpiTotals(counts.AvailableRooms, counts.RoomsSold, counts.OccupiedRooms, counts.RoomRevenue);
        t.Occupancy.ShouldBe(81.05m);          // 77 / 95
        t.OccupancyInclComp.ShouldBe(84.21m);  // 80 / 95
        t.Adr.ShouldBe(200.00m);               // 15,400 / 77
        t.RevPar.ShouldBe(162.11m);            // 15,400 / 95
    }

    [Fact]
    public void Out_of_order_rooms_count_as_available_when_the_property_says_so()
    {
        Kpi.Available(100, 5, excludeOutOfOrder: false).ShouldBe(100);
        Kpi.Available(100, 5, excludeOutOfOrder: true).ShouldBe(95);
        Kpi.Available(3, 5, excludeOutOfOrder: true).ShouldBe(0);
    }

    [Fact]
    public void A_period_sums_first_and_divides_once()
    {
        // Day 1: 10 of 10 sold at 100 = 1,000. Day 2: 1 of 10 at 300 = 300. The average of daily ADRs (200) is wrong; ADR is 1,300 / 11.
        var period = Kpi.Sum([new KpiTotals(10, 10, 10, 1_000m), new KpiTotals(10, 1, 1, 300m)]);
        period.RoomsAvailable.ShouldBe(20);
        period.RoomsSold.ShouldBe(11);
        period.Adr.ShouldBe(118.18m);
        period.Occupancy.ShouldBe(55.00m);
        period.RevPar.ShouldBe(65.00m);
    }

    [Fact]
    public void Nothing_to_divide_by_gives_zero_and_no_variance()
    {
        KpiTotals.Zero.Occupancy.ShouldBe(0m);
        KpiTotals.Zero.Adr.ShouldBe(0m);
        KpiTotals.Zero.RevPar.ShouldBe(0m);
        Kpi.VariancePercent(120m, 0m).ShouldBeNull();
        Kpi.VariancePercent(110m, 100m).ShouldBe(10.00m);
        Kpi.VariancePercent(90m, 120m).ShouldBe(-25.00m);
    }

    [Fact]
    public void Rounding_is_half_away_from_zero()
    {
        Kpi.Divide(0.125m, 1m).ShouldBe(0.13m);
        Kpi.Divide(-0.125m, 1m).ShouldBe(-0.13m);
        Kpi.Percent(1m, 8m).ShouldBe(12.50m);
        Kpi.Percent(1m, 3m).ShouldBe(33.33m);
    }

    [Fact]
    public void The_comparable_day_is_the_same_weekday_last_year()
    {
        var last = Kpi.Comparable(D);
        last.ShouldBe(new DateOnly(2026, 3, 2));
        last.DayOfWeek.ShouldBe(D.DayOfWeek);
    }

    [Fact]
    public void Rooms_sold_never_go_below_zero()
    {
        new DayCounts(10, 0, 0, 1, 1, 1, 0m, 0m, 0, 0, 0, 0, 0, 0, 0, true).RoomsSold.ShouldBe(0);
    }

    // ---------- Business date and audit run ----------

    [Fact]
    public void The_business_date_moves_only_from_the_day_being_closed()
    {
        var day = new BusinessDay(P, D, Now);
        var run = Guid.NewGuid();
        day.Advance(D, run, Now);
        day.Date.ShouldBe(D.AddDays(1));
        day.LastAuditRunId.ShouldBe(run);
        Should.Throw<DomainException>(() => day.Advance(D, Guid.NewGuid(), Now)).Code.ShouldBe("business_date_moved");
        day.Date.ShouldBe(D.AddDays(1));
    }

    [Fact]
    public void An_audit_run_has_seven_steps_in_order_and_only_a_failed_run_resumes()
    {
        var run = new AuditRun(P, D, AuditTrigger.Manual, Guid.NewGuid(), null, Now);
        run.Status.ShouldBe(AuditRunStatus.Pending);
        run.Steps.OrderBy(s => s.Sequence).Select(s => s.Step).ShouldBe([
            AuditSteps.PreChecks, AuditSteps.NoShows, AuditSteps.RoomCharges, AuditSteps.Revenue, AuditSteps.Statistics, AuditSteps.Advance, AuditSteps.Pack]);
        run.Steps.ShouldAllBe(s => s.Status == AuditStepStatus.Pending);

        Should.Throw<DomainException>(() => run.Resume());
        Should.Throw<DomainException>(() => run.Override("x", null));
        run.Start();
        var step = run.Steps.Single(s => s.Step == AuditSteps.Revenue);
        step.Begin(Now);
        step.Fail(Now, "boom");
        run.Fail(Now);
        run.Status.ShouldBe(AuditRunStatus.Failed);
        run.Resume();
        run.Status.ShouldBe(AuditRunStatus.Pending);
        step.Attempts.ShouldBe(1);
    }

    [Fact]
    public void A_run_waiting_for_an_override_needs_a_reason()
    {
        var run = new AuditRun(P, D, AuditTrigger.Scheduled, null, null, Now);
        run.WaitForOverride();
        Should.Throw<DomainException>(() => run.Override("  ", null));
        run.Override("Checked with the duty manager", Guid.NewGuid());
        run.OverrideReason.ShouldBe("Checked with the duty manager");
        run.Status.ShouldBe(AuditRunStatus.Pending);
    }

    // ---------- Timing (approved default 8) ----------

    [Fact]
    public void A_manual_audit_waits_for_the_earliest_time_and_the_scheduled_one_for_the_next_days_cutoff()
    {
        var earliest = new TimeOnly(18, 0);
        AuditTiming.ManualAllowed(D, earliest, D.ToDateTime(new TimeOnly(17, 59))).ShouldBeFalse();
        AuditTiming.ManualAllowed(D, earliest, D.ToDateTime(new TimeOnly(18, 0))).ShouldBeTrue();
        AuditTiming.ManualAllowed(D, earliest, D.AddDays(1).ToDateTime(new TimeOnly(1, 0))).ShouldBeTrue();

        var cutoff = new TimeOnly(3, 0);
        AuditTiming.ScheduledDue(D, cutoff, D.ToDateTime(new TimeOnly(23, 59))).ShouldBeFalse();
        AuditTiming.ScheduledDue(D, cutoff, D.AddDays(1).ToDateTime(new TimeOnly(2, 59))).ShouldBeFalse();
        AuditTiming.ScheduledDue(D, cutoff, D.AddDays(1).ToDateTime(new TimeOnly(3, 0))).ShouldBeTrue();
    }

    // ---------- Shifts (6g) ----------

    [Fact]
    public void Expected_cash_is_the_float_plus_cash_in_minus_cash_out()
    {
        ShiftRules.Expected(100m, 250.505m, 50m).ShouldBe(300.51m);
        ShiftRules.Variance(290m, 300.51m).ShouldBe(-10.51m);
        ShiftRules.NeedsSignOff(-50m, 50m).ShouldBeFalse();
        ShiftRules.NeedsSignOff(-50.01m, 50m).ShouldBeTrue();
    }

    [Fact]
    public void Closing_a_shift_needs_a_reason_for_a_difference_and_a_supervisor_above_the_limit()
    {
        var user = Guid.NewGuid();
        var exact = new CashierShift(P, user, ShiftKind.Cashier, D, 100m, "MYR", Now);
        exact.Close(150m, 150m, null, null, null, 50m, Now);
        exact.Status.ShouldBe(ShiftStatus.SignedOff);
        exact.Variance.ShouldBe(0m);

        var off = new CashierShift(P, user, ShiftKind.Cashier, D, 100m, "MYR", Now);
        Should.Throw<DomainException>(() => off.Close(80m, 150m, null, null, null, 50m, Now)).Code.ShouldBe("variance_reason_required");
        off.Status.ShouldBe(ShiftStatus.Open);
        off.Close(80m, 150m, "Refund paid from the drawer twice", "Check room 101", null, 50m, Now);
        off.Variance.ShouldBe(-70m);
        off.NeedsSignOff.ShouldBeTrue();
        off.Status.ShouldBe(ShiftStatus.Closed);
        Should.Throw<DomainException>(() => off.Close(80m, 150m, "again", null, null, 50m, Now)).Code.ShouldBe("shift_closed");
        Should.Throw<DomainException>(() => off.SignOff(user, Now)).Code.ShouldBe("self_sign_off");
        off.SignOff(Guid.NewGuid(), Now);
        off.Status.ShouldBe(ShiftStatus.SignedOff);
    }

    [Fact]
    public void Only_the_named_colleague_acknowledges_a_handover()
    {
        var next = Guid.NewGuid();
        var shift = new CashierShift(P, Guid.NewGuid(), ShiftKind.FrontDesk, D, 0m, "MYR", Now);
        Should.Throw<DomainException>(() => shift.Acknowledge(next, Now)).Code.ShouldBe("shift_open");
        shift.Close(0m, 0m, null, "VIP in 201", next, 50m, Now);
        Should.Throw<DomainException>(() => shift.Acknowledge(Guid.NewGuid(), Now)).Code.ShouldBe("not_your_handover");
        shift.Acknowledge(next, Now);
        shift.AcknowledgedBy.ShouldBe(next);
    }

    // ---------- Housekeeping discrepancies (6j) ----------

    [Theory]
    [InlineData(true, ObservedOccupancy.Vacant, null, 2, HousekeepingDiscrepancyKind.Skip)]
    [InlineData(false, ObservedOccupancy.Occupied, 1, 0, HousekeepingDiscrepancyKind.Sleep)]
    [InlineData(true, ObservedOccupancy.Occupied, 3, 2, HousekeepingDiscrepancyKind.Persons)]
    [InlineData(true, null, null, 2, HousekeepingDiscrepancyKind.NotCounted)]
    public void Discrepancies_are_classified(bool foOccupied, ObservedOccupancy? seen, int? persons, int registered, HousekeepingDiscrepancyKind expected) =>
        DiscrepancyRules.Classify(foOccupied, seen, persons, registered).ShouldBe(expected);

    [Theory]
    [InlineData(true, ObservedOccupancy.Occupied, 2, 2)]
    [InlineData(true, ObservedOccupancy.Occupied, null, 2)]
    [InlineData(false, ObservedOccupancy.Vacant, null, 0)]
    public void Matching_counts_are_not_discrepancies(bool foOccupied, ObservedOccupancy seen, int? persons, int registered) =>
        DiscrepancyRules.Classify(foOccupied, seen, persons, registered).ShouldBeNull();

    [Fact]
    public void A_room_count_rejects_persons_in_a_vacant_room()
    {
        var count = new HousekeepingRoomCount(P, D, null, Now);
        Should.Throw<DomainException>(() => count.Add(Guid.NewGuid(), ObservedOccupancy.Vacant, 2, null));
        count.Add(Guid.NewGuid(), ObservedOccupancy.Occupied, 2, "Luggage");
        count.Lines.Count.ShouldBe(1);
    }

    // ---------- CSV (plan section 5.3) ----------

    [Fact]
    public void Csv_has_a_bom_quotes_fields_and_defuses_formulas_in_text_only()
    {
        var columns = new[]
        {
            new ReportColumn("name", "Name", ReportColumnKind.Text, false),
            new ReportColumn("amount", "Amount", ReportColumnKind.Money, false),
        };
        var bytes = ReportCsv.Write(columns,
        [
            new ReportRow(["=SUM(A1:A9)", "-12.50"]),
            new ReportRow(["Tan, \"Ben\"", "100.00"]),
            new ReportRow(["@cmd", null]),
            new ReportRow(["+1", "0.00"]),
        ], new ReportRow(["Total", "87.50"]));
        bytes.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
        var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines.ShouldBe([
            "Name,Amount",
            "'=SUM(A1:A9),-12.50", // a negative amount stays a number
            "\"Tan, \"\"Ben\"\"\",100.00",
            "'@cmd,",
            "'+1,0.00",
            "Total,87.50",
        ]);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("-2", "'-2")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "'\rx")]
    [InlineData("Plain", "Plain")]
    [InlineData("", "")]
    public void Dangerous_first_characters_get_an_apostrophe(string value, string expected) => ReportCsv.Protect(value).ShouldBe(expected);
}
