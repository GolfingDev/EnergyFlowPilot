using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Prices;

/// <summary>
/// A fixed-price electricity contract (operator request 2026-12-04): the contractual gross work price in EUR/kWh,
/// valid from the local day <paramref name="ValidFrom"/> through <paramref name="ValidTo"/> (both inclusive, Europe/Berlin);
/// without an end date it is open-ended. The price already contains every surcharge and VAT; nothing is added to it.
/// </summary>
public sealed record FixedTariffPeriod(string Name, decimal PricePerKwh, DateOnly ValidFrom, DateOnly? ValidTo);

/// <summary>One contiguous local-day range in which the effective work price changes between two schedules.</summary>
/// <param name="To">Last affected day (inclusive); null when the change continues without end.</param>
/// <param name="OldPricePerKwh">Fixed price before the change; null means the dynamic supplier's prices applied.</param>
/// <param name="NewPricePerKwh">Fixed price after the change; null means the dynamic supplier's prices apply.</param>
public sealed record FixedTariffChange(DateOnly From, DateOnly? To, decimal? OldPricePerKwh, decimal? NewPricePerKwh);

/// <summary>
/// The fixed-tariff periods and every rule derived from them. Outside a period the dynamic supplier's prices and rules
/// apply again automatically. Day boundaries are local midnights of Europe/Berlin: they always exist (the clock changes
/// at 02:00/03:00), are whole UTC hours and therefore quarter-hour aligned in UTC.
/// </summary>
public sealed class FixedTariffSchedule
{
    /// <summary>Price source id of fixed-tariff quarter hours (decision logs, plans, dashboard).</summary>
    public const string SourceId = "fixedTariff";

    public const int MaximumPeriods = 50;
    public const decimal MaximumPricePerKwh = 2m;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static readonly TimeSpan Quarter = TimeSpan.FromMinutes(15);

    public FixedTariffSchedule(IEnumerable<FixedTariffPeriod> periods, TimeZoneInfo zone, bool isUnreadable = false)
    {
        Periods = periods.OrderBy(period => period.ValidFrom).ToArray();
        Zone = zone;
        IsUnreadable = isUnreadable;
    }

    public static FixedTariffSchedule Empty(TimeZoneInfo zone) => new([], zone);

    public IReadOnlyList<FixedTariffPeriod> Periods { get; }

    public TimeZoneInfo Zone { get; }

    /// <summary>The stored value could not be read; the page says so instead of silently showing no contract.</summary>
    public bool IsUnreadable { get; }

    public static TimeZoneInfo BerlinZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time"); }
    }

    /// <summary>Stored periods; an unreadable value counts as no periods and is flagged (never throws).</summary>
    public static FixedTariffSchedule Parse(string? json, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty(zone);
        try { return new FixedTariffSchedule(JsonSerializer.Deserialize<FixedTariffPeriod[]>(json, Json) ?? [], zone); }
        catch (JsonException) { return new FixedTariffSchedule([], zone, isUnreadable: true); }
    }

    public static string Serialize(IReadOnlyList<FixedTariffPeriod> periods) => JsonSerializer.Serialize(periods, Json);

    /// <summary>Normalises and checks the periods; overlapping contracts are refused with the two periods named.</summary>
    public static IReadOnlyList<FixedTariffPeriod> Validate(IEnumerable<FixedTariffPeriod>? periods)
    {
        var ordered = (periods ?? []).Select(period => period with
        {
            Name = period.Name?.Trim() ?? string.Empty,
            PricePerKwh = Math.Round(period.PricePerKwh, 6, MidpointRounding.AwayFromZero)
        }).OrderBy(period => period.ValidFrom).ToArray();
        if (ordered.Length > MaximumPeriods) throw new ArgumentException($"Höchstens {MaximumPeriods} Festtarif-Zeiträume sind möglich.");
        foreach (var period in ordered)
        {
            if (period.Name.Length is 0 or > 80)
                throw new ArgumentException("Jeder Festtarif braucht einen Vertragsnamen oder Anbieter (höchstens 80 Zeichen).");
            if (period.PricePerKwh <= 0m || period.PricePerKwh > MaximumPricePerKwh)
                throw new ArgumentException($"Der Arbeitspreis von „{period.Name}“ muss größer als 0 und höchstens 200 ct/kWh sein.");
            if (period.ValidFrom.Year is < 2000 or > 2100 || period.ValidTo?.Year is < 2000 or > 2100)
                throw new ArgumentException($"Die Gültigkeit von „{period.Name}“ liegt außerhalb der Jahre 2000 bis 2100.");
            if (period.ValidTo is { } end && end < period.ValidFrom)
                throw new ArgumentException($"Das Enddatum von „{period.Name}“ liegt vor seinem Startdatum.");
        }

        for (var i = 1; i < ordered.Length; i++)
        {
            var previous = ordered[i - 1];
            if (previous.ValidTo is null || previous.ValidTo.Value >= ordered[i].ValidFrom)
                throw new ArgumentException($"Die Festtarife „{previous.Name}“ ({Describe(previous)}) und „{ordered[i].Name}“ ({Describe(ordered[i])}) überschneiden sich. " +
                    "Zuerst den früheren Vertrag mit einem Enddatum beenden.");
        }
        return ordered;
    }

    /// <summary>German description of the validity, e.g. "01.12.2026 bis 31.12.2026" or "ab 01.12.2026 unbefristet".</summary>
    public static string Describe(FixedTariffPeriod period) => period.ValidTo is { } end
        ? $"{period.ValidFrom.ToString("dd.MM.yyyy", German)} bis {end.ToString("dd.MM.yyyy", German)}"
        : $"ab {period.ValidFrom.ToString("dd.MM.yyyy", German)} unbefristet";

    public static string CentText(decimal pricePerKwh) => (pricePerKwh * 100m).ToString("0.00", German) + " ct/kWh";

    public DateTimeOffset StartUtc(FixedTariffPeriod period) => LocalMidnightUtc(period.ValidFrom);

    /// <summary>Exclusive end: midnight after the end date; null without end date.</summary>
    public DateTimeOffset? EndUtc(FixedTariffPeriod period) => period.ValidTo is { } end ? LocalMidnightUtc(end.AddDays(1)) : null;

    public DateTimeOffset LocalMidnightUtc(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), Zone), TimeSpan.Zero);

    public DateOnly LocalDay(DateTimeOffset utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, Zone).DateTime);

    public FixedTariffPeriod? PeriodOn(DateOnly day) =>
        Periods.LastOrDefault(period => period.ValidFrom <= day && (period.ValidTo is null || period.ValidTo.Value >= day));

    public FixedTariffPeriod? PeriodAt(DateTimeOffset utc) => PeriodOn(LocalDay(utc));

    /// <summary>The next period that starts after <paramref name="utc"/>, for "planned" on the page.</summary>
    public FixedTariffPeriod? NextAfter(DateTimeOffset utc)
    {
        var today = LocalDay(utc);
        return Periods.FirstOrDefault(period => period.ValidFrom > today);
    }

    /// <summary>
    /// Why grid charging of the batteries is forbidden at <paramref name="utc"/>, or null when it is allowed. During a
    /// fixed tariff no quarter hour is cheaper than another, so energy bought from the grid only adds losses.
    /// </summary>
    public string? GridChargeLockReason(DateTimeOffset utc) => PeriodAt(utc) is { } period
        ? $"Netzladung gesperrt: Festtarif „{period.Name}“ ({CentText(period.PricePerKwh)}, {Describe(period)}). " +
          "Während eines Festtarifs werden die Akkus nicht aus dem Netz geladen."
        : null;

    /// <summary>A fixed-tariff slot of one UTC quarter hour; marked so every consumer can tell it from published prices.</summary>
    public static TibberPriceForecastSlot Slot(FixedTariffPeriod period, DateTimeOffset startUtc) =>
        new(new ForecastTimeSlot(startUtc, startUtc + Quarter), period.PricePerKwh, "EUR") { IsFixedTariff = true };

    /// <summary>The UTC parts of [<paramref name="fromUtc"/>, <paramref name="toUtc"/>) and the period valid in each (null = dynamic).</summary>
    public IReadOnlyList<(DateTimeOffset FromUtc, DateTimeOffset ToUtc, FixedTariffPeriod? Period)> Segments(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var result = new List<(DateTimeOffset, DateTimeOffset, FixedTariffPeriod?)>();
        if (toUtc <= fromUtc) return result;
        var boundaries = Periods.SelectMany(period => new[] { StartUtc(period), EndUtc(period) ?? DateTimeOffset.MaxValue })
            .Where(at => at > fromUtc && at < toUtc).Append(fromUtc).Append(toUtc).Distinct().Order().ToArray();
        for (var i = 0; i + 1 < boundaries.Length; i++)
        {
            var period = PeriodAt(boundaries[i]);
            if (result.Count > 0 && result[^1].Item3 == period)
                result[^1] = (result[^1].Item1, boundaries[i + 1], period);
            else
                result.Add((boundaries[i], boundaries[i + 1], period));
        }
        return result;
    }

    /// <summary>Fixed-tariff quarter hours overlapping [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), ordered.</summary>
    public IReadOnlyList<TibberPriceForecastSlot> FixedSlots(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var slots = new List<TibberPriceForecastSlot>();
        foreach (var (from, to, period) in Segments(QuarterFloor(fromUtc), toUtc))
        {
            if (period is null) continue;
            for (var at = from; at < to; at += Quarter) slots.Add(Slot(period, at));
        }
        return slots;
    }

    /// <summary>True when some part of the range is not covered by a fixed tariff, i.e. the dynamic supplier is needed.</summary>
    public bool NeedsDynamicPrices(DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
        Segments(QuarterFloor(fromUtc), toUtc).Any(segment => segment.Period is null);

    /// <summary>
    /// Replaces every slot inside a fixed tariff by the contract price and adds the missing fixed quarter hours of the
    /// range; slots outside stay untouched. Used for supplier answers, cached prices and recorded price histories.
    /// </summary>
    public IReadOnlyList<TibberPriceForecastSlot> Overlay(IEnumerable<TibberPriceForecastSlot> slots, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        if (Periods.Count == 0) return slots.ToArray();
        var dynamic = slots.Where(slot => !slot.IsFixedTariff && !OverlapsFixed(slot.TimeSlot));
        return dynamic.Concat(FixedSlots(fromUtc, toUtc)).OrderBy(slot => slot.TimeSlot.StartsAtUtc).ToArray();
    }

    /// <summary>Same as <see cref="Overlay(IEnumerable{TibberPriceForecastSlot}, DateTimeOffset, DateTimeOffset)"/> for the range the slots cover.</summary>
    public IReadOnlyList<TibberPriceForecastSlot> Overlay(IReadOnlyList<TibberPriceForecastSlot> slots) => slots.Count == 0 || Periods.Count == 0
        ? slots
        : Overlay(slots, slots.Min(slot => slot.TimeSlot.StartsAtUtc), slots.Max(slot => slot.TimeSlot.EndsAtUtc));

    /// <summary>The contract price of a measured quarter hour, or null when the dynamic supplier's price applies.</summary>
    public decimal? FixedPriceAt(DateTimeOffset slotStartUtc) => PeriodAt(slotStartUtc)?.PricePerKwh;

    /// <summary>
    /// Measured quarter hours priced as they are billed: inside a fixed tariff the contract price (complete for the whole
    /// quarter hour, also where no supplier price was ever recorded), outside it the stored price. The stored rows keep
    /// the price observed at the time; evaluations apply the contract when they read, so a retroactive change needs no
    /// rewrite of the history and can be undone.
    /// </summary>
    public IReadOnlyList<Energy.EnergyQuarterHour> Apply(IReadOnlyList<Energy.EnergyQuarterHour> quarters) => Periods.Count == 0
        ? quarters
        : quarters.Select(quarter => FixedPriceAt(quarter.SlotStartUtc) is { } price
            ? quarter with { PricePerKwh = price, PriceCoveredSeconds = Energy.EnergyQuarterHour.SlotSeconds }
            : quarter).ToArray();

    private bool OverlapsFixed(ForecastTimeSlot slot) =>
        Segments(slot.StartsAtUtc, slot.EndsAtUtc).Any(segment => segment.Period is not null);

    private static DateTimeOffset QuarterFloor(DateTimeOffset utc) =>
        new(utc.UtcTicks - utc.UtcTicks % Quarter.Ticks, TimeSpan.Zero);

    /// <summary>
    /// The local-day ranges in which the effective work price differs between <paramref name="before"/> and
    /// <paramref name="after"/> (added, removed, shortened, extended or re-priced periods). Ranges are merged when they
    /// touch and have the same old and new price.
    /// </summary>
    public static IReadOnlyList<FixedTariffChange> Changes(IReadOnlyList<FixedTariffPeriod> before, IReadOnlyList<FixedTariffPeriod> after)
    {
        var breaks = before.Concat(after)
            .SelectMany(period => period.ValidTo is { } end ? new[] { period.ValidFrom, end.AddDays(1) } : new[] { period.ValidFrom })
            .Distinct().Order().ToArray();
        static decimal? PriceOn(IReadOnlyList<FixedTariffPeriod> periods, DateOnly day) =>
            periods.LastOrDefault(period => period.ValidFrom <= day && (period.ValidTo is null || period.ValidTo.Value >= day))?.PricePerKwh;

        var changes = new List<FixedTariffChange>();
        for (var i = 0; i < breaks.Length; i++)
        {
            DateOnly? last = i + 1 < breaks.Length ? breaks[i + 1].AddDays(-1) : null;
            var (old, @new) = (PriceOn(before, breaks[i]), PriceOn(after, breaks[i]));
            if (old == @new) continue;
            if (changes.Count > 0 && changes[^1].To is { } previousEnd && previousEnd.AddDays(1) == breaks[i] &&
                changes[^1].OldPricePerKwh == old && changes[^1].NewPricePerKwh == @new)
                changes[^1] = changes[^1] with { To = last };
            else
                changes.Add(new FixedTariffChange(breaks[i], last, old, @new));
        }
        return changes;
    }
}
