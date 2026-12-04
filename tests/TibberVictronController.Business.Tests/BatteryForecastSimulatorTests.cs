using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Tests;

public sealed class BatteryForecastSimulatorTests
{
    private static readonly DateTimeOffset ForecastStartsAtUtc = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OvernightChargingIncludesDemandBeyondTheFirst24Hours()
    {
        // Starting at 10:00, the following afternoon lies outside the old horizon.
        // Only the extended plan can use the preceding cheap night to cover that demand.
        var prices = Enumerable.Repeat(0.25m, 192).ToArray();
        var consumption = new decimal[192];
        for (var index = 56; index < 72; index++) prices[index] = 0.10m;
        for (var index = 112; index < 128; index++)
        {
            prices[index] = 0.50m;
            consumption[index] = 0.75m;
        }
        var configuration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 10m,
            MinimumStateOfChargePercent = 10m,
            PlanningMinimumStateOfChargePercent = 10m,
            PlanningMaximumStateOfChargePercent = 90m,
            MaximumChargePowerWatts = 4000,
            MaximumDischargePowerWatts = 4000,
            RoundTripEfficiencyPercent = 100m
        });
        var simulator = new BatteryForecastSimulator();
        BatteryForecastResult Simulate(int count) => simulator.Simulate(
            CreatePriceForecast(prices.Take(count).ToArray()),
            CreatePvForecast(new decimal[count]),
            CreateConsumptionForecast(consumption.Take(count).ToArray()),
            new BatteryState(10m, ForecastStartsAtUtc), configuration, 0.08m);

        var shortPlan = Simulate(96);
        var extendedPlan = Simulate(192);

        Assert.DoesNotContain(shortPlan.Entries, entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid);
        Assert.Contains(extendedPlan.Entries.Skip(56).Take(16), entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid);
        Assert.InRange(extendedPlan.Entries[71].StateOfChargeAfterPercent, 89m, 90m);
        Assert.Contains(extendedPlan.Entries.Skip(112).Take(16), entry => entry.Decision.Instruction.DecisionState == BatteryDecisionState.Discharge);
    }

    [Fact]
    public void SimulateChoosesCheapestSlotsAndUpdatesStateOfChargeSlotBySlot()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(90m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, maximumChargePowerWatts: 2000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.20m, -0.30m, -0.10m, -0.40m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0m, 0m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.Equal(BatteryDecisionState.Idle, result.Entries[0].Decision.Instruction.DecisionState);
        Assert.Equal(BatteryDecisionState.Charge, result.Entries[1].Decision.Instruction.DecisionState);
        Assert.Equal(BatteryDecisionState.Idle, result.Entries[2].Decision.Instruction.DecisionState);
        Assert.Equal(BatteryDecisionState.Charge, result.Entries[3].Decision.Instruction.DecisionState);
        Assert.Equal(90m, result.Entries[0].StateOfChargeBeforePercent);
        Assert.Equal(95m, result.Entries[1].StateOfChargeAfterPercent);
        Assert.Equal(100m, result.Entries[3].StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateChargesFromPvSurplusBeforeTibberPriceStrategy()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(50m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, maximumChargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.50m);
        var pvForecast = CreatePvForecast(1.00m);
        var consumptionForecast = CreateConsumptionForecast(0.25m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries.Single();
        Assert.Equal(BatteryDecisionState.Charge, entry.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, entry.Decision.Instruction.ChargeSource);
        Assert.Equal(3000, entry.Decision.TargetPowerWatts);
        Assert.Equal(57.5m, entry.StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateKeepsPvHeadroomWhenFutureNegativePriceIsMoreValuableThanFeedInCompensation()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(80m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, maximumChargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.10m, -0.30m);
        var pvForecast = CreatePvForecast(1.00m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.25m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.Equal(BatteryDecisionState.Idle, result.Entries[0].Decision.Instruction.DecisionState);
        Assert.Contains(result.Entries[0].Reasons, reason => reason.Message.Contains("Kapazitaet fuer spaetere negative Strompreise"));
    }

    [Fact]
    public void SimulateDischargesOnlyUpToExpectedGridImportDuringExpensivePricePhase()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(80m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.60m, 0.10m, 0.20m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.50m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var expensiveEntry = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Discharge, expensiveEntry.Decision.Instruction.DecisionState);
        Assert.Equal(2000, expensiveEntry.Decision.TargetPowerWatts);
        Assert.Equal(75m, expensiveEntry.StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateCoversConsumptionFromBatteryEvenBelowAveragePrice()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(80m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.18m, 0.26m, 0.30m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.50m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Discharge, entry.Decision.Instruction.DecisionState);
        Assert.Equal(2000, entry.Decision.TargetPowerWatts);
        Assert.Contains(entry.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.SelfConsumptionDischarge);
    }

    [Fact]
    public void SimulateHoldsBatteryEnergyForMoreExpensiveShortage()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(20m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 10m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.20m, 0.50m);
        var pvForecast = CreatePvForecast(0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.75m, 0.75m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.Equal(BatteryDecisionState.Discharge, result.Entries[0].Decision.Instruction.DecisionState);
        Assert.Equal(1000, result.Entries[0].Decision.TargetPowerWatts);
        Assert.Contains(result.Entries[0].Reasons, reason => reason.RuleName == BatteryForecastRuleIds.HoldForExpensiveSlot);
        Assert.Equal(BatteryDecisionState.Discharge, result.Entries[1].Decision.Instruction.DecisionState);
        Assert.Equal(3000, result.Entries[1].Decision.TargetPowerWatts);
        Assert.DoesNotContain(result.Entries, entry => entry.Decision.Instruction.DecisionState == BatteryDecisionState.Charge);
    }

    [Fact]
    public void SimulateDoesNotGridChargeWhenShortageIsNotMoreExpensiveThanChargingIncludingLosses()
    {
        // Reproduces the night of 2026-10-14: charging at 0.29 EUR only to avoid 0.30 EUR import loses money through efficiency losses,
        // and the expensive evening slot is covered by PV surplus anyway.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(30m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 15m, maximumChargePowerWatts: 5000, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m);
        var priceForecast = CreatePriceForecast(0.29m, 0.29m, 0.30m, 0.30m, 0.25m, 0.45m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m, 0m, 3.00m, 0m);
        var consumptionForecast = CreateConsumptionForecast(1.00m, 1.00m, 1.00m, 1.00m, 1.00m, 1.00m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.09m);

        Assert.DoesNotContain(result.Entries, entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid);
        Assert.Equal(BatteryDecisionState.Discharge, result.Entries[0].Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Entries[4].Decision.Instruction.ChargeSource);
        Assert.Equal(BatteryDecisionState.Discharge, result.Entries[5].Decision.Instruction.DecisionState);
    }

    [Fact]
    public void SimulateGridChargesOnlyForClearlyMoreExpensiveShortage()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(30m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 15m, maximumChargePowerWatts: 5000, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m);
        var priceForecast = CreatePriceForecast(0.29m, 0.29m, 0.30m, 0.30m, 0.25m, 0.45m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m, 0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(1.00m, 1.00m, 1.00m, 1.00m, 0m, 1.00m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.09m);

        var gridChargeEntries = result.Entries
            .Where(entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid)
            .ToArray();
        var gridChargeEntry = Assert.Single(gridChargeEntries);
        Assert.Equal(result.Entries[4].TimeSlot, gridChargeEntry.TimeSlot);
        Assert.Contains(gridChargeEntry.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.PlannedGridCharge);
        Assert.Equal(BatteryDecisionState.Discharge, result.Entries[5].Decision.Instruction.DecisionState);

        // The optimizer plans on a 0.05 kWh energy grid, so the charged energy may miss the exact need by a few Wh.
        Assert.InRange(result.Entries[5].Decision.TargetPowerWatts, 3950, 4000);
    }

    [Fact]
    public void SimulateChargesInCheaperPvSlotInsteadOfExpensiveNight()
    {
        // Pattern of 2026-10-17: the battery is empty at night (0.31), a midday slot with little PV costs 0.28 and the evening 0.45.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(15m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 15m, maximumChargePowerWatts: 5000, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m);
        var priceForecast = CreatePriceForecast(0.31m, 0.31m, 0.28m, 0.45m);
        var pvForecast = CreatePvForecast(0m, 0m, 0.30m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.50m, 0.50m, 0.20m, 1.00m);

        var result = simulator.Simulate(priceForecast, pvForecast, consumptionForecast, batteryState, batteryConfiguration, feedInCompensationPricePerKwh: 0.08m);

        Assert.All(result.Entries.Take(2), entry => Assert.NotEqual(BatteryChargeSource.Grid, entry.Decision.Instruction.ChargeSource));
        Assert.Equal(BatteryChargeSource.Grid, result.Entries[2].Decision.Instruction.ChargeSource);
        Assert.Equal(BatteryDecisionState.Discharge, result.Entries[3].Decision.Instruction.DecisionState);
        Assert.InRange(result.Entries[3].Decision.TargetPowerWatts, 3950, 4000);
    }

    [Fact]
    public void SimulateWithLiveCarLoadHoldsEnergyForMoreExpensiveEvening()
    {
        // 2026-10-17 15:45: an electric car draws 5 kW at 0.33 EUR/kWh, the evening costs 0.42. The forecast only knew the
        // normal house load; with the live load the optimizer keeps the energy the evening needs instead of feeding the car.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(30m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 15m, maximumChargePowerWatts: 5000, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m);
        var priceForecast = CreatePriceForecast(0.33m, 0.42m, 0.42m, 0.42m, 0.42m);
        var pvForecast = CreatePvForecast(0.10m, 0m, 0m, 0m, 0m);
        var consumptionForecast = BatteryForecastService.ApplyCurrentNetLoad(
            CreateConsumptionForecast(0.20m, 0.30m, 0.30m, 0.30m, 0.30m),
            pvForecast,
            ForecastStartsAtUtc,
            currentNetLoadWatts: 5000m);

        var result = simulator.Simulate(priceForecast, pvForecast, consumptionForecast, batteryState, batteryConfiguration, feedInCompensationPricePerKwh: 0.08m);

        Assert.Equal(1.25m, result.Entries[0].ExpectedGridImportBeforeBatteryKwh);
        Assert.Equal(BatteryForecastRuleIds.HoldForExpensiveSlot, result.Entries[0].Reasons[0].RuleName);
        Assert.True(result.Entries[0].Decision.TargetPowerWatts < 1500, $"Der Akku soll das Auto nur mit dem Rest ueber dem Abendbedarf versorgen, geplant waren {result.Entries[0].Decision.TargetPowerWatts} W.");
        Assert.All(result.Entries.Skip(1), entry => Assert.Equal(BatteryDecisionState.Discharge, entry.Decision.Instruction.DecisionState));
    }

    [Fact]
    public void SimulateNeverGridChargesOnEstimatedPrices()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(15m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 15m, maximumChargePowerWatts: 5000, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m);
        var priceForecast = new[]
        {
            new TibberPriceForecastSlot(CreateTimeSlot(0), 0.10m, "EUR") { IsEstimated = true },
            new TibberPriceForecastSlot(CreateTimeSlot(1), 0.45m, "EUR") { IsEstimated = true }
        };

        var result = simulator.Simulate(priceForecast, CreatePvForecast(0m, 0m), CreateConsumptionForecast(0.20m, 1.00m), batteryState, batteryConfiguration, feedInCompensationPricePerKwh: 0.08m);

        Assert.DoesNotContain(result.Entries, entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid);
    }

    [Fact]
    public void SimulateSkipsGridChargingWhenWearCostEatsThePriceSpread()
    {
        // Same situation as the profitable grid charge above, but each extra cycle costs 0.20 EUR/kWh of battery ageing.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(30m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 10m,
            MinimumStateOfChargePercent = 15m,
            MaximumChargePowerWatts = 5000,
            MaximumDischargePowerWatts = 5000,
            RoundTripEfficiencyPercent = 90m,
            WearCostPerKwh = 0.20m
        });
        var priceForecast = CreatePriceForecast(0.29m, 0.29m, 0.30m, 0.30m, 0.25m, 0.45m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m, 0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(1.00m, 1.00m, 1.00m, 1.00m, 0m, 1.00m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.09m);

        Assert.DoesNotContain(result.Entries, entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid);
    }

    [Fact]
    public void SimulateSkipsHoldingBelowConfiguredMinimumSavings()
    {
        // Holding at 0.20 EUR for a 0.50 EUR shortage saves 0.30 EUR/kWh, which is below the configured 0.35 EUR/kWh.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(20m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 10m,
            MinimumStateOfChargePercent = 10m,
            MaximumDischargePowerWatts = 3000,
            RoundTripEfficiencyPercent = 100m,
            MinimumSavingsPerKwh = 0.35m
        });
        var priceForecast = CreatePriceForecast(0.20m, 0.50m);
        var pvForecast = CreatePvForecast(0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.75m, 0.75m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.Equal(3000, result.Entries[0].Decision.TargetPowerWatts);
        Assert.DoesNotContain(result.Entries, entry => entry.Reasons.Any(reason => reason.RuleName == BatteryForecastRuleIds.HoldForExpensiveSlot));
    }

    [Fact]
    public void SimulateDischargesBeforeFuturePvSurplus()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(95m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 10m,
            MinimumStateOfChargePercent = 10m,
            MaximumDischargePowerWatts = 3000,
            RoundTripEfficiencyPercent = 100m,
            TargetEndStateOfChargePercent = 25m,
            PlanningMinimumStateOfChargePercent = 10m
        });
        var priceForecast = CreatePriceForecast(0.12m, 0.40m, 0.40m);
        var pvForecast = CreatePvForecast(0m, 1.50m, 1.50m);
        var consumptionForecast = CreateConsumptionForecast(0.50m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.09m);

        var entry = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Discharge, entry.Decision.Instruction.DecisionState);
        Assert.Contains(entry.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.SelfConsumptionDischarge);
    }

    [Fact]
    public void SimulateDoesNotDischargeBelowConfiguredMinimumStateOfCharge()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(12m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 10m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.60m, 0.10m, 0.20m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.50m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var expensiveEntry = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Discharge, expensiveEntry.Decision.Instruction.DecisionState);
        Assert.Equal(800, expensiveEntry.Decision.TargetPowerWatts);
        Assert.Equal(10m, expensiveEntry.StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateLeavesFullBatteryIdleWhenChargingWouldBeRequired()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(100m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, maximumChargePowerWatts: 3000);
        var priceForecast = CreatePriceForecast(-0.30m);
        var pvForecast = CreatePvForecast(0m);
        var consumptionForecast = CreateConsumptionForecast(0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries.Single();
        Assert.Equal(BatteryDecisionState.Idle, entry.Decision.Instruction.DecisionState);
        Assert.Equal(0, entry.Decision.TargetPowerWatts);
        Assert.Equal(100m, entry.StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateAppliesRoundTripEfficiencyWhenCharging()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(50m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(12m, maximumChargePowerWatts: 3000, roundTripEfficiencyPercent: 90m);
        var priceForecast = CreatePriceForecast(-0.05m);
        var pvForecast = CreatePvForecast(0m);
        var consumptionForecast = CreateConsumptionForecast(0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries.Single();
        Assert.Equal(BatteryDecisionState.Charge, entry.Decision.Instruction.DecisionState);
        Assert.True(entry.StateOfChargeAfterPercent < 56.25m);
        Assert.Equal(55.9293m, entry.StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateAppliesRoundTripEfficiencyWhenDischarging()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(50m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(12m, minimumStateOfChargePercent: 10m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 90m);
        var priceForecast = CreatePriceForecast(0.50m, 0.10m, 0.20m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.75m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Discharge, entry.Decision.Instruction.DecisionState);
        Assert.True(entry.StateOfChargeAfterPercent < 43.75m);
        Assert.Equal(43.4119m, entry.StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateKeepsOneToOneStateOfChargeWhenEfficiencyIsOneHundredPercent()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(50m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(12m, maximumChargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(-0.05m);
        var pvForecast = CreatePvForecast(0m);
        var consumptionForecast = CreateConsumptionForecast(0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.Equal(56.25m, result.Entries.Single().StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulateDischargesBeforeFutureNegativePriceWindow()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(37m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(12m, minimumStateOfChargePercent: 10m, maximumChargePowerWatts: 3000, maximumDischargePowerWatts: 3000);
        var priceForecast = CreatePriceForecast(0.30m, 0.30m, -0.05m, -0.05m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.50m, 0.50m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.Equal(BatteryDecisionState.Discharge, result.Entries[0].Decision.Instruction.DecisionState);
        Assert.Contains(result.Entries[0].Reasons, reason => reason.RuleName == "DISCHARGE_BEFORE_NEGATIVE_PRICE_WINDOW");
        Assert.Equal(BatteryDecisionState.Charge, result.Entries[2].Decision.Instruction.DecisionState);
        Assert.True(result.Entries[2].StateOfChargeAfterPercent > result.Entries[1].StateOfChargeAfterPercent);
        Assert.All(result.Entries, entry => Assert.True(entry.StateOfChargeAfterPercent >= batteryConfiguration.MinimumStateOfChargePercent));
    }

    [Fact]
    public void SimulateKeepsNoEndOfHorizonReserveAndStopsAtPlanningMinimum()
    {
        // The horizon end only reflects when prices are published; only the planning minimum protects the battery.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(26m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(
            12m,
            minimumStateOfChargePercent: 10m,
            maximumDischargePowerWatts: 3000,
            roundTripEfficiencyPercent: 100m,
            targetEndStateOfChargePercent: 25m);
        var priceForecast = CreatePriceForecast(0.30m, 0.30m, 0.30m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.50m, 0.50m, 0.50m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.All(result.Entries, entry => Assert.Equal(BatteryDecisionState.Discharge, entry.Decision.Instruction.DecisionState));
        Assert.DoesNotContain(result.Entries, entry => entry.Reasons.Any(reason => reason.RuleName == BatteryForecastRuleIds.EndSocReserve));
        Assert.All(result.Entries, entry => Assert.True(entry.StateOfChargeAfterPercent >= batteryConfiguration.PlanningMinimumStateOfChargePercent));
    }

    [Fact]
    public void SimulateNeverPlansGridChargingOnEstimatedPrices()
    {
        // Slot 0 has a published price; slots 1 and 2 are estimated from a comparable day.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(20m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 15m, maximumChargePowerWatts: 5000, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 100m);
        var priceForecast = new[]
        {
            new TibberPriceForecastSlot(CreateTimeSlot(0), 0.30m, "EUR"),
            new TibberPriceForecastSlot(CreateTimeSlot(1), 0.10m, "EUR") { IsEstimated = true },
            new TibberPriceForecastSlot(CreateTimeSlot(2), 0.50m, "EUR") { IsEstimated = true }
        };
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0m, 0m, 1.00m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.True(result.Entries[2].IsPriceEstimated);
        Assert.Equal(BatteryChargeSource.Grid, result.Entries[0].Decision.Instruction.ChargeSource);
        Assert.Equal(BatteryDecisionState.Idle, result.Entries[1].Decision.Instruction.DecisionState);
    }

    [Fact]
    public void SimulateLimitsNeedBasedGridChargingToPlanningMaximum()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(50m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 2m,
            MinimumStateOfChargePercent = 10m,
            MaximumChargePowerWatts = 5000,
            MaximumDischargePowerWatts = 3000,
            RoundTripEfficiencyPercent = 100m,
            PlanningMaximumStateOfChargePercent = 90m
        });
        var priceForecast = CreatePriceForecast(0.10m, 0.30m, 0.50m, 0.50m, 0.50m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0m, 0m, 0.75m, 0.75m, 0.75m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Charge, entry.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.Grid, entry.Decision.Instruction.ChargeSource);
        Assert.Equal(3200, entry.Decision.TargetPowerWatts);
        Assert.Equal(90m, entry.StateOfChargeAfterPercent);
        Assert.Contains(entry.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.PlannedGridCharge);
        Assert.All(result.Entries, forecastEntry => Assert.True(forecastEntry.StateOfChargeAfterPercent <= 90m));
    }

    [Fact]
    public void SimulateLimitsPvChargingToPlanningMaximum()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(94m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 10m,
            MaximumChargePowerWatts = 3000,
            RoundTripEfficiencyPercent = 100m,
            PlanningMaximumStateOfChargePercent = 95m
        });
        var priceForecast = CreatePriceForecast(0.20m);
        var pvForecast = CreatePvForecast(1.00m);
        var consumptionForecast = CreateConsumptionForecast(0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries.Single();
        Assert.Equal(BatteryDecisionState.Charge, entry.Decision.Instruction.DecisionState);
        Assert.Equal(400, entry.Decision.TargetPowerWatts);
        Assert.Equal(95m, entry.StateOfChargeAfterPercent);
    }

    [Fact]
    public void SimulatePreventsChargingWithConcreteRuleIdWhenPlanningMaximumIsReached()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(90m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 12m,
            MaximumChargePowerWatts = 3000,
            RoundTripEfficiencyPercent = 100m,
            PlanningMaximumStateOfChargePercent = 90m
        });
        var priceForecast = CreatePriceForecast(-0.10m, 0.30m, 0.50m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        var entry = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Idle, entry.Decision.Instruction.DecisionState);
        Assert.Equal(0, entry.Decision.TargetPowerWatts);
        Assert.Equal(90m, entry.StateOfChargeAfterPercent);
        Assert.Contains(entry.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.PlanningMaximumSocHeadroom);
    }

    [Fact]
    public void SimulateAddsGridChargingToCheapPvSlotInsteadOfLaterExpensiveSlot()
    {
        // 2026-10-17: PV alone does not fill the battery; the cheap midday slot must take the grid share,
        // not the 0.35 EUR slot right before the evening shortage.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(20m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, minimumStateOfChargePercent: 15m, maximumChargePowerWatts: 5000, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m);
        var priceForecast = CreatePriceForecast(0.29m, 0.35m, 0.44m, 0.44m);
        var pvForecast = CreatePvForecast(0.75m, 0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.25m, 0m, 1.00m, 1.00m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.09m);

        var middaySlot = result.Entries[0];
        Assert.Equal(BatteryDecisionState.Charge, middaySlot.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.Grid, middaySlot.Decision.Instruction.ChargeSource);
        Assert.Equal(5000, middaySlot.Decision.TargetPowerWatts);
        Assert.Contains("PV-Ueberschuss", middaySlot.Reasons[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SimulateStaysIdleForNegligibleExpectedImport()
    {
        // Reproduces the NullReferenceException of 2026-10-15 22:30: a tiny import without any planned hold.
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(50m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(10m, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.30m, 0.30m);
        var pvForecast = CreatePvForecast(0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0.0005m, 0.0005m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.All(result.Entries, entry => Assert.Equal(BatteryDecisionState.Idle, entry.Decision.Instruction.DecisionState));
        Assert.All(result.Entries, entry => Assert.Equal(BatteryForecastRuleIds.NeutralIdle, entry.Reasons[0].RuleName));
    }

    [Fact]
    public void SimulateDoesNotGridChargeWithoutConsumptionNeed()
    {
        var simulator = new BatteryForecastSimulator();
        var batteryState = new BatteryState(40m, ForecastStartsAtUtc);
        var batteryConfiguration = new BatteryConfiguration(12m, maximumChargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var priceForecast = CreatePriceForecast(0.05m, 0.30m, 0.50m);
        var pvForecast = CreatePvForecast(0m, 0m, 0m);
        var consumptionForecast = CreateConsumptionForecast(0m, 0m, 0m);

        var result = simulator.Simulate(
            priceForecast,
            pvForecast,
            consumptionForecast,
            batteryState,
            batteryConfiguration,
            feedInCompensationPricePerKwh: 0.08m);

        Assert.All(result.Entries, entry => Assert.Equal(BatteryDecisionState.Idle, entry.Decision.Instruction.DecisionState));
        Assert.All(result.Entries, entry => Assert.Equal(40m, entry.StateOfChargeAfterPercent));
    }

    [Fact]
    public void FixedTariffSlotsAreNeverGridChargedEvenBeforeExpensiveDynamicPrices()
    {
        // Eight fixed-tariff quarter hours at 0.10, then dynamic 0.60 with demand: without the fixed-tariff flag the
        // cheap slots would be used for grid charging.
        var prices = Enumerable.Repeat(0.10m, 8).Concat(Enumerable.Repeat(0.60m, 8)).ToArray();
        var consumption = Enumerable.Repeat(0m, 8).Concat(Enumerable.Repeat(0.5m, 8)).ToArray();
        var configuration = new BatteryConfiguration(10m, maximumChargePowerWatts: 4000, roundTripEfficiencyPercent: 100m);
        IReadOnlyList<TibberPriceForecastSlot> Prices(bool fixedTariff) => CreatePriceForecast(prices)
            .Select((slot, index) => slot with { IsFixedTariff = fixedTariff && index < 8 }).ToArray();
        BatteryForecastResult Simulate(bool fixedTariff) => new BatteryForecastSimulator().Simulate(Prices(fixedTariff),
            CreatePvForecast(new decimal[16]), CreateConsumptionForecast(consumption), new BatteryState(20m, ForecastStartsAtUtc), configuration, 0.08m);

        Assert.Contains(Simulate(false).Entries, entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid);
        Assert.DoesNotContain(Simulate(true).Entries.Take(8), entry => entry.Decision.Instruction.ChargeSource == BatteryChargeSource.Grid);
    }

    private static IReadOnlyList<TibberPriceForecastSlot> CreatePriceForecast(params decimal[] prices)
    {
        return prices
            .Select((price, index) => new TibberPriceForecastSlot(CreateTimeSlot(index), price, "EUR"))
            .ToArray();
    }

    private static IReadOnlyList<PvYieldForecastSlot> CreatePvForecast(params decimal[] expectedPvYieldKwh)
    {
        return expectedPvYieldKwh
            .Select((pvYield, index) => new PvYieldForecastSlot(CreateTimeSlot(index), pvYield))
            .ToArray();
    }

    private static IReadOnlyList<ConsumptionForecastSlot> CreateConsumptionForecast(params decimal[] expectedConsumptionKwh)
    {
        return expectedConsumptionKwh
            .Select((consumption, index) => new ConsumptionForecastSlot(CreateTimeSlot(index), consumption))
            .ToArray();
    }

    private static ForecastTimeSlot CreateTimeSlot(int index)
    {
        var startsAtUtc = ForecastStartsAtUtc.AddMinutes(15 * index);

        return new ForecastTimeSlot(startsAtUtc, startsAtUtc.AddMinutes(15));
    }
}
