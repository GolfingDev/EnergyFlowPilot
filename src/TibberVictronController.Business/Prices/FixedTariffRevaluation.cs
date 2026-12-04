using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Prices;

public sealed record FixedTariffRevaluationDependencies(IBatterySavingsRepository Savings, IBatterySavingsAccountingService Accounting,
    IPublishedPriceArchive PriceArchive, IControllerSettingStore Settings, IUtcClock Clock);

/// <summary>A stored savings day that keeps its old value because it cannot be recalculated reliably.</summary>
/// <param name="StoredFixedPricePerKwh">Price basis the stored value still uses (null = dynamic prices).</param>
public sealed record FixedTariffUnrecalculableDay(string BatteryId, DateOnly Day, decimal? StoredFixedPricePerKwh, string Reason);

public sealed record FixedTariffRevaluationResult(DateTimeOffset FinishedAtUtc, int StaleDays, int RevaluedDays, int RecalculatedDays,
    IReadOnlyList<FixedTariffUnrecalculableDay> NotRecalculable);

/// <summary>
/// Brings the stored battery savings days (Victron, E3/DC; their sum is always added up when read) in line with the
/// current fixed tariffs. A day is stale when its stored price basis differs from the price that applies to it now.
/// Staleness is derived from the data itself, so a run can be interrupted and repeated at any time without double
/// bookings: every day is replaced as a whole, never added to.
/// <list type="bullet">
/// <item>Day inside a fixed tariff: revalued exactly from the stored energies (grid-charged and discharged kWh times the
/// one contract price of that local day). Raw samples are not needed; PV opportunity cost (feed-in) stays unchanged.</item>
/// <item>Day back to dynamic prices: recalculated from the raw samples with the archived supplier prices, and only when
/// that covers at least as much measured time as the stored day; otherwise the stored day stays and is reported.</item>
/// </list>
/// Measurements, decisions and logs are never changed.
/// </summary>
public sealed class FixedTariffRevaluationService(FixedTariffRevaluationDependencies dependencies)
{
    private static readonly BatterySavingsQuery AllDays = new()
    {
        BatteryId = null, StartDate = DateOnly.MinValue, EndDate = DateOnly.MaxValue, Currency = "EUR"
    };

    /// <summary>Stored days whose price basis differs from the current fixed tariffs.</summary>
    public async Task<IReadOnlyList<BatterySavingsDailySummary>> GetStaleDaysAsync(CancellationToken cancellationToken = default)
    {
        var schedule = await FixedTariffSettings.ReadAsync(dependencies.Settings, cancellationToken);
        return (await dependencies.Savings.GetDailySummariesAsync(AllDays, cancellationToken))
            .Where(day => day.FixedPricePerKwh != schedule.PeriodOn(day.AccountingDate)?.PricePerKwh)
            .ToArray();
    }

    /// <param name="pauseAsync">Called between two raw-data recalculations so the Raspberry Pi stays responsive.</param>
    /// <param name="knownUnrecalculable">
    /// Days an earlier run with the same tariffs could not recalculate from raw data: reported again without reading
    /// their samples once more (raw data only ever disappears).
    /// </param>
    public async Task<FixedTariffRevaluationResult> RunAsync(Func<CancellationToken, Task>? pauseAsync = null,
        IReadOnlyCollection<FixedTariffUnrecalculableDay>? knownUnrecalculable = null, CancellationToken cancellationToken = default)
    {
        var schedule = await FixedTariffSettings.ReadAsync(dependencies.Settings, cancellationToken);
        var stale = await GetStaleDaysAsync(cancellationToken);
        var revalued = 0;
        foreach (var day in stale)
        {
            if (schedule.PeriodOn(day.AccountingDate) is not { } period) continue;
            await dependencies.Savings.SaveDailySummaryAsync(Revalue(day, period.PricePerKwh, dependencies.Clock.UtcNow), cancellationToken);
            revalued++;
        }

        var recalculated = 0;
        var notRecalculable = new List<FixedTariffUnrecalculableDay>();
        foreach (var date in stale.Where(day => schedule.PeriodOn(day.AccountingDate) is null).Select(day => day.AccountingDate).Distinct().Order())
        {
            var known = knownUnrecalculable?.Where(day => day.Day == date).ToArray() ?? [];
            if (known.Length > 0 && stale.Where(day => day.AccountingDate == date).All(day => known.Any(k => k.BatteryId == day.BatteryId)))
            {
                notRecalculable.AddRange(known);
                continue;
            }
            var from = schedule.LocalMidnightUtc(date);
            var to = schedule.LocalMidnightUtc(date.AddDays(1));
            var prices = await dependencies.PriceArchive.GetAppliedAsync(from, to, "EUR", cancellationToken);
            await dependencies.Accounting.RecalculateAsync(new BatterySavingsQuery { BatteryId = null, StartDate = date, EndDate = date, Currency = "EUR" },
                prices, cancellationToken);
            var after = (await dependencies.Savings.GetDailySummariesAsync(AllDays with { StartDate = date, EndDate = date }, cancellationToken))
                .Where(day => day.FixedPricePerKwh is not null).ToArray();
            var expectedQuarters = (to - from).TotalMinutes / 15;
            var reason = prices.Count < expectedQuarters * .9
                ? "Für diesen Tag sind nicht genug Preise des dynamischen Anbieters archiviert; der Tageswert bleibt mit dem bisherigen Festpreis bewertet."
                : "Die Live-Messwerte dieses Tages sind nicht mehr vollständig gespeichert; der Tageswert bleibt mit dem bisherigen Festpreis bewertet.";
            notRecalculable.AddRange(after.Select(day => new FixedTariffUnrecalculableDay(day.BatteryId, date, day.FixedPricePerKwh, reason)));
            recalculated += stale.Count(day => day.AccountingDate == date) - after.Length;
            if (pauseAsync is not null) await pauseAsync(cancellationToken);
        }
        return new FixedTariffRevaluationResult(dependencies.Clock.UtcNow, stale.Count, revalued, recalculated, notRecalculable);
    }

    /// <summary>
    /// Values a stored day with one constant contract price. Exact for a fixed-tariff day: every grid charge and every
    /// discharge of that local day falls under the same price, and the stored energies are complete sums of the day.
    /// </summary>
    public static BatterySavingsDailySummary Revalue(BatterySavingsDailySummary day, decimal pricePerKwh, DateTimeOffset updatedAtUtc)
    {
        var gridChargeCost = day.GridChargedEnergyKwh * pricePerKwh;
        var dischargeAvoidedCost = day.DischargedEnergyKwh * pricePerKwh;
        return new BatterySavingsDailySummary(new BatterySavingsDailySummaryValues
        {
            AccountingDate = day.AccountingDate,
            Currency = day.Currency,
            GridChargedEnergyKwh = day.GridChargedEnergyKwh,
            GridChargeCost = gridChargeCost,
            PvChargedEnergyKwh = day.PvChargedEnergyKwh,
            PvOpportunityCost = day.PvOpportunityCost,
            DischargedEnergyKwh = day.DischargedEnergyKwh,
            DischargeAvoidedCost = dischargeAvoidedCost,
            NetSavings = dischargeAvoidedCost - gridChargeCost - day.PvOpportunityCost,
            UpdatedAtUtc = updatedAtUtc
        })
        {
            BatteryId = day.BatteryId,
            MeasuredSeconds = day.MeasuredSeconds,
            FixedPricePerKwh = pricePerKwh
        };
    }
}
