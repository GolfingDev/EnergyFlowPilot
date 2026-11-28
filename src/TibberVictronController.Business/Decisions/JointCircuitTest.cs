using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Decisions;

/// <summary>An operator note during a circuit test, e.g. "F3 Kueche aus", at the instant it was set.</summary>
public sealed record JointCircuitTestMarker(DateTimeOffset AtUtc, string Label);

/// <summary>Measured house consumption around a marker.</summary>
/// <param name="Pending">The window after the marker is not complete yet; the values may still change.</param>
public sealed record JointCircuitTestStep(decimal? BeforeWatts, decimal? AfterWatts, bool Pending)
{
    public decimal? StepWatts => BeforeWatts is { } before && AfterWatts is { } after ? after - before : null;
}

/// <summary>
/// Circuit test (operator request 2026-11-28): both batteries are held at 0 W while the operator switches circuit
/// breakers one by one, so the house consumption changes by exactly the load of the switched circuit.
/// </summary>
public static class JointCircuitTest
{
    public const int DefaultDurationMinutes = 60;
    public const int MinimumDurationMinutes = 5;
    // Upper bound for an unattended test; a forgotten test must not keep both batteries idle for the evening peak.
    public const int MaximumDurationMinutes = 180;
    public const int MaximumMarkers = 100;
    public const int MaximumLabelLength = 60;

    /// <summary>
    /// Samples this close to a marker are ignored: the operator sets the marker and switches within a few seconds,
    /// in either order. The windows on both sides then lie entirely before and after the switching.
    /// </summary>
    public static readonly TimeSpan Guard = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
    // A window with fewer samples has a gap (one sample per second is normal); its median would not be meaningful.
    private const int MinimumSamplesPerWindow = 10;

    /// <summary>Short validity: every tick rebuilds the command, so a stalled loop cannot keep the hold alive.</summary>
    public static JointBatteryCommand HoldCommand(DateTimeOffset nowUtc) =>
        new(0, 0, null, nowUtc.AddSeconds(15), "Sicherungstest: beide Akkus werden auf 0 W gehalten.") { HoldsBothBatteries = true };

    /// <param name="samples">House consumption samples (time, watts) around the marker, in any order.</param>
    /// <remarks>
    /// The median instead of the mean: a fridge compressor starting inside a window would otherwise shift the result
    /// by its start-up peak.
    /// </remarks>
    public static JointCircuitTestStep MeasureStep(IEnumerable<(DateTimeOffset AtUtc, decimal Watts)> samples,
        DateTimeOffset markerUtc, DateTimeOffset nowUtc)
    {
        var list = samples as IReadOnlyCollection<(DateTimeOffset AtUtc, decimal Watts)> ?? samples.ToArray();
        var before = Median(list.Where(s => s.AtUtc >= markerUtc - Guard - Window && s.AtUtc < markerUtc - Guard));
        var after = Median(list.Where(s => s.AtUtc > markerUtc + Guard && s.AtUtc <= markerUtc + Guard + Window));
        return new(before, after, nowUtc < markerUtc + Guard + Window);
    }

    /// <summary>Register value "Automatik" of a heating circuit's pause/party register.</summary>
    public const ushort HeatingAutomatic = 25;

    public static bool IsHeatingPause(ushort value) => value is >= 1 and <= 24;

    /// <summary>
    /// Pause register value that covers the remaining test time, rounded up to the device's half-hour steps
    /// (1 = 12 h ... 23 = 1 h, 24 = 0.5 h). The device ends the pause by itself, so a lost reset write costs at most
    /// half an hour beyond the test.
    /// </summary>
    public static ushort HeatingPauseValue(TimeSpan remaining)
    {
        var halfHours = (int)Math.Clamp(Math.Ceiling(remaining.TotalMinutes / 30), 1, 24);
        return (ushort)(HeatingAutomatic - halfHours);
    }

    /// <summary>Only circuits in "Automatik" are paused; a pause or party the operator set at the device stays.</summary>
    public static IReadOnlyList<int> CircuitsToPause(WeishauptHeatingPauseReading reading) =>
        reading.Circuits.Where(c => c.Value == HeatingAutomatic).Select(c => c.Circuit).ToArray();

    /// <summary>Circuits the test paused that are still in a pause; one the operator changed meanwhile stays as it is.</summary>
    public static IReadOnlyList<int> CircuitsToResume(WeishauptHeatingPauseReading reading, IReadOnlyCollection<int> pausedByTest) =>
        reading.Circuits.Where(c => pausedByTest.Contains(c.Circuit) && IsHeatingPause(c.Value)).Select(c => c.Circuit).ToArray();

    private static decimal? Median(IEnumerable<(DateTimeOffset AtUtc, decimal Watts)> window)
    {
        var values = window.Select(s => s.Watts).Order().ToArray();
        if (values.Length < MinimumSamplesPerWindow) return null;
        var middle = values.Length / 2;
        return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2m;
    }
}
