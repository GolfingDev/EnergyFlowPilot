using System.Globalization;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Energy;

public sealed record EnergyCostSplitDependencies(
    IEnergyQuarterHourRepository QuarterHours,
    IHeatPumpEnergyHourRepository HeatPumpHours,
    IEvChargingSessionRepository Sessions,
    IControllerSettingStore Settings,
    IUtcClock Clock,
    EnergyCostReportService Reports);

/// <summary>An RFID card the wallbox has seen, so it can be assigned to a party on the page.</summary>
public sealed record KnownChargingCard(string IdTag, int Sessions, DateTimeOffset LastStartedAtUtc);

/// <summary>Cost split onto heat pump, cars and household rest and onto the parties; see <see cref="EnergyCostSplitCalculator"/>.</summary>
public sealed class EnergyCostSplitService(EnergyCostSplitDependencies dependencies)
{
    public async Task<CostSplitReport> GetAsync(EnergyPeriod period, CancellationToken cancellationToken = default)
    {
        var zone = await dependencies.Reports.ZoneAsync(cancellationToken);
        var now = dependencies.Clock.UtcNow;
        var (fromUtc, toUtc) = EnergyPeriods.ToUtc(period, zone);
        var until = now < toUtc ? (now > fromUtc ? now : fromUtc) : toUtc;
        // The battery ledger starts at the first measured balance; the monthly mean needs the whole last month.
        var firstBalance = await dependencies.QuarterHours.GetFirstBalanceSlotAsync(cancellationToken);
        var loadFrom = firstBalance is { } first && first < fromUtc ? first : fromUtc;
        var lastDay = EnergyPeriods.LocalDay(until > fromUtc ? until.AddTicks(-1) : until, zone);
        var monthEnd = EnergyPeriods.StartOfDayUtc(new DateOnly(lastDay.Year, lastDay.Month, 1).AddMonths(1), zone);
        var loadTo = monthEnd < now ? monthEnd : now;
        if (loadTo < until) loadTo = until;

        var quarters = await dependencies.Reports.GetPricedAsync(loadFrom, loadTo, cancellationToken);
        var heatPump = await dependencies.HeatPumpHours.GetAsync(fromUtc, until, cancellationToken);
        var sessions = await dependencies.Sessions.GetOverlappingAsync(fromUtc, until, cancellationToken);
        var feedIn = decimal.TryParse((await dependencies.Settings.GetSettingAsync(ControllerSettingDefaults.GridFeedInCompensationPricePerKwhKey,
            cancellationToken))?.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var configuredFeedIn) ? configuredFeedIn : 0m;
        return EnergyCostSplitCalculator.Calculate(new EnergyCostSplitInput(quarters, heatPump, sessions, await GetConfigAsync(cancellationToken),
            await dependencies.Reports.GetTariffsAsync(cancellationToken), feedIn, zone, fromUtc, until,
            EnergyCostReportBuilder.BucketRanges(period, EnergyCostReportBuilder.CostBucketSize(period), zone)));
    }

    public async Task<CostSplitConfig> GetConfigAsync(CancellationToken cancellationToken = default) =>
        CostSplitConfigs.Parse((await dependencies.Settings.GetSettingAsync(ControllerSettingDefaults.CostSplitConfigKey, cancellationToken))?.Value);

    public async Task<CostSplitConfig> SaveConfigAsync(CostSplitConfig config, CancellationToken cancellationToken = default)
    {
        var validated = CostSplitConfigs.Validate(config);
        await dependencies.Settings.SaveSettingAsync(new ControllerSetting(ControllerSettingDefaults.CostSplitConfigKey,
            CostSplitConfigs.Serialize(validated), ControllerSettingSensitivity.Normal, dependencies.Clock.UtcNow), cancellationToken);
        return validated;
    }

    public async Task<IReadOnlyList<KnownChargingCard>> GetKnownCardsAsync(CancellationToken cancellationToken = default) =>
        (await dependencies.Sessions.GetOverlappingAsync(DateTimeOffset.UnixEpoch, dependencies.Clock.UtcNow, cancellationToken))
            .Where(session => !string.IsNullOrWhiteSpace(session.IdTag))
            .GroupBy(session => session.IdTag.Trim(), StringComparer.Ordinal)
            .Select(group => new KnownChargingCard(group.Key, group.Count(), group.Max(session => session.StartedAtUtc)))
            .OrderByDescending(card => card.LastStartedAtUtc)
            .ToArray();
}
