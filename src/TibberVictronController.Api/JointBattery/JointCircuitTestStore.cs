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

    public async Task StartAsync(DateTimeOffset endsAtUtc, CancellationToken token)
    {
        // Markers first: markers of an earlier test must never appear in the new one.
        await SaveMarkersAsync([], token);
        await SaveAsync(ControllerSettingDefaults.JointCircuitTestEndsAtUtcKey, endsAtUtc.ToString("O", CultureInfo.InvariantCulture), token);
    }

    /// <summary>Ends the test; the markers stay readable until the next test starts.</summary>
    public Task StopAsync(CancellationToken token) =>
        SaveAsync(ControllerSettingDefaults.JointCircuitTestEndsAtUtcKey, Inactive.ToString("O", CultureInfo.InvariantCulture), token);

    public Task SaveMarkersAsync(IReadOnlyList<JointCircuitTestMarker> markers, CancellationToken token) =>
        SaveAsync(ControllerSettingDefaults.JointCircuitTestMarkersKey, JsonSerializer.Serialize(markers, Json), token);

    private Task SaveAsync(string key, string value, CancellationToken token) =>
        settings.SaveSettingAsync(new(key, value, ControllerSettingSensitivity.Normal, clock.UtcNow), token);
}
