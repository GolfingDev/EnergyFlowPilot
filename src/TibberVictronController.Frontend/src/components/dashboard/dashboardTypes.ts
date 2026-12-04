export interface ControllerStatusResponseDto {
  electricityPriceProvider?: string;
  /** "Name · price · validity" while a fixed tariff applies; null otherwise. */
  activeFixedTariff?: string | null;
  status: string;
  knownSettingsCount: number;
  persistedSettingsCount: number;
  configuredSensitiveSettingsCount: number;
  generatedAtUtc: string;
  victronMqttStatus: string | null;
  victronMqttLastError: string | null;
  victronMqttLastSuccessfulMessageAtUtc: string | null;
  decisionWorkerLastCompletedCycleStartedAtUtc?: string | null;
  victronMqttMissingSettings?: string[];
}

export interface CurrentBatteryDecisionReasonDto {
  ruleId: string;
  message: string;
}

export interface DecisionLogEntryResponseDto {
  id: string;
  decisionState: string;
  chargeSource: string | null;
  targetPowerWatts: number;
  decidedAtUtc: string;
  validFromUtc: string;
  validToUtc: string;
  stateOfChargePercent: number | null;
  tibberPricePerKwh: number | null;
  tibberPriceCurrency: string | null;
  gridImportWatts: number | null;
  gridExportWatts: number | null;
  batteryPowerWatts: number | null;
  reasons: CurrentBatteryDecisionReasonDto[];
  /** Measured inputs and configured thresholds at decision time; missing on older entries. */
  inputs?: {
    electricityPriceProvider: string | null;
    gridImportWatts: number | null;
    pvProductionWatts: number | null;
    batteryPowerWatts: number | null;
    minimumSavingsPerKwh: number | null;
    wearCostPerKwh: number | null;
    minimumStateOfChargePercent: number | null;
    planningMinimumStateOfChargePercent: number | null;
    planningMaximumStateOfChargePercent: number | null;
    maximumChargePowerWatts: number | null;
    maximumDischargePowerWatts: number | null;
    roundTripEfficiencyPercent: number | null;
  } | null;
}

export interface CurrentBatteryDecisionResponseDto {
  decisionState: string;
  chargeSource: string | null;
  targetPowerWatts: number;
  decidedAtUtc: string;
  validFromUtc: string;
  validToUtc: string;
  stateOfChargePercent: number;
  currentGridImportWatts: number;
  currentPvProductionWatts: number;
  tibberPricePerKwh: number | null;
  tibberPriceCurrency: string | null;
  reasons: CurrentBatteryDecisionReasonDto[];
}

export interface DashboardTelemetryUpdateDto {
  currentGridImportWatts: number;
  currentHouseConsumptionWatts: number | null;
  currentBatteryPowerWatts: number | null;
  stateOfChargePercent: number | null;
  measuredAtUtc: string;
}

export interface BatteryForecastReasonDto {
  ruleName: string;
  message: string;
}

export interface BatteryForecastEntryDto {
  isPriceEstimated: boolean;
  startsAtUtc: string;
  endsAtUtc: string;
  tibberPricePerKwh: number;
  tibberPriceCurrency: string;
  expectedPvYieldKwh: number;
  expectedConsumptionKwh: number;
  stateOfChargeBeforePercent: number;
  stateOfChargeAfterPercent: number;
  decisionState: string;
  chargeSource: string | null;
  targetPowerWatts: number;
  reasons: BatteryForecastReasonDto[];
}

export interface BatteryForecastResponseDto {
  initialStateOfChargePercent: number;
  batteryTotalCapacityKwh: number;
  entries: BatteryForecastEntryDto[];
}

export interface BatterySavingsMetricsDto {
  gridChargedEnergyKwh: number;
  gridChargeCost: number;
  pvChargedEnergyKwh: number;
  pvOpportunityCost: number;
  dischargedEnergyKwh: number;
  dischargeAvoidedCost: number;
  netSavings: number;
  averageGridChargePricePerKwh: number | null;
  averagePvOpportunityPricePerKwh: number | null;
  averageDischargePricePerKwh: number | null;
}

export interface BatterySavingsBatteryDto {
  batteryId: string;
  label: string;
  aggregate: BatterySavingsMetricsDto | null;
  firstRecordedDate: string | null;
  lastRecordedDate: string | null;
  measuredHours: number;
}

export interface BatterySavingsResponseDto {
  scope?: string;
  batteries?: BatterySavingsBatteryDto[];
  coverageNote?: string;
  period: string;
  startDate: string;
  endDate: string;
  currency: string;
  aggregate: BatterySavingsMetricsDto;
  dailySummaries?: (BatterySavingsMetricsDto & { batteryId: string; accountingDate: string })[];
}

export interface ManualChargeStatusResponseDto {
  isActive: boolean;
  powerWatts: number;
  powerKw: number;
  expiresAtUtc: string | null;
  remainingSeconds: number;
  /** Why a manual grid charge cannot be started now (fixed tariff); null when it can. */
  blockedReason?: string | null;
}

export interface ControllerSettingResponseDto {
  key: string;
  value: string | null;
  isSensitive: boolean;
  isConfigured: boolean;
  updatedAtUtc: string;
}

export interface ControllerSettingsResponseDto {
  settings: ControllerSettingResponseDto[];
}

export interface DashboardLoadError {
  source: string;
  message: string;
  details: string;
  /** Setting keys that would fix the error; the error panel offers to enter them. */
  missingSettings?: string[];
}

export interface ApiErrorDto {
  missingSettings?: string[];
  message?: string;
  Message?: string;
  exceptionMessage?: string;
  ExceptionMessage?: string;
  exceptionType?: string;
  ExceptionType?: string;
  traceId?: string;
  TraceId?: string;
}

export interface E3dcTelemetryResponseDto {
  gridImportWatts: number | null;
  pvProductionWatts: number | null;
  batterySocPercent: number | null;
  batteryPowerWatts: number | null;
  measuredAtUtc: string | null;
  lastSuccessfulPollAtUtc: string | null;
}

export type SavingsPeriod = 'day' | 'yesterday' | 'week' | 'month' | 'year';

export interface SavingsPeriodOption {
  label: string;
  value: SavingsPeriod;
}
export interface JointManualChargeDto {
  isActive: boolean;
  targetKwh: number;
  chargedKwh: number;
  maximumPowerWatts: number;
  expiresAtUtc: string | null;
  lastResult: string | null;
  /** Why a manual grid charge cannot be started now (fixed tariff); null when it can. */
  blockedReason?: string | null;
}
export interface JointBatteryShadowDto {
  execution: { status: string; updatedAtUtc: string; ownsControl: boolean; victronTargetWatts: number; e3dcTargetWatts: number;
    victronMeasuredWatts: number; e3dcMeasuredWatts: number; validUntilUtc: string | null };
  isShadow: boolean;
  recoveryPending: boolean;
  manualCharge: JointManualChargeDto;
  committedSlot: JointBatterySlotDto | null;
  status: string;
  message: string;
  /** Settings the preview or execution is missing (SettingQuickFix). */
  missingSettings?: string[];
  updatedAtUtc: string;
  calculatedAtUtc: string | null;
  maximumGridImportWatts: number | null;
  localTelemetry: { measuredAtUtc: string; socPercent: number; usableCapacityKwh: number; reserveKwh: number;
    effectiveChargeLimitWatts: number; effectiveDischargeLimitWatts: number } | null;
  warnings: string[];
  batteries: { id: string; socPercent: number; capacityKwh: number; reserveKwh: number; measuredPowerWatts: number }[];
  slots: JointBatterySlotDto[];
}
export interface JointBatterySlotDto {
  startsAtUtc: string;
  endsAtUtc: string;
  pricePerKwh: number;
  currency: string;
  isPriceEstimated: boolean;
  reason: string;
  targetLimited: boolean;
  targets: { id: string; signedPowerWatts: number; socBeforePercent: number; socAfterPercent: number }[];
}
