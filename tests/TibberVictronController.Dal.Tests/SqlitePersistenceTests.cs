using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TibberVictronController.Business.Models;
using TibberVictronController.Dal.Persistence;
using TibberVictronController.Dal.Repositories;

namespace TibberVictronController.Dal.Tests;

public sealed class SqlitePersistenceTests : IDisposable
{
    private static readonly DateTimeOffset SeededAtUtc = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection sqliteConnection = new("Data Source=:memory:");

    public SqlitePersistenceTests()
    {
        sqliteConnection.Open();
    }

    [Fact]
    public async Task PerBatteryMigrationPreservesLegacyValuesAndSeparatesUpserts()
    {
        await using var db = CreateDbContext();
        var initializer = new ControllerDbInitializer(db);
        await initializer.InitializeAsync(SeededAtUtc);
        await db.Database.ExecuteSqlRawAsync("""
INSERT INTO "BatterySavingsDailySummaries" VALUES ('2026-05-03', 'EUR', '1', '0.2', '0', '0', '1', '0.5', '0.3', 0);
""");
        await initializer.InitializeAsync(SeededAtUtc);
        var repository = new EfBatterySavingsRepository(db);
        var query = new BatterySavingsQuery { StartDate = new(2026, 5, 3), EndDate = new(2026, 5, 3), BatteryId = null };
        var legacy = Assert.Single(await repository.GetDailySummariesAsync(query));
        Assert.Equal("victron", legacy.BatteryId);
        Assert.Equal(.3m, legacy.NetSavings);
        await repository.SaveDailySummaryAsync(CreateSavingsSummary(query.StartDate, .2m, .8m));
        await repository.SaveDailySummaryAsync(CreateSavingsSummary(query.StartDate, .1m, .5m) with { BatteryId = "e3dc", MeasuredSeconds = 300 });
        await initializer.InitializeAsync(SeededAtUtc); // Migration must not overwrite newly calculated rows.
        var rows = await repository.GetDailySummariesAsync(query);
        Assert.Equal(2, rows.Count);
        Assert.Equal(1m, BatterySavingsAggregate.FromDailySummaries(rows).NetSavings);
        Assert.Equal(300, rows.Single(r => r.BatteryId == "e3dc").MeasuredSeconds);
        Assert.Single(await repository.GetDailySummariesAsync(query with { BatteryId = "victron" }));
    }

    [Fact]
    public async Task FixedTariffPriceBasisColumnIsAddedToExistingDatabasesAndRoundTrips()
    {
        await using var db = CreateDbContext();
        var initializer = new ControllerDbInitializer(db);
        await initializer.InitializeAsync(SeededAtUtc);
        var repository = new EfBatterySavingsRepository(db);
        var day = new DateOnly(2026, 5, 3);
        await repository.SaveDailySummaryAsync(CreateSavingsSummary(day, .2m, .8m));
        // A database from before the fixed tariff: the column does not exist yet.
        await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "BatterySavingsByBattery" DROP COLUMN "FixedPricePerKwh";""");

        await initializer.InitializeAsync(SeededAtUtc);
        await initializer.InitializeAsync(SeededAtUtc); // Repeated start: nothing to add any more.
        var query = new BatterySavingsQuery { StartDate = day, EndDate = day, BatteryId = null };
        var existing = Assert.Single(await repository.GetDailySummariesAsync(query));
        await repository.SaveDailySummaryAsync(CreateSavingsSummary(day, .1m, .5m) with { BatteryId = "e3dc", FixedPricePerKwh = .3012m });

        Assert.Null(existing.FixedPricePerKwh);
        Assert.Equal(.6m, existing.NetSavings);
        Assert.Equal(.3012m, (await repository.GetDailySummariesAsync(query with { BatteryId = "e3dc" })).Single().FixedPricePerKwh);
    }

    [Fact]
    public async Task InitializeAsyncCreatesDatabaseAndSeedsDefaultSettings()
    {
        await using var dbContext = CreateDbContext();
        var initializer = new ControllerDbInitializer(dbContext);

        await initializer.InitializeAsync(SeededAtUtc);

        var settings = await dbContext.ControllerSettings.ToListAsync();
        Assert.Equal(ControllerSettingDefaults.GetDefinitions().Count, settings.Count);
        Assert.Contains(settings, setting => setting.Key == ControllerSettingDefaults.TibberAccessTokenKey && setting.Value == null);
        Assert.Contains(settings, setting => setting.Key == ControllerSettingDefaults.PvForecastProviderKey && setting.Value == "forecastSolarPublic");
    }

    [Fact]
    public async Task InitializeAsyncAddsMissingDefaultsWithoutOverwritingExistingUserValues()
    {
        await using var dbContext = CreateDbContext();
        var initializer = new ControllerDbInitializer(dbContext);
        await initializer.InitializeAsync(SeededAtUtc);
        var settingsStore = new EfControllerSettingStore(dbContext);
        var userUpdatedAtUtc = SeededAtUtc.AddHours(1);

        await settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.BatteryTotalCapacityKwhKey,
            "15",
            ControllerSettingSensitivity.Normal,
            userUpdatedAtUtc));
        var removedSetting = await dbContext.ControllerSettings.SingleAsync(setting =>
            setting.Key == ControllerSettingDefaults.PvForecastTimeZoneKey);
        dbContext.ControllerSettings.Remove(removedSetting);
        await dbContext.SaveChangesAsync();

        await initializer.InitializeAsync(SeededAtUtc.AddHours(2));

        var preservedSetting = await settingsStore.GetSettingAsync(ControllerSettingDefaults.BatteryTotalCapacityKwhKey);
        var repairedSetting = await settingsStore.GetSettingAsync(ControllerSettingDefaults.PvForecastTimeZoneKey);
        Assert.Equal("15", preservedSetting?.Value);
        Assert.Equal(userUpdatedAtUtc, preservedSetting?.UpdatedAtUtc);
        Assert.Equal("Europe/Berlin", repairedSetting?.Value);
    }

    [Fact]
    public async Task ControllerSettingStoreSavesAndLoadsSensitiveSettings()
    {
        await using var dbContext = CreateDbContext();
        await new ControllerDbInitializer(dbContext).InitializeAsync(SeededAtUtc);
        var settingsStore = new EfControllerSettingStore(dbContext);

        await settingsStore.SaveSettingAsync(new ControllerSetting(
            ControllerSettingDefaults.TibberAccessTokenKey,
            "secret-token",
            ControllerSettingSensitivity.Sensitive,
            SeededAtUtc.AddMinutes(5)));

        var setting = await settingsStore.GetSettingAsync(ControllerSettingDefaults.TibberAccessTokenKey);
        Assert.True(setting?.IsConfigured);
        Assert.Equal(ControllerSettingSensitivity.Sensitive, setting?.Sensitivity);
        Assert.Null(setting?.GetFrontendReadableValue());
    }

    [Fact]
    public async Task DecisionLogRepositoryPersistsDecisionWithStructuredReasonsAndDeletesOldEntries()
    {
        await using var dbContext = CreateDbContext();
        await new ControllerDbInitializer(dbContext).InitializeAsync(SeededAtUtc);
        var repository = new EfDecisionLogRepository(dbContext);
        var oldEntry = CreateDecisionLogEntry(SeededAtUtc.AddDays(-100));
        var recentEntry = CreateDecisionLogEntry(SeededAtUtc.AddHours(1));

        await repository.SaveDecisionAsync(oldEntry);
        await repository.SaveDecisionAsync(recentEntry);
        var deletedCount = await repository.DeleteDecisionsOlderThanAsync(SeededAtUtc.AddDays(-90));

        var recentEntries = await repository.GetRecentDecisionsAsync(10);
        Assert.Equal(1, deletedCount);
        Assert.Single(recentEntries);
        Assert.Equal(recentEntry.Id, recentEntries[0].Id);
        Assert.Equal("TestRule", recentEntries[0].Reasons[0].RuleName);
    }

    [Fact]
    public async Task OperationalEventRepositoryPersistsEvents()
    {
        await using var dbContext = CreateDbContext();
        await new ControllerDbInitializer(dbContext).InitializeAsync(SeededAtUtc);
        var repository = new EfOperationalEventRepository(dbContext);
        var operationalEvent = new OperationalEvent(
            Guid.NewGuid(),
            SeededAtUtc,
            "TibberApi",
            "Error",
            "Tibber API nicht erreichbar.",
            "HTTP 500");

        await repository.SaveEventAsync(operationalEvent);

        var events = await repository.GetRecentEventsAsync(10);
        Assert.Single(events);
        Assert.Equal("TibberApi", events[0].Category);
        Assert.Equal("HTTP 500", events[0].Details);
    }

    [Fact]
    public async Task BatterySavingsRepositoryPersistsDailySummariesAndAggregatesRanges()
    {
        await using var dbContext = CreateDbContext();
        await new ControllerDbInitializer(dbContext).InitializeAsync(SeededAtUtc);
        var repository = new EfBatterySavingsRepository(dbContext);
        var firstDay = CreateSavingsSummary(new DateOnly(2026, 5, 1), gridCost: 0.10m, avoidedCost: 0.40m);
        var secondDay = CreateSavingsSummary(new DateOnly(2026, 5, 2), gridCost: 0.20m, avoidedCost: 0.70m);

        await repository.SaveDailySummaryAsync(firstDay);
        await repository.SaveDailySummaryAsync(secondDay);

        var query = new BatterySavingsQuery
        {
            StartDate = new DateOnly(2026, 5, 1),
            EndDate = new DateOnly(2026, 5, 31),
            Currency = "EUR"
        };
        var summaries = await repository.GetDailySummariesAsync(query);
        var aggregate = await repository.GetAggregateAsync(query);

        Assert.Equal(2, summaries.Count);
        Assert.Equal(0.80m, aggregate.NetSavings);
        Assert.Equal(0.30m, aggregate.GridChargeCost);
        Assert.Equal(1.10m, aggregate.DischargeAvoidedCost);
    }

    [Fact]
    public async Task LiveConsumptionRepositoryPersistsMeasuredEnergyValues()
    {
        await using var dbContext = CreateDbContext();
        await new ControllerDbInitializer(dbContext).InitializeAsync(SeededAtUtc);
        var repository = new EfLiveConsumptionRepository(dbContext);
        var sample = new LiveConsumptionSample(
            houseConsumptionWatts: 1800m,
            measuredAtUtc: SeededAtUtc.AddMinutes(15),
            gridPowerWatts: 1200m,
            batteryPowerWatts: -600m,
            batterySocPercent: 68.5m,
            pvProductionWatts: 0m);

        await repository.SaveSampleAsync(sample);

        var entity = await dbContext.LiveConsumptionSamples.SingleAsync();
        Assert.Equal(1800m, entity.HouseConsumptionWatts);
        Assert.Equal(1200m, entity.GridPowerWatts);
        Assert.Equal(-600m, entity.BatteryPowerWatts);
        Assert.Equal(68.5m, entity.BatterySocPercent);
        Assert.Equal(0m, entity.PvProductionWatts);
    }

    [Fact]
    public async Task LiveConsumptionRepositoryDeletesSamplesOlderThanThreshold()
    {
        await using var dbContext = CreateDbContext();
        await new ControllerDbInitializer(dbContext).InitializeAsync(SeededAtUtc);
        var repository = new EfLiveConsumptionRepository(dbContext);

        await repository.SaveSampleAsync(new LiveConsumptionSample(
            houseConsumptionWatts: 1000m,
            measuredAtUtc: SeededAtUtc.AddDays(-15),
            gridPowerWatts: 1000m,
            batteryPowerWatts: 0m,
            batterySocPercent: 50m,
            pvProductionWatts: 0m));
        await repository.SaveSampleAsync(new LiveConsumptionSample(
            houseConsumptionWatts: 1200m,
            measuredAtUtc: SeededAtUtc.AddDays(-1),
            gridPowerWatts: 1200m,
            batteryPowerWatts: -200m,
            batterySocPercent: 55m,
            pvProductionWatts: 0m));

        var deletedCount = await repository.DeleteSamplesOlderThanAsync(SeededAtUtc.AddDays(-14));

        Assert.Equal(1, deletedCount);
        var remainingSample = await dbContext.LiveConsumptionSamples.SingleAsync();
        Assert.Equal(SeededAtUtc.AddDays(-1), remainingSample.MeasuredAtUtc);
    }

    [Fact]
    public async Task LiveConsumptionRepositoryLoadsSamplesInUtcRange()
    {
        await using var dbContext = CreateDbContext();
        await new ControllerDbInitializer(dbContext).InitializeAsync(SeededAtUtc);
        var repository = new EfLiveConsumptionRepository(dbContext);

        await repository.SaveSampleAsync(new LiveConsumptionSample(
            100m,
            SeededAtUtc.AddMinutes(-10),
            gridPowerWatts: 100m,
            batteryPowerWatts: null,
            batterySocPercent: null,
            pvProductionWatts: null));
        await repository.SaveSampleAsync(new LiveConsumptionSample(
            200m,
            SeededAtUtc,
            gridPowerWatts: 200m,
            batteryPowerWatts: 50m,
            batterySocPercent: 70m,
            pvProductionWatts: 300m));

        var samples = await repository.GetSamplesAsync(
            SeededAtUtc.AddMinutes(-1),
            SeededAtUtc.AddMinutes(1));

        var sample = Assert.Single(samples);
        Assert.Equal(200m, sample.HouseConsumptionWatts);
        Assert.Equal(200m, sample.GridPowerWatts);
        Assert.Equal(50m, sample.BatteryPowerWatts);
        Assert.Equal(70m, sample.BatterySocPercent);
        Assert.Equal(300m, sample.PvProductionWatts);
    }

    [Fact]
    public async Task HomematicClimateRepositoryWorksOnTableAddedToExistingDatabase()
    {
        await using var dbContext = CreateDbContext();
        var initializer = new ControllerDbInitializer(dbContext);
        await initializer.InitializeAsync(SeededAtUtc);
        // Simulate a database created before the Homematic feature existed: the additive script must recreate a compatible table.
        await dbContext.Database.ExecuteSqlRawAsync("DROP TABLE \"HomematicClimateSamples\";");
        await initializer.InitializeAsync(SeededAtUtc);
        var repository = new EfHomematicClimateRepository(dbContext);

        await repository.SaveSamplesAsync(new[]
        {
            CreateHomematicSample(SeededAtUtc.AddDays(-401), 20.1m),
            CreateHomematicSample(SeededAtUtc, 21.4m)
        });
        var deletedCount = await repository.DeleteSamplesOlderThanAsync(SeededAtUtc.AddDays(-400));
        var samples = await repository.GetSamplesAsync(SeededAtUtc.AddDays(-500), SeededAtUtc.AddMinutes(1));

        Assert.Equal(1, deletedCount);
        var sample = Assert.Single(samples);
        Assert.Equal(SeededAtUtc, sample.PolledAtUtc);
        Assert.Equal(SeededAtUtc.AddMinutes(-3), sample.LastChangedAtUtc);
        Assert.Equal("0050226997F35A:1", sample.ChannelAddress);
        Assert.Equal("Heizung Bad", sample.DeviceName);
        Assert.Equal(HomematicClimateSampleKind.RadiatorThermostat, sample.Kind);
        Assert.Equal(21.4m, sample.ActualTemperatureCelsius);
        Assert.Equal(22m, sample.SetPointTemperatureCelsius);
        Assert.Equal(HomematicSetPointMode.Automatic, sample.SetPointMode);
        Assert.Equal(89m, sample.ValveOpeningPercent);
        Assert.Null(sample.RelativeHumidityPercent);
        Assert.False(sample.IsWindowOpen);
        Assert.True(sample.IsReachable);
    }

    [Fact]
    public async Task WeishauptBiblockRepositoryWorksOnTableAddedToExistingDatabase()
    {
        await using var dbContext = CreateDbContext();
        var initializer = new ControllerDbInitializer(dbContext);
        await initializer.InitializeAsync(SeededAtUtc);
        await dbContext.Database.ExecuteSqlRawAsync("DROP TABLE \"WeishauptBiblockTelemetrySamples\";");
        await initializer.InitializeAsync(SeededAtUtc);
        var repository = new EfWeishauptBiblockTelemetryRepository(dbContext);

        await repository.SaveSampleAsync(new WeishauptBiblockTelemetrySample
        {
            MeasuredAtUtc = SeededAtUtc,
            OutdoorTemperatureCelsius = -4.5m,
            OperatingStatusCode = 19,
            HotWaterTemperatureCelsius = 45m
        });

        var sample = await dbContext.WeishauptBiblockTelemetrySamples.SingleAsync();
        Assert.Equal(-4.5m, sample.OutdoorTemperatureCelsius);
        Assert.Equal((ushort)19, sample.OperatingStatusCode);
        Assert.Equal(45m, sample.HotWaterTemperatureCelsius);
    }

    public void Dispose()
    {
        sqliteConnection.Dispose();
    }

    private static HomematicClimateSample CreateHomematicSample(DateTimeOffset polledAtUtc, decimal actualTemperatureCelsius)
    {
        return new HomematicClimateSample
        {
            PolledAtUtc = polledAtUtc,
            LastChangedAtUtc = polledAtUtc.AddMinutes(-3),
            ChannelAddress = "0050226997F35A:1",
            DeviceType = "HmIP-eTRV-3",
            DeviceName = "Heizung Bad",
            ChannelName = "Heizung Bad:1",
            Kind = HomematicClimateSampleKind.RadiatorThermostat,
            ActualTemperatureCelsius = actualTemperatureCelsius,
            SetPointTemperatureCelsius = 22m,
            SetPointMode = HomematicSetPointMode.Automatic,
            ValveOpeningPercent = 89m,
            IsWindowOpen = false,
            IsReachable = true
        };
    }

    private ControllerDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ControllerDbContext>()
            .UseSqlite(sqliteConnection)
            .Options;

        return new ControllerDbContext(options);
    }

    private static DecisionLogEntry CreateDecisionLogEntry(DateTimeOffset decidedAtUtc)
    {
        var instruction = new BatteryDecisionInstruction(BatteryDecisionState.Discharge, chargeSource: null);
        var currentDecision = new CurrentBatteryDecision(instruction, targetPowerWatts: 1200);

        return new DecisionLogEntry(
            Guid.NewGuid(),
            decidedAtUtc,
            decidedAtUtc,
            decidedAtUtc.AddMinutes(15),
            currentDecision,
            stateOfChargePercent: 55m,
            tibberPricePerKwh: 0.30m,
            tibberPriceCurrency: "EUR",
            gridImportWatts: 1200,
            gridExportWatts: null,
            inputSummaryJson: """{"source":"test"}""",
            new[] { new BatteryDecisionReason("TestRule", "Testbegruendung") });
    }

    private static BatterySavingsDailySummary CreateSavingsSummary(
        DateOnly accountingDate,
        decimal gridCost,
        decimal avoidedCost)
    {
        var values = new BatterySavingsDailySummaryValues
        {
            AccountingDate = accountingDate,
            Currency = "EUR",
            GridChargedEnergyKwh = 1m,
            GridChargeCost = gridCost,
            DischargedEnergyKwh = 1m,
            DischargeAvoidedCost = avoidedCost,
            NetSavings = avoidedCost - gridCost,
            UpdatedAtUtc = SeededAtUtc
        };

        return new BatterySavingsDailySummary(values);
    }
}
