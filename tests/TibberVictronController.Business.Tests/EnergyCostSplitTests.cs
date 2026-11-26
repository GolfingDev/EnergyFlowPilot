using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Energy;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Tests;

public sealed class EnergyCostSplitTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset Start = new(2026, 11, 10, 0, 0, 0, TimeSpan.Zero);
    private static readonly TariffPeriod[] Tariffs = [new(new DateOnly(2026, 1, 1), "Tibber", 30m, 0.08m)];

    [Fact]
    public void HouseConsumptionIsPricedBySourceAndBatteryEnergyKeepsItsChargingPrice()
    {
        var quarters = new[]
        {
            // PV 2 kWh: 1 kWh to the house, 1 kWh into the battery (stored at the feed-in price 0.08).
            Slot(0, price: 0.30m, pv: 2, charge: 1, house: 1),
            // Battery 1 kWh at 0.08 plus 0.5 kWh grid at 0.40.
            Slot(1, price: 0.40m, import: 0.5, discharge: 1, house: 1.5),
            // Grid charging at 0.10: the house uses nothing.
            Slot(2, price: 0.10m, import: 2, charge: 2, house: 0),
            // 1 kWh from the battery: the stored energy is all grid energy at 0.10 now.
            Slot(3, price: 0.50m, discharge: 1, house: 1)
        };

        var totals = Calculate(quarters, until: Start.AddHours(1)).Totals;

        Assert.Equal(3.5, totals.HouseKwh, 6);
        Assert.Equal(1 * 0.08m + (1 * 0.08m + 0.5m * 0.40m) + 1 * 0.10m, Math.Round(totals.HouseCost, 6));
        Assert.Equal(1, totals.PvToHouseKwh, 6);
        Assert.Equal(2, totals.BatteryToHouseKwh, 6);
        Assert.Equal(0.5, totals.GridToHouseKwh, 6);
        // Without heat pump values and cars, everything is household rest.
        Assert.Equal(totals.HouseCost, totals.RestCost);
        Assert.Equal(totals.HouseCost, totals.EnergyCost);
    }

    [Fact]
    public void CarsPayTheirQuarterHourAndTheHeatPumpItsHourTheRestTakesWhatIsLeft()
    {
        var quarters = new[]
        {
            Slot(0, price: 0.20m, import: 4, house: 4, ev: 3),
            Slot(1, price: 0.40m, import: 2, house: 2),
            Slot(2, price: 0.40m, import: 2, house: 2),
            Slot(3, price: 0.40m, import: 2, house: 2)
        };
        var heatPump = new[] { new HeatPumpEnergyHour(Start, 2, Start) };
        var sessions = new[] { Session("CARD-A", Start.AddMinutes(-5), Start.AddMinutes(20)) };

        var totals = Calculate(quarters, heatPump, sessions, until: Start.AddHours(1)).Totals;

        var car = Assert.Single(totals.Vehicles);
        Assert.Equal(3 * 0.20m, car.Cost);
        // Hour mix: 4 kWh at 0.20 + 6 kWh at 0.40 = 3.20 EUR for 10 kWh.
        Assert.Equal(2 * 0.32m, Math.Round(totals.HeatPumpCost, 6));
        Assert.Equal(10 - 3 - 2, totals.RestKwh, 6);
        Assert.Equal(Math.Round(totals.HouseCost - car.Cost - totals.HeatPumpCost, 6), Math.Round(totals.RestCost, 6));
        Assert.Equal(totals.HouseCost, Math.Round(car.Cost + totals.HeatPumpCost + totals.RestCost, 10));
    }

    [Fact]
    public void GridImportWithoutPriceUsesTheFallbackPriceAndSaysSo()
    {
        var quarters = new[] { Slot(0, price: null, import: 1, house: 1) };

        var report = Calculate(quarters, until: Start.AddMinutes(15));

        Assert.Equal(CostSplitConfig.DefaultFallbackPricePerKwh, report.Totals.HouseCost);
        Assert.Equal(1, report.Totals.FallbackPricedKwh, 6);
        Assert.Contains(report.Notes, note => note.Contains("Ersatzpreis von 29,0 ct/kWh"));
    }

    [Fact]
    public void StoredEnergyIsCappedAtTheStorageCapacitySoLossesRaiseItsPrice()
    {
        var config = Config(storageCapacityKwh: 24);
        var quarters = new[]
        {
            Slot(0, price: 0.10m, import: 30, charge: 30, house: 0),
            Slot(1, price: 0.50m, discharge: 12, house: 12)
        };

        var totals = Calculate(quarters, config: config, until: Start.AddMinutes(30)).Totals;

        // 3.00 EUR for 30 kWh charged, of which 24 kWh are stored: 0.125 EUR/kWh.
        Assert.Equal(12 * 0.125m, Math.Round(totals.HouseCost, 6));
    }

    [Fact]
    public void HeatPumpOutsideTheMeasuredBalanceIsPricedWithTheMonthlyMean()
    {
        var quarters = new[] { Slot(0, price: 0.20m, import: 1, house: 1), Slot(1, price: 0.40m, import: 1, house: 1) };
        // An hour later the house balance is not measured.
        var heatPump = new[] { new HeatPumpEnergyHour(Start.AddHours(1), 1, Start) };

        var report = Calculate(quarters, heatPump, until: Start.AddHours(2));

        Assert.Equal(0.30m, Math.Round(report.Totals.HeatPumpCost, 6));
        Assert.Equal(1, report.Totals.UnbalancedKwh, 6);
        Assert.Equal(2, report.Totals.RestKwh, 6);
        Assert.Equal(Math.Round(report.Totals.HouseCost + 0.30m, 6), Math.Round(report.Totals.EnergyCost, 6));
        Assert.Contains(report.Notes, note => note.Contains("Monatsmittel"));
    }

    [Fact]
    public void PartiesPayTheirOwnCarsAndTheirShareOfTheRestAndOfTheBaseFee()
    {
        var config = Config(
            parties: [new CostSplitParty("Oben", 60), new CostSplitParty("Unten", 40)],
            vehicles: [new CostSplitVehicle("CARD-A", "i4", "Oben")]);
        var quarters = new[]
        {
            Slot(0, price: 0.30m, import: 3, house: 3, ev: 2),
            Slot(1, price: 0.30m, import: 2, house: 2, ev: 1)
        };
        var sessions = new[] { Session("CARD-A", Start, Start.AddMinutes(10)), Session("CARD-B", Start.AddMinutes(15), Start.AddMinutes(30)) };

        var totals = Calculate(quarters, sessions: sessions, config: config, until: Start.AddMinutes(30)).Totals;

        var top = totals.Parties.Single(party => party.Name == "Oben");
        var bottom = totals.Parties.Single(party => party.Name == "Unten");
        Assert.Equal(0.60m, top.VehicleCost);
        Assert.Equal(0m, bottom.VehicleCost);
        // Shared: household rest 2 kWh plus the unassigned card 1 kWh, all at 0.30.
        Assert.Equal(0.90m, totals.SharedEnergyCost);
        Assert.Equal(0.54m, top.SharedEnergyCost);
        Assert.Equal(0.36m, bottom.SharedEnergyCost);
        Assert.Equal(totals.BaseFee!.Value * 0.6m, top.BaseFee);
        Assert.Equal(Math.Round(totals.Total, 10), Math.Round(top.Total + bottom.Total, 10));
        var unassigned = totals.Vehicles.Single(vehicle => vehicle.Party is null);
        // The card id is shortened for display: the split is visible to every signed-in user.
        Assert.Equal("Karte …RD-B", unassigned.Label);
    }

    [Fact]
    public void BucketsAddUpToTheWholePeriod()
    {
        var quarters = Enumerable.Range(0, 96 * 2).Select(index => Slot(index, price: index % 4 == 0 ? 0.10m : 0.30m, import: 1, house: 1)).ToArray();
        var buckets = new[] { new EnergyTimeRange(Start, Start.AddDays(1)), new EnergyTimeRange(Start.AddDays(1), Start.AddDays(2)) };

        var report = Calculate(quarters, until: Start.AddDays(2), buckets: buckets);

        Assert.Equal(report.Totals.EnergyCost, report.Buckets.Sum(bucket => bucket.Totals.EnergyCost));
        Assert.Equal(Math.Round(report.Totals.BaseFee!.Value, 10), Math.Round(report.Buckets.Sum(bucket => bucket.Totals.BaseFee!.Value), 10));
    }

    [Fact]
    public void ConfigNeedsSharesOfOneHundredPercentAndExistingParties()
    {
        var parties = new[] { new CostSplitParty("A", 50), new CostSplitParty("B", 40) };
        Assert.Throws<ArgumentException>(() => CostSplitConfigs.Validate(Config(parties: parties)));
        Assert.Throws<ArgumentException>(() => CostSplitConfigs.Validate(Config(parties: [new CostSplitParty("A", 100)],
            vehicles: [new CostSplitVehicle("CARD", "", "B")])));
        Assert.Throws<ArgumentException>(() => CostSplitConfigs.Validate(Config(fallbackPricePerKwh: -0.1m)));

        var valid = CostSplitConfigs.Validate(Config(parties: [new CostSplitParty(" A ", 70), new CostSplitParty("B", 30)],
            vehicles: [new CostSplitVehicle("CARD", "i4", "a")]));
        Assert.Equal("A", valid.Parties[0].Name);
        Assert.Equal("A", valid.Vehicles[0].Party);
        Assert.Equal(valid.Parties, CostSplitConfigs.Parse(CostSplitConfigs.Serialize(valid)).Parties);
        Assert.Equal(CostSplitConfig.Default.FallbackPricePerKwh, CostSplitConfigs.Parse("{}").FallbackPricePerKwh);
        Assert.Equal(CostSplitConfig.Default.FallbackPricePerKwh, CostSplitConfigs.Parse("kaputt").FallbackPricePerKwh);
    }

    [Fact]
    public async Task HeatPumpHoursAreStoredFromTheCountersAndNeverReplacedByMissingValues()
    {
        var samples = new List<WeishauptBiblockTelemetrySample>
        {
            Sample(Start.AddMinutes(2), 100), Sample(Start.AddHours(1).AddMinutes(1), 102), Sample(Start.AddHours(2).AddMinutes(3), 102)
        };
        var repository = new HeatPumpHourRepository();
        var service = new HeatPumpEnergyHistoryService(new HeatPumpEnergyHistoryDependencies(new TelemetryRepository(samples), repository,
            new FixedClock(Start.AddHours(3))));

        Assert.Equal(2, await service.RecalculateAsync(Start, Start.AddHours(3)));
        Assert.Equal([2.0, 0.0], repository.Hours.Values.OrderBy(hour => hour.HourStartUtc).Select(hour => hour.ElectricalKwh));

        // After the retention the samples are gone: nothing is written, the stored hours stay.
        samples.Clear();
        Assert.Equal(0, await service.RecalculateAsync(Start, Start.AddHours(3)));
        Assert.Equal(2, repository.Hours.Count);
    }

    private static CostSplitReport Calculate(IReadOnlyList<EnergyQuarterHour> quarters, IReadOnlyList<HeatPumpEnergyHour>? heatPump = null,
        IReadOnlyList<EvChargingSession>? sessions = null, CostSplitConfig? config = null, DateTimeOffset? until = null,
        IReadOnlyList<EnergyTimeRange>? buckets = null) =>
        EnergyCostSplitCalculator.Calculate(new EnergyCostSplitInput(quarters, heatPump ?? [], sessions ?? [], config ?? CostSplitConfig.Default,
            Tariffs, 0.08m, Berlin, Start, until ?? Start.AddDays(1), buckets ?? []));

    private static CostSplitConfig Config(decimal fallbackPricePerKwh = CostSplitConfig.DefaultFallbackPricePerKwh,
        double storageCapacityKwh = CostSplitConfig.DefaultStorageCapacityKwh, CostSplitParty[]? parties = null, CostSplitVehicle[]? vehicles = null) =>
        new(fallbackPricePerKwh, storageCapacityKwh, parties ?? [], vehicles ?? []);

    private static EnergyQuarterHour Slot(int index, decimal? price, double import = 0, double export = 0, double pv = 0, double charge = 0,
        double discharge = 0, double house = 0, double? ev = null) => new(Start.AddMinutes(15 * index))
    {
        GridCoveredSeconds = EnergyQuarterHour.SlotSeconds,
        GridImportKwh = import,
        GridExportKwh = export,
        BalanceCoveredSeconds = EnergyQuarterHour.SlotSeconds,
        HouseConsumptionKwh = house,
        PvProductionKwh = pv,
        PrimaryBatteryChargeKwh = charge,
        PrimaryBatteryDischargeKwh = discharge,
        SupplementaryBatteryChargeKwh = 0,
        SupplementaryBatteryDischargeKwh = 0,
        EvCoveredSeconds = ev is null ? 0 : EnergyQuarterHour.SlotSeconds,
        EvChargingKwh = ev,
        PriceCoveredSeconds = price is null ? 0 : EnergyQuarterHour.SlotSeconds,
        PricePerKwh = price
    };

    private static EvChargingSession Session(string idTag, DateTimeOffset started, DateTimeOffset stopped) =>
        new(1, "halo", 1, idTag, started, 0, stopped, 1000, null, null, null);

    private static WeishauptBiblockTelemetrySample Sample(DateTimeOffset at, ushort yearKwh) => new()
    {
        MeasuredAtUtc = at,
        OutdoorTemperatureCelsius = 5,
        OperatingStatusCode = 0,
        HotWaterTemperatureCelsius = 50,
        ElectricalYearKwh = yearKwh
    };

    private sealed class FixedClock(DateTimeOffset now) : IUtcClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class TelemetryRepository(List<WeishauptBiblockTelemetrySample> samples) : IWeishauptBiblockTelemetryRepository
    {
        public Task SaveSampleAsync(WeishauptBiblockTelemetrySample sample, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> DeleteSamplesOlderThanAsync(DateTimeOffset thresholdUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<WeishauptBiblockTelemetrySample>> GetSamplesAsync(DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WeishauptBiblockTelemetrySample>>(samples.Where(sample => sample.MeasuredAtUtc >= startsAtUtc && sample.MeasuredAtUtc < endsAtUtc).ToArray());
    }

    private sealed class HeatPumpHourRepository : IHeatPumpEnergyHourRepository
    {
        public Dictionary<DateTimeOffset, HeatPumpEnergyHour> Hours { get; } = [];

        public Task<IReadOnlyList<HeatPumpEnergyHour>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HeatPumpEnergyHour>>(Hours.Values.Where(hour => hour.HourStartUtc >= fromUtc && hour.HourStartUtc < toUtc).ToArray());

        public Task<DateTimeOffset?> GetLatestHourAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Hours.Count == 0 ? (DateTimeOffset?)null : Hours.Keys.Max());

        public Task SaveAsync(IReadOnlyCollection<HeatPumpEnergyHour> hours, CancellationToken cancellationToken = default)
        {
            foreach (var hour in hours) Hours[hour.HourStartUtc] = hour;
            return Task.CompletedTask;
        }
    }
}
