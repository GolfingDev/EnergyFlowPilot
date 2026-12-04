using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Energy;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Prices;

public sealed record FixedTariffDependencies(IControllerSettingStore Settings, IUtcClock Clock, IEnergyQuarterHourRepository QuarterHours,
    IBatterySavingsRepository Savings);

/// <summary>
/// Import cost of the measured quarter hours a change touches, before and after it. A quarter hour without a price
/// counts in <c>UnpricedImportKwh</c> and makes that side incomplete (never priced at 0).
/// </summary>
public sealed record FixedTariffCostSide(decimal Cost, double PricedImportKwh, double UnpricedImportKwh);

/// <param name="From">First affected local day that has already begun.</param>
/// <param name="To">Last affected local day up to today.</param>
/// <param name="MeasuredImportKwh">Grid import measured in the affected days up to now.</param>
public sealed record FixedTariffCostImpact(DateOnly From, DateOnly To, double MeasuredImportKwh, FixedTariffCostSide Before, FixedTariffCostSide After);

/// <summary>What a change of the fixed tariffs does to history, shown before and after saving.</summary>
/// <param name="Changes">All day ranges whose price changes (past and future).</param>
/// <param name="PastChanges">The part of <paramref name="Changes"/> up to today: costs and savings are recalculated there.</param>
/// <param name="SavingsDaysToRevalue">Stored battery savings days (per battery) whose price basis changes.</param>
/// <param name="SavingsDaysNeedingRawData">
/// Of those, days that go back to dynamic prices: they can only be recalculated while their raw samples still exist.
/// </param>
public sealed record FixedTariffChangePreview(
    IReadOnlyList<FixedTariffPeriod> Periods,
    IReadOnlyList<FixedTariffChange> Changes,
    IReadOnlyList<FixedTariffChange> PastChanges,
    FixedTariffCostImpact? Cost,
    int SavingsDaysToRevalue,
    int SavingsDaysNeedingRawData);

/// <summary>Reads, previews and saves the fixed tariffs (settings page "Stromtarif &amp; Prognosen &gt; Festtarif").</summary>
public sealed class FixedTariffService(FixedTariffDependencies dependencies)
{
    public Task<FixedTariffSchedule> GetScheduleAsync(CancellationToken cancellationToken = default) =>
        FixedTariffSettings.ReadAsync(dependencies.Settings, cancellationToken);

    /// <summary>Validates <paramref name="periods"/> and describes their effect without saving anything.</summary>
    public async Task<FixedTariffChangePreview> PreviewAsync(IEnumerable<FixedTariffPeriod> periods, CancellationToken cancellationToken = default)
    {
        var validated = FixedTariffSchedule.Validate(periods);
        var current = await GetScheduleAsync(cancellationToken);
        var proposed = new FixedTariffSchedule(validated, current.Zone);
        var now = dependencies.Clock.UtcNow;
        var today = current.LocalDay(now);
        var changes = FixedTariffSchedule.Changes(current.Periods, validated);
        var past = changes.Where(change => change.From <= today)
            .Select(change => change with { To = change.To is { } end && end < today ? end : today }).ToArray();

        FixedTariffCostImpact? cost = null;
        if (past.Length > 0)
        {
            var from = current.LocalMidnightUtc(past[0].From);
            var quarters = (await dependencies.QuarterHours.GetAsync(from, now, cancellationToken))
                .Where(quarter => past.Any(change => current.LocalDay(quarter.SlotStartUtc) >= change.From &&
                    current.LocalDay(quarter.SlotStartUtc) <= change.To!.Value))
                .ToArray();
            cost = new FixedTariffCostImpact(past[0].From, past[^1].To!.Value, quarters.Sum(quarter => quarter.GridImportKwh),
                Side(current.Apply(quarters)), Side(proposed.Apply(quarters)));
        }

        var stale = (await dependencies.Savings.GetDailySummariesAsync(new BatterySavingsQuery
            {
                BatteryId = null, StartDate = DateOnly.MinValue, EndDate = DateOnly.MaxValue, Currency = "EUR"
            }, cancellationToken))
            .Where(day => day.FixedPricePerKwh != proposed.PeriodOn(day.AccountingDate)?.PricePerKwh)
            .ToArray();
        return new FixedTariffChangePreview(validated, changes, past, cost, stale.Length,
            stale.Count(day => proposed.PeriodOn(day.AccountingDate) is null));
    }

    /// <summary>Saves the periods; the recalculation of stored savings days runs afterwards in the background.</summary>
    public async Task<FixedTariffChangePreview> SaveAsync(IEnumerable<FixedTariffPeriod> periods, CancellationToken cancellationToken = default)
    {
        var preview = await PreviewAsync(periods, cancellationToken);
        await dependencies.Settings.SaveSettingAsync(new ControllerSetting(ControllerSettingDefaults.FixedTariffPeriodsKey,
            FixedTariffSchedule.Serialize(preview.Periods), ControllerSettingSensitivity.Normal, dependencies.Clock.UtcNow), cancellationToken);
        return preview;
    }

    private static FixedTariffCostSide Side(IEnumerable<EnergyQuarterHour> quarters)
    {
        decimal cost = 0; double priced = 0, unpriced = 0;
        foreach (var quarter in quarters.Where(quarter => quarter.GridImportKwh > 0))
        {
            if (quarter.PricePerKwh is { } price) { cost += price * (decimal)quarter.GridImportKwh; priced += quarter.GridImportKwh; }
            else unpriced += quarter.GridImportKwh;
        }
        return new FixedTariffCostSide(Math.Round(cost, 2), Math.Round(priced, 3), Math.Round(unpriced, 3));
    }
}
