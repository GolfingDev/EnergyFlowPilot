/**
 * Fixed electricity tariffs (operator 2026-12-04): types of /api/electricity-prices/fixed-tariffs and the few display
 * helpers every dashboard template shares. All rules (validity, price, grid-charge lock) are decided by the backend.
 */
export interface FixedTariffPeriod {
  name: string;
  /** Gross work price in EUR/kWh; the page shows and accepts ct/kWh. */
  pricePerKwh: number;
  /** Local date (Europe/Berlin) YYYY-MM-DD, inclusive. */
  validFrom: string;
  /** Local date YYYY-MM-DD, inclusive; null = open-ended. */
  validTo: string | null;
}

export interface FixedTariffPeriodView extends FixedTariffPeriod {
  state: 'active' | 'planned' | 'ended';
  startsAtUtc: string;
  endsAtUtc: string | null;
}

export interface FixedTariffChange { from: string; to: string | null; oldPricePerKwh: number | null; newPricePerKwh: number | null }
export interface FixedTariffCostSide { cost: number; pricedImportKwh: number; unpricedImportKwh: number }

export interface FixedTariffPreview {
  periods: FixedTariffPeriod[];
  changes: FixedTariffChange[];
  pastChanges: FixedTariffChange[];
  cost: { from: string; to: string; measuredImportKwh: number; before: FixedTariffCostSide; after: FixedTariffCostSide } | null;
  savingsDaysToRevalue: number;
  savingsDaysNeedingRawData: number;
}

export interface FixedTariffRevaluation {
  isRunning: boolean;
  pendingDays: number | null;
  lastRunAtUtc: string | null;
  revaluedDays: number | null;
  recalculatedDays: number | null;
  notRecalculable: Array<{ batteryId: string; day: string; storedFixedPricePerKwh: number | null; reason: string }>;
  lastError: string | null;
}

export interface FixedTariffs {
  periods: FixedTariffPeriodView[];
  active: FixedTariffPeriodView | null;
  next: FixedTariffPeriodView | null;
  gridChargeLockReason: string | null;
  storedValueUnreadable: boolean;
  revaluation: FixedTariffRevaluation;
}

/** "2026-12-01" → "01.12.2026" without a time zone conversion (the value already is a local date). */
export function localDate(value: string): string {
  const [year, month, day] = value.split('-');
  return `${day}.${month}.${year}`;
}

export function fixedTariffValidity(period: Pick<FixedTariffPeriod, 'validFrom' | 'validTo'>): string {
  return period.validTo ? `${localDate(period.validFrom)} – ${localDate(period.validTo)}` : `ab ${localDate(period.validFrom)} unbefristet`;
}

export function centText(pricePerKwh: number | null): string {
  return pricePerKwh == null ? 'dynamisch' : `${(pricePerKwh * 100).toLocaleString('de-DE', { minimumFractionDigits: 2, maximumFractionDigits: 4 })} ct/kWh`;
}

/** One compact line for dashboards: "Festtarif Stadtwerke Fix · 30,00 ct/kWh · 01.12.2026 – 30.11.2027". */
export function fixedTariffLine(period: FixedTariffPeriod): string {
  return `Festtarif ${period.name} · ${centText(period.pricePerKwh)} · ${fixedTariffValidity(period)}`;
}
