<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { isAdmin } from '../../auth';
import { errorText, getJson } from '../zentrale/zentraleApi';
import CostSplitEditor from './CostSplitEditor.vue';
import { centPerKwh, euro, kwh, percent } from './energyFormat';
import type { CostSplitReportDto } from './energyTypes';

/** Electricity split onto heat pump, cars and household rest, priced by source, and the share of each party. */
const props = defineProps<{ query: string }>();

const split = ref<CostSplitReportDto | null>(null);
const error = ref<string | null>(null);
const loading = ref(false);
const editing = ref(false);

async function load(): Promise<void> {
  loading.value = true;
  try {
    split.value = await getJson<CostSplitReportDto>(`/api/energy-costs/split?${props.query}`, 'Aufteilung konnte nicht geladen werden');
    error.value = null;
  } catch (reason) {
    error.value = errorText(reason, 'Aufteilung konnte nicht geladen werden.');
  } finally {
    loading.value = false;
  }
}
watch(() => props.query, () => void load(), { immediate: true });

const totals = computed(() => split.value?.totals ?? null);
const csvUrl = computed(() => `/api/energy-costs/split.csv?${props.query}`);
const partyNames = computed(() => totals.value?.parties.map((party) => party.name) ?? []);
const bucketUnit: Record<string, string> = { Hour: 'je Stunde', Day: 'je Tag', Month: 'je Monat', Quarter: 'je Quartal' };
function sumOf(consumers: { key: string; cost: number }[], prefix: string): number {
  return consumers.filter((consumer) => consumer.key.startsWith(prefix)).reduce((sum, consumer) => sum + consumer.cost, 0);
}
function onSaved(): void {
  editing.value = false;
  void load();
}
</script>

<template>
  <section class="z-card split" aria-label="Aufteilung nach Verbrauchern">
    <div class="z-card__head">
      <h2>Aufteilung nach Verbrauchern</h2>
      <v-btn v-if="isAdmin" size="small" variant="text" prepend-icon="mdi-tune-variant" @click="editing = !editing">{{ editing ? 'Schließen' : 'Verteilschlüssel' }}</v-btn>
    </div>
    <v-progress-linear v-if="loading" indeterminate color="primary" />
    <p v-if="error" class="z-note z-note--error">{{ error }}</p>
    <CostSplitEditor v-if="editing && isAdmin" @saved="onSaved" />

    <template v-if="totals">
      <ul v-if="split?.notes.length" class="split__notes">
        <li v-for="note in split.notes" :key="note" class="z-note">{{ note }}</li>
      </ul>
      <p class="z-note">
        Hausverbrauch {{ kwh(totals.houseKwh) }} für {{ euro(totals.houseCost) }}:
        <span v-for="(source, index) in totals.sources" :key="source.label">{{ index ? ' · ' : '' }}{{ source.label }} {{ kwh(source.kwh) }} ({{ centPerKwh(source.pricePerKwh) }})</span>
      </p>

      <div class="split__table" role="region" aria-label="Verbraucher" tabindex="0">
        <table>
          <thead><tr><th>Verbraucher</th><th>Zahlt</th><th class="num">Verbrauch</th><th class="num">Ø Preis</th><th class="num">Kosten</th></tr></thead>
          <tbody>
            <tr v-for="consumer in totals.consumers" :key="consumer.key">
              <td>{{ consumer.label }}</td>
              <td>{{ consumer.party ?? (totals.parties.length ? 'nach Schlüssel' : '–') }}</td>
              <td class="num">{{ kwh(consumer.kwh) }}</td>
              <td class="num">{{ centPerKwh(consumer.pricePerKwh) }}</td>
              <td class="num">{{ euro(consumer.cost) }}</td>
            </tr>
            <tr>
              <td>Grundgebühr</td><td>{{ totals.parties.length ? 'nach Schlüssel' : '–' }}</td><td class="num" /><td class="num" />
              <td class="num">{{ totals.baseFee === null ? 'nicht hinterlegt' : euro(totals.baseFee) }}</td>
            </tr>
            <tr class="split__sum"><td>Gesamt</td><td /><td class="num" /><td class="num" /><td class="num">{{ euro(totals.total) }}</td></tr>
          </tbody>
        </table>
      </div>

      <template v-if="totals.parties.length">
        <h3 class="split__subtitle">Partien</h3>
        <div class="split__table" role="region" aria-label="Partien" tabindex="0">
          <table>
            <thead><tr><th>Partie</th><th class="num">Anteil</th><th class="num">Eigene Autos</th><th class="num">Anteil Strom</th><th class="num">Anteil Grundgebühr</th><th class="num">Gesamt</th></tr></thead>
            <tbody>
              <tr v-for="party in totals.parties" :key="party.name">
                <td>{{ party.name }}</td>
                <td class="num">{{ percent(party.sharePercent) }}</td>
                <td class="num">{{ euro(party.vehicleCost) }}<small v-if="party.vehicleKwh"> ({{ kwh(party.vehicleKwh) }})</small></td>
                <td class="num">{{ euro(party.sharedEnergyCost) }}</td>
                <td class="num">{{ euro(party.baseFee) }}</td>
                <td class="num"><strong>{{ euro(party.total) }}</strong></td>
              </tr>
            </tbody>
          </table>
        </div>
      </template>

      <v-expansion-panels variant="accordion" class="split__details">
        <v-expansion-panel :title="`Verlauf ${bucketUnit[split?.bucketSize ?? ''] ?? ''}`">
          <v-expansion-panel-text>
            <div class="split__table" role="region" aria-label="Aufteilung im Zeitverlauf" tabindex="0">
              <table>
                <thead>
                  <tr><th>Zeitraum</th><th class="num">Wärmepumpe</th><th class="num">Autos</th><th class="num">Haushalt</th><th class="num">Grundgebühr</th><th class="num">Gesamt</th>
                    <th v-for="name in partyNames" :key="name" class="num">{{ name }}</th></tr>
                </thead>
                <tbody>
                  <tr v-for="bucket in split?.buckets ?? []" :key="bucket.startUtc">
                    <td>{{ bucket.label }}</td>
                    <td class="num">{{ euro(sumOf(bucket.totals.consumers, 'heatPump')) }}</td>
                    <td class="num">{{ euro(sumOf(bucket.totals.consumers, 'car:')) }}</td>
                    <td class="num">{{ euro(sumOf(bucket.totals.consumers, 'rest')) }}</td>
                    <td class="num">{{ euro(bucket.totals.baseFee) }}</td>
                    <td class="num">{{ euro(bucket.totals.total) }}</td>
                    <td v-for="party in bucket.totals.parties" :key="party.name" class="num">{{ euro(party.total) }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
            <v-btn class="mt-2" size="small" variant="tonal" prepend-icon="mdi-download" :href="csvUrl">Als CSV herunterladen</v-btn>
          </v-expansion-panel-text>
        </v-expansion-panel>
        <v-expansion-panel title="So wird aufgeteilt">
          <v-expansion-panel-text>
            <ul class="z-list">
              <li>Jede Viertelstunde bekommt den Preis des Stroms, den das Haus darin verbraucht: Netzbezug zum dynamischen Preis (ohne Preis zum Ersatzpreis), PV zur Einspeisevergütung, Akkustrom zu dem Preis, zu dem er geladen wurde (PV zur Einspeisevergütung, Netz zum Ladepreis; Ladeverluste stecken im Preis).</li>
              <li>Autos zahlen den Preis der Viertelstunde, in der sie laden; die Wärmepumpe den Preis ihrer Stunde (ihr Zähler zählt nur ganze kWh).</li>
              <li>Haushaltsstrom = Hausverbrauch − Autos − Wärmepumpe, einschließlich Umwandlungsverlusten.</li>
              <li>Verbrauch ohne gemessenen Hausverbrauch zählt mit dem Durchschnittspreis seines Monats.</li>
              <li>Die Wärmepumpe misst mit ihrem internen Zähler (Abdeckung {{ percent(totals.heatPumpCoveragePercent) }}), kein geeichter Stromzähler.</li>
              <li>Vor dem 20.10.2026 gibt es nur den Jahreszähler der Wärmepumpe (5.723 kWh): Er ist im Verhältnis zum Hausverbrauch auf die Stunden ab 1.1. verteilt. Der Jahreswert ist genau, Monatswerte davor sind geschätzt.</li>
              <li>Hausverbrauch, PV, Netz und E3/DC-Akku vor dem 25.10.2026 stammen aus der E3/DC-Historie; der Victron-Akku ist darin im Hausverbrauch enthalten, das Auto im Haushaltsstrom.</li>
            </ul>
          </v-expansion-panel-text>
        </v-expansion-panel>
      </v-expansion-panels>
    </template>
  </section>
</template>

<style scoped>
.split { display: grid; gap: 10px; }
.split__notes { display: grid; gap: 2px; margin: 0; padding: 0 0 0 18px; }
.split__subtitle { margin: 4px 0 0; font-size: .9rem; font-weight: 600; }
.split__table { overflow-x: auto; }
.split__table table { width: 100%; border-collapse: collapse; font-size: .84rem; }
.split__table th, .split__table td { padding: 6px 8px; border-bottom: 1px solid var(--efp-border-soft); text-align: left; white-space: nowrap; }
.split__table th { color: var(--efp-muted); font-weight: 600; }
.split__table .num { text-align: right; font-variant-numeric: tabular-nums; }
.split__table small { color: var(--efp-muted); }
.split__sum td { font-weight: 650; }
.split__details { border-radius: 14px; overflow: hidden; }
</style>
