<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { errorText, getJson, sendJson } from '../zentrale/zentraleApi';
import { kwh, localDate } from './energyFormat';
import type { CostSplitConfigDto, CostSplitConfigResponseDto, EvChargingHistoryImportDto, KnownChargingCardDto } from './energyTypes';

/** Admins only: fallback price, storage capacity, parties with their shares and the cars (RFID cards) assigned to a party. */
const emit = defineEmits<{ saved: [] }>();

interface PartyRow { name: string; share: string }
interface VehicleRow { idTag: string; name: string; party: string }
const fallbackCent = ref('');
const capacity = ref('');
const parties = ref<PartyRow[]>([]);
const vehicles = ref<VehicleRow[]>([]);
const knownCards = ref<KnownChargingCardDto[]>([]);
// Charging without a card belongs to a car (one row per car in the split) or, without a car, to a party.
const withoutCard = ref<string | null>(null);
const withoutCardItems = computed(() => [
  { title: 'nach Schlüssel', value: null as string | null },
  ...vehicles.value.filter((vehicle) => vehicle.idTag.trim()).map((vehicle) => ({ title: `${vehicle.name || vehicle.idTag} (${vehicle.party})`, value: `vehicle:${vehicle.idTag.trim()}` })),
  ...partyNames.value.map((name) => ({ title: `${name} (ohne Auto)`, value: `party:${name}` }))
]);
const importing = ref(false);
const importResult = ref<EvChargingHistoryImportDto | null>(null);
const importMessage = ref<{ type: 'error' | 'ok'; text: string } | null>(null);
const loading = ref(true);
const saving = ref(false);
const message = ref<{ type: 'error' | 'ok'; text: string } | null>(null);

const decimal = (value: number) => String(Math.round(value * 10000) / 10000).replace('.', ',');
const parse = (text: string) => { const trimmed = text.trim().replace(',', '.'); return trimmed === '' ? Number.NaN : Number(trimmed); };
const shareSum = computed(() => parties.value.reduce((sum, party) => sum + (Number.isNaN(parse(party.share)) ? 0 : parse(party.share)), 0));
const partyNames = computed(() => parties.value.map((party) => party.name.trim()).filter((name) => name.length > 0));
const cardItems = computed(() => knownCards.value.map((card) => ({
  value: card.idTag, title: `${card.idTag} (${card.sessions} Ladevorgänge, zuletzt ${localDate(card.lastStartedAtUtc.slice(0, 10))})`
})));

function apply(config: CostSplitConfigDto): void {
  fallbackCent.value = decimal(config.fallbackPricePerKwh * 100);
  capacity.value = decimal(config.storageCapacityKwh);
  parties.value = config.parties.map((party) => ({ name: party.name, share: decimal(party.sharePercent) }));
  vehicles.value = config.vehicles.map((vehicle) => ({ ...vehicle }));
  withoutCard.value = config.chargingWithoutCardVehicle ? `vehicle:${config.chargingWithoutCardVehicle}`
    : config.chargingWithoutCardParty ? `party:${config.chargingWithoutCardParty}` : null;
}

/** One-time import of the car's home charging from BMW (preview first, then write). Each run costs BMW queries. */
async function importHistory(write: boolean): Promise<void> {
  importing.value = true;
  importMessage.value = null;
  try {
    importResult.value = await sendJson<EvChargingHistoryImportDto>('POST', `/api/energy-costs/ev-history-import?write=${write}`, undefined,
      'BMW-Ladehistorie konnte nicht abgefragt werden');
    importMessage.value = write ? { type: 'ok', text: 'Heimladungen übernommen.' } : null;
    if (write) emit('saved');
  } catch (reason) {
    importMessage.value = { type: 'error', text: errorText(reason, 'BMW-Ladehistorie konnte nicht abgefragt werden.') };
  } finally {
    importing.value = false;
  }
}

onMounted(async () => {
  try {
    const response = await getJson<CostSplitConfigResponseDto>('/api/energy-costs/split-config', 'Verteilschlüssel konnte nicht geladen werden');
    knownCards.value = response.knownCards;
    apply(response.config);
  } catch (reason) {
    message.value = { type: 'error', text: errorText(reason, 'Verteilschlüssel konnte nicht geladen werden.') };
  } finally {
    loading.value = false;
  }
});

async function save(): Promise<void> {
  saving.value = true;
  message.value = null;
  try {
    const body: CostSplitConfigDto = {
      fallbackPricePerKwh: parse(fallbackCent.value) / 100,
      storageCapacityKwh: parse(capacity.value),
      parties: parties.value.map((party) => ({ name: party.name, sharePercent: parse(party.share) })),
      vehicles: vehicles.value.map((vehicle) => ({ ...vehicle })),
      chargingWithoutCardParty: withoutCard.value?.startsWith('party:') ? withoutCard.value.slice(6) : null,
      chargingWithoutCardVehicle: withoutCard.value?.startsWith('vehicle:') ? withoutCard.value.slice(8) : null
    };
    if (Number.isNaN(body.fallbackPricePerKwh) || Number.isNaN(body.storageCapacityKwh) || body.parties.some((party) => Number.isNaN(party.sharePercent)))
      throw new Error('Bitte gültige Zahlen eingeben.');
    const saved = await sendJson<CostSplitConfigDto>('PUT', '/api/energy-costs/split-config', body, 'Verteilschlüssel konnte nicht gespeichert werden');
    if (saved) apply(saved);
    message.value = { type: 'ok', text: 'Verteilschlüssel gespeichert.' };
    emit('saved');
  } catch (reason) {
    message.value = { type: 'error', text: errorText(reason, 'Verteilschlüssel konnte nicht gespeichert werden.') };
  } finally {
    saving.value = false;
  }
}
</script>

<template>
  <div class="split-editor">
    <v-progress-linear v-if="loading" indeterminate color="primary" />
    <template v-else>
      <div class="split-editor__row split-editor__row--settings">
        <v-text-field v-model="fallbackCent" label="Ersatzpreis ohne dynamischen Preis" suffix="ct/kWh" inputmode="decimal" density="compact" hide-details />
        <v-text-field v-model="capacity" label="Speicherkapazität beider Akkus" suffix="kWh" inputmode="decimal" density="compact" hide-details />
      </div>

      <h3 class="split-editor__title">Partien</h3>
      <p class="z-note">Wärmepumpe, Haushaltsstrom, Autos ohne zugeordnete Karte und die Grundgebühr werden nach diesen Anteilen verteilt (zusammen 100 %).</p>
      <div v-for="(party, index) in parties" :key="`party-${index}`" class="split-editor__row">
        <v-text-field v-model="party.name" label="Name" density="compact" hide-details />
        <v-text-field v-model="party.share" label="Anteil" suffix="%" inputmode="decimal" density="compact" hide-details />
        <v-btn icon="mdi-delete-outline" size="small" variant="text" aria-label="Partie entfernen" @click="parties.splice(index, 1)" />
      </div>
      <p v-if="parties.length" class="z-note" :class="{ 'z-note--error': Math.abs(shareSum - 100) > 0.01 }">Summe {{ decimal(shareSum) }} %</p>
      <v-btn size="small" variant="text" prepend-icon="mdi-plus" @click="parties.push({ name: '', share: '' })">Partie hinzufügen</v-btn>

      <h3 class="split-editor__title">Autos</h3>
      <p class="z-note">Ein Auto wird an der Ladekarte (RFID) erkannt, mit der die Wallbox den Ladevorgang startet; seine Ladung zahlt die gewählte Partie.</p>
      <div v-for="(vehicle, index) in vehicles" :key="`vehicle-${index}`" class="split-editor__row split-editor__row--vehicle">
        <v-combobox v-model="vehicle.idTag" :items="cardItems" :return-object="false" label="Ladekarte" density="compact" hide-details />
        <v-text-field v-model="vehicle.name" label="Name" density="compact" hide-details />
        <v-select v-model="vehicle.party" :items="partyNames" label="Partie" density="compact" hide-details />
        <v-btn icon="mdi-delete-outline" size="small" variant="text" aria-label="Auto entfernen" @click="vehicles.splice(index, 1)" />
      </div>
      <p v-if="knownCards.length === 0" class="z-note">Die Wallbox hat noch keine Ladekarte gemeldet.</p>
      <v-btn size="small" variant="text" prepend-icon="mdi-plus" :disabled="partyNames.length === 0" @click="vehicles.push({ idTag: '', name: '', party: partyNames[0] ?? '' })">Auto hinzufügen</v-btn>

      <div class="split-editor__row split-editor__row--settings mt-2">
        <v-select v-model="withoutCard" :items="withoutCardItems"
          label="Ladungen ohne Ladekarte gehören zu" density="compact" hide-details />
      </div>
      <p class="z-note">Gilt für Ladungen ohne Ladevorgang an der Wallbox, z. B. aus der BMW-Ladehistorie vor November 2026. Einem Auto zugeordnet, erscheinen sie in derselben Zeile wie seine Ladungen an der Wallbox.</p>

      <div class="d-flex flex-wrap ga-2 mt-3">
        <v-btn size="small" color="primary" variant="tonal" :loading="saving" @click="save">Speichern</v-btn>
      </div>
    </template>
    <p v-if="message" class="z-note" :class="message.type === 'error' ? 'z-note--error' : 'z-note--ok'" role="status">{{ message.text }}</p>

    <h3 class="split-editor__title">BMW-Ladehistorie (einmalig)</h3>
    <p class="z-note">Holt die Ladevorgänge des Autos seit 1.1. von BMW und trägt Ladungen am Standort der Anlage dort ein, wo die Wallbox noch nicht gemessen wurde. Gemessene Werte bleiben unverändert. Jede Abfrage zählt gegen das BMW-Tageskontingent.</p>
    <div class="d-flex flex-wrap ga-2">
      <v-btn size="small" variant="tonal" :loading="importing" @click="importHistory(false)">Prüfen</v-btn>
      <v-btn size="small" color="primary" variant="tonal" :loading="importing" :disabled="!importResult || importResult.written || importResult.quarterHours === 0" @click="importHistory(true)">Übernehmen</v-btn>
    </div>
    <ul v-if="importResult" class="z-list mt-1">
      <li>{{ importResult.sessions }} Ladevorgänge von BMW<span v-if="importResult.firstSessionUtc"> ({{ localDate(importResult.firstSessionUtc.slice(0, 10)) }} bis {{ localDate((importResult.lastSessionUtc ?? importResult.firstSessionUtc).slice(0, 10)) }})</span>: {{ importResult.homeSessions }} zu Hause ({{ kwh(importResult.homeKwh) }}), {{ importResult.otherSessions }} unterwegs, {{ importResult.sessionsWithoutPlace }} ohne Ort.</li>
      <li>{{ importResult.written ? 'Übernommen' : 'Würde übernommen' }}: {{ kwh(importResult.importedKwh) }} in {{ importResult.quarterHours }} Viertelstunden.</li>
      <li v-if="importResult.skippedMeasuredKwh > 0">{{ kwh(importResult.skippedMeasuredKwh) }} bleiben weg, weil die Wallbox dort schon gemessen hat.</li>
      <li v-if="importResult.skippedWithoutHouseKwh > 0">{{ kwh(importResult.skippedWithoutHouseKwh) }} bleiben weg, weil für die Zeit kein Hausverbrauch bekannt ist.</li>
    </ul>
    <p v-if="importMessage" class="z-note" :class="importMessage.type === 'error' ? 'z-note--error' : 'z-note--ok'" role="status">{{ importMessage.text }}</p>
  </div>
</template>

<style scoped>
.split-editor { display: grid; gap: 6px; }
.split-editor__title { margin: 10px 0 0; font-size: .9rem; font-weight: 600; }
.split-editor__row { display: grid; grid-template-columns: minmax(140px, 1fr) 130px 40px; gap: 8px; align-items: center; }
.split-editor__row--settings { grid-template-columns: repeat(2, minmax(0, 260px)); }
.split-editor__row--vehicle { grid-template-columns: minmax(160px, 1.4fr) minmax(120px, 1fr) minmax(120px, 1fr) 40px; }
@media (max-width: 760px) {
  .split-editor__row, .split-editor__row--settings, .split-editor__row--vehicle { grid-template-columns: 1fr 1fr; }
}
</style>
