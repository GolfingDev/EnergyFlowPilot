namespace TibberVictronController.Business.Models;

/// <summary>
/// Provides the central default catalog for database seeding and future setting repair.
/// </summary>
public static class ControllerSettingDefaults
{
    public const string E3dcRscpEnabledKey = "e3dc.rscp.enabled";
    public const string E3dcRscpHostKey = "e3dc.rscp.host";
    public const string E3dcRscpPortKey = "e3dc.rscp.port";
    public const string E3dcRscpUserKey = "e3dc.rscp.user";
    public const string E3dcRscpPasswordKey = "e3dc.rscp.password";
    public const string E3dcRscpKeyKey = "e3dc.rscp.key";
    public const string JointBatteryEnabledKey = "jointBattery.shadowEnabled";
    public const string JointBatteryExecutionEnabledKey = "jointBattery.executionEnabled";
    public const string JointBatteryRecoveryPendingKey = "jointBattery.recoveryPending";
    // Internal state of a manual joint charge; written only by the joint manual-charge service, never via the settings API.
    public const string JointManualChargePrefix = "jointBattery.manualCharge.";
    public const string JointManualChargeTargetKwhKey = JointManualChargePrefix + "targetKwh";
    public const string JointManualChargeMaximumPowerWattsKey = JointManualChargePrefix + "maximumPowerWatts";
    public const string JointManualChargeExpiresAtUtcKey = JointManualChargePrefix + "expiresAtUtc";
    public const string JointManualChargeBaselineKwhKey = JointManualChargePrefix + "baselineKwh";
    // Normal settings need a non-empty value; this marker means "baseline not captured yet".
    public const string JointManualChargeNoBaseline = "none";
    // Internal state of a circuit test; written only by the circuit test service and the execution loop.
    public const string JointCircuitTestPrefix = "jointBattery.circuitTest.";
    public const string JointCircuitTestEndsAtUtcKey = JointCircuitTestPrefix + "endsAtUtc";
    public const string JointCircuitTestMarkersKey = JointCircuitTestPrefix + "markers";
    public const string JointCircuitTestPauseHeatingKey = JointCircuitTestPrefix + "pauseHeating";
    // Heating circuits the test paused and has not resumed yet, e.g. "1,3"; "none" when nothing is pending.
    public const string JointCircuitTestPausedCircuitsKey = JointCircuitTestPrefix + "pausedCircuits";
    public const string JointCircuitTestNoPausedCircuits = "none";
    // Device switch for the only heat pump write besides the hot water setpoint (default off, checked by the caller).
    public const string WeishauptHeatingPauseEnabledKey = "weishauptHeatingPause.enabled";
    public const string JointBatteryPhase1LimitKey = "jointBattery.phase1MaximumImportWatts";
    public const string JointBatteryPhase2LimitKey = "jointBattery.phase2MaximumImportWatts";
    public const string JointBatteryPhase3LimitKey = "jointBattery.phase3MaximumImportWatts";
    public const string JointBatteryVictronInputLimitKey = "jointBattery.victronMaximumAcInputWatts";
    public const string JointBatteryGridLimitKey = "jointBattery.maximumGridImportWatts";
    public const string E3dcPlanningMaximumSocKey = "jointBattery.e3dc.maximumSocPercent";
    public const string E3dcEfficiencyKey = "jointBattery.e3dc.roundTripEfficiencyPercent";
    // false: request up to the E3/DC system limit and use what the device grants; true: never request more than
    // its reported effective limit (EMS_USED_CHARGE/DISCHARGE_LIMIT, e.g. 97 W at the reserve).
    public const string E3dcRespectReportedLimitsKey = "jointBattery.e3dc.respectReportedLimits";
    // Own upper limits for E3/DC requests in watts; 0 means none. They only lower requests, nothing is written to the device.
    public const string E3dcMaximumChargePowerKey = "jointBattery.e3dc.maximumChargePowerWatts";
    public const string E3dcMaximumDischargePowerKey = "jointBattery.e3dc.maximumDischargePowerWatts";
    public const string EvOcppEnabledKey = "ev.ocpp.enabled";
    public const string EvOcppChargePointIdKey = "ev.ocpp.chargePointId";
    // Normal settings need a non-empty value; this marker means "no wallbox accepted yet".
    public const string EvOcppChargePointNotConfigured = "not-configured";
    public const string BmwCarDataClientIdKey = "bmw.cardata.clientId";
    public const string BmwCarDataVinKey = "bmw.cardata.vin";
    public const string BmwCarDataNotConfigured = "not-configured";
    public const string BmwCarDataAutoVin = "auto";
    // Internal CarData sign-in state; written only by the CarData service, never via the settings API.
    public const string BmwCarDataSessionPrefix = "bmw.cardata.session.";
    public const string BmwCarDataRefreshTokenKey = BmwCarDataSessionPrefix + "refreshToken";
    public const string BmwCarDataGcidKey = BmwCarDataSessionPrefix + "gcid";
    public const string BmwCarDataLastSnapshotKey = BmwCarDataSessionPrefix + "lastSnapshot";
    public const string BmwCarDataContainerIdKey = BmwCarDataSessionPrefix + "containerId";
    // Why BMW ended the sign-in; survives a restart so the car page does not just say "not signed in".
    public const string BmwCarDataSignInProblemKey = BmwCarDataSessionPrefix + "signInProblem";
    public const string BmwCarDataNoSnapshot = "none";
    public const string SiteAddressKey = "site.address";
    public const string SiteAddressNotConfigured = "not-configured";
    public const string EvCarUsableCapacityKwhKey = "ev.car.usableCapacityKwh";
    public const string EvCarConsumptionKey = "ev.car.consumptionKwhPer100Km";
    public const string EvCarMinimumSocKey = "ev.car.minimumSocPercent";
    public const string EvTripMarginKey = "ev.trip.marginPercent";
    public const string EvCarBaseSocKey = "ev.car.baseSocPercent";
    public const string EvCarUseLearnedConsumptionKey = "ev.car.useLearnedConsumption";
    public const string PvForecastLearnedCorrectionEnabledKey = "pvForecast.learnedCorrectionEnabled";
    public const string EvTripWinterSurchargeKey = "ev.trip.winterSurchargePerKelvinPercent";
    public const string EvChargingControlEnabledKey = "ev.charging.controlEnabled";
    public const string EvChargingCheapPercentileKey = "ev.charging.cheapPercentile";
    public const string EvChargingPvGridAllowanceKey = "ev.charging.pvGridAllowanceWatts";
    public const string EvWallboxMaximumPowerKey = "ev.wallbox.maximumPowerWatts";
    public const string EvCalendarEnabledKey = "ev.calendar.enabled";
    public const string EvCalendarMailboxKey = "ev.calendar.mailbox";
    public const string EvCalendarMailboxNotConfigured = "not-configured";
    public const string WeishauptHotWaterEnabledKey = "weishauptHotWater.enabled";
    public const string WeishauptHotWaterCheapPriceKey = "weishauptHotWater.cheapPricePerKwh";
    public const string WeishauptHotWaterPvSurplusKey = "weishauptHotWater.pvSurplusWatts";
    public const string WeishauptHotWaterMinimumAdvantageKey = "weishauptHotWater.minimumPriceAdvantagePerKwh";
    public const string WeishauptHotWaterExtraEnergyKey = "weishauptHotWater.extraEnergyPercent";
    public const string WeishauptHotWaterDemandHourKey = "weishauptHotWater.demandHourLocal";
    public const string WeishauptHotWaterInitialHoldHoursKey = "weishauptHotWater.initialHoldHours";
    public const string WeishauptHotWaterInitialChargeMinutesKey = "weishauptHotWater.initialChargeMinutes";
    public const string BatteryTotalCapacityKwhKey = "battery.totalCapacityKwh";
    public const string BatteryMinimumStateOfChargePercentKey = "battery.minimumStateOfChargePercent";
    public const string BatteryMaximumChargePowerWattsKey = "battery.maximumChargePowerWatts";
    public const string BatteryMaximumDischargePowerWattsKey = "battery.maximumDischargePowerWatts";
    public const string BatteryRoundTripEfficiencyPercentKey = "battery.roundTripEfficiencyPercent";
    public const string BatteryTargetEndStateOfChargePercentKey = "battery.targetEndStateOfChargePercent";
    public const string BatteryPlanningMinimumStateOfChargePercentKey = "battery.planningMinimumStateOfChargePercent";
    public const string BatteryPlanningMaximumStateOfChargePercentKey = "battery.planningMaximumStateOfChargePercent";
    public const string BatteryTemporaryStateOfChargePercentKey = "battery.temporaryStateOfChargePercent";
    public const string BatteryWearCostPerKwhKey = "battery.wearCostPerKwh";
    public const string DecisionMinimumSavingsPerKwhKey = "decision.minimumSavingsPerKwh";
    public const string TelemetryTemporaryGridImportWattsKey = "telemetry.temporaryGridImportWatts";
    public const string TelemetryTemporaryPvProductionWattsKey = "telemetry.temporaryPvProductionWatts";
    public const string TelemetryGridPowerDeadbandWattsKey = "telemetry.gridPowerDeadbandWatts";
    public const string TelemetryLiveSampleRetentionDaysKey = "telemetry.liveSampleRetentionDays";
    public const string TelemetryGridImportSourceKey = "telemetry.sources.gridImportWatts";
    public const string TelemetryPvProductionSourceKey = "telemetry.sources.pvProductionWatts";
    public const string TelemetryBatterySocSourceKey = "telemetry.sources.batterySocPercent";
    public const string ConsumptionForecastAverageDailyConsumptionKwhKey = "consumptionForecast.averageDailyConsumptionKwh";
    public const string ConsumptionForecastTimeZoneKey = "consumptionForecast.timeZone";
    public const string DecisionLogRetentionDaysKey = "decisionLog.retentionDays";
    // Off by default: the cleanup permanently deletes old decision logs; the operator switches it on after a backup.
    public const string DecisionLogCleanupEnabledKey = "decisionLog.cleanupEnabled";
    public const string DecisionWorkerIntervalSecondsKey = "decisionWorker.intervalSeconds";
    public const string DecisionDirectionChangeHoldCyclesKey = "decision.directionChangeHoldCycles";
    public const string DecisionDirectionChangeMinimumPreviousPowerWattsKey = "decision.directionChangeMinimumPreviousPowerWatts";
    public const string DecisionDirectionChangeMaximumNewPowerWattsKey = "decision.directionChangeMaximumNewPowerWatts";
    public const string ManualChargePowerWattsKey = "manualCharge.powerWatts";
    public const string ManualChargeExpiresAtUtcKey = "manualCharge.expiresAtUtc";
    public const string WorkerFailureEmailEnabledKey = "notifications.workerFailureEmail.enabled";
    /// <summary>Push messages when control, measurements, disk space or the backup fail; notifications write nothing to hardware.</summary>
    public const string OperationsAlertsEnabledKey = "operations.alerts.enabled";
    public const string WorkerFailureEmailSmtpHostKey = "notifications.workerFailureEmail.smtpHost";
    public const string WorkerFailureEmailSmtpPortKey = "notifications.workerFailureEmail.smtpPort";
    public const string WorkerFailureEmailSmtpUsernameKey = "notifications.workerFailureEmail.smtpUsername";
    public const string WorkerFailureEmailSmtpPasswordKey = "notifications.workerFailureEmail.smtpPassword";
    public const string WorkerFailureEmailFromAddressKey = "notifications.workerFailureEmail.fromAddress";
    public const string WorkerFailureEmailToAddressKey = "notifications.workerFailureEmail.toAddress";
    public const string WorkerFailureEmailEnableSslKey = "notifications.workerFailureEmail.enableSsl";
    public const string WorkerFailureEmailSubjectPrefixKey = "notifications.workerFailureEmail.subjectPrefix";
    public const string DashboardAutoRefreshIntervalSecondsKey = "dashboard.autoRefreshIntervalSeconds";
    public const string ForecastHorizonHoursKey = "forecast.horizonHours";
    public const string GridFeedInCompensationPricePerKwhKey = "gridFeedIn.compensationPricePerKwh";
    public const string PvForecastProviderKey = "pvForecast.provider";
    public const string PvForecastApiEndpointKey = "pvForecast.apiEndpoint";
    public const string PvForecastApiKeyKey = "pvForecast.apiKey";
    public const string PvForecastLatitudeKey = "pvForecast.latitude";
    public const string PvForecastLongitudeKey = "pvForecast.longitude";
    public const string PvForecastPeakPowerKwpKey = "pvForecast.peakPowerKwp";
    public const string PvForecastDeclinationDegreesKey = "pvForecast.declinationDegrees";
    public const string PvForecastAzimuthDegreesKey = "pvForecast.azimuthDegrees";
    public const string PvForecastTimeZoneKey = "pvForecast.timeZone";
    public const string TibberApiEndpointKey = "tibber.apiEndpoint";
    public const string ElectricityPriceProviderKey = "electricityPrices.provider";
    public const string ElectricitySupplierNameKey = "electricityPrices.supplierName";
    public const string PriceSettingNotConfigured = "not-configured";
    public const string EnergyChartsZoneKey = "energyCharts.biddingZone";
    public const string EnergyChartsSurchargeKey = "energyCharts.grossSurchargePerKwh";
    public const string EnergyChartsVatKey = "energyCharts.vatPercent";
    public const string TariffComparisonOffersKey = "electricityPrices.comparisonOffers";
    public const string ElectricityPriceProviderChangedAtKey = "electricityPrices.providerChangedAtUtc";
    public const string OctopusApiKeyKey = "octopus.apiKey";
    // Octopus Germany documents the sign-in with the customer's e-mail and password (operator 2026-11-07: no API key).
    public const string OctopusEmailKey = "octopus.email";
    public const string OctopusPasswordKey = "octopus.password";
    public const string OctopusAccountNumberKey = "octopus.accountNumber";
    public const string OctopusAccountNumberNotConfigured = "not-configured";
    public const string ElectricityPriceProviderNeverChanged = "never";
    public const string TibberHomeSelectionKey = "tibber.homeSelection";
    public const string TibberAccessTokenKey = "tibber.accessToken";
    // energyforecast.de: exchange price forecast beyond the auction, for now only measured in the shadow (2026-11-06).
    public const string PriceForecastTokenKey = "priceForecast.energyForecast.token";
    // Internal progress of the energy history backfill (UTC day up to which the history is calculated).
    public const string EnergyHistoryPrefix = "energyHistory.";
    public const string EnergyHistoryBackfilledThroughKey = EnergyHistoryPrefix + "backfilledThroughUtc";
    public const string EnergyHistoryNotStarted = "none";
    // Internal progress of the one-time import of logged prices into the published price archive (UTC day).
    public const string PriceArchiveBackfilledThroughKey = EnergyHistoryPrefix + "priceArchiveBackfilledThroughUtc";
    // Contract periods (base fee, feed-in compensation) for the electricity cost page; edited there, JSON list.
    public const string ElectricityTariffPeriodsKey = "electricityTariff.periods";
    // Fixed-price contracts with start and optional end date (JSON list, EUR/kWh gross); edited in the electricity price
    // settings through their own endpoint. Inside a period they replace the dynamic supplier's prices and forbid grid charging.
    public const string FixedTariffPeriodsKey = "electricityTariff.fixedPeriods";
    // Cost split onto heat pump, cars and household rest and the parties paying it; edited on the cost page, JSON object.
    public const string CostSplitConfigKey = "costSplit.config";
    public const string VictronHostKey = "victron.host";
    public const string VictronPortKey = "victron.port";
    public const string VictronPortalIdKey = "victron.portalId";
    public const string VictronKeepAliveSecondsKey = "victron.keepAliveSeconds";
    public const string VictronStaleAfterSecondsKey = "victron.staleAfterSeconds";
    public const string VictronDryRunKey = "victron.dryRun";
    public const string VictronControlModeKey = "victron.controlMode";
    public const string VictronTopicGridPowerKey = "victron.topics.gridPower";
    public const string VictronTopicBatterySocKey = "victron.topics.batterySoc";
    public const string VictronTopicBatteryPowerKey = "victron.topics.batteryPower";
    public const string VictronTopicHouseConsumptionKey = "victron.topics.houseConsumption";
    public const string VictronWriteTopicChargeDischargeSetpointKey = "victron.writeTopics.chargeDischargeSetpoint";
    public const string VictronWriteTopicHub4ModeKey = "victron.writeTopics.hub4Mode";
    public const string VictronExternalEssPhaseCountKey = "victron.externalEss.phaseCount";
    public const string VictronExternalEssSwitchModeViaMqttKey = "victron.externalEss.switchModeViaMqtt";
    public const string VictronExternalEssL1AcPowerSetpointTopicKey = "victron.externalEss.writeTopics.l1AcPowerSetpoint";
    public const string VictronExternalEssL2AcPowerSetpointTopicKey = "victron.externalEss.writeTopics.l2AcPowerSetpoint";
    public const string VictronExternalEssL3AcPowerSetpointTopicKey = "victron.externalEss.writeTopics.l3AcPowerSetpoint";
    public const string VictronWriteTopicDisableChargeKey = "victron.writeTopics.disableCharge";
    public const string VictronWriteTopicDisableFeedInKey = "victron.writeTopics.disableFeedIn";
    public const string VictronBatteryIdleThresholdWattsKey = "victron.batteryIdleThresholdWatts";
    public const string HagerEnergyApiBaseUrlKey = "hagerEnergy.apiBaseUrl";
    public const string HagerEnergyAuthorizationEndpointKey = "hagerEnergy.authorizationEndpoint";
    public const string HagerEnergyTokenEndpointKey = "hagerEnergy.tokenEndpoint";
    public const string HagerEnergyRedirectUriKey = "hagerEnergy.redirectUri";
    public const string HagerEnergyPostLoginRedirectUrlKey = "hagerEnergy.postLoginRedirectUrl";
    public const string HagerEnergyScopeKey = "hagerEnergy.scope";
    public const string HagerEnergyOAuthStateKey = "hagerEnergy.oauthState";
    public const string HagerEnergyApiKeyKey = "hagerEnergy.apiKey";
    public const string HagerEnergyClientIdKey = "hagerEnergy.clientId";
    public const string HagerEnergyClientSecretKey = "hagerEnergy.clientSecret";
    public const string HagerEnergyRefreshTokenKey = "hagerEnergy.refreshToken";
    public const string HagerEnergyAccessTokenKey = "hagerEnergy.accessToken";
    public const string HagerEnergyInstallationIdKey = "hagerEnergy.installationId";
    public const string HagerEnergyGridImportJsonPathKey = "hagerEnergy.jsonPaths.gridImportWatts";
    public const string HagerEnergyPvProductionJsonPathKey = "hagerEnergy.jsonPaths.pvProductionWatts";
    public const string HagerEnergyBatterySocJsonPathKey = "hagerEnergy.jsonPaths.batterySocPercent";
    public const string HagerEnergyPollingIntervalSecondsKey = "hagerEnergy.pollingIntervalSeconds";
    public const string HomematicEnabledKey = "homematic.enabled";
    public const string HomematicBaseUrlKey = "homematic.baseUrl";
    public const string HomematicApiTokenKey = "homematic.apiToken";
    public const string HomematicPollingIntervalSecondsKey = "homematic.pollingIntervalSeconds";
    public const string HomematicSampleRetentionDaysKey = "homematic.sampleRetentionDays";
    public const string WeishauptBiblockModbusEnabledKey = "weishauptBiblockModbus.enabled";
    public const string WeishauptBiblockModbusHostKey = "weishauptBiblockModbus.host";
    public const string WeishauptBiblockModbusPortKey = "weishauptBiblockModbus.port";
    public const string WeishauptBiblockModbusSlaveIdKey = "weishauptBiblockModbus.slaveId";
    public const string WeishauptBiblockModbusPollingIntervalSecondsKey = "weishauptBiblockModbus.pollingIntervalSeconds";
    public const string WeishauptBiblockModbusSampleRetentionDaysKey = "weishauptBiblockModbus.sampleRetentionDays";

    private static readonly ControllerSettingDefinition[] Definitions =
    {
        new(E3dcRscpEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(E3dcRscpHostKey, "127.0.0.1", ControllerSettingSensitivity.Normal),
        new(E3dcRscpPortKey, "5033", ControllerSettingSensitivity.Normal),
        new(E3dcRscpUserKey, null, ControllerSettingSensitivity.Sensitive),
        new(E3dcRscpPasswordKey, null, ControllerSettingSensitivity.Sensitive),
        new(E3dcRscpKeyKey, null, ControllerSettingSensitivity.Sensitive),
        new(JointBatteryEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(JointBatteryExecutionEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(JointBatteryRecoveryPendingKey, "false", ControllerSettingSensitivity.Normal),
        new(JointManualChargeTargetKwhKey, "0", ControllerSettingSensitivity.Normal),
        new(JointManualChargeMaximumPowerWattsKey, "0", ControllerSettingSensitivity.Normal),
        new(JointManualChargeExpiresAtUtcKey, "1970-01-01T00:00:00.0000000+00:00", ControllerSettingSensitivity.Normal),
        new(JointManualChargeBaselineKwhKey, JointManualChargeNoBaseline, ControllerSettingSensitivity.Normal),
        new(JointCircuitTestEndsAtUtcKey, "1970-01-01T00:00:00.0000000+00:00", ControllerSettingSensitivity.Normal),
        new(JointCircuitTestMarkersKey, "[]", ControllerSettingSensitivity.Normal),
        new(JointCircuitTestPauseHeatingKey, "false", ControllerSettingSensitivity.Normal),
        new(JointCircuitTestPausedCircuitsKey, JointCircuitTestNoPausedCircuits, ControllerSettingSensitivity.Normal),
        new(WeishauptHeatingPauseEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(JointBatteryPhase1LimitKey, "0", ControllerSettingSensitivity.Normal),
        new(JointBatteryPhase2LimitKey, "0", ControllerSettingSensitivity.Normal),
        new(JointBatteryPhase3LimitKey, "0", ControllerSettingSensitivity.Normal),
        new(JointBatteryVictronInputLimitKey, "0", ControllerSettingSensitivity.Normal),
        new(JointBatteryGridLimitKey, "0", ControllerSettingSensitivity.Normal),
        new(E3dcPlanningMaximumSocKey, "95", ControllerSettingSensitivity.Normal),
        new(E3dcEfficiencyKey, "90", ControllerSettingSensitivity.Normal),
        new(E3dcRespectReportedLimitsKey, "false", ControllerSettingSensitivity.Normal),
        new(E3dcMaximumChargePowerKey, "0", ControllerSettingSensitivity.Normal),
        new(E3dcMaximumDischargePowerKey, "0", ControllerSettingSensitivity.Normal),
        new(EvOcppEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(EvOcppChargePointIdKey, EvOcppChargePointNotConfigured, ControllerSettingSensitivity.Normal),
        new(BmwCarDataClientIdKey, BmwCarDataNotConfigured, ControllerSettingSensitivity.Normal),
        new(BmwCarDataVinKey, BmwCarDataAutoVin, ControllerSettingSensitivity.Normal),
        new(BmwCarDataRefreshTokenKey, null, ControllerSettingSensitivity.Sensitive),
        new(BmwCarDataGcidKey, null, ControllerSettingSensitivity.Sensitive),
        new(BmwCarDataLastSnapshotKey, BmwCarDataNoSnapshot, ControllerSettingSensitivity.Normal),
        new(BmwCarDataContainerIdKey, BmwCarDataNoSnapshot, ControllerSettingSensitivity.Normal),
        new(BmwCarDataSignInProblemKey, BmwCarDataNoSnapshot, ControllerSettingSensitivity.Normal),
        new(SiteAddressKey, SiteAddressNotConfigured, ControllerSettingSensitivity.Normal),
        // i4 eDrive40/M50 (about 81 kWh usable); eDrive35 has about 67 kWh.
        new(EvCarUsableCapacityKwhKey, "81", ControllerSettingSensitivity.Normal),
        new(EvCarConsumptionKey, "18", ControllerSettingSensitivity.Normal),
        new(EvCarMinimumSocKey, "15", ControllerSettingSensitivity.Normal),
        new(EvTripMarginKey, "5", ControllerSettingSensitivity.Normal),
        new(EvCarBaseSocKey, "50", ControllerSettingSensitivity.Normal),
        new(EvCarUseLearnedConsumptionKey, "true", ControllerSettingSensitivity.Normal),
        new(PvForecastLearnedCorrectionEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(EvTripWinterSurchargeKey, "1.2", ControllerSettingSensitivity.Normal),
        new(EvChargingControlEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(EvChargingCheapPercentileKey, "25", ControllerSettingSensitivity.Normal),
        new(EvChargingPvGridAllowanceKey, "1000", ControllerSettingSensitivity.Normal),
        new(EvWallboxMaximumPowerKey, "11000", ControllerSettingSensitivity.Normal),
        new(EvCalendarEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(EvCalendarMailboxKey, EvCalendarMailboxNotConfigured, ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterCheapPriceKey, "0.20", ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterPvSurplusKey, "2000", ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterMinimumAdvantageKey, "0.03", ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterExtraEnergyKey, "15", ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterDemandHourKey, "18", ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterInitialHoldHoursKey, "6", ControllerSettingSensitivity.Normal),
        new(WeishauptHotWaterInitialChargeMinutesKey, "60", ControllerSettingSensitivity.Normal),
        new(BatteryTotalCapacityKwhKey, "10", ControllerSettingSensitivity.Normal),
        new(BatteryMinimumStateOfChargePercentKey, "10", ControllerSettingSensitivity.Normal),
        new(BatteryMaximumChargePowerWattsKey, "3000", ControllerSettingSensitivity.Normal),
        new(BatteryMaximumDischargePowerWattsKey, "3000", ControllerSettingSensitivity.Normal),
        new(BatteryRoundTripEfficiencyPercentKey, "90", ControllerSettingSensitivity.Normal),
        new(BatteryTargetEndStateOfChargePercentKey, "25", ControllerSettingSensitivity.Normal),
        new(BatteryPlanningMinimumStateOfChargePercentKey, "15", ControllerSettingSensitivity.Normal),
        new(BatteryPlanningMaximumStateOfChargePercentKey, "95", ControllerSettingSensitivity.Normal),
        new(BatteryWearCostPerKwhKey, "0", ControllerSettingSensitivity.Normal),
        new(DecisionMinimumSavingsPerKwhKey, "0.03", ControllerSettingSensitivity.Normal),
        new(BatteryTemporaryStateOfChargePercentKey, "55", ControllerSettingSensitivity.Normal),
        new(TelemetryTemporaryGridImportWattsKey, "0", ControllerSettingSensitivity.Normal),
        new(TelemetryTemporaryPvProductionWattsKey, "0", ControllerSettingSensitivity.Normal),
        new(TelemetryGridPowerDeadbandWattsKey, "30", ControllerSettingSensitivity.Normal),
        new(TelemetryLiveSampleRetentionDaysKey, "14", ControllerSettingSensitivity.Normal),
        new(TelemetryGridImportSourceKey, "victronMqtt", ControllerSettingSensitivity.Normal),
        new(TelemetryPvProductionSourceKey, "victronMqtt", ControllerSettingSensitivity.Normal),
        new(TelemetryBatterySocSourceKey, "victronMqtt", ControllerSettingSensitivity.Normal),
        new(ConsumptionForecastAverageDailyConsumptionKwhKey, "24", ControllerSettingSensitivity.Normal),
        new(ConsumptionForecastTimeZoneKey, "Europe/Berlin", ControllerSettingSensitivity.Normal),
        new(DecisionLogRetentionDaysKey, "90", ControllerSettingSensitivity.Normal),
        new(DecisionLogCleanupEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(DecisionWorkerIntervalSecondsKey, "60", ControllerSettingSensitivity.Normal),
        new(DecisionDirectionChangeHoldCyclesKey, "2", ControllerSettingSensitivity.Normal),
        new(DecisionDirectionChangeMinimumPreviousPowerWattsKey, "1000", ControllerSettingSensitivity.Normal),
        new(DecisionDirectionChangeMaximumNewPowerWattsKey, "500", ControllerSettingSensitivity.Normal),
        new(ManualChargePowerWattsKey, "0", ControllerSettingSensitivity.Normal),
        new(ManualChargeExpiresAtUtcKey, "1970-01-01T00:00:00.0000000+00:00", ControllerSettingSensitivity.Normal),
        new(OperationsAlertsEnabledKey, "true", ControllerSettingSensitivity.Normal),
        new(WorkerFailureEmailEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(WorkerFailureEmailSmtpHostKey, "localhost", ControllerSettingSensitivity.Normal),
        new(WorkerFailureEmailSmtpPortKey, "25", ControllerSettingSensitivity.Normal),
        new(WorkerFailureEmailSmtpUsernameKey, null, ControllerSettingSensitivity.Sensitive),
        new(WorkerFailureEmailSmtpPasswordKey, null, ControllerSettingSensitivity.Sensitive),
        new(WorkerFailureEmailFromAddressKey, "controller@localhost", ControllerSettingSensitivity.Normal),
        new(WorkerFailureEmailToAddressKey, "operator@localhost", ControllerSettingSensitivity.Normal),
        new(WorkerFailureEmailEnableSslKey, "false", ControllerSettingSensitivity.Normal),
        new(WorkerFailureEmailSubjectPrefixKey, "EnergyFlowPilot", ControllerSettingSensitivity.Normal),
        new(DashboardAutoRefreshIntervalSecondsKey, "60", ControllerSettingSensitivity.Normal),
        new(ForecastHorizonHoursKey, "24", ControllerSettingSensitivity.Normal),
        new(GridFeedInCompensationPricePerKwhKey, "0.08", ControllerSettingSensitivity.Normal),
        new(PvForecastProviderKey, "forecastSolarPublic", ControllerSettingSensitivity.Normal),
        new(PvForecastApiEndpointKey, "https://api.forecast.solar/estimate", ControllerSettingSensitivity.Normal),
        new(PvForecastApiKeyKey, null, ControllerSettingSensitivity.Sensitive),
        new(PvForecastLatitudeKey, "52.52", ControllerSettingSensitivity.Normal),
        new(PvForecastLongitudeKey, "13.405", ControllerSettingSensitivity.Normal),
        new(PvForecastPeakPowerKwpKey, "10", ControllerSettingSensitivity.Normal),
        new(PvForecastDeclinationDegreesKey, "35", ControllerSettingSensitivity.Normal),
        new(PvForecastAzimuthDegreesKey, "0", ControllerSettingSensitivity.Normal),
        new(PvForecastTimeZoneKey, "Europe/Berlin", ControllerSettingSensitivity.Normal),
        new(TibberApiEndpointKey, "https://api.tibber.com/v1-beta/gql", ControllerSettingSensitivity.Normal),
        new(ElectricityPriceProviderKey, "tibber", ControllerSettingSensitivity.Normal),
        new(ElectricitySupplierNameKey, PriceSettingNotConfigured, ControllerSettingSensitivity.Normal),
        new(EnergyChartsZoneKey, "DE-LU", ControllerSettingSensitivity.Normal),
        new(EnergyChartsSurchargeKey, PriceSettingNotConfigured, ControllerSettingSensitivity.Normal),
        new(EnergyChartsVatKey, "19", ControllerSettingSensitivity.Normal),
        new(TariffComparisonOffersKey, "[]", ControllerSettingSensitivity.Normal),
        new(ElectricityPriceProviderChangedAtKey, ElectricityPriceProviderNeverChanged, ControllerSettingSensitivity.Normal),
        new(OctopusApiKeyKey, null, ControllerSettingSensitivity.Sensitive),
        new(OctopusEmailKey, null, ControllerSettingSensitivity.Sensitive),
        new(OctopusPasswordKey, null, ControllerSettingSensitivity.Sensitive),
        new(OctopusAccountNumberKey, OctopusAccountNumberNotConfigured, ControllerSettingSensitivity.Normal),
        new(TibberHomeSelectionKey, "first", ControllerSettingSensitivity.Normal),
        new(TibberAccessTokenKey, null, ControllerSettingSensitivity.Sensitive),
        new(PriceForecastTokenKey, null, ControllerSettingSensitivity.Sensitive),
        new(EnergyHistoryBackfilledThroughKey, EnergyHistoryNotStarted, ControllerSettingSensitivity.Normal),
        new(PriceArchiveBackfilledThroughKey, EnergyHistoryNotStarted, ControllerSettingSensitivity.Normal),
        new(ElectricityTariffPeriodsKey, "[]", ControllerSettingSensitivity.Normal),
        new(FixedTariffPeriodsKey, "[]", ControllerSettingSensitivity.Normal),
        new(CostSplitConfigKey, "{}", ControllerSettingSensitivity.Normal),
        new(VictronHostKey, "192.168.x.x", ControllerSettingSensitivity.Normal),
        new(VictronPortKey, "1883", ControllerSettingSensitivity.Normal),
        new(VictronPortalIdKey, "portal-id", ControllerSettingSensitivity.Normal),
        new(VictronKeepAliveSecondsKey, "15", ControllerSettingSensitivity.Normal),
        new(VictronStaleAfterSecondsKey, "30", ControllerSettingSensitivity.Normal),
        new(VictronDryRunKey, "true", ControllerSettingSensitivity.Normal),
        new(VictronControlModeKey, "normalEss", ControllerSettingSensitivity.Normal),
        new(VictronTopicGridPowerKey, "N/{portalId}/grid/30/Ac/Power", ControllerSettingSensitivity.Normal),
        new(VictronTopicBatterySocKey, "N/{portalId}/battery/512/Soc", ControllerSettingSensitivity.Normal),
        new(VictronTopicBatteryPowerKey, "N/{portalId}/battery/512/Dc/0/Power", ControllerSettingSensitivity.Normal),
        new(VictronTopicHouseConsumptionKey, "N/{portalId}/system/0/Ac/Consumption/L1/Power,N/{portalId}/system/0/Ac/Consumption/L2/Power,N/{portalId}/system/0/Ac/Consumption/L3/Power", ControllerSettingSensitivity.Normal),
        new(VictronWriteTopicChargeDischargeSetpointKey, "W/{portalId}/settings/0/Settings/CGwacs/AcPowerSetPoint", ControllerSettingSensitivity.Normal),
        new(VictronWriteTopicHub4ModeKey, "W/{portalId}/settings/0/Settings/CGwacs/Hub4Mode", ControllerSettingSensitivity.Normal),
        new(VictronExternalEssPhaseCountKey, "1", ControllerSettingSensitivity.Normal),
        new(VictronExternalEssSwitchModeViaMqttKey, "false", ControllerSettingSensitivity.Normal),
        new(VictronExternalEssL1AcPowerSetpointTopicKey, "W/{portalId}/vebus/276/Hub4/L1/AcPowerSetpoint", ControllerSettingSensitivity.Normal),
        new(VictronExternalEssL2AcPowerSetpointTopicKey, "W/{portalId}/vebus/276/Hub4/L2/AcPowerSetpoint", ControllerSettingSensitivity.Normal),
        new(VictronExternalEssL3AcPowerSetpointTopicKey, "W/{portalId}/vebus/276/Hub4/L3/AcPowerSetpoint", ControllerSettingSensitivity.Normal),
        new(VictronWriteTopicDisableChargeKey, "W/{portalId}/vebus/276/Hub4/DisableCharge", ControllerSettingSensitivity.Normal),
        new(VictronWriteTopicDisableFeedInKey, "W/{portalId}/vebus/276/Hub4/DisableFeedIn", ControllerSettingSensitivity.Normal),
        new(VictronBatteryIdleThresholdWattsKey, "100", ControllerSettingSensitivity.Normal),
        new(HagerEnergyApiBaseUrlKey, "https://api.hagerenergy.com", ControllerSettingSensitivity.Normal),
        new(HagerEnergyTokenEndpointKey, "https://auth.hagerenergy.com/realms/customer/protocol/openid-connect/token", ControllerSettingSensitivity.Normal),
        new(HagerEnergyClientIdKey, null, ControllerSettingSensitivity.Sensitive),
        new(HagerEnergyClientSecretKey, null, ControllerSettingSensitivity.Sensitive),
        new(HagerEnergyInstallationIdKey, null, ControllerSettingSensitivity.Sensitive),
        new(HagerEnergyGridImportJsonPathKey, "auto", ControllerSettingSensitivity.Normal),
        new(HagerEnergyPvProductionJsonPathKey, "auto", ControllerSettingSensitivity.Normal),
        new(HagerEnergyBatterySocJsonPathKey, "auto", ControllerSettingSensitivity.Normal),
        new(HagerEnergyPollingIntervalSecondsKey, "60", ControllerSettingSensitivity.Normal),
        new(HomematicEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(HomematicBaseUrlKey, "http://homematic-raspi", ControllerSettingSensitivity.Normal),
        new(HomematicApiTokenKey, null, ControllerSettingSensitivity.Sensitive),
        new(HomematicPollingIntervalSecondsKey, "300", ControllerSettingSensitivity.Normal),
        new(HomematicSampleRetentionDaysKey, "400", ControllerSettingSensitivity.Normal),
        new(WeishauptBiblockModbusEnabledKey, "false", ControllerSettingSensitivity.Normal),
        new(WeishauptBiblockModbusHostKey, "192.168.69.39", ControllerSettingSensitivity.Normal),
        new(WeishauptBiblockModbusPortKey, "502", ControllerSettingSensitivity.Normal),
        new(WeishauptBiblockModbusSlaveIdKey, "1", ControllerSettingSensitivity.Normal),
        new(WeishauptBiblockModbusPollingIntervalSecondsKey, "300", ControllerSettingSensitivity.Normal),
        new(WeishauptBiblockModbusSampleRetentionDaysKey, "400", ControllerSettingSensitivity.Normal)
    };

    /// <summary>
    /// Gets all known setting definitions that must exist in the database.
    /// </summary>
    public static IReadOnlyList<ControllerSettingDefinition> GetDefinitions()
    {
        return Definitions;
    }

    /// <summary>
    /// Creates the default settings used when the database is created or repaired.
    /// </summary>
    public static IReadOnlyList<ControllerSetting> CreateDefaultSettings(DateTimeOffset updatedAtUtc)
    {
        if (updatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("Der Aktualisierungszeitpunkt fuer Default-Einstellungen muss in UTC angegeben sein.", nameof(updatedAtUtc));
        }

        return Definitions
            .Select(definition => definition.CreateSetting(updatedAtUtc))
            .ToArray();
    }
}
