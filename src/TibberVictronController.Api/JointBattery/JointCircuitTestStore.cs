using System.Globalization;
using System.Text.Json;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Api.JointBattery;

/// <summary>
/// Persists a circuit test in the settings store so it survives restarts (and a restart cannot extend it). The
/// settings API refuses these keys; only the circuit test service and the execution loop change them.
/// </summary>
public sealed class JointCircuitTestStore(IControllerSettingStore settings, IUtcClock clock)
{
    private static readonly DateTimeOffset Inactive = DateTimeOffset.UnixEpoch;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <returns>The end of the current or just expired test; null when no test was started or it was ended.</returns>
    public async Task<DateTimeOffset?> ReadEndAsync(CancellationToken token)
    {
        var value = (await settings.GetSettingAsync(ControllerSettingDefaults.JointCircuitTestEndsAtUtcKey, token))?.Value;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var endsAt) && endsAt > Inactive ? endsAt : null;
    }

    public async Task<IReadOnlyList<JointCircuitTestMarker>> ReadMarkersAsync(CancellationToken token)
    {
        var value = (await settings.GetSettingAsync(ControllerSettingDefaults.JointCircuitTestMarkersKey, token))?.Value;
        if (string.IsNullOrWhiteSpace(value)) return [];
        // Markers are a display aid only; damaged content must never block the test or its end.
        try { return JsonSerializer.Deserialize<JointCircuitTestMarker[]>(value, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public async Task StartAsync(DateTimeOffset endsAtUtc, CancellationToken token, bool pauseHeating = false)
    {
        // Markers and the pause request first: neither may carry over from an earlier test into the new one.
        await SaveMarkersAsync([], token);
        await SavePauseHeatingAsync(pauseHeating, token);
        await SaveAsync(ControllerSettingDefaults.JointCircuitTestEndsAtUtcKey, endsAtUtc.ToString("O", CultureInfo.InvariantCulture), token);
    }

    /// <summary>The operator asked to pause the heating circuits for this test and it has not been carried out yet.</summary>
    public async Task<bool> ReadPauseHeatingAsync(CancellationToken token) =>
        bool.TryParse((await settings.GetSettingAsync(ControllerSettingDefaults.JointCircuitTestPauseHeatingKey, token))?.Value, out var pause) && pause;

    public Task SavePauseHeatingAsync(bool pause, CancellationToken token) =>
        SaveAsync(ControllerSettingDefaults.JointCircuitTestPauseHeatingKey, pause ? "true" : "false", token);

    /// <summary>Heating circuits this controller paused and has not resumed yet.</summary>
    public async Task<IReadOnlyList<int>> ReadPausedCircuitsAsync(CancellationToken token)
    {
        var value = (await settings.GetSettingAsync(ControllerSettingDefaults.JointCircuitTestPausedCircuitsKey, token))?.Value;
        if (string.IsNullOrWhiteSpace(value) || value == ControllerSettingDefaults.JointCircuitTestNoPausedCircuits) return [];
        return value.Split(',').Select(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 0)
            .Where(c => c is >= 1 and <= 3).Distinct().ToArray();
    }

    public Task SavePausedCircuitsAsync(IReadOnlyCollection<int> circuits, CancellationToken token) =>
        SaveAsync(ControllerSettingDefaults.JointCircuitTestPausedCircuitsKey, circuits.Count == 0
            ? ControllerSettingDefaults.JointCircuitTestNoPausedCircuits
            : string.Join(',', circuits.Order().Select(c => c.ToString(CultureInfo.InvariantCulture))), token);

    /// <summary>Ends the test; the markers stay readable until the next test starts.</summary>
    public Task StopAsync(CancellationToken token) =>
        SaveAsync(ControllerSettingDefaults.JointCircuitTestEndsAtUtcKey, Inactive.ToString("O", CultureInfo.InvariantCulture), token);

    public Task SaveMarkersAsync(IReadOnlyList<JointCircuitTestMarker> markers, CancellationToken token) =>
        SaveAsync(ControllerSettingDefaults.JointCircuitTestMarkersKey, JsonSerializer.Serialize(markers, Json), token);

    private Task SaveAsync(string key, string value, CancellationToken token) =>
        settings.SaveSettingAsync(new(key, value, ControllerSettingSensitivity.Normal, clock.UtcNow), token);
}
