using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Prices;

/// <summary>Reads the stored fixed-tariff periods; the one place that knows the setting key and the time zone.</summary>
public static class FixedTariffSettings
{
    private static readonly Lazy<TimeZoneInfo> Zone = new(FixedTariffSchedule.BerlinZone);

    public static TimeZoneInfo BerlinZone => Zone.Value;

    public static async Task<FixedTariffSchedule> ReadAsync(IControllerSettingStore? settings, CancellationToken cancellationToken = default) =>
        settings is null ? FixedTariffSchedule.Empty(Zone.Value) : FixedTariffSchedule.Parse(
            (await settings.GetSettingAsync(ControllerSettingDefaults.FixedTariffPeriodsKey, cancellationToken))?.Value, Zone.Value);
}
