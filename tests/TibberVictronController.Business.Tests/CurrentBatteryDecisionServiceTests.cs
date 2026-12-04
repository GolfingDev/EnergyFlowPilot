using System.Globalization;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;
using TibberVictronController.Business.Tests.TestDoubles;

namespace TibberVictronController.Business.Tests;

public sealed class CurrentBatteryDecisionServiceTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 5, 2, 10, 5, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false, 27)]
    [InlineData(true, 27)]
    [InlineData(false, 3500)]
    [InlineData(false, -2000)]
    public async Task GridChargeIsBlockedBySecondaryDischargeForManualAndAllPlannedPaths(bool manual, int gridWatts)
    {
        var config = new BatteryConfiguration(19.2m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m);
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(config),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(gridWatts, 3090, NowUtc, 3030)
            { SupplementaryBatteryMonitoringRequired = true, SupplementaryBatteryMeasuredAtUtc = NowUtc, SupplementaryBatteryDischargeWatts = 774 }),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.20m, 0.45m)),
            BatteryForecastService = new StaticBatteryForecastService(CreatePlanForecast(config,
                new BatteryDecisionInstruction(BatteryDecisionState.Charge, BatteryChargeSource.Grid), 3846, BatteryForecastRuleIds.PlannedGridCharge)),
            ControllerSettingStore = CreateSettingsStore(manual ? 3846 : 0, manual ? NowUtc.AddMinutes(15) : null),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });
        var result = await service.CalculateCurrentDecisionAsync();
        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Equal(0, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, r => r.RuleName == CurrentBatteryDecisionRuleIds.SupplementaryGridChargeBlocked);
        Assert.Contains("SupplementaryBatteryDischargeWatts", result.InputSummaryJson);
        using var json = System.Text.Json.JsonDocument.Parse(result.InputSummaryJson);
        Assert.Equal(5000, json.RootElement.GetProperty("DecisionParameters").GetProperty("MaximumChargePowerWatts").GetInt32());
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncReturnsIdleForStaleSiteTelemetry()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(55m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(500, 1200, NowUtc.AddMinutes(-10))),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.35m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.StaleSiteTelemetry);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncReturnsIdleWhenBatteryStateIsMissing()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new ThrowingBatteryStateProvider("Es liegt noch kein Live-Akkuladestand aus Victron MQTT vor."),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(500, 1200, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.35m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.MissingBatteryState);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncReturnsIdleWhenSiteTelemetryIsMissing()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(55m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m)),
            CurrentSiteTelemetryProvider = new ThrowingCurrentSiteTelemetryProvider("Es liegt noch kein Live-Hausverbrauch aus Victron MQTT vor."),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.35m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.MissingSiteTelemetry);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncCoversCurrentGridImportWhenPriceLookupFails()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(55m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(500, 0, NowUtc)),
            TibberPriceForecastProvider = new ThrowingTibberPriceForecastProvider("Tibber API ist derzeit nicht erreichbar."),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(500, result.Decision.TargetPowerWatts);
        Assert.Null(result.TibberPricePerKwh);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.CoverCurrentGridImport);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDischargesOnlyUpToCurrentGridImport()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(1200, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.48m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(1200, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncUsesOldSocWhenSiteTelemetryIsFresh()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc.AddHours(-2))),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(1200, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.48m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(1200, result.Decision.TargetPowerWatts);
        Assert.Equal(NowUtc.AddHours(-2), result.BatteryState.MeasuredAtUtc);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncUsesActiveManualGridCharge()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 3000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(1200, 0, NowUtc)),
            TibberPriceForecastProvider = new ThrowingTibberPriceForecastProvider("Tibber darf fuer manuelle Ladung nicht gebraucht werden."),
            ControllerSettingStore = CreateSettingsStore(manualChargePowerWatts: 2500, manualChargeExpiresAtUtc: NowUtc.AddMinutes(30)),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.Grid, result.Decision.Instruction.ChargeSource);
        Assert.Equal(2500, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.ManualGridCharge);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncCapsManualGridChargeToBatteryMaximum()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 3000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(1200, 0, NowUtc)),
            TibberPriceForecastProvider = new ThrowingTibberPriceForecastProvider("Tibber darf fuer manuelle Ladung nicht gebraucht werden."),
            ControllerSettingStore = CreateSettingsStore(manualChargePowerWatts: 5000, manualChargeExpiresAtUtc: NowUtc.AddMinutes(30)),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(3000, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason =>
            reason.RuleName == CurrentBatteryDecisionRuleIds.ManualGridCharge &&
            reason.Message.Contains("5000 Watt", StringComparison.Ordinal) &&
            reason.Message.Contains("3000 Watt", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-30)]
    [InlineData(0)]
    [InlineData(30)]
    public async Task CalculateCurrentDecisionAsyncIgnoresGridPowerInsideDeadband(int currentGridImportWatts)
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 3000, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(currentGridImportWatts, 1200, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.48m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Equal(currentGridImportWatts, result.SiteTelemetry.CurrentGridImportWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.GridPowerDeadband);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDischargesAboveGridPowerDeadband()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(31, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.48m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(31, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDischargesAtNeutralPriceWhenForecastKeepsReserve()
    {
        var batteryConfiguration = new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 12m,
            MinimumStateOfChargePercent = 10m,
            MaximumDischargePowerWatts = 3000,
            RoundTripEfficiencyPercent = 100m,
            TargetEndStateOfChargePercent = 25m,
            PlanningMinimumStateOfChargePercent = 15m,
            PlanningMaximumStateOfChargePercent = 95m
        });
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(95m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(batteryConfiguration),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(800, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.20m, 0.18m, 0.30m)),
            BatteryForecastService = new StaticBatteryForecastService(new BatteryForecastResult(
                new BatteryState(95m, NowUtc),
                batteryConfiguration,
                new[]
                {
                    CreateForecastEntry(
                        stateOfChargeBeforePercent: 95m,
                        stateOfChargeAfterPercent: 70m)
                })),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(800, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.ForecastAllowsLoadCoverageDischarge);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncChargesFromPvAboveGridPowerDeadband()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 3000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-31, 1200, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(31, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncChargesFromPvWhenCurrentGridImportIsNegative()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 3000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-1400, 2200, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(1400, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.AbsorbGridExport);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncChargesFromPvExportWhenPriceLookupFails()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 3000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-1400, 2200, NowUtc)),
            TibberPriceForecastProvider = new ThrowingTibberPriceForecastProvider("Tibber API ist derzeit nicht erreichbar."),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(1400, result.Decision.TargetPowerWatts);
        Assert.Null(result.TibberPricePerKwh);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.AbsorbGridExport);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncLogsWhenPvChargeIsLimitedBySettings()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 2500)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-4200, 5000, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(2500, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason =>
            reason.RuleName == CurrentBatteryDecisionRuleIds.ChargePowerLimitedBySettings &&
            reason.Message.Contains("4200 Watt", StringComparison.Ordinal) &&
            reason.Message.Contains("2500 Watt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDoesNotChargeFromPvAbovePlanningMaximum()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(99m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(new BatteryConfigurationValues
            {
                TotalCapacityKwh = 12m,
                MaximumChargePowerWatts = 3000,
                PlanningMaximumStateOfChargePercent = 95m
            })),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-1400, 2200, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Equal(0, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.PlanningMaximumSocHeadroom);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncKeepsActivePvChargePowerInExportCalculation()
    {
        var decisionLogRepository = new FakeDecisionLogRepository();
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddMinutes(-1),
            validFromUtc: NowUtc.AddMinutes(-1),
            validToUtc: NowUtc.AddMinutes(54),
            decisionState: BatteryDecisionState.Charge,
            chargeSource: BatteryChargeSource.PV,
            targetPowerWatts: 5000));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 5000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-3000, 8000, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = decisionLogRepository
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(5000, result.Decision.TargetPowerWatts);
        Assert.Equal(-8000, result.SiteTelemetry.CurrentGridImportWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDoesNotInferExportFromActivePvChargeWhenGridImports()
    {
        var decisionLogRepository = new FakeDecisionLogRepository();
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddMinutes(-1),
            validFromUtc: NowUtc.AddMinutes(-1),
            validToUtc: NowUtc.AddMinutes(54),
            decisionState: BatteryDecisionState.Charge,
            chargeSource: BatteryChargeSource.PV,
            targetPowerWatts: 476));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 5000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(12, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = decisionLogRepository
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Equal(0, result.Decision.TargetPowerWatts);
        Assert.Equal(12, result.SiteTelemetry.CurrentGridImportWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.GridPowerDeadband);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncHoldsSmallPvChargeAfterStrongDischarge()
    {
        var decisionLogRepository = new FakeDecisionLogRepository();
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddMinutes(-1),
            validFromUtc: NowUtc.AddMinutes(-1),
            validToUtc: NowUtc.AddMinutes(14),
            decisionState: BatteryDecisionState.Discharge,
            chargeSource: null,
            targetPowerWatts: 2500));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(69m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 5000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-190, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = decisionLogRepository
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Equal(0, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.DirectionChangeHold);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncAllowsSmallPvChargeAfterConfiguredHoldCycles()
    {
        var decisionLogRepository = new FakeDecisionLogRepository();
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddMinutes(-1),
            validFromUtc: NowUtc.AddMinutes(-1),
            validToUtc: NowUtc.AddMinutes(14),
            decisionState: BatteryDecisionState.Idle,
            chargeSource: null,
            targetPowerWatts: 0));
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddMinutes(-2),
            validFromUtc: NowUtc.AddMinutes(-2),
            validToUtc: NowUtc.AddMinutes(13),
            decisionState: BatteryDecisionState.Idle,
            chargeSource: null,
            targetPowerWatts: 0));
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddMinutes(-3),
            validFromUtc: NowUtc.AddMinutes(-3),
            validToUtc: NowUtc.AddMinutes(12),
            decisionState: BatteryDecisionState.Discharge,
            chargeSource: null,
            targetPowerWatts: 2500));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(69m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 5000)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-190, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = decisionLogRepository
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(190, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDischargesFullLoadIncludingRunningBatteryDischarge()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(537, 0, NowUtc, currentBatteryPowerWatts: -820)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.48m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(537 + 820 - 30, result.Decision.TargetPowerWatts);
        Assert.Equal(537, result.SiteTelemetry.CurrentGridImportWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncKeepsDischargingWhenBatteryAlreadyCoversLoad()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(5, 0, NowUtc, currentBatteryPowerWatts: -1000)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.48m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(975, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncConvertsDischargePowerToAcSideWithEfficiency()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 81m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(0, 0, NowUtc, currentBatteryPowerWatts: -1000)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.48m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(900 - 30, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncAbsorbsFullPvSurplusIncludingRunningBatteryCharge()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-1500, 4000, NowUtc, currentBatteryPowerWatts: 1200)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.18m, 0.15m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(2700, result.Decision.TargetPowerWatts);
        Assert.Equal(-1500, result.SiteTelemetry.CurrentGridImportWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncReducesDischargeByMeasuredFeedInBasedOnRequestedPower()
    {
        // Reproduces 2026-10-14 23:20: 4070 W were requested, the inverter drew 4854 W DC (AC-output loads and losses)
        // and 380 W were fed into the grid. The next target must shrink by the measured feed-in plus the import margin.
        var decisionLogRepository = new FakeDecisionLogRepository();
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddSeconds(-20),
            validFromUtc: NowUtc.AddSeconds(-20),
            validToUtc: NowUtc.AddMinutes(10),
            decisionState: BatteryDecisionState.Discharge,
            chargeSource: null,
            targetPowerWatts: 4070));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(19.2m, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-380, 0, NowUtc, currentBatteryPowerWatts: -4854)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.40m, 0.30m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = decisionLogRepository
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(4070 - 380 - 30, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDoesNotCoverSupplementaryBatteryChargingFromSite()
    {
        // Reproduces 2026-10-14 22:00: the E3/DC charged with about 2 kW from the site while the Victron battery discharged.
        var decisionLogRepository = new FakeDecisionLogRepository();
        decisionLogRepository.SavedEntries.Add(CreateDecisionLogEntry(
            decidedAtUtc: NowUtc.AddSeconds(-20),
            validFromUtc: NowUtc.AddSeconds(-20),
            validToUtc: NowUtc.AddMinutes(10),
            decisionState: BatteryDecisionState.Discharge,
            chargeSource: null,
            targetPowerWatts: 4600));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(60m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(19.2m, maximumDischargePowerWatts: 5000, roundTripEfficiencyPercent: 90m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(20, 0, NowUtc, currentBatteryPowerWatts: -4900)
            {
                SupplementaryBatteryChargeFromSiteWatts = 2000
            }),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.40m, 0.30m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = decisionLogRepository
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(4600 + 20 - 2000 - 30, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason => reason.Message.Contains("Zweitspeicher", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncDoesNotAbsorbExportFromDischargingSupplementaryBattery()
    {
        // Reproduces 2026-10-15 19:54: no PV, the E3/DC discharged 1059 W and 735 W went into the grid.
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(41m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(19.2m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-735, 0, NowUtc, currentBatteryPowerWatts: 0)
            {
                SupplementaryBatteryDischargeWatts = 1059
            }),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.45m, 0.40m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Contains(result.Reasons, reason => reason.RuleName == CurrentBatteryDecisionRuleIds.SupplementaryDischargeExport);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncAbsorbsOnlyExportBeyondSupplementaryDischarge()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(41m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(19.2m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-2000, 3000, NowUtc, currentBatteryPowerWatts: 0)
            {
                SupplementaryBatteryDischargeWatts = 500
            }),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.40m)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.PV, result.Decision.Instruction.ChargeSource);
        Assert.Equal(1500, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncAddsPlannedGridShareToLivePvSurplus()
    {
        // The plan expects 1000 W PV surplus plus 2000 W grid charging; live there are 1500 W surplus.
        var batteryConfiguration = new BatteryConfiguration(19.2m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m);
        var planEntry = new BatteryForecastEntry(
            new ForecastTimeSlot(NowUtc.AddMinutes(-5), NowUtc.AddMinutes(10)),
            TibberPricePerKwh: 0.29m,
            TibberPriceCurrency: "EUR",
            ExpectedPvYieldKwh: 0.50m,
            ExpectedConsumptionKwh: 0.25m,
            ExpectedGridImportBeforeBatteryKwh: -0.25m,
            StateOfChargeBeforePercent: 30m,
            StateOfChargeAfterPercent: 34m,
            new CurrentBatteryDecision(new BatteryDecisionInstruction(BatteryDecisionState.Charge, BatteryChargeSource.Grid), 3000),
            new[] { new BatteryDecisionReason(BatteryForecastRuleIds.PlannedGridCharge, "Test-Plan.") });
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(30m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(batteryConfiguration),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(-1500, 0, NowUtc, currentBatteryPowerWatts: 0)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.29m, 0.44m)),
            BatteryForecastService = new StaticBatteryForecastService(new BatteryForecastResult(new BatteryState(30m, NowUtc), batteryConfiguration, new[] { planEntry })),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.Grid, result.Decision.Instruction.ChargeSource);
        Assert.Equal(1500 + 2000, result.Decision.TargetPowerWatts);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncGridChargesOnlyWithPlannedPower()
    {
        var batteryConfiguration = new BatteryConfiguration(12m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m);
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(batteryConfiguration),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(800, 0, NowUtc, currentBatteryPowerWatts: 0)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.20m, 0.45m)),
            BatteryForecastService = new StaticBatteryForecastService(CreatePlanForecast(
                batteryConfiguration,
                new BatteryDecisionInstruction(BatteryDecisionState.Charge, BatteryChargeSource.Grid),
                1200,
                BatteryForecastRuleIds.PlannedGridCharge)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Charge, result.Decision.Instruction.DecisionState);
        Assert.Equal(BatteryChargeSource.Grid, result.Decision.Instruction.ChargeSource);
        Assert.Equal(1200, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.PlannedGridCharge);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncHoldsBatteryEnergyWhenPlanReservesItForExpensiveSlot()
    {
        var batteryConfiguration = new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m);
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(batteryConfiguration),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(800, 0, NowUtc, currentBatteryPowerWatts: 0)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.20m, 0.45m)),
            BatteryForecastService = new StaticBatteryForecastService(CreatePlanForecast(
                batteryConfiguration,
                new BatteryDecisionInstruction(BatteryDecisionState.Idle, chargeSource: null),
                0,
                BatteryForecastRuleIds.HoldForExpensiveSlot)),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Contains(result.Reasons, reason => reason.RuleName == BatteryForecastRuleIds.HoldForExpensiveSlot);
    }

    [Fact]
    public async Task CalculateCurrentDecisionAsyncCoversLoadWithoutGridChargeWhenForecastFails()
    {
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(new BatteryConfiguration(12m, maximumDischargePowerWatts: 3000, roundTripEfficiencyPercent: 100m)),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(800, 0, NowUtc)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.10m, 0.45m)),
            BatteryForecastService = new ThrowingBatteryForecastService("PV-Prognose nicht erreichbar."),
            ControllerSettingStore = CreateSettingsStore(),
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Discharge, result.Decision.Instruction.DecisionState);
        Assert.Equal(800, result.Decision.TargetPowerWatts);
        Assert.Contains(result.Reasons, reason =>
            reason.RuleName == CurrentBatteryDecisionRuleIds.CoverCurrentGridImport &&
            reason.Message.Contains("PV-Prognose nicht erreichbar.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixedTariffBlocksPlannedAndManualGridChargeAndEndsTheManualCharge(bool manual)
    {
        var config = new BatteryConfiguration(12m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m);
        var settings = CreateSettingsStore(manual ? 2500 : 0, manual ? NowUtc.AddMinutes(30) : null);
        await settings.SaveSettingAsync(new ControllerSetting(ControllerSettingDefaults.FixedTariffPeriodsKey,
            """[{"name":"Stadtwerke Fix","pricePerKwh":0.30,"validFrom":"2026-05-01","validTo":"2026-05-31"}]""",
            ControllerSettingSensitivity.Normal, NowUtc));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(config),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(800, 0, NowUtc, currentBatteryPowerWatts: 0)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.30m, 0.30m)),
            BatteryForecastService = new StaticBatteryForecastService(CreatePlanForecast(config,
                new BatteryDecisionInstruction(BatteryDecisionState.Charge, BatteryChargeSource.Grid), 1200, BatteryForecastRuleIds.PlannedGridCharge)),
            ControllerSettingStore = settings,
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryDecisionState.Idle, result.Decision.Instruction.DecisionState);
        Assert.Equal(0, result.Decision.TargetPowerWatts);
        var reason = Assert.Single(result.Reasons, r => r.RuleName == CurrentBatteryDecisionRuleIds.FixedTariffGridChargeBlocked);
        Assert.Contains("Stadtwerke Fix", reason.Message);
        Assert.DoesNotContain(result.Reasons, r => r.RuleName == CurrentBatteryDecisionRuleIds.ManualGridCharge);
        Assert.Contains("\"fixedTariff\"", result.InputSummaryJson);
        // The manual charge is ended for good: it must not resume when the fixed tariff ends.
        Assert.Equal("0", (await settings.GetSettingAsync(ControllerSettingDefaults.ManualChargePowerWattsKey))!.Value);
    }

    [Fact]
    public async Task OutsideTheFixedTariffPlannedGridChargingStaysAllowed()
    {
        var config = new BatteryConfiguration(12m, maximumChargePowerWatts: 5000, roundTripEfficiencyPercent: 100m);
        var settings = CreateSettingsStore();
        await settings.SaveSettingAsync(new ControllerSetting(ControllerSettingDefaults.FixedTariffPeriodsKey,
            """[{"name":"Fix ab Juni","pricePerKwh":0.30,"validFrom":"2026-06-01","validTo":null}]""", ControllerSettingSensitivity.Normal, NowUtc));
        var service = CreateService(new CurrentBatteryDecisionServiceDependencies
        {
            UtcClock = new FixedUtcClock(NowUtc),
            BatteryStateProvider = new FakeBatteryStateProvider(new BatteryState(40m, NowUtc)),
            BatteryConfigurationProvider = new FakeBatteryConfigurationProvider(config),
            CurrentSiteTelemetryProvider = new FakeCurrentSiteTelemetryProvider(new CurrentSiteTelemetry(800, 0, NowUtc, currentBatteryPowerWatts: 0)),
            TibberPriceForecastProvider = new StaticTibberPriceForecastProvider(CreatePriceForecast(0.20m, 0.45m)),
            BatteryForecastService = new StaticBatteryForecastService(CreatePlanForecast(config,
                new BatteryDecisionInstruction(BatteryDecisionState.Charge, BatteryChargeSource.Grid), 1200, BatteryForecastRuleIds.PlannedGridCharge)),
            ControllerSettingStore = settings,
            DecisionLogRepository = new FakeDecisionLogRepository()
        });

        var result = await service.CalculateCurrentDecisionAsync();

        Assert.Equal(BatteryChargeSource.Grid, result.Decision.Instruction.ChargeSource);
        Assert.DoesNotContain(result.Reasons, r => r.RuleName == CurrentBatteryDecisionRuleIds.FixedTariffGridChargeBlocked);
    }

    private static BatteryForecastResult CreatePlanForecast(
        BatteryConfiguration batteryConfiguration,
        BatteryDecisionInstruction instruction,
        int targetPowerWatts,
        string ruleId)
    {
        return new BatteryForecastResult(
            new BatteryState(40m, NowUtc),
            batteryConfiguration,
            new[]
            {
                new BatteryForecastEntry(
                    new ForecastTimeSlot(NowUtc.AddMinutes(-5), NowUtc.AddMinutes(10)),
                    TibberPricePerKwh: 0.20m,
                    TibberPriceCurrency: "EUR",
                    ExpectedPvYieldKwh: 0m,
                    ExpectedConsumptionKwh: 0.20m,
                    ExpectedGridImportBeforeBatteryKwh: 0.20m,
                    StateOfChargeBeforePercent: 40m,
                    StateOfChargeAfterPercent: 40m,
                    new CurrentBatteryDecision(instruction, targetPowerWatts),
                    new[] { new BatteryDecisionReason(ruleId, "Test-Plan.") })
            });
    }

    private static CurrentBatteryDecisionService CreateService(CurrentBatteryDecisionServiceDependencies dependencies)
    {
        return new CurrentBatteryDecisionService(dependencies);
    }

    private static FakeControllerSettingStore CreateSettingsStore(
        int manualChargePowerWatts = 0,
        DateTimeOffset? manualChargeExpiresAtUtc = null)
    {
        var settingsStore = new FakeControllerSettingStore();
        settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.GridFeedInCompensationPricePerKwhKey,
            "0.08",
            ControllerSettingSensitivity.Normal,
            NowUtc)).GetAwaiter().GetResult();
        settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.TelemetryGridPowerDeadbandWattsKey,
            "30",
            ControllerSettingSensitivity.Normal,
            NowUtc)).GetAwaiter().GetResult();
        settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.DecisionDirectionChangeHoldCyclesKey,
            "2",
            ControllerSettingSensitivity.Normal,
            NowUtc)).GetAwaiter().GetResult();
        settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.DecisionDirectionChangeMinimumPreviousPowerWattsKey,
            "1000",
            ControllerSettingSensitivity.Normal,
            NowUtc)).GetAwaiter().GetResult();
        settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.DecisionDirectionChangeMaximumNewPowerWattsKey,
            "500",
            ControllerSettingSensitivity.Normal,
            NowUtc)).GetAwaiter().GetResult();
        settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.ManualChargePowerWattsKey,
            manualChargePowerWatts.ToString(CultureInfo.InvariantCulture),
            ControllerSettingSensitivity.Normal,
            NowUtc)).GetAwaiter().GetResult();
        settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.ManualChargeExpiresAtUtcKey,
            (manualChargeExpiresAtUtc ?? new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero)).ToString("O", CultureInfo.InvariantCulture),
            ControllerSettingSensitivity.Normal,
            NowUtc)).GetAwaiter().GetResult();

        return settingsStore;
    }

    private static IReadOnlyList<TibberPriceForecastSlot> CreatePriceForecast(params decimal[] prices)
    {
        return prices
            .Select((price, index) => new TibberPriceForecastSlot(
                new ForecastTimeSlot(NowUtc.AddHours(index), NowUtc.AddHours(index + 1)),
                price,
                "EUR"))
            .ToArray();
    }

    private static DecisionLogEntry CreateDecisionLogEntry(
        DateTimeOffset decidedAtUtc,
        DateTimeOffset validFromUtc,
        DateTimeOffset validToUtc,
        BatteryDecisionState decisionState,
        BatteryChargeSource? chargeSource,
        int targetPowerWatts)
    {
        return new DecisionLogEntry(
            Guid.NewGuid(),
            decidedAtUtc,
            validFromUtc,
            validToUtc,
            new CurrentBatteryDecision(new BatteryDecisionInstruction(decisionState, chargeSource), targetPowerWatts),
            stateOfChargePercent: 40m,
            tibberPricePerKwh: 0.30m,
            tibberPriceCurrency: "EUR",
            gridImportWatts: null,
            gridExportWatts: null,
            inputSummaryJson: "{}",
            new[] { new BatteryDecisionReason(CurrentBatteryDecisionRuleIds.AbsorbGridExport, "Testentscheidung.") });
    }

    private static BatteryForecastEntry CreateForecastEntry(
        decimal stateOfChargeBeforePercent,
        decimal stateOfChargeAfterPercent)
    {
        return new BatteryForecastEntry(
            new ForecastTimeSlot(NowUtc, NowUtc.AddHours(1)),
            TibberPricePerKwh: 0.20m,
            TibberPriceCurrency: "EUR",
            ExpectedPvYieldKwh: 0m,
            ExpectedConsumptionKwh: 0.80m,
            ExpectedGridImportBeforeBatteryKwh: 0.80m,
            stateOfChargeBeforePercent,
            stateOfChargeAfterPercent,
            new CurrentBatteryDecision(new BatteryDecisionInstruction(BatteryDecisionState.Idle, chargeSource: null), 0),
            new[] { new BatteryDecisionReason(BatteryForecastRuleIds.NeutralIdle, "Test-Forecast.") });
    }

    private sealed class FakeCurrentSiteTelemetryProvider : ICurrentSiteTelemetryProvider
    {
        private readonly CurrentSiteTelemetry siteTelemetry;

        public FakeCurrentSiteTelemetryProvider(CurrentSiteTelemetry siteTelemetry)
        {
            this.siteTelemetry = siteTelemetry;
        }

        public Task<CurrentSiteTelemetry> GetCurrentSiteTelemetryAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(siteTelemetry);
        }
    }

    private sealed class ThrowingCurrentSiteTelemetryProvider : ICurrentSiteTelemetryProvider
    {
        private readonly string message;

        public ThrowingCurrentSiteTelemetryProvider(string message)
        {
            this.message = message;
        }

        public Task<CurrentSiteTelemetry> GetCurrentSiteTelemetryAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FakeDecisionLogRepository : IDecisionLogRepository
    {
        public List<DecisionLogEntry> SavedEntries { get; } = new();

        public Task SaveDecisionAsync(DecisionLogEntry decisionLogEntry, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SavedEntries.Add(decisionLogEntry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DecisionLogEntry>> GetRecentDecisionsAsync(int maxCount, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<DecisionLogEntry>>(SavedEntries.Take(maxCount).ToArray());
        }

        public Task<IReadOnlyList<DecisionLogEntry>> GetDecisionsAsync(
            DateTimeOffset fromUtc,
            DateTimeOffset toUtc,
            int maxCount,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<DecisionLogEntry>>(SavedEntries
                .Where(entry => entry.DecidedAtUtc >= fromUtc && entry.DecidedAtUtc <= toUtc)
                .OrderBy(entry => entry.DecidedAtUtc)
                .Take(maxCount)
                .ToArray());
        }

        public Task<int> DeleteDecisionsOlderThanAsync(DateTimeOffset thresholdUtc, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(0);
        }
    }

    private sealed class FixedUtcClock : IUtcClock
    {
        public FixedUtcClock(DateTimeOffset utcNow)
        {
            UtcNow = utcNow;
        }

        public DateTimeOffset UtcNow { get; }
    }

    private sealed class StaticTibberPriceForecastProvider : ITibberPriceForecastProvider
    {
        private readonly IReadOnlyList<TibberPriceForecastSlot> priceForecast;

        public StaticTibberPriceForecastProvider(IReadOnlyList<TibberPriceForecastSlot> priceForecast)
        {
            this.priceForecast = priceForecast;
        }

        public Task<IReadOnlyList<TibberPriceForecastSlot>> GetPriceForecastAsync(
            DateTimeOffset startsAtUtc,
            DateTimeOffset endsAtUtc,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(priceForecast);
        }
    }

    private sealed class StaticBatteryForecastService : IBatteryForecastService
    {
        private readonly BatteryForecastResult forecastResult;

        public StaticBatteryForecastService(BatteryForecastResult forecastResult)
        {
            this.forecastResult = forecastResult;
        }

        public Task<BatteryForecastResult> CalculateForecastAsync(
            DateTimeOffset startsAtUtc,
            DateTimeOffset endsAtUtc,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(forecastResult);
        }
    }

    private sealed class ThrowingBatteryForecastService : IBatteryForecastService
    {
        private readonly string message;

        public ThrowingBatteryForecastService(string message)
        {
            this.message = message;
        }

        public Task<BatteryForecastResult> CalculateForecastAsync(
            DateTimeOffset startsAtUtc,
            DateTimeOffset endsAtUtc,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(message);
        }
    }

    private sealed class ThrowingTibberPriceForecastProvider : ITibberPriceForecastProvider
    {
        private readonly string message;

        public ThrowingTibberPriceForecastProvider(string message)
        {
            this.message = message;
        }

        public Task<IReadOnlyList<TibberPriceForecastSlot>> GetPriceForecastAsync(
            DateTimeOffset startsAtUtc,
            DateTimeOffset endsAtUtc,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(message);
        }
    }

    private sealed class ThrowingBatteryStateProvider : IBatteryStateProvider
    {
        private readonly string message;

        public ThrowingBatteryStateProvider(string message)
        {
            this.message = message;
        }

        public Task<BatteryState> GetCurrentBatteryStateAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(message);
        }
    }
}
