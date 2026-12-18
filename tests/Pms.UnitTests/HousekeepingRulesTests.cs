using Pms.Domain.Common;
using Pms.Domain.Housekeeping;
using Pms.Domain.Rooms;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>Phase 7 domain rules: room status codes, readiness, task priority and state machine, stay fees and mid-stay limits.</summary>
public sealed class HousekeepingRulesTests
{
    private static readonly DateOnly D = new(2027, 3, 1);
    private static readonly DateTime Now = new(2027, 3, 1, 2, 0, 0, DateTimeKind.Utc);

    // ---------- Status codes and readiness ----------

    [Theory]
    [InlineData(Occupancy.Vacant, HousekeepingState.Clean, RoomOperationalStatus.InService, "VC")]
    [InlineData(Occupancy.Vacant, HousekeepingState.Dirty, RoomOperationalStatus.InService, "VD")]
    [InlineData(Occupancy.Vacant, HousekeepingState.Inspected, RoomOperationalStatus.InService, "VI")]
    [InlineData(Occupancy.Occupied, HousekeepingState.Clean, RoomOperationalStatus.InService, "OC")]
    [InlineData(Occupancy.Occupied, HousekeepingState.Dirty, RoomOperationalStatus.InService, "OD")]
    [InlineData(Occupancy.Vacant, HousekeepingState.Clean, RoomOperationalStatus.OutOfOrder, "OOO")]
    [InlineData(Occupancy.Occupied, HousekeepingState.Dirty, RoomOperationalStatus.OutOfService, "OOS")]
    public void Status_code_combines_the_three_dimensions(Occupancy o, HousekeepingState h, RoomOperationalStatus op, string code) =>
        RoomStatusCode.Of(o, h, op).ShouldBe(code);

    [Fact]
    public void A_room_is_ready_when_vacant_clean_and_not_out_of_order_and_inspected_when_the_property_requires_it()
    {
        RoomStatusCode.IsReady(Occupancy.Vacant, HousekeepingState.Clean, RoomOperationalStatus.InService, false).ShouldBeTrue();
        RoomStatusCode.IsReady(Occupancy.Vacant, HousekeepingState.Clean, RoomOperationalStatus.InService, true).ShouldBeFalse();
        RoomStatusCode.IsReady(Occupancy.Vacant, HousekeepingState.Inspected, RoomOperationalStatus.InService, true).ShouldBeTrue();
        RoomStatusCode.IsReady(Occupancy.Vacant, HousekeepingState.Dirty, RoomOperationalStatus.InService, false).ShouldBeFalse();
        RoomStatusCode.IsReady(Occupancy.Occupied, HousekeepingState.Clean, RoomOperationalStatus.InService, false).ShouldBeFalse();
        RoomStatusCode.IsReady(Occupancy.Vacant, HousekeepingState.Inspected, RoomOperationalStatus.OutOfOrder, false).ShouldBeFalse();
        // Out of service still sells (doc 3(a)): only out of order is removed from inventory.
        RoomStatusCode.IsReady(Occupancy.Vacant, HousekeepingState.Clean, RoomOperationalStatus.OutOfService, false).ShouldBeTrue();
    }

    // ---------- Priority (approved default 5) ----------

    [Fact]
    public void Arrivals_come_first_vip_or_imminent_ones_urgent_and_turndowns_last()
    {
        HousekeepingRules.Priority(HousekeepingTaskType.Departure, false, false, null, Now).ShouldBe(TaskPriority.Normal);
        HousekeepingRules.Priority(HousekeepingTaskType.Departure, true, false, null, Now).ShouldBe(TaskPriority.High);
        HousekeepingRules.Priority(HousekeepingTaskType.Departure, true, true, null, Now).ShouldBe(TaskPriority.Urgent);
        HousekeepingRules.Priority(HousekeepingTaskType.Departure, true, false, Now.AddMinutes(45), Now).ShouldBe(TaskPriority.Urgent);
        HousekeepingRules.Priority(HousekeepingTaskType.Departure, true, false, Now.AddHours(3), Now).ShouldBe(TaskPriority.High);
        HousekeepingRules.Priority(HousekeepingTaskType.Reclean, false, false, null, Now).ShouldBe(TaskPriority.High);
        HousekeepingRules.Priority(HousekeepingTaskType.Turndown, true, true, null, Now).ShouldBe(TaskPriority.Low);
        HousekeepingRules.Priority(HousekeepingTaskType.StayOver, false, false, null, Now).ShouldBe(TaskPriority.Normal);
    }

    [Fact]
    public void Generation_is_due_from_the_task_time_on_the_business_date_and_deep_cleans_by_interval()
    {
        HousekeepingRules.IsGenerationDue(D, new TimeOnly(6, 0), D.ToDateTime(new TimeOnly(5, 59))).ShouldBeFalse();
        HousekeepingRules.IsGenerationDue(D, new TimeOnly(6, 0), D.ToDateTime(new TimeOnly(6, 0))).ShouldBeTrue();
        HousekeepingRules.IsGenerationDue(D, new TimeOnly(6, 0), D.AddDays(1).ToDateTime(new TimeOnly(1, 0))).ShouldBeTrue();
        HousekeepingRules.DeepCleanDue(0, null, D).ShouldBeFalse();
        HousekeepingRules.DeepCleanDue(30, null, D).ShouldBeTrue();
        HousekeepingRules.DeepCleanDue(30, D.AddDays(-29), D).ShouldBeFalse();
        HousekeepingRules.DeepCleanDue(30, D.AddDays(-30), D).ShouldBeTrue();
    }

    // ---------- Task state machine ----------

    private static HousekeepingTask Task(HousekeepingTaskType type = HousekeepingTaskType.Departure) =>
        new(Guid.NewGuid(), Guid.NewGuid(), D, type, TaskPriority.Normal, null);

    [Fact]
    public void A_task_is_started_finished_and_inspected_in_order()
    {
        var t = Task();
        t.Minutes.ShouldBe(30);
        Should.Throw<DomainException>(() => t.Finish(null, Now, null)).Code.ShouldBe("invalid_task_transition");
        Should.Throw<DomainException>(() => t.RecordInspection(true));
        t.Start(Guid.NewGuid(), Now);
        t.Status.ShouldBe(HousekeepingTaskStatus.InProgress);
        t.Finish(null, Now.AddMinutes(25), "Done");
        t.Status.ShouldBe(HousekeepingTaskStatus.Done);
        Should.Throw<DomainException>(() => t.Assign(Guid.NewGuid(), 0)).Code.ShouldBe("task_closed");
        t.RecordInspection(false);
        t.Status.ShouldBe(HousekeepingTaskStatus.Failed);
        t.Reopen("Hair in the shower");
        t.Status.ShouldBe(HousekeepingTaskStatus.Pending);
        t.Priority.ShouldBe(TaskPriority.High);
        t.StartedAtUtc.ShouldBeNull();
        t.Notes!.ShouldContain("Hair in the shower");
    }

    [Fact]
    public void Do_not_disturb_can_be_started_later_and_skip_needs_a_reason()
    {
        var t = Task(HousekeepingTaskType.StayOver);
        t.MarkDoNotDisturb("Sign on the door");
        t.Status.ShouldBe(HousekeepingTaskStatus.DoNotDisturb);
        t.Start(null, Now);
        t.Status.ShouldBe(HousekeepingTaskStatus.InProgress);

        var s = Task(HousekeepingTaskType.StayOver);
        Should.Throw<DomainException>(() => s.Skip("  "));
        s.Skip("Guest declined service");
        s.Status.ShouldBe(HousekeepingTaskStatus.Skipped);
        Should.Throw<DomainException>(() => s.Cancel());
        Should.Throw<DomainException>(() => s.Start(null, Now));
    }

    [Fact]
    public void An_open_stay_over_becomes_a_departure_when_the_guest_leaves_early()
    {
        var t = Task(HousekeepingTaskType.StayOver);
        t.ChangeType(HousekeepingTaskType.Departure, TaskPriority.High);
        t.Type.ShouldBe(HousekeepingTaskType.Departure);
        t.Minutes.ShouldBe(30);
        t.Priority.ShouldBe(TaskPriority.High);
    }

    // ---------- Maintenance ----------

    [Fact]
    public void A_ticket_is_resolved_then_closed_and_a_closed_ticket_cannot_change()
    {
        var t = new MaintenanceTicket(Guid.NewGuid(), "MT-000001", Guid.NewGuid(), null, MaintenanceCategory.Plumbing, TaskPriority.High,
            "Leaking tap", null, Now);
        t.Status.ShouldBe(MaintenanceStatus.Open);
        Should.Throw<DomainException>(() => t.Close(Now));
        t.Resolve("Washer replaced", Now);
        t.Status.ShouldBe(MaintenanceStatus.Resolved);
        t.Close(Now);
        t.Status.ShouldBe(MaintenanceStatus.Closed);
        Should.Throw<DomainException>(() => t.Update(MaintenanceCategory.Other, TaskPriority.Low, "x"));
    }

    // ---------- Fees (approved defaults 9 and 10) ----------

    private static FeeSuggestion? Late(int h, int m, DateOnly? on = null) =>
        StayFeeRules.LateCheckOut(D, (on ?? D).ToDateTime(new TimeOnly(h, m)), new TimeOnly(12, 0), 30, new TimeOnly(18, 0), 50m, 200m);

    [Fact]
    public void Late_check_out_is_free_within_grace_then_half_then_a_full_night()
    {
        Late(12, 30).ShouldBeNull();
        Late(12, 31)!.Amount.ShouldBe(100m);
        Late(17, 59)!.Percent.ShouldBe(50m);
        Late(18, 0)!.Amount.ShouldBe(200m);
        Late(9, 0, D.AddDays(1))!.Amount.ShouldBe(200m);
        Late(23, 0, D.AddDays(-1)).ShouldBeNull();
    }

    private static FeeSuggestion? Early(int h, int m, DateOnly? on = null) =>
        StayFeeRules.EarlyCheckIn(D, (on ?? D).ToDateTime(new TimeOnly(h, m)), new TimeOnly(15, 0), 60, new TimeOnly(6, 0), 50m, 199.99m);

    [Fact]
    public void Early_check_in_is_free_from_grace_half_before_and_a_full_night_before_dawn()
    {
        Early(14, 0).ShouldBeNull();
        Early(16, 0).ShouldBeNull();
        Early(13, 59)!.Amount.ShouldBe(100.00m); // 99.995 rounds half away from zero
        Early(5, 59)!.Amount.ShouldBe(199.99m);
        Early(5, 0, D.AddDays(-1)).ShouldBeNull();
    }

    // ---------- Mid-stay limits ----------

    [Fact]
    public void Extensions_must_move_the_departure_later_by_at_most_sixty_nights()
    {
        Should.Throw<DomainException>(() => StayChangeRules.CheckExtension(D, D)).Code.ShouldBe("invalid_extension");
        Should.Throw<DomainException>(() => StayChangeRules.CheckExtension(D, D.AddDays(61))).Code.ShouldBe("invalid_extension");
        StayChangeRules.CheckExtension(D, D.AddDays(60));
    }

    [Fact]
    public void A_rate_range_lies_inside_the_stay_and_in_house_not_before_the_business_date()
    {
        StayChangeRules.CheckRateRange(D, D.AddDays(4), D.AddDays(1), D.AddDays(3), true, D.AddDays(1));
        Should.Throw<DomainException>(() => StayChangeRules.CheckRateRange(D, D.AddDays(4), D.AddDays(2), D.AddDays(2), false, D)).Code.ShouldBe("invalid_range");
        Should.Throw<DomainException>(() => StayChangeRules.CheckRateRange(D, D.AddDays(4), D.AddDays(-1), D.AddDays(2), false, D)).Code.ShouldBe("invalid_range");
        Should.Throw<DomainException>(() => StayChangeRules.CheckRateRange(D, D.AddDays(4), D, D.AddDays(2), true, D.AddDays(1))).Code.ShouldBe("night_posted");
    }
}
