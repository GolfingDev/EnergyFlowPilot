using System.Globalization;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Energy;

public sealed record EnergyTimeRange(DateTimeOffset StartUtc, DateTimeOffset EndUtc);

/// <summary>Car charging of one RFID card; <see cref="Party"/> is null when the card is not assigned (then split by the key).</summary>
public sealed record CostSplitVehicleShare(string IdTag, string Label, string? Party, double Kwh, decimal Cost);

/// <summary>What one party pays: its own cars, its share of the shared energy cost and of the base fee.</summary>
public sealed record CostSplitPartyShare(string Name, decimal SharePercent, double VehicleKwh, decimal VehicleCost, decimal SharedEnergyCost,
    decimal? BaseFee, decimal Total);

/// <summary>
/// Consumers and costs of one window. Energy in kWh, money in EUR. House values cover only the time with a measured
/// house balance; car and heat pump energy outside it is priced with the monthly mean and listed in
/// <see cref="UnbalancedKwh"/>.
/// </summary>
public sealed record CostSplitTotals
{
    public double EvaluatedHours { get; init; }
    public double BalanceCoverage { get; init; }
    public double HeatPumpCoverage { get; init; }

    public double HouseKwh { get; init; }
    public decimal HouseCost { get; init; }
    public double GridToHouseKwh { get; init; }
    public decimal GridToHouseCost { get; init; }
    public double PvToHouseKwh { get; init; }
    public decimal PvToHouseCost { get; init; }
    public double BatteryToHouseKwh { get; init; }
    public decimal BatteryToHouseCost { get; init; }
    /// <summary>Grid import without a dynamic price, priced with the configured fallback price.</summary>
    public double FallbackPricedKwh { get; init; }

    public double HeatPumpKwh { get; init; }
    public decimal HeatPumpCost { get; init; }
    public IReadOnlyList<CostSplitVehicleShare> Vehicles { get; init; } = [];
    /// <summary>Household rest = house − cars − heat pump, including conversion losses and measurement differences.</summary>
    public double RestKwh { get; init; }
    public decimal RestCost { get; init; }
    public double UnbalancedKwh { get; init; }

    public decimal EnergyCost { get; init; }
    public decimal? BaseFee { get; init; }
    public bool BaseFeeComplete { get; init; }
    /// <summary>Energy cost + base fee (the part that is known).</summary>
    public decimal Total { get; init; }

    /// <summary>Heat pump + household rest + cars without an assigned party: split by the key.</summary>
    public decimal SharedEnergyCost { get; init; }
    /// <summary>
    /// Energy sold to the grid and its feed-in compensation (export x feed-in price of the day), for FinancePilot, which
    /// splits it onto the PV owners (operator 2026-12-04); not part of the cost split.
    /// </summary>
    public double FeedInKwh { get; init; }
    public decimal FeedInRevenue { get; init; }
    public IReadOnlyList<CostSplitPartyShare> Parties { get; init; } = [];
}

public sealed record CostSplitBucket(DateTimeOffset StartUtc, DateTimeOffset EndUtc, CostSplitTotals Totals);

public sealed record CostSplitReport(DateTimeOffset FromUtc, DateTimeOffset UntilUtc, CostSplitTotals Totals, IReadOnlyList<CostSplitBucket> Buckets,
    IReadOnlyList<string> Notes);

/// <param name="QuarterHours">Sorted, from the first measured house balance (start of the battery ledger) to the end of the month of <paramref name="UntilUtc"/> as far as measured.</param>
/// <param name="DefaultFeedInPricePerKwh">PV value where no tariff period has a feed-in compensation (<c>gridFeedIn.compensationPricePerKwh</c>).</param>
public sealed record EnergyCostSplitInput(
    IReadOnlyList<EnergyQuarterHour> QuarterHours,
    IReadOnlyList<HeatPumpEnergyHour> HeatPumpHours,
    IReadOnlyList<EvChargingSession> Sessions,
    CostSplitConfig Config,
    IReadOnlyList<TariffPeriod> Tariffs,
    decimal DefaultFeedInPricePerKwh,
    TimeZoneInfo Zone,
    DateTimeOffset FromUtc,
    DateTimeOffset UntilUtc,
    IReadOnlyList<EnergyTimeRange> Buckets);

/// <summary>
/// Splits the electricity of the house onto heat pump, cars and household rest and prices it by source (operator
/// decisions 2026-11-26, see energy-costs.md "Cost split"):
/// <list type="bullet">
/// <item>Each quarter hour with a measured house balance gets the price mix of the energy the house used: grid import at
/// the dynamic price (fallback price where none is known), PV at the feed-in compensation (what the PV owner gives up),
/// battery energy at the price it was stored for (PV at the feed-in compensation, grid at the charging price; the
/// charging losses stay in the stored cost).</item>
/// <item>Cars pay the mix of the quarter hour they charged in, the heat pump the mix of its hour (its counters only have
/// hourly resolution), the household rest what is left of the house cost.</item>
/// <item>Consumption without a time-resolved house balance is priced at the mean mix of its local calendar month.</item>
/// </list>
/// </summary>
public static class EnergyCostSplitCalculator
{
    private const double Epsilon = 1e-9;
    private const double UnassignedCarNoteKwh = 0.05;
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private sealed record PricedSlot(DateTimeOffset StartUtc, int BalanceSeconds, double LoadKwh, decimal LoadCost, double GridKwh, decimal GridCost,
        double PvKwh, decimal PvCost, double BatteryKwh, decimal BatteryCost, double FallbackKwh);

    private sealed record PricedUse(DateTimeOffset StartUtc, double Kwh, decimal Cost, bool Balanced, string IdTag);

    public static CostSplitReport Calculate(EnergyCostSplitInput input)
    {
        var slots = Ledger(input);
        var months = slots.Where(slot => slot.LoadKwh > Epsilon)
            .GroupBy(slot => MonthOf(slot.StartUtc, input.Zone))
            .ToDictionary(group => group.Key, group => group.Sum(slot => slot.LoadCost) / (decimal)group.Sum(slot => slot.LoadKwh));
        decimal MonthMean(DateTimeOffset atUtc) => months.TryGetValue(MonthOf(atUtc, input.Zone), out var mean) ? mean : input.Config.FallbackPricePerKwh;

        var bySlot = slots.ToDictionary(slot => slot.StartUtc);
        var byHour = slots.Where(slot => slot.LoadKwh > Epsilon).GroupBy(slot => HourOf(slot.StartUtc))
            .ToDictionary(group => group.Key, group => group.Sum(slot => slot.LoadCost) / (decimal)group.Sum(slot => slot.LoadKwh));

        var cars = Cars(input, bySlot, MonthMean);
        var heatPump = input.HeatPumpHours
            .Where(hour => hour.HourStartUtc >= input.FromUtc && hour.HourStartUtc < input.UntilUtc && hour.ElectricalKwh >= 0)
            .OrderBy(hour => hour.HourStartUtc)
            .Select(hour => byHour.TryGetValue(hour.HourStartUtc, out var mix)
                ? new PricedUse(hour.HourStartUtc, hour.ElectricalKwh, mix * (decimal)hour.ElectricalKwh, true, string.Empty)
                : new PricedUse(hour.HourStartUtc, hour.ElectricalKwh, MonthMean(hour.HourStartUtc) * (decimal)hour.ElectricalKwh, false, string.Empty))
            .ToArray();

        var totals = Summarize(input, slots, cars, heatPump, input.FromUtc, input.UntilUtc);
        var buckets = input.Buckets.Where(bucket => bucket.StartUtc < input.UntilUtc)
            .Select(bucket => new CostSplitBucket(bucket.StartUtc, bucket.EndUtc,
                Summarize(input, slots, cars, heatPump, bucket.StartUtc, bucket.EndUtc < input.UntilUtc ? bucket.EndUtc : input.UntilUtc)))
            .ToArray();
        var firstBalance = input.QuarterHours.FirstOrDefault(slot => slot.BalanceCoveredSeconds > 0)?.SlotStartUtc;
        return new CostSplitReport(input.FromUtc, input.UntilUtc, totals, buckets, Notes(input, totals, firstBalance));
    }

    /// <summary>
    /// Walks all quarter hours in order and prices the house consumption by source, carrying the stored battery energy
    /// and its cost from one quarter hour to the next.
    /// </summary>
    private static List<PricedSlot> Ledger(EnergyCostSplitInput input)
    {
        var result = new List<PricedSlot>();
        double storedKwh = 0;
        decimal storedCost = 0;
        foreach (var slot in input.QuarterHours)
        {
            if (slot.BalanceCoveredSeconds <= 0 || slot.HouseConsumptionKwh is not { } house) continue;
            var gridPrice = slot.PricePerKwh ?? input.Config.FallbackPricePerKwh;
            var pvPrice = FeedInPrice(input, slot.SlotStartUtc);
            var pv = Positive(slot.PvProductionKwh);
            var charge = Positive(slot.PrimaryBatteryChargeKwh) + Positive(slot.SupplementaryBatteryChargeKwh);
            var discharge = Positive(slot.PrimaryBatteryDischargeKwh) + Positive(slot.SupplementaryBatteryDischargeKwh);
            // Energy moved from one battery into the other (or a direction change within the quarter hour) stays stored.
            var transfer = Math.Min(charge, discharge);
            charge -= transfer;
            discharge -= transfer;

            // Discharged energy carries the average price of what is stored; energy the ledger never saw being charged
            // (before its start or during measurement gaps) is priced like grid power of this quarter hour.
            var averageStored = storedKwh > Epsilon ? storedCost / (decimal)storedKwh : gridPrice;
            var fromStore = Math.Min(discharge, storedKwh);
            var dischargeCost = averageStored * (decimal)fromStore + gridPrice * (decimal)(discharge - fromStore);
            var dischargePrice = discharge > Epsilon ? dischargeCost / (decimal)discharge : 0;
            storedKwh -= fromStore;
            storedCost = storedKwh > Epsilon ? storedCost - averageStored * (decimal)fromStore : 0;

            // Sources per use: export is PV surplus first, then battery; the house takes PV, then battery, then grid;
            // battery charging takes the remaining PV, then grid. Within a quarter hour this is a balance, not a meter.
            double pvLeft = pv, batteryLeft = discharge, exportLeft = Positive(slot.GridExportKwh);
            var taken = Math.Min(pvLeft, exportLeft);
            pvLeft -= taken;
            exportLeft -= taken;
            batteryLeft -= Math.Min(batteryLeft, exportLeft);

            var load = Math.Max(0, house);
            var pvToLoad = Math.Min(pvLeft, load);
            pvLeft -= pvToLoad;
            var batteryToLoad = Math.Min(batteryLeft, load - pvToLoad);
            // The rest of the house comes from the grid; a measurement difference (house above the measured supply)
            // is priced like grid power, too.
            var gridLikeLoad = load - pvToLoad - batteryToLoad;
            var pvToBattery = Math.Min(pvLeft, charge);
            var gridToBattery = charge - pvToBattery;

            var pvCost = pvPrice * (decimal)pvToLoad;
            var batteryCost = dischargePrice * (decimal)batteryToLoad;
            var gridCost = gridPrice * (decimal)gridLikeLoad;
            var fallbackKwh = slot.PricePerKwh is null ? gridLikeLoad + gridToBattery : 0;
            result.Add(new PricedSlot(slot.SlotStartUtc, slot.BalanceCoveredSeconds, load, pvCost + batteryCost + gridCost, gridLikeLoad, gridCost,
                pvToLoad, pvCost, batteryToLoad, batteryCost, fallbackKwh));

            storedKwh += charge;
            storedCost += pvPrice * (decimal)pvToBattery + gridPrice * (decimal)gridToBattery;
            // The batteries hold less than was charged into them (losses): the stored energy is capped at the storage
            // capacity while its cost stays, so the losses raise the price of the energy that comes out again.
            if (storedKwh > input.Config.StorageCapacityKwh) storedKwh = input.Config.StorageCapacityKwh;
        }

        return result;
    }

    private static PricedUse[] Cars(EnergyCostSplitInput input, IReadOnlyDictionary<DateTimeOffset, PricedSlot> bySlot, Func<DateTimeOffset, decimal> monthMean)
    {
        var sessions = input.Sessions.OrderBy(session => session.StartedAtUtc).ToArray();
        return input.QuarterHours
            .Where(slot => slot.SlotStartUtc >= input.FromUtc && slot.SlotStartUtc < input.UntilUtc && slot.EvChargingKwh is > Epsilon)
            .Select(slot =>
            {
                var kwh = slot.EvChargingKwh!.Value;
                var idTag = SessionOf(sessions, slot.SlotStartUtc)?.IdTag?.Trim() ?? string.Empty;
                return bySlot.TryGetValue(slot.SlotStartUtc, out var priced) && priced.LoadKwh > Epsilon
                    ? new PricedUse(slot.SlotStartUtc, kwh, priced.LoadCost / (decimal)priced.LoadKwh * (decimal)kwh, true, idTag)
                    : new PricedUse(slot.SlotStartUtc, kwh, monthMean(slot.SlotStartUtc) * (decimal)kwh, false, idTag);
            })
            .ToArray();
    }

    // The session that covers most of the quarter hour; null without one (charging the wallbox reported outside a session).
    private static EvChargingSession? SessionOf(IReadOnlyList<EvChargingSession> sessions, DateTimeOffset slotStartUtc)
    {
        var slotEnd = slotStartUtc.AddMinutes(15);
        EvChargingSession? best = null;
        var bestOverlap = TimeSpan.Zero;
        foreach (var session in sessions)
        {
            if (session.StartedAtUtc >= slotEnd) break;
            var end = session.StoppedAtUtc ?? DateTimeOffset.MaxValue;
            var overlap = (end < slotEnd ? end : slotEnd) - (session.StartedAtUtc > slotStartUtc ? session.StartedAtUtc : slotStartUtc);
            if (overlap > bestOverlap)
            {
                best = session;
                bestOverlap = overlap;
            }
        }

        return best;
    }

    private static CostSplitTotals Summarize(EnergyCostSplitInput input, IReadOnlyList<PricedSlot> slots, IReadOnlyList<PricedUse> cars,
        IReadOnlyList<PricedUse> heatPump, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var seconds = Math.Max(0, (toUtc - fromUtc).TotalSeconds);
        if (seconds <= 0) return new CostSplitTotals();
        var house = Slice(slots, slot => slot.StartUtc, fromUtc, toUtc).ToArray();
        var carUses = Slice(cars, use => use.StartUtc, fromUtc, toUtc).ToArray();
        var heatPumpUses = Slice(heatPump, use => use.StartUtc, fromUtc, toUtc).ToArray();
        var exported = Slice(input.QuarterHours, slot => slot.SlotStartUtc, fromUtc, toUtc)
            .Where(slot => slot.GridCoveredSeconds > 0 && slot.GridExportKwh > 0).ToArray();

        var houseKwh = house.Sum(slot => slot.LoadKwh);
        var houseCost = house.Sum(slot => slot.LoadCost);
        var balancedCarKwh = carUses.Where(use => use.Balanced).Sum(use => use.Kwh);
        var balancedCarCost = carUses.Where(use => use.Balanced).Sum(use => use.Cost);
        var balancedHeatPumpKwh = heatPumpUses.Where(use => use.Balanced).Sum(use => use.Kwh);
        var balancedHeatPumpCost = heatPumpUses.Where(use => use.Balanced).Sum(use => use.Cost);
        var unbalanced = carUses.Concat(heatPumpUses).Where(use => !use.Balanced).ToArray();
        var energyCost = houseCost + unbalanced.Sum(use => use.Cost);

        // One row per car (operator 2026-11-28): its cards and the charging without a card that belongs to it (e.g. from
        // the car's own history) are added up; only cards and charging nobody assigned stay rows of their own.
        static string Short(string idTag) => idTag.Length > 4 ? idTag[^4..] : idTag;
        var vehicles = carUses
            .Select(use => (Use: use, Vehicle: input.Config.VehicleFor(use.IdTag)))
            .GroupBy(item => item.Vehicle is { } vehicle
                ? "car:" + (vehicle.Name.Length > 0 ? vehicle.Name.ToUpperInvariant() : vehicle.IdTag) + "|" + vehicle.Party
                : "card:" + item.Use.IdTag, StringComparer.Ordinal)
            .Select(group =>
            {
                var (first, configured) = group.First();
                var label = configured is { Name.Length: > 0 } ? configured.Name
                    : configured is not null ? $"Auto (Karte …{Short(configured.IdTag)})"
                    : first.IdTag.Length == 0 ? "Auto ohne Ladekarte" : $"Karte …{Short(first.IdTag)}";
                // Charging without a card and without a car goes to the configured party (or the key).
                var party = configured?.Party ?? (first.IdTag.Length == 0 ? input.Config.ChargingWithoutCardParty : null);
                return new CostSplitVehicleShare(configured?.IdTag ?? first.IdTag, label, party, group.Sum(item => item.Use.Kwh),
                    group.Sum(item => item.Use.Cost));
            })
            .OrderBy(vehicle => vehicle.Party is null).ThenBy(vehicle => vehicle.Label, StringComparer.CurrentCulture)
            .ToArray();

        var heatPumpCost = heatPumpUses.Sum(use => use.Cost);
        var restCost = houseCost - balancedCarCost - balancedHeatPumpCost;
        var shared = heatPumpCost + restCost + vehicles.Where(vehicle => vehicle.Party is null).Sum(vehicle => vehicle.Cost);
        var (baseFee, baseFeeComplete) = EnergyCostReportBuilder.BaseFee(fromUtc, toUtc, input.Tariffs, input.Zone);
        var parties = input.Config.Parties.Select(party =>
        {
            var own = vehicles.Where(vehicle => vehicle.Party == party.Name).ToArray();
            var share = party.SharePercent / 100;
            var partyBaseFee = baseFee is { } fee ? fee * share : (decimal?)null;
            var ownCost = own.Sum(vehicle => vehicle.Cost);
            return new CostSplitPartyShare(party.Name, party.SharePercent, own.Sum(vehicle => vehicle.Kwh), ownCost, shared * share, partyBaseFee,
                ownCost + shared * share + (partyBaseFee ?? 0));
        }).ToArray();

        return new CostSplitTotals
        {
            EvaluatedHours = seconds / 3600,
            BalanceCoverage = Math.Min(1, house.Sum(slot => (double)slot.BalanceSeconds) / seconds),
            HeatPumpCoverage = Math.Min(1, heatPumpUses.Length * 3600.0 / seconds),
            HouseKwh = houseKwh,
            HouseCost = houseCost,
            GridToHouseKwh = house.Sum(slot => slot.GridKwh),
            GridToHouseCost = house.Sum(slot => slot.GridCost),
            PvToHouseKwh = house.Sum(slot => slot.PvKwh),
            PvToHouseCost = house.Sum(slot => slot.PvCost),
            BatteryToHouseKwh = house.Sum(slot => slot.BatteryKwh),
            BatteryToHouseCost = house.Sum(slot => slot.BatteryCost),
            FallbackPricedKwh = house.Sum(slot => slot.FallbackKwh),
            HeatPumpKwh = heatPumpUses.Sum(use => use.Kwh),
            HeatPumpCost = heatPumpCost,
            Vehicles = vehicles,
            RestKwh = houseKwh - balancedCarKwh - balancedHeatPumpKwh,
            RestCost = restCost,
            UnbalancedKwh = unbalanced.Sum(use => use.Kwh),
            EnergyCost = energyCost,
            BaseFee = baseFee,
            BaseFeeComplete = baseFeeComplete,
            Total = energyCost + (baseFee ?? 0),
            SharedEnergyCost = shared,
            Parties = parties,
            FeedInKwh = exported.Sum(slot => slot.GridExportKwh),
            FeedInRevenue = exported.Sum(slot => FeedInPrice(input, slot.SlotStartUtc) * (decimal)slot.GridExportKwh)
        };
    }

    private static IReadOnlyList<string> Notes(EnergyCostSplitInput input, CostSplitTotals totals, DateTimeOffset? firstBalanceUtc)
    {
        var notes = new List<string>();
        if (firstBalanceUtc is not { } first || first >= input.UntilUtc)
            notes.Add("Für diesen Zeitraum gibt es keinen gemessenen Hausverbrauch; eine Aufteilung ist noch nicht möglich.");
        else if (first > input.FromUtc)
            notes.Add(string.Format(German, "Hausverbrauch und Wallbox werden erst seit {0:dd.MM.yyyy} gemessen; die Zeit davor ist noch nicht aufgeteilt.",
                TimeZoneInfo.ConvertTime(first, input.Zone)));
        else if (totals.BalanceCoverage < EnergyCostReportBuilder.SufficientCoverage)
            notes.Add(string.Format(German, "Der Hausverbrauch ist nur zu {0:0} % der Zeit gemessen; Haushaltsstrom und Kosten gelten für die gemessene Zeit.",
                totals.BalanceCoverage * 100));
        if (totals.FallbackPricedKwh > 0.005)
            notes.Add(string.Format(German, "{0:0.0} kWh Netzbezug ohne dynamischen Preis sind mit dem Ersatzpreis von {1:0.0} ct/kWh berechnet.",
                totals.FallbackPricedKwh, input.Config.FallbackPricePerKwh * 100));
        if (totals.BalanceCoverage > 0 && totals.HeatPumpCoverage == 0)
            notes.Add("Für diesen Zeitraum gibt es keine Wärmepumpenwerte; ihr Verbrauch steckt im Haushaltsstrom.");
        else if (totals.BalanceCoverage > 0 && totals.HeatPumpCoverage < EnergyCostReportBuilder.SufficientCoverage)
            notes.Add(string.Format(German, "Der Wärmepumpenzähler fehlt für {0:0} Stunden; deren Verbrauch zählt zum Haushaltsstrom.",
                (1 - totals.HeatPumpCoverage) * totals.EvaluatedHours));
        if (totals.UnbalancedKwh > 0.05)
            notes.Add(string.Format(German, "{0:0.0} kWh von Auto oder Wärmepumpe fallen in Zeit ohne gemessenen Hausverbrauch und sind mit dem Monatsmittel bepreist.",
                totals.UnbalancedKwh));
        var unassigned = totals.Vehicles.Where(vehicle => vehicle.Party is null).Sum(vehicle => vehicle.Kwh);
        if (unassigned > UnassignedCarNoteKwh && input.Config.Parties.Count > 0)
            notes.Add(string.Format(German, "{0:0.0} kWh Autoladung ohne zugeordnete Ladekarte werden nach dem Schlüssel verteilt.", unassigned));
        if (input.Config.Parties.Count == 0)
            notes.Add("Noch kein Verteilschlüssel hinterlegt: die Kosten werden nur nach Verbrauchern ausgewiesen.");
        if (!totals.BaseFeeComplete)
            notes.Add(totals.BaseFee is null ? "Die Grundgebühr ist für diesen Zeitraum nicht hinterlegt (Tarifzeiträume)."
                : "Die Grundgebühr ist nur für einen Teil des Zeitraums hinterlegt (Tarifzeiträume).");
        return notes;
    }

    private static IEnumerable<T> Slice<T>(IReadOnlyList<T> sorted, Func<T, DateTimeOffset> start, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        int low = 0, high = sorted.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (start(sorted[middle]) < fromUtc) low = middle + 1;
            else high = middle;
        }

        for (var i = low; i < sorted.Count && start(sorted[i]) < toUtc; i++) yield return sorted[i];
    }

    // The feed-in compensation of the local day (tariff period), otherwise gridFeedIn.compensationPricePerKwh.
    private static decimal FeedInPrice(EnergyCostSplitInput input, DateTimeOffset slotStartUtc) =>
        TariffPeriods.ValidOn(input.Tariffs, EnergyPeriods.LocalDay(slotStartUtc, input.Zone))?.FeedInPricePerKwh ?? input.DefaultFeedInPricePerKwh;

    private static double Positive(double? value) => value is > 0 ? value.Value : 0;

    private static (int Year, int Month) MonthOf(DateTimeOffset utc, TimeZoneInfo zone)
    {
        var day = EnergyPeriods.LocalDay(utc, zone);
        return (day.Year, day.Month);
    }

    private static DateTimeOffset HourOf(DateTimeOffset utc) => new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
}
