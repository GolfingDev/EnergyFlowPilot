using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Energy;
using TibberVictronController.Business.Models;
using TibberVictronController.Business.Prices;
using TibberVictronController.Business.Tests.TestDoubles;

namespace TibberVictronController.Business.Tests;

/// <summary>Fixed electricity tariffs: schedule rules, grid-charge lock in both decision paths, costs and savings recalculation.</summary>
public sealed class FixedTariffTests
{
    private static readonly TimeZoneInfo Berlin = FixedTariffSchedule.BerlinZone();

    private static FixedTariffPeriod Period(string name, decimal price, int fromYear, int fromMonth, int fromDay, DateOnly? to = null) =>
        new(name, price, new DateOnly(fromYear, fromMonth, fromDay), to);

    private static FixedTariffSchedule Schedule(params FixedTariffPeriod[] periods) => new(periods, Berlin);

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- schedule

    [Fact]
    public void EndDateIsInclusiveAndTheDynamicPricesReturnAtTheFollowingLocalMidnight()
    {
        var schedule = Schedule(Period("Fix", 0.30m, 2026, 12, 1, new DateOnly(2026, 12, 31)));

        Assert.Equal(Utc(2026, 11, 30, 23), schedule.StartUtc(schedule.Periods[0]));
        Assert.Equal(Utc(2026, 12, 31, 23), schedule.EndUtc(schedule.Periods[0]));
        Assert.Null(schedule.PeriodAt(Utc(2026, 11, 30, 22, 45)));
        Assert.NotNull(schedule.PeriodAt(Utc(2026, 11, 30, 23)));
        Assert.NotNull(schedule.PeriodAt(Utc(2026, 12, 31, 22, 45)));
        Assert.Null(schedule.PeriodAt(Utc(2026, 12, 31, 23)));
        Assert.Null(schedule.GridChargeLockReason(Utc(2026, 12, 31, 23)));
    }

    [Fact]
    public void OpenEndedPeriodHasNoEndAndIsDescribedAsUnlimited()
    {
        var schedule = Schedule(Period("Fix", 0.30m, 2026, 12, 1));

        Assert.Null(schedule.EndUtc(schedule.Periods[0]));
        Assert.NotNull(schedule.PeriodAt(Utc(2040, 6, 1, 12)));
        Assert.Equal("ab 01.12.2026 unbefristet", FixedTariffSchedule.Describe(schedule.Periods[0]));
        var reason = schedule.GridChargeLockReason(Utc(2027, 1, 1, 12))!;
        Assert.Contains("Netzladung gesperrt", reason);
        Assert.Contains("30,00 ct/kWh", reason);
    }

    [Theory]
    [InlineData(2026, 3, 29, 92)]
    [InlineData(2026, 10, 25, 100)]
    [InlineData(2026, 6, 1, 96)]
    public void ADayOfFixedTariffHasOneSlotPerLocalQuarterHourAlsoOnDaylightSavingDays(int year, int month, int day, int expected)
    {
        var date = new DateOnly(year, month, day);
        var schedule = Schedule(new FixedTariffPeriod("Fix", 0.30m, date, date));

        var slots = schedule.FixedSlots(schedule.StartUtc(schedule.Periods[0]), schedule.EndUtc(schedule.Periods[0])!.Value);

        Assert.Equal(expected, slots.Count);
        Assert.All(slots, slot => Assert.True(slot.IsFixedTariff && slot.TotalPricePerKwh == 0.30m));
        Assert.Equal(slots.Count, slots.Select(slot => slot.TimeSlot.StartsAtUtc).Distinct().Count());
    }

    [Fact]
    public void SegmentsComposeSeveralBoundariesAcrossTheTurnOfTheYear()
    {
        var a = Period("A", 0.30m, 2026, 1, 1, new DateOnly(2026, 1, 31));
        var b = Period("B", 0.32m, 2026, 2, 2);
        var schedule = Schedule(a, b);

        var segments = schedule.Segments(Utc(2025, 12, 31, 12), Utc(2026, 2, 3, 0));

        Assert.Equal(4, segments.Count);
        Assert.Equal((Utc(2025, 12, 31, 12), Utc(2025, 12, 31, 23), (FixedTariffPeriod?)null), segments[0]);
        Assert.Equal((Utc(2025, 12, 31, 23), Utc(2026, 1, 31, 23), (FixedTariffPeriod?)a), segments[1]);
        Assert.Equal((Utc(2026, 1, 31, 23), Utc(2026, 2, 1, 23), (FixedTariffPeriod?)null), segments[2]);
        Assert.Equal((Utc(2026, 2, 1, 23), Utc(2026, 2, 3, 0), (FixedTariffPeriod?)b), segments[3]);
        Assert.True(schedule.NeedsDynamicPrices(Utc(2026, 1, 31, 20), Utc(2026, 2, 2, 0)));
        Assert.False(schedule.NeedsDynamicPrices(Utc(2026, 1, 5, 0), Utc(2026, 1, 6, 0)));
    }

    [Fact]
    public void OverlayReplacesPricesInsideTheTariffFillsMissingQuarterHoursAndKeepsTheRest()
    {
        var schedule = Schedule(Period("Fix", 0.30m, 2026, 1, 1, new DateOnly(2026, 1, 31)));
        var from = Utc(2026, 1, 31, 22);
        // Supplier answer only for the second half: the fixed quarter hours before it are added from the contract.
        var dynamic = Enumerable.Range(2, 6).Select(i => new TibberPriceForecastSlot(
            new ForecastTimeSlot(from.AddMinutes(15 * i), from.AddMinutes(15 * (i + 1))), 0.25m, "EUR")).ToArray();

        var result = schedule.Overlay(dynamic, from, from.AddHours(2));

        Assert.Equal(8, result.Count);
        Assert.All(result.Take(4), slot => Assert.True(slot.IsFixedTariff && slot.TotalPricePerKwh == 0.30m));
        Assert.All(result.Skip(4), slot => Assert.True(!slot.IsFixedTariff && slot.TotalPricePerKwh == 0.25m));
        Assert.Equal(Utc(2026, 1, 31, 23), result[4].TimeSlot.StartsAtUtc);
    }

    [Fact]
    public void ValidationRefusesOverlapsAndInvalidInputAndNormalisesNames()
    {
        var overlap = Assert.Throws<ArgumentException>(() => FixedTariffSchedule.Validate([
            Period("Alt", 0.30m, 2026, 1, 1, new DateOnly(2026, 6, 30)), Period("Neu", 0.28m, 2026, 6, 30)]));
        Assert.Contains("„Alt“", overlap.Message);
        Assert.Contains("„Neu“", overlap.Message);
        // An open-ended contract followed by another one overlaps as well.
        Assert.Throws<ArgumentException>(() => FixedTariffSchedule.Validate([Period("Alt", 0.30m, 2026, 1, 1), Period("Neu", 0.28m, 2027, 1, 1)]));
        Assert.Throws<ArgumentException>(() => FixedTariffSchedule.Validate([Period("X", 0.30m, 2026, 5, 1, new DateOnly(2026, 4, 30))]));
        Assert.Throws<ArgumentException>(() => FixedTariffSchedule.Validate([Period("X", 0m, 2026, 5, 1)]));
        Assert.Throws<ArgumentException>(() => FixedTariffSchedule.Validate([Period("X", 2.5m, 2026, 5, 1)]));
        Assert.Throws<ArgumentException>(() => FixedTariffSchedule.Validate([Period("  ", 0.30m, 2026, 5, 1)]));

        var valid = FixedTariffSchedule.Validate([Period(" B ", 0.32m, 2026, 7, 1), Period("A", 0.30m, 2026, 1, 1, new DateOnly(2026, 6, 30))]);
        Assert.Equal(["A", "B"], valid.Select(period => period.Name));
    }

    [Fact]
    public void StoredValueRoundTripsAndAnUnreadableValueIsFlaggedInsteadOfThrowing()
    {
        var periods = new[] { Period("Fix", 0.3012m, 2026, 12, 1, new DateOnly(2027, 11, 30)) };

        var parsed = FixedTariffSchedule.Parse(FixedTariffSchedule.Serialize(periods), Berlin);
        var broken = FixedTariffSchedule.Parse("{kein json", Berlin);

        Assert.Equal(periods, parsed.Periods);
        Assert.False(parsed.IsUnreadable);
        Assert.True(broken.IsUnreadable);
        Assert.Empty(broken.Periods);
    }

    [Fact]
    public void ChangesNameExactlyTheDaysWhosePriceDiffers()
    {
        var before = new[] { Period("A", 0.30m, 2026, 1, 1, new DateOnly(2026, 3, 31)) };
        var after = new[] { Period("A", 0.30m, 2026, 1, 1, new DateOnly(2026, 2, 28)), Period("B", 0.32m, 2026, 3, 1) };

        var changes = FixedTariffSchedule.Changes(before, after);

        Assert.Equal([
            new FixedTariffChange(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), 0.30m, 0.32m),
            new FixedTariffChange(new DateOnly(2026, 4, 1), null, null, 0.32m)], changes);
        Assert.Empty(FixedTariffSchedule.Changes(after, after));
    }

    [Fact]
    public void MeasuredQuarterHoursAreBilledWithTheContractPriceOnlyInsideTheTariff()
    {
        var schedule = Schedule(Period("Fix", 0.30m, 2026, 12, 1, new DateOnly(2026, 12, 1)));
        var inside = new EnergyQuarterHour(Utc(2026, 12, 1, 10)) { GridImportKwh = 1, PricePerKwh = null, PriceCoveredSeconds = 0 };
        var outside = new EnergyQuarterHour(Utc(2026, 12, 2, 10)) { GridImportKwh = 1, PricePerKwh = 0.21m, PriceCoveredSeconds = 900 };

        var priced = schedule.Apply([inside, outside]);

        Assert.Equal((0.30m, 900), (priced[0].PricePerKwh, priced[0].PriceCoveredSeconds));
        Assert.Equal(0.21m, priced[1].PricePerKwh);
        Assert.Null(inside.PricePerKwh);
    }

    [Fact]
    public async Task CostReportAppliesTheContractRetroactivelyWithoutTouchingStoredQuarterHours()
    {
        var quarters = new FakeQuarterHours([new EnergyQuarterHour(Utc(2026, 11, 5, 10)) { GridImportKwh = 2, PricePerKwh = 0.20m, PriceCoveredSeconds = 900 }]);
        var settings = new FakeControllerSettingStore();
        var reports = new EnergyCostReportService(new EnergyCostReportDependencies(quarters, settings, new Clock(Utc(2026, 12, 4, 12))));

        var before = await reports.GetPricedAsync(Utc(2026, 11, 5, 0), Utc(2026, 11, 6, 0));
        await SaveTariffsAsync(settings, Period("Fix", 0.30m, 2026, 11, 1));
        var after = await reports.GetPricedAsync(Utc(2026, 11, 5, 0), Utc(2026, 11, 6, 0));

        Assert.Equal(0.40m, before[0].ImportCost);
        Assert.Equal(0.60m, after[0].ImportCost);
        Assert.Equal(0.20m, quarters.Stored[0].PricePerKwh);
    }

    // ---------------------------------------------------------------- joint planner

    private static readonly DateTimeOffset PlanStart = Utc(2026, 12, 4, 17);

    private static JointBatteryUnit Unit(string id, decimal soc) =>
        new(id, new BatteryConfiguration(new BatteryConfigurationValues { TotalCapacityKwh = 10,
            MinimumStateOfChargePercent = 10, PlanningMinimumStateOfChargePercent = 10, PlanningMaximumStateOfChargePercent = 95,
            MaximumChargePowerWatts = 3000, MaximumDischargePowerWatts = 3000, RoundTripEfficiencyPercent = 90 }), new BatteryState(soc, PlanStart), 0);

    private static JointBatteryPlan JointPlan(decimal soc, int count, Func<int, decimal> price, Func<int, bool> isFixed, Func<int, decimal> consumption,
        Func<int, decimal>? pv = null)
    {
        var slots = Enumerable.Range(0, count).Select(i => new ForecastTimeSlot(PlanStart.AddMinutes(15 * i), PlanStart.AddMinutes(15 * (i + 1)))).ToArray();
        return new JointBatteryPlanner().Calculate(new JointBatteryPlanInput {
            NowUtc = PlanStart, Batteries = [Unit("victron", soc), Unit("e3dc", soc)],
            Prices = slots.Select((time, i) => new TibberPriceForecastSlot(time, price(i), "EUR") { IsFixedTariff = isFixed(i) }).ToArray(),
            Pv = slots.Select((time, i) => new PvYieldForecastSlot(time, pv?.Invoke(i) ?? 0)).ToArray(),
            Consumption = slots.Select((time, i) => new ConsumptionForecastSlot(time, consumption(i))).ToArray(),
            MaximumGridImportWatts = 0, FeedInCompensationPerKwh = 0.08m
        });
    }

    [Fact]
    public void JointPlannerNeverGridChargesInAFixedTariffEvenBeforeExpensiveDynamicPrices()
    {
        decimal Price(int i) => i < 4 ? 0.10m : 0.60m;
        decimal Demand(int i) => i < 4 ? 0m : 0.4m;

        var dynamic = JointPlan(12, 12, Price, _ => false, Demand);
        var fixedTariff = JointPlan(12, 12, Price, i => i < 4, Demand);

        Assert.Contains(dynamic.Slots.Take(4), slot => slot.ChargeSource == BatteryChargeSource.Grid);
        Assert.DoesNotContain(fixedTariff.Slots, slot => slot.ChargeSource == BatteryChargeSource.Grid);
        Assert.All(fixedTariff.Slots.Take(4), slot => Assert.True(slot.IsFixedTariff));
    }

    [Fact]
    public void WithinOneFixedTariffTheBatteriesDischargeForTheHouseInsteadOfHolding()
    {
        var plan = JointPlan(30, 8, _ => 0.30m, _ => true, _ => 0.25m);

        Assert.True(plan.Slots[0].Targets.Sum(target => target.SignedPowerWatts) < 0);
    }

    [Fact]
    public void PvSurplusIsStillStoredDuringAFixedTariff()
    {
        // Nearly empty batteries, PV surplus in the first hour, house demand afterwards: storing saves the contract price
        // instead of earning only the feed-in compensation.
        var plan = JointPlan(12, 12, _ => 0.30m, _ => true, i => i < 4 ? 0.05m : 0.4m, i => i < 4 ? 0.6m : 0m);

        Assert.True(plan.Slots[0].Targets.Sum(target => target.SignedPowerWatts) > 0);
        Assert.DoesNotContain(plan.Slots, slot => slot.ChargeSource == BatteryChargeSource.Grid);
    }

    // ---------------------------------------------------------------- tick selector

    private const string Lock = "Netzladung gesperrt: Festtarif „Fix“.";
    private static readonly DateTimeOffset TickNow = Utc(2026, 12, 4, 12, 5);
    private static readonly ForecastTimeSlot TickSlot = new(TickNow.AddMinutes(-5), TickNow.AddMinutes(10));

    private static JointBatterySlot TickPlanSlot(int victron, int e3dc, BatteryChargeSource? source) =>
        new(TickSlot, 0.25m, "EUR", false, source, [new("victron", victron, 50, 52), new("e3dc", e3dc, 50, 51)], "Plan", false);

    private static JointBatteryPlan TickPlan(JointBatterySlot slot) => new(TickNow.AddSeconds(-10), [], [slot], 0, []);

    [Fact]
    public void LockTurnsAPlannedGridChargeIntoSelfConsumption()
    {
        var selection = JointBatteryTickSelector.Select(new(TickNow, null, TickPlan(TickPlanSlot(1000, 500, BatteryChargeSource.Grid)), null, Lock));

        Assert.Equal(JointBatteryTickOutcome.SelfConsumptionFallback, selection.Outcome);
        Assert.Equal(Lock, selection.FallbackCause);
        Assert.Null(selection.Command.ChargeSource);
        Assert.True(selection.Command.VictronWatts < 0 && selection.Command.E3dcWatts < 0);
    }

    [Fact]
    public void TariffStartEndsACommittedGridChargeAtOnceNotAtTheEndOfTheQuarterHour()
    {
        var committed = TickPlanSlot(1000, 500, BatteryChargeSource.Grid);

        var selection = JointBatteryTickSelector.Select(new(TickNow, committed, TickPlan(committed), null, Lock));

        Assert.Equal(JointBatteryTickOutcome.SelfConsumptionFallback, selection.Outcome);
        Assert.Null(selection.CommittedSlot);
        Assert.NotEqual(BatteryChargeSource.Grid, selection.Command.ChargeSource);
    }

    [Fact]
    public void LockLeavesDischargeAndPvChargingAlone()
    {
        var discharge = TickPlanSlot(-1000, -500, null);
        var pv = TickPlanSlot(800, 0, BatteryChargeSource.PV);

        Assert.Equal(JointBatteryTickOutcome.NewCommitment, JointBatteryTickSelector.Select(new(TickNow, null, TickPlan(discharge), null, Lock)).Outcome);
        var committed = JointBatteryTickSelector.Select(new(TickNow, discharge, TickPlan(discharge), null, Lock));
        Assert.NotEqual(JointBatteryTickOutcome.SelfConsumptionFallback, committed.Outcome);
        Assert.Equal(-1000, committed.Command.VictronWatts);
        Assert.Equal(BatteryChargeSource.PV, JointBatteryTickSelector.Select(new(TickNow, null, TickPlan(pv), null, Lock)).Command.ChargeSource);
    }

    [Fact]
    public void FinalGuardReplacesEveryGridCommandWhileLocked()
    {
        var grid = new JointBatteryCommand(2000, 1000, BatteryChargeSource.Grid, TickNow.AddMinutes(10), "Manuell");
        var pv = grid with { ChargeSource = BatteryChargeSource.PV };

        var guarded = JointBatteryTickSelector.WithoutGridCharging(grid, TickNow, Lock);

        Assert.Null(guarded.ChargeSource);
        Assert.Contains(Lock, guarded.Reason);
        Assert.Same(grid, JointBatteryTickSelector.WithoutGridCharging(grid, TickNow, null));
        Assert.Same(pv, JointBatteryTickSelector.WithoutGridCharging(pv, TickNow, Lock));
    }

    // ---------------------------------------------------------------- preview and revaluation

    private static BatterySavingsDailySummary SavingsDay(string battery, DateOnly day, decimal? fixedPrice, decimal gridKwh = 2m, decimal dischargedKwh = 5m) =>
        new(new BatterySavingsDailySummaryValues
        {
            AccountingDate = day, Currency = "EUR", GridChargedEnergyKwh = gridKwh, GridChargeCost = gridKwh * 0.20m, PvChargedEnergyKwh = 3m,
            PvOpportunityCost = 0.24m, DischargedEnergyKwh = dischargedKwh, DischargeAvoidedCost = dischargedKwh * 0.35m,
            NetSavings = dischargedKwh * 0.35m - gridKwh * 0.20m - 0.24m, UpdatedAtUtc = Utc(2026, 11, 6, 0)
        }) { BatteryId = battery, MeasuredSeconds = 86400, FixedPricePerKwh = fixedPrice };

    private static async Task SaveTariffsAsync(FakeControllerSettingStore settings, params FixedTariffPeriod[] periods) =>
        await settings.SaveSettingAsync(new ControllerSetting(ControllerSettingDefaults.FixedTariffPeriodsKey, FixedTariffSchedule.Serialize(periods),
            ControllerSettingSensitivity.Normal, Utc(2026, 12, 4, 12)));

    [Fact]
    public async Task PreviewShowsPastDaysCostImpactAndSavingsDaysWithoutSaving()
    {
        var settings = new FakeControllerSettingStore();
        var savings = new FakeSavings([SavingsDay("victron", new DateOnly(2026, 11, 5), null), SavingsDay("e3dc", new DateOnly(2026, 11, 5), null)]);
        var quarters = new FakeQuarterHours([
            new EnergyQuarterHour(Utc(2026, 11, 5, 10)) { GridImportKwh = 1, PricePerKwh = 0.20m, PriceCoveredSeconds = 900 },
            new EnergyQuarterHour(Utc(2026, 11, 5, 11)) { GridImportKwh = 1, PricePerKwh = null }]);
        var service = new FixedTariffService(new FixedTariffDependencies(settings, new Clock(Utc(2026, 12, 4, 12)), quarters, savings));

        var preview = await service.PreviewAsync([Period("Fix", 0.30m, 2026, 11, 1)]);

        Assert.Equal([new FixedTariffChange(new DateOnly(2026, 11, 1), null, null, 0.30m)], preview.Changes);
        Assert.Equal(new DateOnly(2026, 12, 4), Assert.Single(preview.PastChanges).To);
        Assert.Equal(new FixedTariffCostSide(0.20m, 1, 1), preview.Cost!.Before);
        Assert.Equal(new FixedTariffCostSide(0.60m, 2, 0), preview.Cost.After);
        Assert.Equal(2, preview.SavingsDaysToRevalue);
        Assert.Equal(0, preview.SavingsDaysNeedingRawData);
        Assert.Null(await settings.GetSettingAsync(ControllerSettingDefaults.FixedTariffPeriodsKey));

        await service.SaveAsync([Period("Fix", 0.30m, 2026, 11, 1)]);
        Assert.Single((await service.GetScheduleAsync()).Periods);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync([Period("A", 0.30m, 2026, 1, 1), Period("B", 0.30m, 2026, 2, 1)]));
    }

    [Fact]
    public async Task RevaluationRepricesFixedDaysFromStoredEnergiesAndARepeatedRunChangesNothing()
    {
        var settings = new FakeControllerSettingStore();
        await SaveTariffsAsync(settings, Period("Fix", 0.30m, 2026, 11, 1));
        var day = new DateOnly(2026, 11, 5);
        var savings = new FakeSavings([SavingsDay("victron", day, null), SavingsDay("e3dc", day, null, gridKwh: 0m, dischargedKwh: 4m),
            SavingsDay("victron", new DateOnly(2026, 10, 31), null)]);
        var accounting = new FakeAccounting(savings, rawDays: []);
        var service = new FixedTariffRevaluationService(new FixedTariffRevaluationDependencies(savings, accounting, new FakeArchive(),
            settings, new Clock(Utc(2026, 12, 4, 12))));

        var first = await service.RunAsync();
        var victron = savings.Get("victron", day);
        var e3dc = savings.Get("e3dc", day);
        var saves = savings.SaveCount;
        var second = await service.RunAsync();

        Assert.Equal((2, 2, 0), (first.StaleDays, first.RevaluedDays, first.RecalculatedDays));
        Assert.Equal((0.60m, 1.50m, 0.66m, 0.30m), (victron.GridChargeCost, victron.DischargeAvoidedCost, victron.NetSavings, victron.FixedPricePerKwh));
        Assert.Equal((0m, 1.20m, 0.96m), (e3dc.GridChargeCost, e3dc.DischargeAvoidedCost, e3dc.NetSavings));
        Assert.Equal(0.24m, victron.PvOpportunityCost);
        Assert.Null(savings.Get("victron", new DateOnly(2026, 10, 31)).FixedPricePerKwh);
        Assert.Equal((0, 0), (second.StaleDays, second.RevaluedDays));
        Assert.Equal(saves, savings.SaveCount);
        Assert.Empty(accounting.Calls);
    }

    [Fact]
    public async Task DaysBackToDynamicPricesAreRecalculatedOnlyWhereRawDataExistsAndTheRestIsReported()
    {
        var settings = new FakeControllerSettingStore();
        var withRaw = new DateOnly(2026, 11, 28);
        var withoutRaw = new DateOnly(2026, 10, 2);
        var savings = new FakeSavings([SavingsDay("victron", withRaw, 0.30m), SavingsDay("e3dc", withRaw, 0.30m), SavingsDay("victron", withoutRaw, 0.30m)]);
        var accounting = new FakeAccounting(savings, rawDays: [withRaw]);
        var archive = new FakeArchive();
        var service = new FixedTariffRevaluationService(new FixedTariffRevaluationDependencies(savings, accounting, archive, settings,
            new Clock(Utc(2026, 12, 4, 12))));

        var first = await service.RunAsync();

        Assert.Equal((3, 0, 2), (first.StaleDays, first.RevaluedDays, first.RecalculatedDays));
        Assert.Null(savings.Get("victron", withRaw).FixedPricePerKwh);
        var missing = Assert.Single(first.NotRecalculable);
        Assert.Equal(("victron", withoutRaw, (decimal?)0.30m), (missing.BatteryId, missing.Day, missing.StoredFixedPricePerKwh));
        Assert.Contains("nicht genug Preise", missing.Reason);
        // The stored day keeps its complete value instead of being replaced by an incomplete one.
        Assert.Equal(0.40m, savings.Get("victron", withoutRaw).GridChargeCost);
        Assert.Equal(2, accounting.Calls.Count);

        var second = await service.RunAsync(knownUnrecalculable: first.NotRecalculable);
        Assert.Equal(missing, Assert.Single(second.NotRecalculable));
        Assert.Equal(2, accounting.Calls.Count);
    }

    // ---------------------------------------------------------------- fakes

    private sealed class Clock(DateTimeOffset now) : IUtcClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeQuarterHours(IReadOnlyList<EnergyQuarterHour> stored) : IEnergyQuarterHourRepository
    {
        internal IReadOnlyList<EnergyQuarterHour> Stored => stored;
        public Task<IReadOnlyList<EnergyQuarterHour>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EnergyQuarterHour>>(stored.Where(q => q.SlotStartUtc >= fromUtc && q.SlotStartUtc < toUtc).ToArray());
        public Task<DateTimeOffset?> GetFirstBalanceSlotAsync(CancellationToken cancellationToken = default) => Task.FromResult<DateTimeOffset?>(null);
        public Task SaveAsync(IReadOnlyCollection<EnergyQuarterHour> quarterHours, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Stored quarter hours must not be rewritten.");
    }

    private sealed class FakeSavings(IEnumerable<BatterySavingsDailySummary> initial) : IBatterySavingsRepository
    {
        private readonly Dictionary<(string, DateOnly), BatterySavingsDailySummary> days = initial.ToDictionary(day => (day.BatteryId, day.AccountingDate));
        internal int SaveCount { get; private set; }
        internal BatterySavingsDailySummary Get(string battery, DateOnly day) => days[(battery, day)];

        public Task SaveDailySummaryAsync(BatterySavingsDailySummary summary, CancellationToken cancellationToken = default)
        {
            days[(summary.BatteryId, summary.AccountingDate)] = summary;
            SaveCount++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<BatterySavingsDailySummary>> GetDailySummariesAsync(BatterySavingsQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BatterySavingsDailySummary>>(days.Values.Where(day => (query.BatteryId is null || day.BatteryId == query.BatteryId) &&
                day.AccountingDate >= query.StartDate && day.AccountingDate <= query.EndDate).OrderBy(day => day.AccountingDate).ToArray());

        public Task<BatterySavingsAggregate> GetAggregateAsync(BatterySavingsQuery query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>Recalculates a day from "raw samples" only for the days that still have them, like the real accounting.</summary>
    private sealed class FakeAccounting(FakeSavings savings, DateOnly[] rawDays) : IBatterySavingsAccountingService
    {
        internal List<DateOnly> Calls { get; } = [];
        public Task RefreshAsync(BatterySavingsQuery query, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RefreshRecentDaysAsync(int dayCount, string currency, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task RecalculateAsync(BatterySavingsQuery query, IReadOnlyList<TibberPriceForecastSlot> prices, CancellationToken cancellationToken = default)
        {
            Calls.Add(query.StartDate);
            if (!rawDays.Contains(query.StartDate)) return;
            foreach (var day in await savings.GetDailySummariesAsync(query, cancellationToken))
                await savings.SaveDailySummaryAsync(day with { FixedPricePerKwh = null }, cancellationToken);
        }
    }

    private sealed class FakeArchive : IPublishedPriceArchive
    {
        public Task SaveAsync(string source, IReadOnlyList<TibberPriceForecastSlot> publishedSlots, DateTimeOffset recordedAtUtc,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<TibberPriceForecastSlot>> GetAsync(HistoricalPriceRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TibberPriceForecastSlot>>([]);
        public Task<IReadOnlyList<TibberPriceForecastSlot>> GetAppliedAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, string currency,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TibberPriceForecastSlot>>([]);
        public Task RemoveOtherSuppliersFromAsync(string source, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
