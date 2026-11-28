// Contracts of /api/energy-costs (EnergyCostDtos.cs). Null always means "not measured / not known", never zero.

export type EnergyPeriodKind = 'Day' | 'Week' | 'Month' | 'Quarter' | 'Year' | 'Custom';

export interface EnergyTotalsDto {
  evaluatedHours: number;
  gridCoveragePercent: number;
  balanceCoveragePercent: number;
  houseConsumptionKwh: number | null;
  gridImportKwh: number | null;
  gridExportKwh: number | null;
  pvProductionKwh: number | null;
  primaryBatteryChargeKwh: number | null;
  primaryBatteryDischargeKwh: number | null;
  supplementaryBatteryChargeKwh: number | null;
  supplementaryBatteryDischargeKwh: number | null;
  evChargingKwh: number | null;
  importCost: number | null;
  unpricedImportKwh: number;
  weightedPricePerKwh: number | null;
  baseFee: number | null;
  baseFeeComplete: boolean;
  feedInCompensation: number | null;
  feedInComplete: boolean;
  totalAfterCompensation: number | null;
  importCostComplete: boolean;
  totalComplete: boolean;
}

export interface EnergyBucketDto {
  startUtc: string;
  endUtc: string;
  label: string;
  totals: EnergyTotalsDto;
}

export interface EnergyChangeDto {
  absolute: number | null;
  percent: number | null;
}

export interface TariffPeriodDto {
  validFrom: string;
  supplier: string;
  monthlyBaseFee: number | null;
  feedInPricePerKwh: number | null;
}

export interface EnergyCostReportDto {
  kind: EnergyPeriodKind;
  start: string;
  end: string;
  label: string;
  evaluatedUntilUtc: string;
  isRunning: boolean;
  totals: EnergyTotalsDto;
  previousLabel: string;
  previousFromUtc: string;
  previousToUtc: string;
  previous: EnergyTotalsDto;
  comparison: {
    houseConsumptionKwh: EnergyChangeDto;
    gridImportKwh: EnergyChangeDto;
    gridExportKwh: EnergyChangeDto;
    importCost: EnergyChangeDto;
    totalAfterCompensation: EnergyChangeDto;
    problem: string | null;
  };
  averages: {
    completeDays: number;
    gridDays: number;
    balanceDays: number;
    houseConsumptionKwhPerDay: number | null;
    gridImportKwhPerDay: number | null;
    importCostPerDay: number | null;
    excludedDays: { day: string; reason: string }[];
  };
  seriesSize: 'QuarterHour' | 'Hour' | 'Day' | 'Month' | 'Quarter';
  series: EnergyBucketDto[];
  costSize: 'QuarterHour' | 'Hour' | 'Day' | 'Month' | 'Quarter';
  costBuckets: EnergyBucketDto[];
  notes: string[];
  tariffs: TariffPeriodDto[];
  tariffsIncomplete: boolean;
}

export interface EnergyQuarterHourDto {
  startUtc: string;
  localTime: string;
  gridImportKwh: number;
  gridExportKwh: number;
  houseConsumptionKwh: number | null;
  pricePerKwh: number | null;
  importCost: number | null;
  gridCoveragePercent: number;
  balanceCoveragePercent: number;
}

export interface EnergyDayDto {
  day: string;
  quarterHours: EnergyQuarterHourDto[];
}

export interface EnergyChartDataset {
  label: string;
  data: (number | null)[];
  color: string;
  stack?: string;
}

export interface CostSplitPartyDto { name: string; sharePercent: number }
export interface CostSplitVehicleDto { idTag: string; name: string; party: string }
export interface CostSplitConfigDto {
  fallbackPricePerKwh: number;
  storageCapacityKwh: number;
  parties: CostSplitPartyDto[];
  vehicles: CostSplitVehicleDto[];
  chargingWithoutCardParty: string | null;
  chargingWithoutCardVehicle: string | null;
}
export interface KnownChargingCardDto { idTag: string; sessions: number; lastStartedAtUtc: string }
export interface CostSplitConfigResponseDto { config: CostSplitConfigDto; knownCards: KnownChargingCardDto[] }

export interface CostSplitConsumerDto { key: string; label: string; party: string | null; kwh: number; cost: number; pricePerKwh: number | null }
export interface CostSplitSourceDto { label: string; kwh: number; cost: number; pricePerKwh: number | null }
export interface CostSplitPartyShareDto {
  name: string;
  sharePercent: number;
  vehicleKwh: number;
  vehicleCost: number;
  sharedEnergyCost: number;
  baseFee: number | null;
  total: number;
}
export interface CostSplitTotalsDto {
  balanceCoveragePercent: number;
  heatPumpCoveragePercent: number;
  houseKwh: number;
  houseCost: number;
  sources: CostSplitSourceDto[];
  fallbackPricedKwh: number;
  consumers: CostSplitConsumerDto[];
  unbalancedKwh: number;
  energyCost: number;
  baseFee: number | null;
  baseFeeComplete: boolean;
  total: number;
  sharedEnergyCost: number;
  parties: CostSplitPartyShareDto[];
}
export interface CostSplitBucketDto { startUtc: string; endUtc: string; label: string; totals: CostSplitTotalsDto }
export interface CostSplitReportDto {
  label: string;
  evaluatedUntilUtc: string;
  bucketSize: string;
  totals: CostSplitTotalsDto;
  buckets: CostSplitBucketDto[];
  notes: string[];
}
export interface EvChargingHistoryImportDto {
  written: boolean;
  sessions: number;
  homeSessions: number;
  otherSessions: number;
  sessionsWithoutPlace: number;
  homeKwh: number;
  importedKwh: number;
  skippedMeasuredKwh: number;
  skippedWithoutHouseKwh: number;
  quarterHours: number;
  firstSessionUtc: string | null;
  lastSessionUtc: string | null;
}
