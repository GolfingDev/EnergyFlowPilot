<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue';
import { errorText, getJson, sendJson } from './zentraleApi';

/** Mirrors JointCircuitTestDto; the server measures every step, this card only shows it. */
interface CircuitTestMarkerDto {
  atUtc: string;
  label: string;
  beforeWatts: number | null;
  afterWatts: number | null;
  stepWatts: number | null;
  pending: boolean;
}
interface CircuitTestDto {
  isActive: boolean;
  endsAtUtc: string | null;
  batteriesAtRest: boolean;
  victronMeasuredWatts: number;
  e3dcMeasuredWatts: number;
  executionMessage: string;
  houseWatts: number | null;
  houseMeasuredAtUtc: string | null;
  markers: CircuitTestMarkerDto[];
  lastResult: string | null;
  heatingPausePending: boolean;
  pausedHeatingCircuits: number[];
  heatingMessage: string | null;
}

const props = withDefaults(defineProps<{ canControl?: boolean }>(), { canControl: false });

const url = '/api/joint-battery/circuit-test';
const status = ref<CircuitTestDto | null>(null);
const durationMinutes = ref(60);
const pauseHeating = ref(false);
const label = ref('');
const busy = ref(false);
const error = ref<string | null>(null);
const now = ref(Date.now());
let timer: number | undefined;
let clock: number | undefined;

const durations = [15, 30, 60, 90, 120, 180].map(minutes => ({ title: `${minutes} Minuten`, value: minutes }));
const timeFormat = new Intl.DateTimeFormat('de-DE', { timeZone: 'Europe/Berlin', hour: '2-digit', minute: '2-digit', second: '2-digit' });
const watts = (value: number | null | undefined) => value === null || value === undefined ? '–' : `${Math.round(value).toLocaleString('de-DE')} W`;
const signedWatts = (value: number | null) => value === null ? '–' : `${value > 0 ? '+' : ''}${Math.round(value).toLocaleString('de-DE')} W`;

const remaining = computed(() => {
  if (!status.value?.endsAtUtc) return '';
  const seconds = Math.max(0, Math.round((Date.parse(status.value.endsAtUtc) - now.value) / 1000));
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')} min`;
});
const heatingText = computed(() => {
  const value = status.value;
  if (!value) return '';
  if (value.heatingPausePending) return 'Heizkreis-Pause wird gesetzt …';
  if (value.pausedHeatingCircuits.length) return `Heizkreis ${value.pausedHeatingCircuits.join(' und ')} pausiert${value.isActive ? '' : ', wird zurückgesetzt …'}`;
  return value.heatingMessage ?? '';
});
const markers = computed(() => [...(status.value?.markers ?? [])].reverse());

async function load(): Promise<void> {
  try {
    status.value = await getJson<CircuitTestDto>(url, 'Sicherungstest konnte nicht geladen werden');
  } catch (reason) {
    error.value = errorText(reason, 'Sicherungstest konnte nicht geladen werden.');
  }
  schedule();
}

// Fast while a test runs (house power and pending steps change by the second), slow otherwise.
function schedule(): void {
  window.clearTimeout(timer);
  const busyServer = status.value?.isActive || status.value?.markers.some(m => m.pending) || status.value?.pausedHeatingCircuits.length;
  timer = window.setTimeout(() => void load(), busyServer ? 3000 : 30000);
}

async function act(action: () => Promise<CircuitTestDto | null>): Promise<void> {
  busy.value = true;
  error.value = null;
  try {
    const result = await action();
    if (result) status.value = result;
  } catch (reason) {
    error.value = errorText(reason, 'Befehl wurde nicht ausgeführt.');
  } finally {
    busy.value = false;
    schedule();
  }
}

function start(): void {
  const heating = pauseHeating.value ? ' Die Heizkreise der Wärmepumpe werden für diese Zeit pausiert.' : '';
  if (!window.confirm(`Sicherungstest starten? Beide Akkus werden ${durationMinutes.value} Minuten auf 0 W gehalten; das Haus bezieht seinen Strom so lange komplett aus dem Netz.${heating}`)) return;
  void act(() => sendJson<CircuitTestDto>('POST', url, { durationMinutes: durationMinutes.value, pauseHeating: pauseHeating.value }, 'Sicherungstest wurde nicht gestartet'));
}
const stop = () => act(() => sendJson<CircuitTestDto>('DELETE', url, undefined, 'Sicherungstest konnte nicht beendet werden'));
async function mark(): Promise<void> {
  const text = label.value.trim();
  if (!text) return;
  await act(() => sendJson<CircuitTestDto>('POST', `${url}/markers`, { label: text }, 'Markierung wurde nicht gesetzt'));
  if (!error.value) label.value = '';
}

onMounted(() => { void load(); clock = window.setInterval(() => { now.value = Date.now(); }, 1000); });
onUnmounted(() => { window.clearTimeout(timer); window.clearInterval(clock); });
</script>

<template>
  <section class="z-card" aria-labelledby="z-circuit-test-title">
    <header class="z-card__head">
      <h2 id="z-circuit-test-title"><v-icon icon="mdi-electric-switch" size="22" class="circuit-icon" />Sicherungstest</h2>
    </header>
    <p class="text-body-2">
      Hält beide Akkus auf 0 W, damit jede Sicherung, die du schaltest, ihre volle Last im Hausverbrauch zeigt.
      Zu jeder Markierung misst der Server den Hausverbrauch 15 bis 45 Sekunden davor und danach.
    </p>
    <p v-if="error" class="z-note z-note--error" role="alert">{{ error }}</p>

    <template v-if="status?.isActive">
      <div class="circuit-status" role="status">
        <strong>Läuft noch {{ remaining }}</strong>
        <span>Hausverbrauch {{ watts(status.houseWatts) }}</span>
        <span :class="status.batteriesAtRest ? 'circuit-ok' : 'circuit-wait'">
          {{ status.batteriesAtRest ? 'Akkus ruhen' : 'Akkus werden angehalten …' }}
          (Victron {{ watts(status.victronMeasuredWatts) }}, E3/DC {{ watts(status.e3dcMeasuredWatts) }})
        </span>
      </div>
      <p class="text-caption">
        Ablauf: Markierung setzen, innerhalb von 10 Sekunden schalten, dann eine Minute warten. Die Wärmepumpe sollte dabei
        stehen; der Verdichter läuft sonst unabhängig mit (auch während einer Heizkreis-Pause, wenn Warmwasser nachheizt).
      </p>
      <div v-if="props.canControl" class="d-flex flex-wrap ga-2 align-center mt-2">
        <v-text-field v-model="label" label="Markierung" placeholder="z. B. F3 Küche aus" maxlength="60" density="compact" hide-details
          style="max-width: 18rem" @keyup.enter="mark" />
        <v-btn size="small" color="primary" variant="flat" :loading="busy" :disabled="!label.trim()" @click="mark">Markieren</v-btn>
        <v-btn size="small" variant="tonal" :loading="busy" @click="stop">Test beenden</v-btn>
      </div>
    </template>
    <template v-else>
      <p v-if="status?.lastResult" class="text-caption">{{ status.lastResult }}</p>
      <div v-if="props.canControl" class="d-flex flex-wrap ga-2 align-center mt-2">
        <v-select v-model="durationMinutes" :items="durations" label="Dauer" density="compact" hide-details style="max-width: 11rem" />
        <v-checkbox v-model="pauseHeating" label="Heizkreise der Wärmepumpe pausieren" density="compact" hide-details />
        <v-btn size="small" color="primary" variant="flat" :loading="busy" @click="start">Sicherungstest starten</v-btn>
      </div>
    </template>

    <p v-if="heatingText" class="text-caption mt-2" role="status"><v-icon icon="mdi-heat-pump-outline" size="16" /> {{ heatingText }}</p>

    <table v-if="markers.length" class="circuit-table">
      <thead><tr><th>Zeit</th><th>Markierung</th><th>Vorher</th><th>Nachher</th><th>Stufe</th></tr></thead>
      <tbody>
        <tr v-for="marker in markers" :key="marker.atUtc">
          <td>{{ timeFormat.format(new Date(marker.atUtc)) }}</td>
          <td>{{ marker.label }}</td>
          <td>{{ watts(marker.beforeWatts) }}</td>
          <td>{{ marker.pending && marker.afterWatts === null ? 'misst …' : watts(marker.afterWatts) }}</td>
          <td><strong>{{ marker.pending ? 'misst …' : signedWatts(marker.stepWatts) }}</strong></td>
        </tr>
      </tbody>
    </table>
  </section>
</template>

<style scoped>
.circuit-icon { color: var(--efp-primary); }
.circuit-status { display: flex; flex-wrap: wrap; gap: 6px 16px; margin-block: 12px 4px; padding: 12px; border-left: 3px solid var(--efp-primary); background: var(--efp-card-accent); font-size: .9rem; }
.circuit-ok { color: rgb(var(--v-theme-success)); }
.circuit-wait { color: rgb(var(--v-theme-warning)); }
.circuit-table { width: 100%; margin-top: 12px; border-collapse: collapse; font-size: .85rem; font-variant-numeric: tabular-nums; }
.circuit-table th, .circuit-table td { padding: 4px 8px; border-bottom: 1px solid var(--efp-border); text-align: right; }
.circuit-table th:nth-child(2), .circuit-table td:nth-child(2) { text-align: left; }
</style>
