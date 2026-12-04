using TibberVictronController.Dal.WebPush;
using TibberVictronController.Api.Operations;
using TibberVictronController.Api.Push;
using TibberVictronController.Api.Prices;
using TibberVictronController.Api.Energy;
using TibberVictronController.Business.Energy;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using TibberVictronController.Api.JointBattery;
using TibberVictronController.Dal.E3dc;
using TibberVictronController.Dal.Ocpp;
using TibberVictronController.Dal.BmwCarData;
using TibberVictronController.Dal.Routing;
using TibberVictronController.Dal.Calendar;
using TibberVictronController.Business.EvCharging;
using TibberVictronController.Api.EvCharging;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;
using TibberVictronController.Business.Dashboard;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Homematic;
using TibberVictronController.Business.Services;
using TibberVictronController.Api.Dashboard;
using TibberVictronController.Api.Decision;
using TibberVictronController.Dal.Battery;
using TibberVictronController.Dal.Consumption;
using TibberVictronController.Dal.HagerEnergy;
using TibberVictronController.Dal.Homematic;
using TibberVictronController.Dal.Mqtt;
using TibberVictronController.Dal.Persistence;
using TibberVictronController.Dal.Repositories;
using TibberVictronController.Dal.Tibber;
using TibberVictronController.Dal.Octopus;
using TibberVictronController.Dal.Prices;
using TibberVictronController.Dal.Victron;
using TibberVictronController.Dal.Weather;
using TibberVictronController.Dal.Weishaupt;

namespace TibberVictronController.Api.Configuration;

/// <summary>
/// Registers controller services and keeps Program.cs focused on the application pipeline.
/// </summary>
public static class ControllerServiceCollectionExtensions
{
    private const string ControllerDatabaseConnectionName = "ControllerDatabase";

    /// <summary>
    /// Registers SQLite persistence, repositories and application services used by the API.
    /// </summary>
    public static IServiceCollection AddControllerApplication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ControllerDatabaseConnectionName);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Die SQLite-Connection-String-Einstellung 'ControllerDatabase' fehlt.");
        }

        services.AddSingleton<IUtcClock, SystemUtcClock>();
        services.AddSignalR();
        services.AddDbContext<ControllerDbContext>(options => options.UseSqlite(connectionString));
        services.AddScoped<ControllerDbInitializer>();
        var dataProtection = services.AddDataProtection().SetApplicationName("EnergyFlowPilot");
        // Keep the key ring beside the database: both must be backed up together, and the service HOME
        // (default key location) is not part of the data directory.
        if (GetDataProtectionKeyDirectory(connectionString) is { } keyDirectory)
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
        services.AddScoped<EfControllerSettingStore>();
        services.AddScoped<ScopedSettingReadCache>();
        // The read cache is off unless a scope turns it on (the joint execution tick does).
        services.AddScoped<IControllerSettingStore>(provider => new CachingControllerSettingStore(new ProtectedRscpSettingStore(
            provider.GetRequiredService<EfControllerSettingStore>(), provider.GetRequiredService<IDataProtectionProvider>(),
            provider.GetService<ILogger<ProtectedRscpSettingStore>>()), provider.GetRequiredService<ScopedSettingReadCache>()));
        services.AddSingleton<E3dcRscpSession>();
        services.AddScoped<IE3dcTelemetrySource, E3dcRscpTelemetrySource>();
        services.AddScoped<IE3dcPowerControl, E3dcRscpPowerControl>();
        services.AddScoped<IJointBatteryHardware, JointBatteryHardware>();
        services.AddScoped<JointBatteryExecutionCoordinator>();
        services.AddSingleton<JointBatteryExecutionState>();
        services.AddScoped<JointBatteryRecoveryOverride>();
        services.AddScoped<JointManualChargeService>();
        services.AddScoped<JointCircuitTestService>();
        services.AddSingleton<SystemdJointBatteryWatchdog>();
        services.AddSingleton<IJointBatteryWatchdog>(sp => sp.GetRequiredService<SystemdJointBatteryWatchdog>());
        services.AddHostedService<JointBatteryExecutionBackgroundService>();
        services.AddScoped<JointBatteryPlanCalculation>();
        services.AddSingleton<JointBatteryPriceHistory>();
        services.AddSingleton<JointBatteryRuntimeState>();
        services.AddSingleton<JointBatteryInputCache>();
        services.AddSingleton<JointConsumptionProfileCache>();
        services.AddHostedService<JointBatteryPlanningBackgroundService>();
        services.AddScoped<DatabaseVictronMqttSettingsProvider>();
        services.AddScoped<DatabaseHagerEnergySettingsProvider>();
        services.AddScoped<DatabaseHomematicSettingsProvider>();
        services.AddScoped<DatabaseWeishauptBiblockModbusSettingsProvider>();
        services.AddScoped<DatabaseWeishauptHotWaterSettingsProvider>();
        services.AddScoped<IWeishauptHotWaterControl, WeishauptHotWaterModbusControl>();
        services.AddScoped<IWeishauptHeatingPauseControl, WeishauptHeatingPauseModbusControl>();
        services.AddHostedService<JointCircuitTestHeatingPauseBackgroundService>();
        services.AddScoped<IWeishauptHotWaterStateStore, EfWeishauptHotWaterStateStore>();
        services.AddScoped<WeishauptHotWaterControlService>();
        services.AddScoped<WeishauptHotWaterReportService>();
        services.AddScoped<WeishauptEnergyHistoryService>();
        services.AddScoped<TelemetrySourceSelector>();
        services.AddSingleton<VictronMqttRuntimeStatus>();
        services.AddSingleton<DecisionWorkerRuntimeStatus>();
        services.AddSingleton<DecisionCalculationTrigger>();
        services.AddSingleton<SignificantTelemetryChangeDetector>();
        services.AddSingleton<VictronSetpointRefreshState>();
        services.AddSingleton<SupplementaryGridChargeGuard>();
        services.AddScoped<ISupplementaryGridChargeSafety, SupplementaryGridChargeSafety>();
        services.AddScoped<EfDecisionLogRepository>();
        services.AddScoped<IDecisionLogRepository>(provider => provider.GetRequiredService<EfDecisionLogRepository>());
        services.AddHostedService<DecisionLogRetentionBackgroundService>();
        services.AddScoped<EfPublishedPriceArchive>();
        services.AddScoped<IPublishedPriceArchive>(provider => provider.GetRequiredService<EfPublishedPriceArchive>());
        services.AddHostedService<PublishedPriceArchiveBackgroundService>();
        services.AddScoped<IBatterySavingsRepository, EfBatterySavingsRepository>();
        services.AddScoped<IBatterySavingsAccountingService, BatterySavingsAccountingService>();
        services.AddScoped<IOperationalEventRepository, EfOperationalEventRepository>();
        services.AddScoped<IEvChargingSessionRepository, EfEvChargingSessionRepository>();
        services.AddSingleton<EvChargerStatusStore>();
        services.AddSingleton<IEvChargerStatusSource>(provider => provider.GetRequiredService<EvChargerStatusStore>());
        services.AddSingleton<IEvChargerControl>(provider => provider.GetRequiredService<EvChargerStatusStore>());
        services.AddHttpClient<CarDataAuthClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<CarDataApiClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<CarStatusStore>();
        // Planning sees BMW's last report plus what the wallbox charged since; the raw store stays for CarData itself.
        services.AddSingleton<EstimatingCarStatusSource>();
        services.AddSingleton<ICarStatusSource>(provider => provider.GetRequiredService<EstimatingCarStatusSource>());
        services.AddSingleton<CarDataService>();
        services.AddScoped<IEvTripRepository, EfEvTripRepository>();
        services.AddScoped<IPvForecastSnapshotRepository, EfPvForecastSnapshotRepository>();
        services.AddScoped<ICarSampleRepository, EfCarSampleRepository>();
        services.AddScoped<IPriceForecastSnapshotRepository, EfPriceForecastSnapshotRepository>();
        services.AddHttpClient<IPriceForecastSource, EnergyForecastClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<PriceForecastShadowState>();
        services.AddHostedService<PriceForecastShadowService>();
        services.AddScoped<PriceTimelineService>();
        services.AddScoped<IEnergyMeasurementReader, EfEnergyMeasurementReader>();
        services.AddScoped<IEnergyQuarterHourRepository, EfEnergyQuarterHourRepository>();
        services.AddScoped(provider => new EnergyHistoryService(new EnergyHistoryDependencies(
            provider.GetRequiredService<IEnergyMeasurementReader>(), provider.GetRequiredService<IEnergyQuarterHourRepository>(),
            provider.GetRequiredService<IUtcClock>(), provider.GetRequiredService<IPublishedPriceArchive>())));
        services.AddHostedService<EnergyHistoryBackgroundService>();
        services.AddScoped(provider => new EnergyCostReportService(new EnergyCostReportDependencies(
            provider.GetRequiredService<IEnergyQuarterHourRepository>(), provider.GetRequiredService<IControllerSettingStore>(),
            provider.GetRequiredService<IUtcClock>())));
        services.AddScoped<IHeatPumpEnergyHourRepository, EfHeatPumpEnergyHourRepository>();
        services.AddScoped(provider => new HeatPumpEnergyHistoryService(new HeatPumpEnergyHistoryDependencies(
            provider.GetRequiredService<IWeishauptBiblockTelemetryRepository>(), provider.GetRequiredService<IHeatPumpEnergyHourRepository>(),
            provider.GetRequiredService<IUtcClock>())));
        services.AddScoped(provider => new EnergyCostSplitService(new EnergyCostSplitDependencies(
            provider.GetRequiredService<IEnergyQuarterHourRepository>(), provider.GetRequiredService<IHeatPumpEnergyHourRepository>(),
            provider.GetRequiredService<IEvChargingSessionRepository>(), provider.GetRequiredService<IControllerSettingStore>(),
            provider.GetRequiredService<IUtcClock>(), provider.GetRequiredService<EnergyCostReportService>())));
        // Fixed tariffs (settings "Stromtarif & Prognosen > Festtarif") and the background revaluation of stored savings days.
        services.AddScoped(provider => new TibberVictronController.Business.Prices.FixedTariffService(new TibberVictronController.Business.Prices.FixedTariffDependencies(
            provider.GetRequiredService<IControllerSettingStore>(), provider.GetRequiredService<IUtcClock>(),
            provider.GetRequiredService<IEnergyQuarterHourRepository>(), provider.GetRequiredService<IBatterySavingsRepository>())));
        services.AddScoped(provider => new TibberVictronController.Business.Prices.FixedTariffRevaluationService(new TibberVictronController.Business.Prices.FixedTariffRevaluationDependencies(
            provider.GetRequiredService<IBatterySavingsRepository>(), provider.GetRequiredService<IBatterySavingsAccountingService>(),
            provider.GetRequiredService<IPublishedPriceArchive>(), provider.GetRequiredService<IControllerSettingStore>(),
            provider.GetRequiredService<IUtcClock>())));
        services.AddSingleton<TibberVictronController.Api.Prices.FixedTariffRevaluationTrigger>();
        services.AddSingleton<TibberVictronController.Api.Prices.FixedTariffRevaluationState>();
        services.AddHostedService<TibberVictronController.Api.Prices.FixedTariffRevaluationBackgroundService>();
        // Read-only partner API for FinancePilot; off without PartnerApi__Key and PartnerApi__ListenUrl in the environment.
        services.AddSingleton(new TibberVictronController.Api.Partner.PartnerApiOptions(configuration["PartnerApi:ListenUrl"], configuration["PartnerApi:Key"]));
        services.AddHostedService<TibberVictronController.Api.Partner.PartnerApiHostedService>();
        services.AddSingleton<IVehicleChargingHistorySource>(provider => provider.GetRequiredService<CarDataService>());
        services.AddScoped(provider => new EvChargingHistoryImportService(new EvChargingHistoryImportDependencies(
            provider.GetRequiredService<IVehicleChargingHistorySource>(), provider.GetRequiredService<IEnergyQuarterHourRepository>(),
            provider.GetRequiredService<IControllerSettingStore>(), provider.GetRequiredService<IUtcClock>())));
        services.AddSingleton<PvForecastLearning>();
        services.AddHttpClient<IRoutePlanner, OsmRoutePlanner>(client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient<IPlaceSearch, PhotonPlaceSearch>(client => client.Timeout = TimeSpan.FromSeconds(8));
        services.AddScoped(provider => new EvTripPlanningDependencies(
            provider.GetRequiredService<IEvTripRepository>(),
            provider.GetRequiredService<IRoutePlanner>(),
            provider.GetRequiredService<IControllerSettingStore>(),
            provider.GetRequiredService<ICarStatusSource>(),
            provider.GetRequiredService<IUtcClock>(),
            provider.GetService<ITemperatureProvider>(),
            provider.GetService<ICarSampleRepository>()));
        services.AddScoped<EvTripPlanningService>();
        services.AddHttpClient<GraphCalendarClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<ICalendarSource, GraphCalendarSource>();
        services.AddScoped(provider => new CalendarTripSyncDependencies(
            provider.GetRequiredService<ICalendarSource>(),
            provider.GetRequiredService<IRoutePlanner>(),
            provider.GetRequiredService<IEvTripRepository>(),
            provider.GetRequiredService<IControllerSettingStore>(),
            provider.GetRequiredService<IUtcClock>(),
            provider.GetRequiredService<IUserCalendarRepository>()));
        services.AddScoped<CalendarTripSyncService>();
        services.AddScoped<IUserCalendarRepository, EfUserCalendarRepository>();
        services.AddScoped<EvChargePlanService>();
        services.AddSingleton<EvCheapPriceThresholdCache>();
        services.AddScoped<EvBaseChargeChoiceService>();
        services.AddScoped<IWebPushRepository, EfWebPushRepository>();
        services.AddHttpClient<WebPushClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<WebPushService>();
        services.AddSingleton<BaseChoiceAnswerToken>();
        services.AddSingleton(OperationsAlertPaths.FromConnectionString(connectionString));
        services.AddSingleton<OperationsSnapshotReader>();
        services.AddScoped<IOperationsAlertSender, WebPushOperationsAlertSender>();
        services.AddHostedService<OperationsAlertBackgroundService>();
        services.AddSingleton<EvChargingControlState>();
        services.AddSingleton<EvChargeLoadForecast>();
        services.AddScoped<TibberVictronController.Api.Automations.AutomationStatusService>();
        services.AddHostedService<EvChargingControlService>();
        services.AddScoped<CalendarSyncRunner>();
        services.AddSingleton<CalendarSyncState>();
        services.AddHostedService<CalendarSyncBackgroundService>();
        services.AddHostedService(provider => provider.GetRequiredService<CarDataService>());
        services.AddScoped<ILiveConsumptionRepository, EfLiveConsumptionRepository>();
        services.AddScoped<IHomematicClimateRepository, EfHomematicClimateRepository>();
        services.AddScoped<IWeishauptBiblockTelemetryRepository, EfWeishauptBiblockTelemetryRepository>();
        services.AddScoped<IHomematicClimateHistoryService, HomematicClimateHistoryService>();
        services.AddScoped<IWorkerFailureNotifier, WorkerFailureEmailNotifier>();
        services.AddSingleton<IDashboardLiveUpdatePublisher, SignalRDashboardLiveUpdatePublisher>();
        services.AddSingleton<DashboardChangeWatcher>();
        services.AddHostedService<DashboardChangeWatcherBackgroundService>();
        services.AddScoped<IVictronSetpointPublisher, MqttVictronSetpointPublisher>();
        services.AddSingleton<VictronMqttClientService>();
        services.AddSingleton<IVictronMqttControlClient>(serviceProvider => serviceProvider.GetRequiredService<VictronMqttClientService>());
        services.AddSingleton<MqttTelemetrySnapshotStore>();
        services.AddScoped<IControllerSettingsService, ControllerSettingsService>();
        services.AddScoped<IBatteryConfigurationProvider, DatabaseBatteryConfigurationProvider>();
        services.AddScoped<ConfiguredBatteryStateProvider>();
        services.AddScoped<ConfiguredCurrentSiteTelemetryProvider>();
        services.AddScoped<MqttBatteryStateProvider>();
        services.AddScoped<MqttCurrentSiteTelemetryProvider>();
        services.AddScoped<ResilientBatteryStateProvider>();
        services.AddScoped<ResilientCurrentSiteTelemetryProvider>();
        services.AddSingleton<HagerEnergyTokenCache>();
        services.AddSingleton<HagerEnergyTelemetrySnapshotStore>();
        services.AddHttpClient<HagerEnergyApiClient>();
        services.AddHttpClient<IHomematicClimateSource, HomematicXmlApiClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<IWeishauptBiblockTelemetrySource, WeishauptBiblockModbusClient>();
        services.AddScoped<HagerEnergyBatteryStateProvider>();
        services.AddScoped<HagerEnergyCurrentSiteTelemetryProvider>();
        services.AddScoped<IBatteryStateProvider, SelectedBatteryStateProvider>();
        services.AddScoped<ICurrentSiteTelemetryProvider, SelectedCurrentSiteTelemetryProvider>();
        services.AddSingleton<OpenMeteoTemperatureCache>();
        services.AddHttpClient<ITemperatureProvider, OpenMeteoTemperatureProvider>();
        services.AddSingleton<ConsumptionForecastModelCache>();
        services.AddScoped<IHistoricalConsumptionProvider, AverageDailyConsumptionForecastProvider>();
        services.AddSingleton<PriceDriverCache>();
        services.AddHttpClient<IPriceDriverProvider, PriceDriverProvider>();
        services.AddScoped<BatteryForecastService>();
        services.AddScoped<IBatteryForecastService, JointAwareBatteryForecastService>();
        services.AddScoped(serviceProvider => new CurrentBatteryDecisionServiceDependencies
        {
            GridChargeGuard = serviceProvider.GetRequiredService<SupplementaryGridChargeGuard>(),
            UtcClock = serviceProvider.GetRequiredService<IUtcClock>(),
            BatteryStateProvider = serviceProvider.GetRequiredService<IBatteryStateProvider>(),
            BatteryConfigurationProvider = serviceProvider.GetRequiredService<IBatteryConfigurationProvider>(),
            CurrentSiteTelemetryProvider = serviceProvider.GetRequiredService<ICurrentSiteTelemetryProvider>(),
            TibberPriceForecastProvider = serviceProvider.GetRequiredService<IElectricityPriceForecastProvider>(),
            BatteryForecastService = serviceProvider.GetRequiredService<IBatteryForecastService>(),
            ControllerSettingStore = serviceProvider.GetRequiredService<IControllerSettingStore>(),
            DecisionLogRepository = serviceProvider.GetRequiredService<IDecisionLogRepository>()
        });
        services.AddScoped<CurrentBatteryDecisionService>();
        services.AddScoped<ICurrentBatteryDecisionService, JointAwareBatteryDecisionService>();
        services.AddScoped(serviceProvider => new DashboardSummaryServiceDependencies
        {
            UtcClock = serviceProvider.GetRequiredService<IUtcClock>(),
            DecisionLogRepository = serviceProvider.GetRequiredService<IDecisionLogRepository>(),
            LiveConsumptionRepository = serviceProvider.GetRequiredService<ILiveConsumptionRepository>(),
            BatteryForecastService = serviceProvider.GetRequiredService<IBatteryForecastService>(),
            BatteryConfigurationProvider = serviceProvider.GetRequiredService<IBatteryConfigurationProvider>(),
            TibberPriceForecastProvider = serviceProvider.GetRequiredService<IElectricityPriceForecastProvider>(),
            ControllerSettingStore = serviceProvider.GetRequiredService<IControllerSettingStore>()
        });
        services.AddScoped<DashboardSummaryService>();
        services.AddScoped<IDashboardSummaryService, JointAwareDashboardSummaryService>();
        services.AddSingleton<TibberPriceForecastCache>();
        services.AddHttpClient(nameof(TibberPriceForecastProvider));
        services.AddScoped<TibberPriceForecastProvider>(serviceProvider =>
        {
            var httpClientFactory = serviceProvider.GetRequiredService<IHttpClientFactory>();

            return new TibberPriceForecastProvider(
                httpClientFactory.CreateClient(nameof(TibberPriceForecastProvider)),
                serviceProvider.GetRequiredService<IControllerSettingStore>(),
                serviceProvider.GetRequiredService<TibberPriceForecastCache>());
        });
        services.AddSingleton<OctopusPriceCache>();
        services.AddSingleton<EnergyChartsPriceCache>();
        services.AddScoped<DynamicTariffComparisonService>();
        services.AddHttpClient<EnergyChartsPriceForecastProvider>(client => {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("EnergyFlowPilot");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        services.AddScoped<IEnergyMarketPriceProvider>(sp => sp.GetRequiredService<EnergyChartsPriceForecastProvider>());
        services.AddHttpClient<OctopusPriceForecastProvider>(client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<IElectricityPriceForecastProvider, SelectedElectricityPriceForecastProvider>();
        services.AddSingleton<ForecastSolarPvForecastCache>();
        services.AddHttpClient<ForecastSolarPvForecastProvider>();
        services.AddScoped<IWeatherForecastProvider, CachedWeatherForecastProvider>();
        services.AddHostedService<DecisionExecutionBackgroundService>();
        services.AddHostedService<BatterySavingsAccountingBackgroundService>();
        services.AddHostedService<HagerEnergyPollingBackgroundService>();
        services.AddHostedService<HomematicPollingBackgroundService>();
        services.AddHostedService<WeishauptBiblockModbusPollingBackgroundService>();
        services.AddHostedService<WeishauptHotWaterBackgroundService>();
        services.AddHostedService<VictronSetpointRefreshBackgroundService>();
        services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<VictronMqttClientService>());

        return services;
    }

    private static string? GetDataProtectionKeyDirectory(string connectionString)
    {
        var dataSource = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource;
        // In-memory databases (tests) have no durable location; the framework default is sufficient there.
        if (string.IsNullOrWhiteSpace(dataSource) || dataSource == ":memory:" ||
            dataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase))
            return null;
        var databaseDirectory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
        return string.IsNullOrEmpty(databaseDirectory) ? null : Path.Combine(databaseDirectory, "data-protection-keys");
    }
}
