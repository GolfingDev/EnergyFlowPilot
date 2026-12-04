<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { isAdmin } from '../../auth';
import { errorText, getJson, sendJson } from '../zentrale/zentraleApi';
import { centText, fixedTariffValidity, localDate, type FixedTariffPeriod, type FixedTariffPreview, type FixedTariffs } from './fixedTariff';
import '../zentrale/zentrale.css';

/*
 * Settings "Stromtarif & Prognosen > Festtarif" (operator 2026-12-04). The page only edits the list; validation,
 * overlap checks, the impact on history and the recalculation are all done by the backend. A change is always
 * previewed before it can be saved, because it can reprice days that already passed.
 */
interface Row { name: string; priceCents: string; validFrom: string; validTo: string }

const url = '/api/electricity-prices/fixed-tariffs';
const state = ref<FixedTariffs | null>(null);
const rows = ref<Row[]>([]);
const preview = ref<FixedTariffPreview | null>(null);
const savedPreview = ref<FixedTariffPreview | null>(null);
const error = ref<string | null>(null);
const busy = ref(false);
const changed = ref(false);
let timer: number | undefined;

const today = () => new Date().toLocaleDateString('sv-SE', { timeZone: 'Europe/Berlin' });
const euros = (value: number) => value.toLocaleString('de-DE', { style: 'currency', currency: 'EUR' });
const kwh = (value: number) => `${value.toLocaleString('de-DE', { maximumFractionDigits: 1 })} kWh`;
const stateLabel = { active: 'aktiv', planned: 'geplant', ended: 'beendet' } as const;
const revaluation = computed(() => state.value?.revaluation ?? null);
const missingDays = computed(() => revaluation.value?.notRecalculable ?? []);

function toRows(periods: FixedTariffPeriod[]): Row[] {
  return periods.map(period => ({
    name: period.name,
    priceCents: String(Math.round(period.pricePerKwh * 1_000_000) / 10_000).replace('.', ','),
    validFrom: period.validFrom,
    validTo: period.validTo ?? ''
  }));
}

function toPeriods(): FixedTariffPeriod[] {
  return rows.value.map(row => ({
    name: row.name,
    pricePerKwh: Number(row.priceCents.replace(',', '.')) / 100,
    validFrom: row.validFrom,
    validTo: row.validTo || null
  }));
}

function edited(): void {
  changed.value = true;
  preview.value = null;
  savedPreview.value = null;
  error.value = null;
}

function add(): void {
  // A new contract starts the day after the last one ends, or today.
  const last = [...rows.value].sort((a, b) => a.validFrom.localeCompare(b.validFrom)).at(-1);
  let start = today();
  if (last?.validTo) {
    const next = new Date(`${last.validTo}T12:00:00Z`);
    next.setUTCDate(next.getUTCDate() + 1);
    start = next.toISOString().slice(0, 10);
  }
  rows.value.push({ name: '', priceCents: '', validFrom: start, validTo: '' });
  edited();
}

function endToday(row: Row): void {
  row.validTo = today();
  edited();
}

async function load(): Promise<void> {
  try {
    state.value = await getJson<FixedTariffs>(url, 'Festtarife konnten nicht geladen werden');
    if (!changed.value) rows.value = toRows(state.value.periods);
    error.value = null;
  } catch (reason) {
    error.value = errorText(reason, 'Festtarife konnten nicht geladen werden.');
  }
  // Follow a running recalculation closely, otherwise once a minute.
  window.clearTimeout(timer);
  timer = window.setTimeout(() => void load(), state.value?.revaluation.isRunning ? 5_000 : 60_000);
}

async function check(): Promise<void> {
  busy.value = true; error.value = null;
  try { preview.value = await sendJson<FixedTariffPreview>('POST', `${url}/preview`, toPeriods(), 'Prüfung fehlgeschlagen'); }
  catch (reason) { error.value = errorText(reason, 'Prüfung fehlgeschlagen.'); }
  finally { busy.value = false; }
}

async function save(): Promise<void> {
  busy.value = true; error.value = null;
  try {
    savedPreview.value = await sendJson<FixedTariffPreview>('PUT', url, toPeriods(), 'Speichern fehlgeschlagen');
    preview.value = null;
    changed.value = false;
    await load();
  } catch (reason) { error.value = errorText(reason, 'Speichern fehlgeschlagen.'); }
  finally { busy.value = false; }
}

function discard(): void {
  rows.value = toRows(state.value?.periods ?? []);
  changed.value = false;
  preview.value = null;
  error.value = null;
}

function changeText(change: FixedTariffPreview['changes'][number]): string {
  const range = change.to ? `${localDate(change.from)} – ${localDate(change.to)}` : `ab ${localDate(change.from)}`;
  return `${range}: ${centText(change.oldPricePerKwh)} → ${centText(change.newPricePerKwh)}`;
}

onMounted(() => void load());
onBeforeUnmount(() => window.clearTimeout(timer));
</script>

<template>
  <section class="fixed-tariff" aria-labelledby="fixed-tariff-title">
    <h3 id="fixed-tariff-title">Festtarif</h3>
    <p>
      Für einen Vertrag mit festem Arbeitspreis: Im angegebenen Zeitraum (Start- und Enddatum jeweils einschließlich) gilt
      der Vertragspreis brutto für jede Viertelstunde, auch rückwirkend für Stromkosten und Akku-Ersparnis. Die Akkus werden
      dann nicht aus dem Netz geladen; PV-Überschuss wird weiter gespeichert und das Haus aus den Akkus versorgt. Außerhalb
      der Zeiträume gelten automatisch wieder die Preise und Regeln des dynamischen Anbieters.
    </p>
    <p class="fixed-tariff__hint">Grundpreis und Einspeisevergütung pflegst du wie bisher in den Tarifzeiträumen auf der Seite „Stromkosten &amp; Verbrauch“.</p>

    <div v-if="state" class="fixed-tariff__status">
      <span v-if="state.active" class="chip chip--active">Aktiv: {{ state.active.name }} · {{ centText(state.active.pricePerKwh) }} · {{ fixedTariffValidity(state.active) }}</span>
      <span v-else class="chip">Derzeit dynamische Preise</span>
      <span v-if="state.next" class="chip">Geplant: {{ state.next.name }} · {{ centText(state.next.pricePerKwh) }} · {{ fixedTariffValidity(state.next) }}</span>
    </div>
    <p v-if="state?.gridChargeLockReason" class="z-note">{{ state.gridChargeLockReason }}</p>
    <p v-if="state?.storedValueUnreadable" class="z-note z-note--error" role="alert">
      Die gespeicherten Festtarife sind nicht lesbar; bis zur Korrektur gelten die dynamischen Preise. Bitte die Zeiträume neu eintragen und speichern.
    </p>

    <div class="fixed-tariff__rows">
      <p v-if="!rows.length" class="z-note">Kein Festtarif eingetragen.</p>
      <fieldset v-for="(row, index) in rows" :key="index" :disabled="busy || !isAdmin">
        <legend>
          Vertrag {{ index + 1 }}
          <template v-if="!changed && state?.periods[index]"> · {{ stateLabel[state.periods[index].state] }}</template>
        </legend>
        <div class="fixed-tariff__fields">
          <label>Vertrag / Anbieter<input v-model="row.name" maxlength="80" placeholder="z. B. Stadtwerke Fix 24" @input="edited" /></label>
          <label>Arbeitspreis brutto (ct/kWh)<input v-model="row.priceCents" inputmode="decimal" placeholder="z. B. 29,85" @input="edited" /></label>
          <label>Gültig ab<input v-model="row.validFrom" type="date" @change="edited" /></label>
          <label>Gültig bis (leer = unbefristet)<input v-model="row.validTo" type="date" @change="edited" /></label>
        </div>
        <div v-if="isAdmin" class="fixed-tariff__row-actions">
          <button v-if="!row.validTo || row.validTo > today()" type="button" @click="endToday(row)">Heute beenden</button>
          <button type="button" @click="rows.splice(index, 1); edited()">Entfernen</button>
        </div>
      </fieldset>
    </div>

    <div v-if="isAdmin" class="fixed-tariff__actions">
      <button type="button" :disabled="busy || rows.length >= 50" @click="add">Festtarif hinzufügen</button>
      <button type="button" :disabled="busy || !changed" @click="discard">Verwerfen</button>
      <button type="button" class="primary" :disabled="busy || !changed" @click="check">{{ busy && !preview ? 'Wird geprüft …' : 'Änderung prüfen' }}</button>
    </div>
    <p v-else class="z-note">Festtarife können nur mit der Rolle Admin geändert werden.</p>
    <p v-if="error" class="z-note z-note--error" role="alert">{{ error }}</p>

    <div v-if="preview" class="fixed-tariff__preview" aria-live="polite">
      <h4>Auswirkung der Änderung</h4>
      <p v-if="!preview.changes.length">Die Preise ändern sich an keinem Tag.</p>
      <ul v-else>
        <li v-for="change in preview.changes" :key="change.from">{{ changeText(change) }}</li>
      </ul>
      <template v-if="preview.pastChanges.length">
        <p><strong>Rückwirkend:</strong> Stromkosten und Akku-Ersparnis werden für bereits vergangene Tage neu bewertet.</p>
        <p v-if="preview.cost">
          Gemessener Netzbezug {{ localDate(preview.cost.from) }} – {{ localDate(preview.cost.to) }}: {{ kwh(preview.cost.measuredImportKwh) }}.
          Kosten bisher {{ euros(preview.cost.before.cost) }}<template v-if="preview.cost.before.unpricedImportKwh > 0"> (ohne {{ kwh(preview.cost.before.unpricedImportKwh) }} ohne Preis)</template>,
          künftig {{ euros(preview.cost.after.cost) }}<template v-if="preview.cost.after.unpricedImportKwh > 0"> (ohne {{ kwh(preview.cost.after.unpricedImportKwh) }} ohne Preis)</template>.
        </p>
        <p>
          {{ preview.savingsDaysToRevalue }} gespeicherte Akku-Ersparnis-Tage (Victron und E3/DC einzeln) werden im Hintergrund neu berechnet.
          <template v-if="preview.savingsDaysNeedingRawData > 0">
            {{ preview.savingsDaysNeedingRawData }} davon kehren zu dynamischen Preisen zurück; sie lassen sich nur neu berechnen, solange ihre Messwerte und archivierten Preise vorhanden sind.
          </template>
        </p>
      </template>
      <div class="fixed-tariff__actions">
        <button type="button" :disabled="busy" @click="preview = null">Abbrechen</button>
        <button type="button" class="primary" :disabled="busy" @click="save">{{ busy ? 'Wird gespeichert …' : 'Festtarife speichern' }}</button>
      </div>
    </div>
    <p v-if="savedPreview" class="z-note" role="status">Gespeichert. Die Planung und alle Ansichten verwenden ab sofort die neuen Preise.</p>

    <div v-if="revaluation" class="fixed-tariff__revaluation">
      <h4>Neuberechnung der Akku-Ersparnis</h4>
      <p v-if="revaluation.isRunning">Läuft<template v-if="revaluation.pendingDays != null"> · {{ revaluation.pendingDays }} Tage betroffen</template> …</p>
      <p v-else-if="revaluation.lastRunAtUtc">
        Zuletzt {{ new Date(revaluation.lastRunAtUtc).toLocaleString('de-DE', { timeZone: 'Europe/Berlin', dateStyle: 'short', timeStyle: 'short' }) }}:
        {{ revaluation.revaluedDays ?? 0 }} Tage mit Festpreis bewertet, {{ revaluation.recalculatedDays ?? 0 }} aus Messwerten neu berechnet.
      </p>
      <p v-else>Noch nicht gelaufen; startet nach dem Speichern und sonst stündlich.</p>
      <p v-if="revaluation.lastError" class="z-note z-note--error" role="alert">{{ revaluation.lastError }}</p>
      <details v-if="missingDays.length">
        <summary>{{ missingDays.length }} Tage nicht neu berechenbar (Teilabdeckung)</summary>
        <ul>
          <li v-for="day in missingDays" :key="`${day.batteryId}-${day.day}`">
            {{ localDate(day.day) }} · {{ day.batteryId === 'e3dc' ? 'E3/DC' : 'Victron' }} · bewertet mit {{ centText(day.storedFixedPricePerKwh) }}: {{ day.reason }}
          </li>
        </ul>
      </details>
    </div>
  </section>
</template>

<style scoped>
.fixed-tariff { margin-top: 20px; padding: 18px; border: 1px solid var(--efp-border); border-radius: 10px; background: var(--efp-card); }
h3 { margin: 0 0 8px; font-size: 1rem; } h4 { margin: 14px 0 6px; font-size: .9rem; }
p, li { font-size: .85rem; line-height: 1.5; } p { margin: 8px 0; } ul { margin: 6px 0; padding-left: 20px; }
.fixed-tariff__hint { color: var(--efp-muted); }
.fixed-tariff__status { display: flex; flex-wrap: wrap; gap: 8px; margin: 10px 0; }
.chip { padding: 4px 10px; border: 1px solid var(--efp-border); border-radius: 999px; font-size: .78rem; }
.chip--active { border-color: var(--efp-primary); font-weight: 600; }
fieldset { min-width: 0; padding: 12px; border: 1px solid var(--efp-border); border-radius: 6px; margin: 12px 0; } legend { font-size: .8rem; }
.fixed-tariff__fields { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 12px; }
label { display: flex; flex-direction: column; gap: 5px; font-size: .78rem; min-width: 0; }
input { border: 1px solid var(--efp-border); border-radius: 5px; padding: 8px; background: var(--efp-bg); color: var(--efp-text); min-width: 0; }
.fixed-tariff__row-actions, .fixed-tariff__actions { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 10px; }
button { border: 1px solid var(--efp-border); border-radius: 6px; padding: 8px 12px; font-size: .8rem; } button:disabled { opacity: .45; }
button.primary { background: var(--efp-primary); color: white; }
.fixed-tariff__preview { margin-top: 14px; padding: 12px; border: 1px solid var(--efp-primary); border-radius: 8px; }
.fixed-tariff__revaluation { margin-top: 14px; border-top: 1px solid var(--efp-border); }
summary { cursor: pointer; font-size: .85rem; }
</style>
