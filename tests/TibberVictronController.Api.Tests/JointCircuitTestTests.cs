using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TibberVictronController.Api.Configuration;
using TibberVictronController.Api.JointBattery;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Api.Tests;

public sealed class JointCircuitTestTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ActiveTestHoldsBothBatteriesAtZeroInsteadOfThePlan()
    {
        var (settings, clock) = await ReadyAsync();
        await new JointCircuitTestStore(settings, clock).StartAsync(Start.AddMinutes(30), CancellationToken.None);
        var (worker, state, hardware, events) = Worker(settings, clock);

        // Neutral transition (two confirmed neutral readings), then the hold itself.
        for (var i = 0; i < 4; i++) await worker.TickAsync(CancellationToken.None);

        Assert.Equal("Active", state.Current.Status);
        Assert.Contains("Sicherungstest", state.Current.Message);
        Assert.Equal(0, state.Current.VictronTargetWatts);
        Assert.Equal(0, state.Current.E3dcTargetWatts);
        // Only neutral commands reached the devices, and the missing plan did not start self-consumption.
        Assert.All(hardware.Commands, c => Assert.True(c is "Victron:0" or "E3dc:Idle:0", c));
        Assert.DoesNotContain(events.Saved, e => e.Category == "JointBatteryFallback");
        // The hold is persisted like every other decision, with rule and reason.
        Assert.Contains(events.Decisions, d => d.Reasons.Any(r => r.RuleName == "JointBattery.Active" && r.Message.Contains("Sicherungstest")));
    }

    [Fact]
    public async Task ExpiredTestEndsWithAnEventAndHandsBackToThePlan()
    {
        var (settings, clock) = await ReadyAsync();
        var store = new JointCircuitTestStore(settings, clock);
        await store.StartAsync(Start.AddMinutes(-1), CancellationToken.None);
        var (worker, state, _, events) = Worker(settings, clock);

        await worker.TickAsync(CancellationToken.None);

        Assert.Null(await store.ReadEndAsync(CancellationToken.None));
        Assert.Contains("Ablauf", state.CircuitTestResult);
        Assert.Contains(events.Saved, e => e.Category == "JointBatteryCircuitTest");
        // Back on the plan, which is missing here: self-consumption keeps the batteries working.
        Assert.Contains(events.Saved, e => e.Category == "JointBatteryFallback");
    }

    [Fact]
    public async Task SwitchingJointControlOffEndsTheTest()
    {
        var (settings, clock) = await ReadyAsync();
        await settings.SaveSettingAsync(new(ControllerSettingDefaults.VictronDryRunKey, "true", ControllerSettingSensitivity.Normal, Start));
        var store = new JointCircuitTestStore(settings, clock);
        await store.StartAsync(Start.AddMinutes(30), CancellationToken.None);
        var (worker, state, _, _) = Worker(settings, clock);

        await worker.TickAsync(CancellationToken.None);

        Assert.Null(await store.ReadEndAsync(CancellationToken.None));
        Assert.Contains("Shadow-Modus", state.CircuitTestResult);
    }

    [Fact]
    public async Task StartNeedsLiveJointControlNoManualChargeAndABoundedDuration()
    {
        var settings = new Settings();
        var clock = new Clock();
        var state = new JointBatteryExecutionState();
        var service = new JointCircuitTestService(settings, clock, state, new Samples());
        Assert.Contains("gemeinsame Steuerung", await service.TryStartAsync(new(60), CancellationToken.None));

        (settings, clock) = await ReadyAsync();
        service = new JointCircuitTestService(settings, clock, state, new Samples());
        Assert.Contains("Minuten", await service.TryStartAsync(new(181), CancellationToken.None));
        Assert.Contains("Minuten", await service.TryStartAsync(new(4), CancellationToken.None));

        await new JointManualChargeStore(settings, clock).StartAsync(2m, 0, CancellationToken.None);
        Assert.Contains("manuelle Ladung", await service.TryStartAsync(new(60), CancellationToken.None));
        await new JointManualChargeStore(settings, clock).StopAsync(CancellationToken.None);

        Assert.Null(await service.TryStartAsync(new(null), CancellationToken.None));
        var status = await service.GetStatusAsync(CancellationToken.None);
        Assert.True(status.IsActive);
        Assert.Equal(Start.AddMinutes(JointCircuitTest.DefaultDurationMinutes), status.EndsAtUtc);
        Assert.Contains("bereits", await service.TryStartAsync(new(30), CancellationToken.None));

        // The reverse: no manual charge while the test runs.
        Assert.Contains("Sicherungstest", await new JointManualChargeService(settings, clock, state).TryStartAsync(new(2m, null), CancellationToken.None));

        await service.StopAsync(CancellationToken.None);
        status = await service.GetStatusAsync(CancellationToken.None);
        Assert.False(status.IsActive);
        Assert.Contains("beendet", status.LastResult);
    }

    [Fact]
    public async Task StateIsNotEditableViaTheSettingsApi()
    {
        var settingsService = new TibberVictronController.Business.Services.ControllerSettingsService(new Settings(), new Clock());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            settingsService.UpdateSettingAsync(ControllerSettingDefaults.JointCircuitTestEndsAtUtcKey, Start.AddHours(5).ToString("O")));
        await Assert.ThrowsAsync<ArgumentException>(() => settingsService.UpdateSettingAsync(ControllerSettingDefaults.JointCircuitTestMarkersKey, "[]"));
    }

    [Fact]
    public async Task MarkersNeedARunningTestAndReportTheStepAroundThem()
    {
        var (settings, clock) = await ReadyAsync();
        var samples = new Samples();
        var service = new JointCircuitTestService(settings, clock, new JointBatteryExecutionState(), samples);
        Assert.Contains("laufenden", await service.TryAddMarkerAsync(new("F3 aus"), CancellationToken.None));

        Assert.Null(await service.TryStartAsync(new(30), CancellationToken.None));
        Assert.Contains("Text", await service.TryAddMarkerAsync(new("  "), CancellationToken.None));
        Assert.Contains("Text", await service.TryAddMarkerAsync(new(new string('x', 61)), CancellationToken.None));

        clock.Now = Start.AddMinutes(5);
        var marker = clock.Now;
        Assert.Null(await service.TryAddMarkerAsync(new("  F3 Kueche aus "), CancellationToken.None));
        // 480 W before, 300 W after switching a few seconds after the marker; one start-up spike in each window.
        for (var s = -60; s <= 60; s++)
            samples.Add(marker.AddSeconds(s), s < 5 ? 480 : 300);
        samples.Add(marker.AddSeconds(-30.5), 2500);
        samples.Add(marker.AddSeconds(30.5), 2500);

        var pending = (await service.GetStatusAsync(CancellationToken.None)).Markers.Single();
        Assert.True(pending.Pending);

        clock.Now = marker.AddMinutes(1);
        var measured = (await service.GetStatusAsync(CancellationToken.None)).Markers.Single();
        Assert.Equal("F3 Kueche aus", measured.Label);
        Assert.False(measured.Pending);
        Assert.Equal(480, measured.BeforeWatts);
        Assert.Equal(300, measured.AfterWatts);
        Assert.Equal(-180, measured.StepWatts);
    }

    private static async Task<(Settings, Clock)> ReadyAsync()
    {
        var settings = new Settings();
        foreach (var (key, value) in new[] {
            (ControllerSettingDefaults.JointBatteryExecutionEnabledKey, "true"), (ControllerSettingDefaults.VictronDryRunKey, "false"),
            (ControllerSettingDefaults.E3dcRscpEnabledKey, "true"), (ControllerSettingDefaults.E3dcRscpHostKey, "192.0.2.10"),
            (ControllerSettingDefaults.E3dcRscpPortKey, "5033"), (ControllerSettingDefaults.E3dcRscpUserKey, "test-user"),
            (ControllerSettingDefaults.E3dcRscpPasswordKey, "test-password"), (ControllerSettingDefaults.E3dcRscpKeyKey, "test-key"),
            (ControllerSettingDefaults.VictronControlModeKey, "externalEss"), (ControllerSettingDefaults.JointBatteryPhase1LimitKey, "14720"),
            (ControllerSettingDefaults.JointBatteryPhase2LimitKey, "14720"), (ControllerSettingDefaults.JointBatteryPhase3LimitKey, "14720"),
            (ControllerSettingDefaults.JointBatteryVictronInputLimitKey, "14720") })
            await settings.SaveSettingAsync(new(key, value, ControllerSettingSensitivity.Normal, Start));
        return (settings, new Clock());
    }

    private static (JointBatteryExecutionBackgroundService, JointBatteryExecutionState, Hardware, Events) Worker(Settings settings, Clock clock)
    {
        var state = new JointBatteryExecutionState();
        var hardware = new Hardware(clock);
        var events = new Events();
        var mqtt = new TibberVictronController.Dal.Mqtt.MqttTelemetrySnapshotStore();
        mqtt.UpdateBatterySoc(50m, Start); mqtt.UpdateGridPower(500m, Start); mqtt.UpdateBatteryPower(0m, Start);
        var services = new ServiceCollection().AddSingleton<IControllerSettingStore>(settings).AddSingleton<IUtcClock>(clock)
            .AddSingleton(state).AddSingleton<IJointBatteryHardware>(hardware).AddScoped<JointBatteryExecutionCoordinator>()
            .AddSingleton<IOperationalEventRepository>(events).AddSingleton(new JointBatteryRuntimeState()).AddSingleton(mqtt)
            // Reaching "Active" projects the executed target into the Victron decision log.
            .AddScoped<ICurrentBatteryDecisionService>(provider => new JointAwareBatteryDecisionService(provider))
            .AddSingleton<IDecisionLogRepository>(events).BuildServiceProvider();
        var worker = new JointBatteryExecutionBackgroundService(services.GetRequiredService<IServiceScopeFactory>(), state,
            new VictronSetpointRefreshState(), NullLogger<JointBatteryExecutionBackgroundService>.Instance, new Watchdog());
        return (worker, state, hardware, events);
    }

    /// <summary>Idle batteries with a 3 kW PV export: without the hold, the live limiter would start PV charging.</summary>
    private sealed class Hardware(Clock clock) : IJointBatteryHardware
    {
        internal List<string> Commands { get; } = [];
        public Task SetVictronAsync(int watts, CancellationToken token)
        { Commands.Add("Victron:" + watts); return Task.CompletedTask; }
        public Task<E3dcPowerAcknowledgement> SetE3dcAsync(E3dcPowerCommand command, CancellationToken token)
        {
            Commands.Add($"E3dc:{command.Mode}:{command.PowerWatts}");
            return Task.FromResult(new E3dcPowerAcknowledgement(command.PowerWatts, 0, 0, clock.UtcNow));
        }
        public Task<JointBatteryLiveSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new JointBatteryLiveSnapshot(clock.UtcNow,
            [Unit("victron"), Unit("e3dc")], [-1000, -1000, -1000], [200], 0, 0, new([14720, 14720, 14720], 14720, 1, 0)));
        private JointBatteryUnit Unit(string id) => new(id, new BatteryConfiguration(new BatteryConfigurationValues
        {
            TotalCapacityKwh = 10, MaximumChargePowerWatts = 3000, MaximumDischargePowerWatts = 3000, MinimumStateOfChargePercent = 10,
            PlanningMinimumStateOfChargePercent = 10, PlanningMaximumStateOfChargePercent = 95
        }), new(50, clock.UtcNow), 0);
    }

    private sealed class Samples : ILiveConsumptionRepository
    {
        private readonly List<LiveConsumptionSample> samples = [];
        internal void Add(DateTimeOffset at, decimal watts) => samples.Add(new(watts, at));
        public Task SaveSampleAsync(LiveConsumptionSample sample, CancellationToken cancellationToken = default)
        { samples.Add(sample); return Task.CompletedTask; }
        public Task<IReadOnlyList<LiveConsumptionSample>> GetSamplesAsync(DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LiveConsumptionSample>>(samples.Where(s => s.MeasuredAtUtc >= startsAtUtc && s.MeasuredAtUtc <= endsAtUtc)
                .OrderBy(s => s.MeasuredAtUtc).ToArray());
        public Task<int> DeleteSamplesOlderThanAsync(DateTimeOffset thresholdUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class Events : IOperationalEventRepository, IDecisionLogRepository
    {
        internal List<OperationalEvent> Saved { get; } = [];
        internal List<DecisionLogEntry> Decisions { get; } = [];
        public Task SaveEventAsync(OperationalEvent operationalEvent, CancellationToken cancellationToken = default)
        { Saved.Add(operationalEvent); return Task.CompletedTask; }
        public Task<IReadOnlyList<OperationalEvent>> GetRecentEventsAsync(int maxCount, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OperationalEvent>>(Saved);
        public Task SaveDecisionAsync(DecisionLogEntry decisionLogEntry, CancellationToken cancellationToken = default)
        { Decisions.Add(decisionLogEntry); return Task.CompletedTask; }
        public Task<IReadOnlyList<DecisionLogEntry>> GetRecentDecisionsAsync(int maxCount, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DecisionLogEntry>>(Decisions);
        public Task<IReadOnlyList<DecisionLogEntry>> GetDecisionsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxCount,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DecisionLogEntry>>(Decisions);
        public Task<int> DeleteDecisionsOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class Clock : IUtcClock
    {
        internal DateTimeOffset Now { get; set; } = Start;
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class Watchdog : IJointBatteryWatchdog
    {
        public bool IsSupervised => true;
        public Task PulseAsync(CancellationToken token) => Task.CompletedTask;
    }

    private sealed class Settings : IControllerSettingStore
    {
        private readonly Dictionary<string, ControllerSetting> values = [];
        public Task<ControllerSetting?> GetSettingAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(values.GetValueOrDefault(key));
        public Task<IReadOnlyList<ControllerSetting>> GetAllSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ControllerSetting>>(values.Values.ToArray());
        public Task SaveSettingAsync(ControllerSetting setting, CancellationToken cancellationToken = default)
        { values[setting.Key] = setting; return Task.CompletedTask; }
    }
}
