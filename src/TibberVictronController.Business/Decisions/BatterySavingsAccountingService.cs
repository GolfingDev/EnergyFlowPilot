using System.Globalization;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Decisions;

/// <summary>
/// Converts real measured live telemetry into durable daily battery savings summaries.
/// </summary>
public sealed class BatterySavingsAccountingService : IBatterySavingsAccountingService
{
    private const decimal MinimumAccountingPowerWatts = 25m;
    private static readonly TimeSpan MaximumSampleGap = TimeSpan.FromMinutes(5);

    private readonly ILiveConsumptionRepository liveConsumptionRepository;
    private readonly IBatterySavingsRepository batterySavingsRepository;
    private readonly IElectricityPriceForecastProvider tibberPriceForecastProvider;
    private readonly IControllerSettingStore controllerSettingStore;
    private readonly IUtcClock utcClock;
    private readonly BatterySavingsCalculator calculator = new();

    public BatterySavingsAccountingService(
        ILiveConsumptionRepository liveConsumptionRepository,
        IBatterySavingsRepository batterySavingsRepository,
        IElectricityPriceForecastProvider tibberPriceForecastProvider,
        IControllerSettingStore controllerSettingStore,
        IUtcClock utcClock)
    {
        this.liveConsumptionRepository = liveConsumptionRepository
            ?? throw new ArgumentNullException(nameof(liveConsumptionRepository));
        this.batterySavingsRepository = batterySavingsRepository
            ?? throw new ArgumentNullException(nameof(batterySavingsRepository));
        this.tibberPriceForecastProvider = tibberPriceForecastProvider
            ?? throw new ArgumentNullException(nameof(tibberPriceForecastProvider));
        this.controllerSettingStore = controllerSettingStore
            ?? throw new ArgumentNullException(nameof(controllerSettingStore));
        this.utcClock = utcClock
            ?? throw new ArgumentNullException(nameof(utcClock));
    }

    public async Task RefreshAsync(BatterySavingsQuery query, CancellationToken cancellationToken = default)
    {
        ValidateQuery(query);

        var reportingTimeZone = ResolveBerlinTimeZone();
        var startsAtUtc = ConvertLocalDateStartToUtc(query.StartDate, reportingTimeZone);
        var endsAtUtc = ConvertLocalDateStartToUtc(query.EndDate.AddDays(1), reportingTimeZone);
        var samples = await liveConsumptionRepository.GetSamplesAsync(startsAtUtc, endsAtUtc, cancellationToken);

        if (samples.Count < 2)
        {
            return;
        }

        var prices = await tibberPriceForecastProvider.GetPriceForecastAsync(startsAtUtc, endsAtUtc, cancellationToken);
        var changedAt = await controllerSettingStore.GetSettingAsync(
            ControllerSettingDefaults.ElectricityPriceProviderChangedAtKey, cancellationToken);
        DateOnly? transitionDay = DateTimeOffset.TryParse(changedAt?.Value, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var changed)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(changed, reportingTimeZone).DateTime) : null;
        var relevantPrices = prices
            // Daily summaries cannot safely mix suppliers. Preserve old/transition-day summaries unchanged. A fixed
            // tariff covers whole local days with one contract price, so its days never mix suppliers.
            .Where(price => price.IsFixedTariff || transitionDay is null ||
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(price.TimeSlot.StartsAtUtc, reportingTimeZone).DateTime) > transitionDay)
            .ToArray();

        await SaveSummariesAsync(query, samples, relevantPrices, reportingTimeZone, cancellationToken);
    }

    /// <summary>
    /// Recalculates the days of <paramref name="query"/> from the raw samples that still exist with the given applied
    /// prices (e.g. archived supplier prices after a fixed tariff was removed). Same rules as <see cref="RefreshAsync"/>:
    /// a stored day is only replaced by a result covering at least as much measured time.
    /// </summary>
    public async Task RecalculateAsync(BatterySavingsQuery query, IReadOnlyList<TibberPriceForecastSlot> prices, CancellationToken cancellationToken = default)
    {
        ValidateQuery(query);
        var reportingTimeZone = ResolveBerlinTimeZone();
        var samples = await liveConsumptionRepository.GetSamplesAsync(ConvertLocalDateStartToUtc(query.StartDate, reportingTimeZone),
            ConvertLocalDateStartToUtc(query.EndDate.AddDays(1), reportingTimeZone), cancellationToken);
        if (samples.Count < 2) return;
        await SaveSummariesAsync(query, samples, prices, reportingTimeZone, cancellationToken);
    }

    private async Task SaveSummariesAsync(BatterySavingsQuery query, IReadOnlyList<LiveConsumptionSample> samples,
        IReadOnlyList<TibberPriceForecastSlot> prices, TimeZoneInfo reportingTimeZone, CancellationToken cancellationToken)
    {
        var relevantPrices = prices
            .Where(price => string.Equals(price.Currency, query.Currency, StringComparison.OrdinalIgnoreCase))
            .OrderBy(price => price.TimeSlot.StartsAtUtc)
            .ToArray();

        if (relevantPrices.Length == 0)
        {
            return;
        }

        // Each stored day records its price basis, so a later change of the fixed tariffs finds the days to revalue.
        var fixedTariffs = await Prices.FixedTariffSettings.ReadAsync(controllerSettingStore, cancellationToken);
        var feedInCompensationPricePerKwh = await GetFeedInCompensationPricePerKwhAsync(cancellationToken);
        // Raw samples are deleted after their retention period, so an older day may only be partly visible here. Like the
        // energy history, a stored day is replaced only by a result covering at least as much measured time.
        var storedSeconds = (await batterySavingsRepository.GetDailySummariesAsync(query with { BatteryId = null }, cancellationToken))
            .ToDictionary(stored => (stored.BatteryId, stored.AccountingDate), stored => stored.MeasuredSeconds);
        foreach (var batteryId in new[] { "victron", "e3dc" })
        {
            var movements = CreateMovements(samples, relevantPrices, feedInCompensationPricePerKwh, query.Currency, batteryId);
            var summaries = calculator.CalculateDailySummaries(movements, new BatterySavingsCalculationOptions
            {
                ReportingTimeZone = reportingTimeZone,
                UpdatedAtUtc = utcClock.UtcNow
            });
            foreach (var summary in summaries)
            {
                if (summary.AccountingDate < query.StartDate || summary.AccountingDate > query.EndDate) continue;
                var seconds = movements.Select(m => m.TimeSlot).Distinct()
                    .Where(t => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t.StartsAtUtc, reportingTimeZone).DateTime) == summary.AccountingDate)
                    .Sum(t => (decimal)t.Duration.TotalSeconds);
                if (storedSeconds.TryGetValue((batteryId, summary.AccountingDate), out var stored) && seconds < stored) continue;
                await batterySavingsRepository.SaveDailySummaryAsync(summary with { BatteryId = batteryId, MeasuredSeconds = seconds,
                    FixedPricePerKwh = fixedTariffs.PeriodOn(summary.AccountingDate)?.PricePerKwh }, cancellationToken);
            }
        }
    }

    public async Task RefreshRecentDaysAsync(
        int dayCount,
        string currency,
        CancellationToken cancellationToken = default)
    {
        if (dayCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(dayCount), "Es muss mindestens ein Tag aktualisiert werden.");
        }

        if (string.IsNullOrWhiteSpace(currency))
        {
            throw new ArgumentException("Die Waehrung muss angegeben werden.", nameof(currency));
        }

        var reportingTimeZone = ResolveBerlinTimeZone();
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcClock.UtcNow, reportingTimeZone).DateTime);
        var query = new BatterySavingsQuery
        {
            StartDate = localToday.AddDays(-(dayCount - 1)),
            EndDate = localToday,
            Currency = currency
        };

        await RefreshAsync(query, cancellationToken);
    }

    private static IReadOnlyList<BatterySavingsSlotMovement> CreateMovements(
        IReadOnlyList<LiveConsumptionSample> samples,
        IReadOnlyList<TibberPriceForecastSlot> prices,
        decimal feedInCompensationPricePerKwh,
        string currency, string batteryId = "victron")
    {
        var orderedSamples = samples
            .OrderBy(sample => sample.MeasuredAtUtc)
            .ToArray();
        var movements = new List<BatterySavingsSlotMovement>();

        for (var index = 1; index < orderedSamples.Length; index++)
        {
            var previous = orderedSamples[index - 1];
            var current = orderedSamples[index];
            var duration = current.MeasuredAtUtc - previous.MeasuredAtUtc;

            if (duration <= TimeSpan.Zero || duration > MaximumSampleGap)
            {
                continue;
            }

            var jointPrice = FindPrice(prices, previous.MeasuredAtUtc.AddTicks(duration.Ticks / 2));
            if (jointPrice is not null && !jointPrice.IsEstimated &&
                TryJointFlows(previous, current, out var flows))
            {
                var offset = batteryId == "victron" ? 0 : 3;
                var time = new ForecastTimeSlot(previous.MeasuredAtUtc, current.MeasuredAtUtc);
                // A zero movement records observed idle intervals, distinct from missing E3/DC history.
                movements.Add(CreateMovement(time, BatteryDecisionState.Discharge, null, flows[offset + 2],
                    jointPrice.TotalPricePerKwh, currency, feedInCompensationPricePerKwh));
                AddChargeMovementIfRelevant(movements, time, BatteryChargeSource.Grid, flows[offset], jointPrice.TotalPricePerKwh, currency, feedInCompensationPricePerKwh);
                AddChargeMovementIfRelevant(movements, time, BatteryChargeSource.PV, flows[offset + 1], jointPrice.TotalPricePerKwh, currency, feedInCompensationPricePerKwh);
                continue;
            }
            if (batteryId == "e3dc") continue; // Never turn missing supplementary telemetry into zero energy.
            if (previous.BatteryPowerWatts is null || current.BatteryPowerWatts is null)
            {
                continue;
            }

            // Skip only a genuine direction reversal (positive ↔ negative).
            // Multiplying the two values gives a negative product only when they have opposite signs.
            // Math.Sign(0)==0 would otherwise incorrectly reject transitions to/from idle.
            if (previous.BatteryPowerWatts.Value * current.BatteryPowerWatts.Value < 0)
            {
                continue;
            }

            var averageBatteryPowerWatts = (previous.BatteryPowerWatts.Value + current.BatteryPowerWatts.Value) / 2m;
            if (Math.Abs(averageBatteryPowerWatts) < MinimumAccountingPowerWatts)
            {
                continue;
            }

            var price = FindPrice(prices, previous.MeasuredAtUtc.AddTicks(duration.Ticks / 2));
            if (price is null || price.IsEstimated)
            {
                continue;
            }

            var timeSlot = new ForecastTimeSlot(previous.MeasuredAtUtc, current.MeasuredAtUtc);
            if (averageBatteryPowerWatts < 0m)
            {
                var effectiveDischargePowerWatts = CalculateEffectiveDischargePowerWatts(previous, current, Math.Abs(averageBatteryPowerWatts));
                if (effectiveDischargePowerWatts < MinimumAccountingPowerWatts)
                {
                    continue;
                }

                movements.Add(CreateMovement(
                    timeSlot,
                    BatteryDecisionState.Discharge,
                    chargeSource: null,
                    effectiveDischargePowerWatts,
                    price.TotalPricePerKwh,
                    currency,
                    feedInCompensationPricePerKwh));
                continue;
            }

            var chargePowerWatts = averageBatteryPowerWatts;
            var pvChargePowerWatts = EstimatePvChargePowerWatts(previous, current, chargePowerWatts);
            var gridChargePowerWatts = Math.Max(0m, chargePowerWatts - pvChargePowerWatts);

            AddChargeMovementIfRelevant(
                movements,
                timeSlot,
                BatteryChargeSource.PV,
                pvChargePowerWatts,
                price.TotalPricePerKwh,
                currency,
                feedInCompensationPricePerKwh);
            AddChargeMovementIfRelevant(
                movements,
                timeSlot,
                BatteryChargeSource.Grid,
                gridChargePowerWatts,
                price.TotalPricePerKwh,
                currency,
                feedInCompensationPricePerKwh);
        }

        return movements;
    }

    /// <summary>
    /// Split simultaneous measured flows once at site level. Own E3/DC PV charges its battery first;
    /// transfers are excluded on both sides, grid charging and export are apportioned, never counted twice.
    /// </summary>
    private static bool TryJointFlows(LiveConsumptionSample previous, LiveConsumptionSample current, out decimal[] flows)
    {
        flows = new decimal[6];
        if (previous.BatteryPowerWatts is not { } p0 || current.BatteryPowerWatts is not { } p1 ||
            previous.SupplementaryBatteryPowerWatts is not { } s0 || current.SupplementaryBatteryPowerWatts is not { } s1 ||
            previous.GridPowerWatts is not { } g0 || current.GridPowerWatts is not { } g1 ||
            previous.SupplementaryPvProductionWatts is not { } pv0 || current.SupplementaryPvProductionWatts is not { } pv1 ||
            p0 * p1 < 0 || s0 * s1 < 0) return false;
        var p = (p0 + p1) / 2; var s = (s0 + s1) / 2;
        var grid = (g0 + g1) / 2; var ownPv = Math.Max(0, (pv0 + pv1) / 2);
        var pc = Math.Max(0, p); var sc = Math.Max(0, s);
        var pd = Math.Max(0, -p); var sd = Math.Max(0, -s);
        var directPv = Math.Min(sc, ownPv);
        var transferToSecondary = Math.Min(pd, sc - directPv);
        var transferToPrimary = Math.Min(sd, pc);
        pc -= transferToPrimary; sc -= transferToSecondary;
        pd -= transferToSecondary; sd -= transferToPrimary;
        var externalCharge = pc + sc - directPv;
        var gridCharge = Math.Min(externalCharge, Math.Max(0, grid));
        var pg = externalCharge > 0 ? gridCharge * pc / externalCharge : 0;
        var sg = gridCharge - pg;
        var discharge = pd + sd;
        var delivered = Math.Max(0, discharge - Math.Max(0, -grid));
        flows = [pg, pc - pg, discharge > 0 ? delivered * pd / discharge : 0,
                 sg, sc - sg, discharge > 0 ? delivered * sd / discharge : 0];
        return true;
    }

    /// <summary>
    /// Returns the part of the discharge that really replaced grid import.
    /// </summary>
    /// <remarks>
    /// Discharge that leaves the site as feed-in or charges the supplementary E3/DC battery avoids no grid purchase at the
    /// current price, so it must not be counted as savings.
    /// </remarks>
    private static decimal CalculateEffectiveDischargePowerWatts(
        LiveConsumptionSample previous,
        LiveConsumptionSample current,
        decimal dischargePowerWatts)
    {
        var averageGridPowerWatts = AverageNullable(previous.GridPowerWatts, current.GridPowerWatts) ?? 0m;
        var feedInWatts = Math.Min(dischargePowerWatts, Math.Max(0m, -averageGridPowerWatts));
        var supplementaryChargeFromSiteWatts = AverageNullable(
            CalculateSupplementaryChargeFromSiteWatts(previous),
            CalculateSupplementaryChargeFromSiteWatts(current)) ?? 0m;
        var transferWatts = Math.Min(dischargePowerWatts - feedInWatts, supplementaryChargeFromSiteWatts);

        return Math.Max(0m, dischargePowerWatts - feedInWatts - transferWatts);
    }

    private static decimal? CalculateSupplementaryChargeFromSiteWatts(LiveConsumptionSample sample)
    {
        return sample.SupplementaryBatteryPowerWatts is { } supplementaryBatteryPowerWatts
            ? Math.Max(0m, supplementaryBatteryPowerWatts - Math.Max(0m, sample.SupplementaryPvProductionWatts ?? 0m))
            : null;
    }

    private static decimal EstimatePvChargePowerWatts(
        LiveConsumptionSample previous,
        LiveConsumptionSample current,
        decimal chargePowerWatts)
    {
        var averagePvProductionWatts = AverageNullable(previous.PvProductionWatts, current.PvProductionWatts);
        var averageHouseConsumptionWatts = (previous.HouseConsumptionWatts + current.HouseConsumptionWatts) / 2m;

        if (averagePvProductionWatts is not null)
        {
            var pvSurplusWatts = Math.Max(0m, averagePvProductionWatts.Value - Math.Max(0m, averageHouseConsumptionWatts));

            return Math.Min(chargePowerWatts, pvSurplusWatts);
        }

        var averageGridPowerWatts = AverageNullable(previous.GridPowerWatts, current.GridPowerWatts);
        if (averageGridPowerWatts is null)
        {
            return 0m;
        }

        var gridChargePowerWatts = Math.Min(chargePowerWatts, Math.Max(0m, averageGridPowerWatts.Value));

        return Math.Max(0m, chargePowerWatts - gridChargePowerWatts);
    }

    private static void AddChargeMovementIfRelevant(
        List<BatterySavingsSlotMovement> movements,
        ForecastTimeSlot timeSlot,
        BatteryChargeSource chargeSource,
        decimal powerWatts,
        decimal tibberPricePerKwh,
        string currency,
        decimal feedInCompensationPricePerKwh)
    {
        if (powerWatts < MinimumAccountingPowerWatts)
        {
            return;
        }

        movements.Add(CreateMovement(
            timeSlot,
            BatteryDecisionState.Charge,
            chargeSource,
            powerWatts,
            tibberPricePerKwh,
            currency,
            feedInCompensationPricePerKwh));
    }

    private static BatterySavingsSlotMovement CreateMovement(
        ForecastTimeSlot timeSlot,
        BatteryDecisionState decisionState,
        BatteryChargeSource? chargeSource,
        decimal powerWatts,
        decimal tibberPricePerKwh,
        string currency,
        decimal feedInCompensationPricePerKwh)
    {
        return new BatterySavingsSlotMovement
        {
            TimeSlot = timeSlot,
            Instruction = new BatteryDecisionInstruction(decisionState, chargeSource),
            TargetPowerWatts = (int)Math.Round(powerWatts, MidpointRounding.AwayFromZero),
            TibberPricePerKwh = tibberPricePerKwh,
            Currency = currency,
            PvSalePricePerKwh = feedInCompensationPricePerKwh
        };
    }

    private async Task<decimal> GetFeedInCompensationPricePerKwhAsync(CancellationToken cancellationToken)
    {
        var setting = await controllerSettingStore.GetSettingAsync(
            ControllerSettingDefaults.GridFeedInCompensationPricePerKwhKey,
            cancellationToken);

        if (setting is null || !setting.IsConfigured)
        {
            throw new MissingSettingException("Die Einspeiseverguetung ist nicht konfiguriert.", ControllerSettingDefaults.GridFeedInCompensationPricePerKwhKey);
        }

        if (!decimal.TryParse(setting.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var pricePerKwh))
        {
            throw new MissingSettingException("Die Einspeiseverguetung muss als Dezimalzahl konfiguriert sein.", ControllerSettingDefaults.GridFeedInCompensationPricePerKwhKey);
        }

        if (pricePerKwh < 0m)
        {
            throw new InvalidOperationException("Die Einspeiseverguetung darf nicht negativ sein.");
        }

        return pricePerKwh;
    }

    private static TibberPriceForecastSlot? FindPrice(
        IReadOnlyList<TibberPriceForecastSlot> prices,
        DateTimeOffset measuredAtUtc)
    {
        return prices.FirstOrDefault(price =>
            price.TimeSlot.StartsAtUtc <= measuredAtUtc &&
            price.TimeSlot.EndsAtUtc > measuredAtUtc);
    }

    private static decimal? AverageNullable(decimal? first, decimal? second)
    {
        if (first is not null && second is not null)
        {
            return (first.Value + second.Value) / 2m;
        }

        return first ?? second;
    }

    private static DateTimeOffset ConvertLocalDateStartToUtc(DateOnly localDate, TimeZoneInfo timeZone)
    {
        var localDateTime = localDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var utcDateTime = TimeZoneInfo.ConvertTimeToUtc(localDateTime, timeZone);

        return new DateTimeOffset(utcDateTime, TimeSpan.Zero);
    }

    private static TimeZoneInfo ResolveBerlinTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        }
    }

    private static void ValidateQuery(BatterySavingsQuery query)
    {
        if (query is null)
        {
            throw new ArgumentNullException(nameof(query), "Die Batterie-Ersparnis-Abfrage darf nicht null sein.");
        }

        if (query.EndDate < query.StartDate)
        {
            throw new ArgumentException("Das Enddatum muss nach dem Startdatum liegen.", nameof(query));
        }

        if (string.IsNullOrWhiteSpace(query.Currency))
        {
            throw new ArgumentException("Die Waehrung muss angegeben werden.", nameof(query));
        }
    }
}
