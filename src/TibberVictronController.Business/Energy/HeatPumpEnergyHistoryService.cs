using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Services;

namespace TibberVictronController.Business.Energy;

public sealed record HeatPumpEnergyHistoryDependencies(IWeishauptBiblockTelemetryRepository Telemetry, IHeatPumpEnergyHourRepository Repository,
    IUtcClock Clock);

/// <summary>
/// Stores the hourly heat pump consumption permanently, so the cost split survives the deletion of the telemetry samples
/// (<c>weishauptBiblockModbus.sampleRetentionDays</c>). Only measured hours are written: a recalculation after the samples
/// are gone yields no value and therefore never replaces a stored one.
/// </summary>
public sealed class HeatPumpEnergyHistoryService(HeatPumpEnergyHistoryDependencies dependencies)
{
    /// <returns>Number of measured hours written.</returns>
    public async Task<int> RecalculateAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var from = Hour(fromUtc);
        var to = Hour(toUtc);
        if (to <= from) return 0;
        // The last hour needs the first reading of the following hour as its end.
        var samples = await dependencies.Telemetry.GetSamplesAsync(from, to.AddHours(1), cancellationToken);
        var now = dependencies.Clock.UtcNow;
        var hours = WeishauptEnergyHistoryService.BuildHours(samples, from, to)
            .Where(hour => hour.ElectricalKwh is not null)
            .Select(hour => new HeatPumpEnergyHour(hour.StartsAtUtc, (double)hour.ElectricalKwh!.Value, now))
            .ToArray();
        if (hours.Length > 0) await dependencies.Repository.SaveAsync(hours, cancellationToken);
        return hours.Length;
    }

    public Task<DateTimeOffset?> GetLatestHourAsync(CancellationToken cancellationToken = default) =>
        dependencies.Repository.GetLatestHourAsync(cancellationToken);

    private static DateTimeOffset Hour(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }
}
