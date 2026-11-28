using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Energy;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Tests;

public sealed class EvChargingHistoryImportTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
    private const double SiteLatitude = 50.0, SiteLongitude = 8.0;

    [Fact]
    public void EnergyFollowsTheChargingBlocksAndAddsUpToTheSessionEnergy()
    {
        // 11 kW for 30 min, then 3.7 kW for 15 min; the car reports 7.0 kWh from the grid (the blocks give 6.425).
        var session = Session(Start, Start.AddMinutes(45), 7.0, SiteLatitude, SiteLongitude,
            new VehicleChargingBlock(Start, Start.AddMinutes(30), 11), new VehicleChargingBlock(Start.AddMinutes(30), Start.AddMinutes(45), 3.7));

        var slots = EvChargingHistoryImportService.Distribute([session]);

        Assert.Equal(3, slots.Count);
        Assert.Equal(7.0, slots.Values.Sum(), 9);
        Assert.Equal(slots[Start], slots[Start.AddMinutes(15)], 9);
        Assert.True(slots[Start.AddMinutes(30)] < slots[Start]);
    }

    [Fact]
    public void WithoutBlocksTheEnergyIsSpreadEvenly()
    {
        var slots = EvChargingHistoryImportService.Distribute([Session(Start.AddMinutes(10), Start.AddMinutes(40), 3, SiteLatitude, SiteLongitude)]);

        Assert.Equal(0.5, slots[Start], 9);
        Assert.Equal(1.5, slots[Start.AddMinutes(15)], 9);
        Assert.Equal(1, slots[Start.AddMinutes(30)], 9);
    }

    [Fact]
    public void HomeIsJudgedByTheDistanceToTheSite()
    {
        Assert.True(EvChargingHistoryImportService.IsHome(Session(Start, Start, 1, 50.001, 8.001), SiteLatitude, SiteLongitude));
        Assert.False(EvChargingHistoryImportService.IsHome(Session(Start, Start, 1, 50.1, 8.0), SiteLatitude, SiteLongitude));
        Assert.False(EvChargingHistoryImportService.IsHome(Session(Start, Start, 1, null, null) with { AtPublicChargingPoint = true }, SiteLatitude, SiteLongitude));
        Assert.Null(EvChargingHistoryImportService.IsHome(Session(Start, Start, 1, null, null), SiteLatitude, SiteLongitude));
    }

    [Fact]
    public async Task OnlyQuarterHoursWithHouseBalanceAndWithoutWallboxMeasurementAreFilled()
    {
        var quarters = new QuarterHourRepository(
            Slot(Start, balance: true, evMeasured: false),
            Slot(Start.AddMinutes(15), balance: true, evMeasured: true),
            Slot(Start.AddMinutes(30), balance: false, evMeasured: false));
        var sessions = new[]
        {
            Session(Start, Start.AddMinutes(45), 3, SiteLatitude, SiteLongitude),
            Session(Start.AddDays(1), Start.AddDays(1).AddHours(1), 20, 48.0, 11.0) // elsewhere
        };
        var service = new EvChargingHistoryImportService(new EvChargingHistoryImportDependencies(new Source(sessions), quarters, new Settings(),
            new FixedClock(Start.AddDays(10))));

        var preview = await service.ImportAsync(Start.AddDays(-1), Start.AddDays(5), write: false);
        Assert.False(preview.Written);
        Assert.Empty(quarters.Saved);

        var result = await service.ImportAsync(Start.AddDays(-1), Start.AddDays(5), write: true);

        Assert.Equal((2, 1, 1), (result.Sessions, result.HomeSessions, result.OtherSessions));
        Assert.Equal(1, result.ImportedKwh, 9);
        Assert.Equal(1, result.SkippedMeasuredKwh, 9);
        Assert.Equal(1, result.SkippedWithoutHouseKwh, 9);
        var saved = Assert.Single(quarters.Saved);
        Assert.Equal(Start, saved.SlotStartUtc);
        Assert.Equal(1, saved.EvChargingKwh!.Value, 9);
        Assert.Equal(EnergyQuarterHour.SlotSeconds, saved.EvCoveredSeconds);
    }

    [Fact]
    public void ChargingWithoutCardIsPaidByTheConfiguredParty()
    {
        var config = CostSplitConfigs.Validate(new CostSplitConfig(0.29m, 24, [new CostSplitParty("Oben", 50), new CostSplitParty("Unten", 50)], [])
        {
            ChargingWithoutCardParty = "oben"
        });
        Assert.Equal("Oben", config.ChargingWithoutCardParty);
        Assert.Equal("Oben", CostSplitConfigs.Parse(CostSplitConfigs.Serialize(config)).ChargingWithoutCardParty);
        Assert.Throws<ArgumentException>(() => CostSplitConfigs.Validate(config with { ChargingWithoutCardParty = "Keller" }));

        var slot = Slot(Start, balance: true, evMeasured: true) with { GridImportKwh = 2, HouseConsumptionKwh = 2, EvChargingKwh = 1, PricePerKwh = 0.30m };
        var report = EnergyCostSplitCalculator.Calculate(new EnergyCostSplitInput([slot], [], [], config,
            [new TariffPeriod(new DateOnly(2026, 1, 1), "T", 0m, 0.09m)], 0.09m, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"),
            Start, Start.AddMinutes(15), []));

        var car = Assert.Single(report.Totals.Vehicles);
        Assert.Equal(("Auto ohne Ladekarte", "Oben"), (car.Label, car.Party));
        Assert.Equal(0.30m, report.Totals.Parties.Single(party => party.Name == "Oben").VehicleCost);
    }

    [Fact]
    public void ACarAppearsOnceWithItsCardAndItsChargingWithoutCard()
    {
        var parties = new[] { new CostSplitParty("Oben", 50), new CostSplitParty("Unten", 50) };
        var vehicles = new[] { new CostSplitVehicle("CARD-A", "BMW", "Oben") };
        // Stored before 2026-11-28 with only the party: its only car becomes the owner of the charging without a card.
        var stored = CostSplitConfigs.Parse("""{"parties":[{"name":"Oben","sharePercent":50},{"name":"Unten","sharePercent":50}],"vehicles":[{"idTag":"CARD-A","name":"BMW","party":"Oben"}],"chargingWithoutCardParty":"Oben"}""");
        Assert.Equal("CARD-A", stored.ChargingWithoutCardVehicle);
        var config = CostSplitConfigs.Validate(new CostSplitConfig(0.29m, 24, parties, vehicles) { ChargingWithoutCardVehicle = "CARD-A", ChargingWithoutCardParty = "Unten" });
        Assert.Null(config.ChargingWithoutCardParty);
        Assert.Throws<ArgumentException>(() => CostSplitConfigs.Validate(config with { ChargingWithoutCardVehicle = "CARD-X" }));

        var withoutCard = Slot(Start, balance: true, evMeasured: true) with { GridImportKwh = 2, HouseConsumptionKwh = 2, EvChargingKwh = 1, PricePerKwh = 0.30m };
        var withCard = withoutCard with { SlotStartUtc = Start.AddMinutes(15), EvChargingKwh = 1.5 };
        var session = new EvChargingSession(1, "halo", 1, "CARD-A", Start.AddMinutes(15), 0, Start.AddMinutes(30), 1500, null, null, null);
        var report = EnergyCostSplitCalculator.Calculate(new EnergyCostSplitInput([withoutCard, withCard], [], [session], config,
            [new TariffPeriod(new DateOnly(2026, 1, 1), "T", 0m, 0.09m)], 0.09m, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"),
            Start, Start.AddMinutes(30), []));

        var car = Assert.Single(report.Totals.Vehicles);
        Assert.Equal(("BMW", "Oben", 2.5), (car.Label, car.Party, car.Kwh));
    }

    private static VehicleChargingSession Session(DateTimeOffset start, DateTimeOffset end, double kwh, double? latitude, double? longitude,
        params VehicleChargingBlock[] blocks) => new(start, end, kwh, latitude, longitude, null, false, blocks);

    private static EnergyQuarterHour Slot(DateTimeOffset start, bool balance, bool evMeasured) => new(start)
    {
        GridCoveredSeconds = EnergyQuarterHour.SlotSeconds,
        BalanceCoveredSeconds = balance ? EnergyQuarterHour.SlotSeconds : 0,
        HouseConsumptionKwh = balance ? 3 : null,
        EvCoveredSeconds = evMeasured ? EnergyQuarterHour.SlotSeconds : 0,
        EvChargingKwh = evMeasured ? 0 : null
    };

    private sealed class Source(IReadOnlyList<VehicleChargingSession> sessions) : IVehicleChargingHistorySource
    {
        public Task<IReadOnlyList<VehicleChargingSession>> GetSessionsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult(sessions);
    }

    private sealed class QuarterHourRepository(params EnergyQuarterHour[] slots) : IEnergyQuarterHourRepository
    {
        public List<EnergyQuarterHour> Saved { get; } = [];

        public Task<IReadOnlyList<EnergyQuarterHour>> GetAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EnergyQuarterHour>>(slots.Where(slot => slot.SlotStartUtc >= fromUtc && slot.SlotStartUtc < toUtc).ToArray());

        public Task<DateTimeOffset?> GetFirstBalanceSlotAsync(CancellationToken cancellationToken = default) => Task.FromResult<DateTimeOffset?>(null);

        public Task SaveAsync(IReadOnlyCollection<EnergyQuarterHour> quarterHours, CancellationToken cancellationToken = default)
        {
            Saved.AddRange(quarterHours);
            return Task.CompletedTask;
        }
    }

    private sealed class Settings : IControllerSettingStore
    {
        private readonly Dictionary<string, string> values = new()
        {
            [ControllerSettingDefaults.SiteAddressKey] = "Teststraße 1",
            [ControllerSettingDefaults.PvForecastLatitudeKey] = "50.0",
            [ControllerSettingDefaults.PvForecastLongitudeKey] = "8.0"
        };

        public Task<ControllerSetting?> GetSettingAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(values.TryGetValue(key, out var value)
                ? new ControllerSetting(key, value, ControllerSettingSensitivity.Normal, DateTimeOffset.UnixEpoch) : null);

        public Task<IReadOnlyList<ControllerSetting>> GetAllSettingsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveSettingAsync(ControllerSetting setting, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FixedClock(DateTimeOffset now) : IUtcClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
