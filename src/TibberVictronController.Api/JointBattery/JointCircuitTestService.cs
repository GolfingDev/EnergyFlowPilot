using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Api.JointBattery;

public sealed record JointCircuitTestRequestDto(int? DurationMinutes, bool? PauseHeating = null);
public sealed record JointCircuitTestMarkerRequestDto(string? Label);
public sealed record JointCircuitTestMarkerDto(DateTimeOffset AtUtc, string Label, decimal? BeforeWatts, decimal? AfterWatts,
    decimal? StepWatts, bool Pending);
/// <param name="BatteriesAtRest">Execution confirms the hold and both batteries measure at most 100 W.</param>
public sealed record JointCircuitTestDto(bool IsActive, DateTimeOffset? EndsAtUtc, bool BatteriesAtRest, int VictronMeasuredWatts,
    int E3dcMeasuredWatts, string ExecutionMessage, decimal? HouseWatts, DateTimeOffset? HouseMeasuredAtUtc,
    IReadOnlyList<JointCircuitTestMarkerDto> Markers, string? LastResult)
{
    /// <summary>Pausing the heating circuits was requested for this test and is not carried out yet.</summary>
    public bool HeatingPausePending { get; init; }
    /// <summary>Heating circuits the test paused and has not set back to "Automatik" yet.</summary>
    public IReadOnlyList<int> PausedHeatingCircuits { get; init; } = [];
    public string? HeatingMessage { get; init; }
}

/// <summary>Validates and reports circuit tests; the execution loop holds the batteries while one is active.</summary>
public sealed class JointCircuitTestService(IControllerSettingStore settings, IUtcClock clock, JointBatteryExecutionState state,
    ILiveConsumptionRepository samples)
{
    // Markers are a read-modify-write of one setting; two quick clicks must not lose one of them.
    private static readonly SemaphoreSlim MarkerGate = new(1, 1);

    private JointCircuitTestStore Store => new(settings, clock);

    /// <returns>Null on success, otherwise a German reason why the test was not started.</returns>
    public async Task<string?> TryStartAsync(JointCircuitTestRequestDto request, CancellationToken token)
    {
        async Task<bool> Flag(string key, bool fallback) => bool.TryParse((await settings.GetSettingAsync(key, token))?.Value, out var value) ? value : fallback;
        if (!await Flag(ControllerSettingDefaults.JointBatteryExecutionEnabledKey, false) || await Flag(ControllerSettingDefaults.VictronDryRunKey, true))
            return "Der Sicherungstest benoetigt die eingeschaltete gemeinsame Steuerung ohne globalen Shadow-Modus.";
        if (await new JointManualChargeStore(settings, clock).ReadAsync(token) is not null)
            return "Bitte zuerst die manuelle Ladung beenden.";
        // A second start would discard the markers of the running test.
        if (await IsActiveAsync(token))
            return "Ein Sicherungstest laeuft bereits.";
        var minutes = request.DurationMinutes ?? JointCircuitTest.DefaultDurationMinutes;
        if (minutes is < JointCircuitTest.MinimumDurationMinutes or > JointCircuitTest.MaximumDurationMinutes)
            return $"Die Dauer muss zwischen {JointCircuitTest.MinimumDurationMinutes} und {JointCircuitTest.MaximumDurationMinutes} Minuten liegen.";

        var pauseHeating = request.PauseHeating == true;
        if (pauseHeating)
        {
            // The device switch is checked here and again right before the write (heating pause service).
            if (!await Flag(ControllerSettingDefaults.WeishauptHeatingPauseEnabledKey, false) || !await Flag(ControllerSettingDefaults.WeishauptBiblockModbusEnabledKey, false))
                return "Die Heizkreis-Pause ist in den Einstellungen nicht freigegeben (Heizkreise im Sicherungstest pausieren, Weishaupt-Modbus).";
            if ((await Store.ReadPausedCircuitsAsync(token)).Count > 0)
                return "Die Heizkreis-Pause des letzten Tests wird noch aufgehoben; bitte kurz warten.";
        }

        state.CircuitTestResult = null;
        state.CircuitTestHeatingMessage = null;
        await Store.StartAsync(clock.UtcNow.AddMinutes(minutes), token, pauseHeating);
        return null;
    }

    public async Task StopAsync(CancellationToken token)
    {
        if (!await IsActiveAsync(token)) return;
        await Store.StopAsync(token);
        state.CircuitTestResult = "Sicherungstest beendet; die Planung steuert die Akkus wieder.";
    }

    /// <returns>Null on success, otherwise a German reason why the marker was not set.</returns>
    public async Task<string?> TryAddMarkerAsync(JointCircuitTestMarkerRequestDto request, CancellationToken token)
    {
        var label = request.Label?.Trim() ?? "";
        if (label.Length is 0 or > JointCircuitTest.MaximumLabelLength)
            return $"Die Markierung braucht einen Text mit hoechstens {JointCircuitTest.MaximumLabelLength} Zeichen.";
        await MarkerGate.WaitAsync(token);
        try
        {
            if (!await IsActiveAsync(token)) return "Markierungen sind nur waehrend eines laufenden Sicherungstests moeglich.";
            var markers = await Store.ReadMarkersAsync(token);
            if (markers.Count >= JointCircuitTest.MaximumMarkers)
                return $"Hoechstens {JointCircuitTest.MaximumMarkers} Markierungen pro Sicherungstest.";
            await Store.SaveMarkersAsync([.. markers, new JointCircuitTestMarker(clock.UtcNow, label)], token);
            return null;
        }
        finally { MarkerGate.Release(); }
    }

    public async Task<JointCircuitTestDto> GetStatusAsync(CancellationToken token)
    {
        var now = clock.UtcNow;
        var endsAt = await Store.ReadEndAsync(token);
        var active = endsAt is { } end && now < end;
        var markers = await Store.ReadMarkersAsync(token);

        var markerDtos = new List<JointCircuitTestMarkerDto>();
        if (markers.Count > 0)
        {
            var window = JointCircuitTest.Guard + JointCircuitTest.Window;
            var around = (await samples.GetSamplesAsync(markers.Min(m => m.AtUtc) - window, markers.Max(m => m.AtUtc) + window, token))
                .Select(s => (s.MeasuredAtUtc, s.HouseConsumptionWatts)).ToArray();
            foreach (var marker in markers)
            {
                var step = JointCircuitTest.MeasureStep(around, marker.AtUtc, now);
                markerDtos.Add(new(marker.AtUtc, marker.Label, Round(step.BeforeWatts), Round(step.AfterWatts), Round(step.StepWatts), step.Pending));
            }
        }

        var latest = (await samples.GetSamplesAsync(now.AddSeconds(-15), now.AddSeconds(1), token)).LastOrDefault();
        var execution = state.Current;
        // Only a fresh confirmation counts: an old "Active" from before a stalled loop says nothing about now.
        var atRest = active && execution.OwnsControl && execution.Status == "Active" && now - execution.UpdatedAtUtc <= TimeSpan.FromSeconds(10) &&
            execution.VictronTargetWatts == 0 && execution.E3dcTargetWatts == 0 &&
            Math.Abs(execution.VictronMeasuredWatts) <= 100 && Math.Abs(execution.E3dcMeasuredWatts) <= 100;
        return new(active, active ? endsAt : null, atRest, execution.VictronMeasuredWatts, execution.E3dcMeasuredWatts, execution.Message,
            Round(latest?.HouseConsumptionWatts), latest?.MeasuredAtUtc, markerDtos, active ? null : state.CircuitTestResult)
        {
            HeatingPausePending = active && await Store.ReadPauseHeatingAsync(token),
            PausedHeatingCircuits = await Store.ReadPausedCircuitsAsync(token),
            HeatingMessage = state.CircuitTestHeatingMessage
        };
    }

    private async Task<bool> IsActiveAsync(CancellationToken token) => await Store.ReadEndAsync(token) is { } end && clock.UtcNow < end;

    private static decimal? Round(decimal? watts) => watts is { } value ? Math.Round(value, 0, MidpointRounding.AwayFromZero) : null;
}
