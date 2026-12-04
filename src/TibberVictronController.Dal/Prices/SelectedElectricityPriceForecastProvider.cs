using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;
using TibberVictronController.Business.Prices;
using TibberVictronController.Dal.Octopus;
using TibberVictronController.Dal.Tibber;

namespace TibberVictronController.Dal.Prices;

/// <summary>
/// One scoped selection shared by all consumers (planning, execution, dashboard, savings, hot water). Unknown providers
/// never silently use Tibber. Fixed-tariff periods are composed in here, so every consumer sees the contract price for
/// those quarter hours and the dynamic supplier's prices outside them (docs/20-domain/fixed-tariff.md).
/// </summary>
public sealed class SelectedElectricityPriceForecastProvider(
    IControllerSettingStore settings, TibberPriceForecastProvider tibber, OctopusPriceForecastProvider octopus,
    EnergyChartsPriceForecastProvider energyCharts)
    : IElectricityPriceForecastProvider
{
    private string? selectedSource;

    /// <summary>The configured dynamic supplier; fixed-tariff slots carry their own marker.</summary>
    public string Source => selectedSource ?? "tibber";

    public async Task<IReadOnlyList<TibberPriceForecastSlot>> GetPriceForecastAsync(
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc, CancellationToken cancellationToken = default)
    {
        selectedSource ??= (await settings.GetSettingAsync(ControllerSettingDefaults.ElectricityPriceProviderKey, cancellationToken))?.Value ?? "tibber";
        var schedule = await FixedTariffSettings.ReadAsync(settings, cancellationToken);
        if (schedule.Periods.Count == 0) return await GetDynamicAsync(startsAtUtc, endsAtUtc, cancellationToken);

        // A range entirely inside fixed tariffs needs no supplier at all, so a failing supplier API changes nothing.
        var segments = schedule.Segments(startsAtUtc, endsAtUtc);
        var dynamicParts = segments.Where(segment => segment.Period is null).ToArray();
        if (dynamicParts.Length == 0) return schedule.FixedSlots(startsAtUtc, endsAtUtc);

        IReadOnlyList<TibberPriceForecastSlot> dynamic;
        try
        {
            dynamic = await GetDynamicAsync(dynamicParts[0].FromUtc, dynamicParts[^1].ToUtc, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested && segments[0].Period is not null)
        {
            // The fixed tariff at the start of the range still applies; consumers see a shorter horizon, exactly as
            // when a supplier has not published further yet. A range starting with dynamic prices fails as before.
            return schedule.FixedSlots(startsAtUtc, segments[0].ToUtc);
        }
        return schedule.Overlay(dynamic, startsAtUtc, endsAtUtc);
    }

    private async Task<IReadOnlyList<TibberPriceForecastSlot>> GetDynamicAsync(
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc, CancellationToken cancellationToken) => Source switch
    {
        "tibber" => await tibber.GetPriceForecastAsync(startsAtUtc, endsAtUtc, cancellationToken),
        "octopusGermany" => await octopus.GetPriceForecastAsync(startsAtUtc, endsAtUtc, cancellationToken),
        "energyCharts" => await energyCharts.GetPriceForecastAsync(startsAtUtc, endsAtUtc, cancellationToken),
        _ => throw new InvalidOperationException("Unbekannte Strompreisquelle; Tibber, Octopus oder Energy-Charts auswaehlen.")
    };
}
