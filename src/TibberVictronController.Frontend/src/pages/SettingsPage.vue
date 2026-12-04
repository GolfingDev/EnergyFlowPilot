<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { holdAppUpdate } from '../appUpdate';
import { expertMode } from '../uiMode';
import DynamicTariffComparison from '../components/settings/DynamicTariffComparison.vue';
import FixedTariffEditor from '../components/settings/FixedTariffEditor.vue';
import PvForecastCorrection from '../components/settings/PvForecastCorrection.vue';
import PriceForecastAccuracy from '../components/settings/PriceForecastAccuracy.vue';
import SettingQuickFix from '../components/settings/SettingQuickFix.vue';
import SiteAddressCard from '../components/settings/SiteAddressCard.vue';
import { useRoute } from 'vue-router';
import { isEverydaySetting, usesCents, settingInputValue, settingStoredValue, secretPresentation, settingUpdatePayload, numericControlErrors } from './settingsPresentation';

interface ControllerStatusResponseDto {
  status: string;
  knownSettingsCount: number;
  persistedSettingsCount: number;
  configuredSensitiveSettingsCount: number;
  generatedAtUtc: string;
  victronMqttStatus: string | null;
  victronMqttLastError: string | null;
  victronMqttMissingSettings?: string[];
  victronMqttLastSuccessfulMessageAtUtc: string | null;
}

interface ControllerSettingResponseDto {
  key: string;
  value: string | null;
  isSensitive: boolean;
  isConfigured: boolean;
  updatedAtUtc: string;
}

interface ControllerSettingsResponseDto {
  settings: ControllerSettingResponseDto[];
}

interface UpdateControllerSettingRequestDto {
  value: string | null;
}

interface SettingMetadataDto {
  key: string;
  displayName: string;
  description: string;
  group: string;
  inputKind: string;
  unit: string | null;
  isSensitive: boolean;
  defaultValue: string | null;
}

interface GuiMetadataResponseDto {
  settings: SettingMetadataDto[];
}

interface HagerEnergyAuthorizationUrlResponseDto {
  authorizationUrl: string;
}

interface SettingsErrorDto {
  message: string;
  exceptionMessage?: string;
  exceptionType?: string;
  traceId?: string;
}

interface UiError {
  message: string;
  details: string;
}

type SectionKey = 'operations' | 'battery' | 'control' | 'heating' | 'sources' | 'forecast' | 'advanced';
type FieldCategory = 'normal' | 'important' | 'critical';

interface SectionDefinition {
  key: SectionKey;
  title: string;
  description: string;
}

interface FieldDefinition {
  key: string;
  section: SectionKey;
  subgroup: string;
  category: FieldCategory;
  helpText?: string;
  inputMode?: 'default' | 'timezone';
}

interface SelectOption {
  title: string;
  value: string;
}

const sectionDefinitions: SectionDefinition[] = [
  { key: 'control', title: 'Ladestrategie', description: 'Wann sich Laden und Zurückhalten von Akkuenergie lohnen soll.' },
  { key: 'battery', title: 'Batteriegrenzen', description: 'Planungsreserve, Ladeziel und Leistungsgrenzen. Technische Batteriedaten nur im erweiterten Modus.' },
  { key: 'heating', title: 'Warmwasser', description: 'Eigene Preis- und PV-Steuerung der Warmwasseranhebung, unabhängig von der Akku-Schwelle.' },
  { key: 'forecast', title: 'Stromtarif & Prognosen', description: 'Einrichtung von Stromanbieter, Zugangsdaten, PV-Anlage und Verbrauchsmodell.' },
  { key: 'sources', title: 'Verbindungen', description: 'Einmalige Einrichtung von Victron, Hager, Homematic, Wärmepumpe und Wallbox.' },
  { key: 'operations', title: 'Betrieb & Diagnose', description: 'Simulationsmodus, Aktualisierung, Aufbewahrung und Benachrichtigungen.' },
  { key: 'advanced', title: 'Technische Details', description: 'MQTT-Topics, OAuth-Endpunkte, SMTP und technische Sonderwerte.' }
];

const fieldDefinitions: FieldDefinition[] = [
  { key: 'e3dc.rscp.enabled', section: 'sources', subgroup: 'Lokaler E3/DC-Zugang', category: 'important' },
  { key: 'e3dc.rscp.host', section: 'sources', subgroup: 'Lokaler E3/DC-Zugang', category: 'important' },
  { key: 'e3dc.rscp.port', section: 'sources', subgroup: 'Lokaler E3/DC-Zugang', category: 'normal' },
  { key: 'e3dc.rscp.user', section: 'sources', subgroup: 'Lokaler E3/DC-Zugang', category: 'critical' },
  { key: 'e3dc.rscp.password', section: 'sources', subgroup: 'Lokaler E3/DC-Zugang', category: 'critical' },
  { key: 'e3dc.rscp.key', section: 'sources', subgroup: 'Lokaler E3/DC-Zugang', category: 'critical' },
  { key: 'ev.ocpp.enabled', section: 'sources', subgroup: 'Wallbox (OCPP)', category: 'important' },
  { key: 'ev.ocpp.chargePointId', section: 'sources', subgroup: 'Wallbox (OCPP)', category: 'important' },
  { key: 'bmw.cardata.clientId', section: 'sources', subgroup: 'BMW CarData', category: 'important' },
  { key: 'bmw.cardata.vin', section: 'sources', subgroup: 'BMW CarData', category: 'normal' },
  { key: 'ev.charging.controlEnabled', section: 'control', subgroup: 'Auto & Fahrten', category: 'critical' },
  { key: 'ev.charging.pvGridAllowanceWatts', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.calendar.enabled', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.calendar.mailbox', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.car.minimumSocPercent', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.car.baseSocPercent', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.car.useLearnedConsumption', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'pvForecast.learnedCorrectionEnabled', section: 'forecast', subgroup: 'PV-Anlage', category: 'important' },
  { key: 'ev.car.consumptionKwhPer100Km', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.trip.marginPercent', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.trip.winterSurchargePerKelvinPercent', section: 'control', subgroup: 'Auto & Fahrten', category: 'important' },
  { key: 'ev.car.usableCapacityKwh', section: 'control', subgroup: 'Auto & Fahrten', category: 'critical' },
  { key: 'ev.wallbox.maximumPowerWatts', section: 'control', subgroup: 'Auto & Fahrten', category: 'critical' },
  { key: 'jointBattery.shadowEnabled', section: 'control', subgroup: 'Gemeinsame Akku-Vorschau', category: 'important' },
  { key: 'jointBattery.executionEnabled', section: 'control', subgroup: 'Gemeinsame Akkusteuerung', category: 'critical' },
  { key: 'jointBattery.phase1MaximumImportWatts', section: 'control', subgroup: 'Anschlussgrenzen', category: 'critical' },
  { key: 'jointBattery.phase2MaximumImportWatts', section: 'control', subgroup: 'Anschlussgrenzen', category: 'critical' },
  { key: 'jointBattery.phase3MaximumImportWatts', section: 'control', subgroup: 'Anschlussgrenzen', category: 'critical' },
  { key: 'jointBattery.victronMaximumAcInputWatts', section: 'control', subgroup: 'Anschlussgrenzen', category: 'critical' },
  { key: 'jointBattery.maximumGridImportWatts', section: 'control', subgroup: 'Gemeinsame Akku-Vorschau', category: 'important' },
  { key: 'jointBattery.e3dc.maximumSocPercent', section: 'battery', subgroup: 'E3/DC-Vorschau', category: 'important' },
  { key: 'jointBattery.e3dc.roundTripEfficiencyPercent', section: 'battery', subgroup: 'E3/DC-Vorschau', category: 'important' },
  { key: 'jointBattery.e3dc.respectReportedLimits', section: 'battery', subgroup: 'E3/DC-Vorschau', category: 'important' },
  { key: 'jointBattery.e3dc.maximumChargePowerWatts', section: 'battery', subgroup: 'E3/DC-Vorschau', category: 'important' },
  { key: 'jointBattery.e3dc.maximumDischargePowerWatts', section: 'battery', subgroup: 'E3/DC-Vorschau', category: 'important' },
  { key: 'decision.minimumSavingsPerKwh', section: 'control', subgroup: 'Wirtschaftliche Steuerung', category: 'important', helpText: 'Mindestvorteil für Netzladung und Verschieben von Akkuenergie. 3 bedeutet 3 ct/kWh, nicht 3 EUR. Verluste und konfigurierte Verschleißkosten werden zusätzlich berücksichtigt. Kein maximaler Einkaufspreis.' },
  { key: 'battery.wearCostPerKwh', section: 'control', subgroup: 'Wirtschaftliche Steuerung', category: 'important', helpText: 'Zusätzliche Verschleißkosten für netzgeladene Energie. Einmal anhand der Batterie kalkulieren; nur im erweiterten Modus sichtbar.' },
  { key: 'electricityPrices.supplierName', section: 'forecast', subgroup: 'Strompreise', category: 'important', helpText: 'Name deines Stromanbieters, unabhängig von der technischen Preisquelle.' },
  { key: 'energyCharts.biddingZone', section: 'forecast', subgroup: 'Energy-Charts / eigener Tarif', category: 'important' },
  { key: 'energyCharts.grossSurchargePerKwh', section: 'forecast', subgroup: 'Energy-Charts / eigener Tarif', category: 'critical', helpText: 'Bruttoaufschlag inklusive Netzentgelten, Abgaben und Lieferantenmarge. Bei Energy-Charts erforderlich; 0 ausdrücklich eintragen, wenn kein Aufschlag gilt.' },
  { key: 'energyCharts.vatPercent', section: 'forecast', subgroup: 'Energy-Charts / eigener Tarif', category: 'important' },
  { key: 'electricityPrices.provider', section: 'forecast', subgroup: 'Strompreise', category: 'critical', helpText: 'Direkte Tibber-/Octopus-Schnittstelle oder Energy-Charts mit eigenem Tarifaufschlag. Anbietername frei wählbar; kein automatischer Quellenwechsel.' },
  { key: 'octopus.email', section: 'forecast', subgroup: 'Octopus Deutschland', category: 'critical', helpText: 'E-Mail des Octopus-Kundenkontos. Wird verschlüsselt gespeichert und nicht wieder angezeigt; leer lassen behält den gespeicherten Wert.' },
  { key: 'octopus.password', section: 'forecast', subgroup: 'Octopus Deutschland', category: 'critical', helpText: 'Passwort des Octopus-Kundenkontos. Wird verschlüsselt gespeichert und nie angezeigt; leer lassen behält das gespeicherte Passwort.' },
  { key: 'octopus.apiKey', section: 'forecast', subgroup: 'Octopus Deutschland', category: 'normal', helpText: 'Nur falls Octopus einen API-Key ausgibt; E-Mail und Passwort haben Vorrang. Leer lassen behält den gespeicherten Schlüssel.' },
  { key: 'octopus.accountNumber', section: 'forecast', subgroup: 'Octopus Deutschland', category: 'important' },
  { key: 'battery.totalCapacityKwh', section: 'battery', subgroup: 'Harte Grenzen', category: 'critical' },
  { key: 'battery.minimumStateOfChargePercent', section: 'battery', subgroup: 'Harte Grenzen', category: 'critical', helpText: 'Harte Untergrenze zum Schutz des Akkus.' },
  { key: 'battery.maximumChargePowerWatts', section: 'battery', subgroup: 'Harte Grenzen', category: 'critical' },
  { key: 'battery.maximumDischargePowerWatts', section: 'battery', subgroup: 'Harte Grenzen', category: 'critical' },
  { key: 'battery.planningMinimumStateOfChargePercent', section: 'battery', subgroup: 'Planungsprofil', category: 'important' },
  { key: 'battery.planningMaximumStateOfChargePercent', section: 'battery', subgroup: 'Planungsprofil', category: 'critical', helpText: 'Sehr hohe Werte lassen wenig Platz für unerwarteten PV-Überschuss.' },
  { key: 'battery.targetEndStateOfChargePercent', section: 'battery', subgroup: 'Planungsprofil', category: 'important' },
  { key: 'battery.roundTripEfficiencyPercent', section: 'battery', subgroup: 'Wirkungsgrad', category: 'important' },
  { key: 'tibber.accessToken', section: 'forecast', subgroup: 'Tibber', category: 'critical', helpText: 'Token werden nie im Klartext angezeigt. Leer lassen behält einen vorhandenen geheimen Wert.' },
  { key: 'tibber.homeSelection', section: 'forecast', subgroup: 'Tibber', category: 'normal' },
  { key: 'priceForecast.energyForecast.token', section: 'forecast', subgroup: 'Preisprognose (energyforecast.de)', category: 'normal', helpText: 'API-Token von energyforecast.de. Wird verschlüsselt gespeichert und nie angezeigt; leer lassen behält einen vorhandenen Wert.' },
  { key: 'forecast.horizonHours', section: 'control', subgroup: 'Planungshorizont', category: 'important' },
  { key: 'gridFeedIn.compensationPricePerKwh', section: 'control', subgroup: 'Wirtschaftliche Steuerung', category: 'important' },
  { key: 'pvForecast.apiKey', section: 'forecast', subgroup: 'Forecast.Solar', category: 'critical', helpText: 'Optionaler Forecast.Solar API-Key für bezahlte Pläne. Leer lassen behält einen vorhandenen geheimen Wert.' },
  { key: 'pvForecast.latitude', section: 'forecast', subgroup: 'Standort', category: 'important' },
  { key: 'pvForecast.longitude', section: 'forecast', subgroup: 'Standort', category: 'important' },
  { key: 'pvForecast.peakPowerKwp', section: 'forecast', subgroup: 'PV-Anlage', category: 'important' },
  { key: 'pvForecast.declinationDegrees', section: 'forecast', subgroup: 'PV-Anlage', category: 'normal' },
  { key: 'pvForecast.azimuthDegrees', section: 'forecast', subgroup: 'PV-Anlage', category: 'normal' },
  { key: 'pvForecast.timeZone', section: 'forecast', subgroup: 'Standort', category: 'normal', inputMode: 'timezone' },
  { key: 'consumptionForecast.averageDailyConsumptionKwh', section: 'forecast', subgroup: 'Verbrauchsprofil', category: 'important' },
  { key: 'consumptionForecast.timeZone', section: 'advanced', subgroup: 'Zeitzonen', category: 'normal' },
  { key: 'victron.dryRun', section: 'operations', subgroup: 'Betriebsmodus', category: 'critical', helpText: 'Simulationsmodus: Entscheidungen werden berechnet, aber Hardware wird nicht aktiv gesteuert.' },
  { key: 'telemetry.sources.gridImportWatts', section: 'sources', subgroup: 'Live-Datenquellen', category: 'critical', helpText: 'Quelle fuer Netzbezug und Netzeinspeisung. Fuer die Steuerung typischerweise MQTT.' },
  { key: 'telemetry.sources.pvProductionWatts', section: 'sources', subgroup: 'Live-Datenquellen', category: 'important', helpText: 'Quelle fuer die PV-Leistung. Fuer E3/DC typischerweise Hager API.' },
  { key: 'telemetry.sources.batterySocPercent', section: 'sources', subgroup: 'Live-Datenquellen', category: 'critical', helpText: 'Quelle fuer den Akkuladestand. Fuer die Steuerung typischerweise MQTT.' },
  { key: 'decisionLog.retentionDays', section: 'operations', subgroup: 'Betrieb', category: 'normal', helpText: 'Wie lange Entscheidungsprotokolle gespeichert bleiben (mindestens 30 Tage). Wirkt nur mit eingeschaltetem Aufräumen.' },
  { key: 'decisionLog.cleanupEnabled', section: 'operations', subgroup: 'Betrieb', category: 'critical', helpText: 'Löscht Entscheidungen, die älter als die Log-Aufbewahrung sind, dauerhaft und in kleinen Portionen. Erst nach einer Sicherung einschalten.' },
  { key: 'decisionWorker.intervalSeconds', section: 'operations', subgroup: 'Betrieb', category: 'important', helpText: 'Intervall für den automatischen Entscheidungs-Worker im Hintergrund.' },
  { key: 'dashboard.autoRefreshIntervalSeconds', section: 'operations', subgroup: 'Betrieb', category: 'normal', helpText: 'Intervall für die automatische Aktualisierung der Dashboard-Daten. 0 deaktiviert die Automatik.' },
  { key: 'operations.alerts.enabled', section: 'operations', subgroup: 'Benachrichtigungen', category: 'important', helpText: 'Push-Nachricht an alle Geräte mit eingeschalteten Benachrichtigungen, wenn die gemeinsame Akkusteuerung 10 Minuten nicht steuert oder 15 Minuten ohne Plan läuft, 5 Minuten keine Victron-Messwerte kommen, weniger als 2 GB Speicher frei sind oder die Datensicherung älter als 36 Stunden ist. Erinnerung alle 6 Stunden, eine Meldung bei Entwarnung. Steuert keine Hardware.' },
  { key: 'notifications.workerFailureEmail.enabled', section: 'operations', subgroup: 'Benachrichtigungen', category: 'important', helpText: 'Versendet bei Worker-Fehlern automatisch eine E-Mail an den Betreiber.' },
  { key: 'notifications.workerFailureEmail.smtpHost', section: 'advanced', subgroup: 'SMTP', category: 'important' },
  { key: 'notifications.workerFailureEmail.smtpPort', section: 'advanced', subgroup: 'SMTP', category: 'normal' },
  { key: 'notifications.workerFailureEmail.smtpUsername', section: 'advanced', subgroup: 'SMTP', category: 'normal' },
  { key: 'notifications.workerFailureEmail.smtpPassword', section: 'advanced', subgroup: 'SMTP', category: 'critical', helpText: 'Geheimer SMTP-Zugang für den Versand von Fehlermails.' },
  { key: 'notifications.workerFailureEmail.fromAddress', section: 'advanced', subgroup: 'SMTP', category: 'important' },
  { key: 'notifications.workerFailureEmail.toAddress', section: 'advanced', subgroup: 'SMTP', category: 'important' },
  { key: 'notifications.workerFailureEmail.enableSsl', section: 'advanced', subgroup: 'SMTP', category: 'important' },
  { key: 'notifications.workerFailureEmail.subjectPrefix', section: 'advanced', subgroup: 'SMTP', category: 'normal' },
  { key: 'hagerEnergy.apiBaseUrl', section: 'advanced', subgroup: 'Hager OAuth & API', category: 'important' },
  { key: 'hagerEnergy.authorizationEndpoint', section: 'advanced', subgroup: 'Hager OAuth & API', category: 'important', helpText: 'Discovery-URL aus der Hager-Doku. Die Login- und Token-URL werden daraus automatisch gelesen.' },
  { key: 'hagerEnergy.redirectUri', section: 'advanced', subgroup: 'Hager OAuth & API', category: 'important', helpText: 'Muss exakt als Redirect URI in der Hager-App registriert sein.' },
  { key: 'hagerEnergy.apiKey', section: 'sources', subgroup: 'Hager Energy API', category: 'critical', helpText: 'Optionaler api_key Header gemaess Hager-Energy-OpenAPI, falls fuer deinen Client ausgegeben.' },
  { key: 'hagerEnergy.clientId', section: 'sources', subgroup: 'Hager Energy API', category: 'critical' },
  { key: 'hagerEnergy.clientSecret', section: 'sources', subgroup: 'Hager Energy API', category: 'critical', helpText: 'Leer lassen, wenn dein OAuth-Client ohne Secret arbeitet.' },
  { key: 'hagerEnergy.installationId', section: 'sources', subgroup: 'Hager Energy API', category: 'critical' },
  { key: 'homematic.enabled', section: 'sources', subgroup: 'Homematic', category: 'important' },
  { key: 'weishauptBiblockModbus.enabled', section: 'sources', subgroup: 'Weishaupt Biblock', category: 'important' },
  { key: 'weishauptBiblockModbus.host', section: 'sources', subgroup: 'Weishaupt Biblock', category: 'important' },
  { key: 'weishauptBiblockModbus.port', section: 'sources', subgroup: 'Weishaupt Biblock', category: 'normal' },
  { key: 'weishauptBiblockModbus.slaveId', section: 'sources', subgroup: 'Weishaupt Biblock', category: 'normal' },
  { key: 'weishauptBiblockModbus.pollingIntervalSeconds', section: 'sources', subgroup: 'Weishaupt Biblock', category: 'normal' },
  { key: 'weishauptBiblockModbus.sampleRetentionDays', section: 'sources', subgroup: 'Weishaupt Biblock', category: 'normal' },
  { key: 'weishauptHotWater.enabled', section: 'heating', subgroup: 'Weishaupt Warmwasser', category: 'critical' },
  { key: 'weishauptHeatingPause.enabled', section: 'heating', subgroup: 'Weishaupt Heizkreise', category: 'critical' },
  { key: 'weishauptHotWater.minimumPriceAdvantagePerKwh', section: 'heating', subgroup: 'Weishaupt Warmwasser', category: 'important' },
  { key: 'weishauptHotWater.extraEnergyPercent', section: 'heating', subgroup: 'Weishaupt Warmwasser', category: 'important' },
  { key: 'weishauptHotWater.demandHourLocal', section: 'heating', subgroup: 'Weishaupt Warmwasser', category: 'important' },
  { key: 'weishauptHotWater.initialHoldHours', section: 'heating', subgroup: 'Weishaupt Warmwasser', category: 'normal' },
  { key: 'weishauptHotWater.initialChargeMinutes', section: 'heating', subgroup: 'Weishaupt Warmwasser', category: 'normal' },
  { key: 'weishauptHotWater.pvSurplusWatts', section: 'heating', subgroup: 'Weishaupt Warmwasser', category: 'important' },
  { key: 'homematic.baseUrl', section: 'sources', subgroup: 'Homematic', category: 'important' },
  { key: 'homematic.apiToken', section: 'sources', subgroup: 'Homematic', category: 'critical', helpText: 'Token aus tokenregister.cgi der XML-API. Leer lassen behält einen vorhandenen geheimen Wert.' },
  { key: 'homematic.pollingIntervalSeconds', section: 'sources', subgroup: 'Homematic', category: 'normal' },
  { key: 'homematic.sampleRetentionDays', section: 'sources', subgroup: 'Homematic', category: 'normal' },
  { key: 'victron.host', section: 'sources', subgroup: 'Victron MQTT', category: 'critical' },
  { key: 'victron.port', section: 'sources', subgroup: 'Victron MQTT', category: 'important' },
  { key: 'victron.portalId', section: 'sources', subgroup: 'Victron MQTT', category: 'important' },
  { key: 'victron.keepAliveSeconds', section: 'advanced', subgroup: 'Victron Laufzeit', category: 'important' },
  { key: 'victron.staleAfterSeconds', section: 'advanced', subgroup: 'Victron Laufzeit', category: 'critical' },
  { key: 'victron.controlMode', section: 'control', subgroup: 'Victron Steuermodus', category: 'critical', helpText: 'External ESS nur nutzen, wenn im Cerbo ESS auf Externe Steuerung gestellt ist.' },
  { key: 'victron.externalEss.switchModeViaMqtt', section: 'control', subgroup: 'Victron Steuermodus', category: 'critical', helpText: 'Setzt den Cerbo-ESS-Modus per MQTT passend zum ausgewaehlten Steuermodus.' },
  { key: 'victron.batteryIdleThresholdWatts', section: 'control', subgroup: 'Hub4-Steuerung', category: 'critical', helpText: 'Unterhalb dieser Zielleistung werden Laden und Entladen per Hub4-Flags gesperrt.' },
  { key: 'victron.topics.gridPower', section: 'advanced', subgroup: 'MQTT-Lesethemen', category: 'normal' },
  { key: 'victron.topics.batterySoc', section: 'advanced', subgroup: 'MQTT-Lesethemen', category: 'normal' },
  { key: 'victron.topics.batteryPower', section: 'advanced', subgroup: 'MQTT-Lesethemen', category: 'normal' },
  { key: 'victron.topics.houseConsumption', section: 'advanced', subgroup: 'MQTT-Lesethemen', category: 'normal' },
  { key: 'victron.writeTopics.chargeDischargeSetpoint', section: 'advanced', subgroup: 'MQTT-Schreibthemen', category: 'critical' },
  { key: 'victron.writeTopics.hub4Mode', section: 'advanced', subgroup: 'MQTT-Schreibthemen', category: 'critical' },
  { key: 'victron.externalEss.phaseCount', section: 'advanced', subgroup: 'External ESS', category: 'critical' },
  { key: 'victron.externalEss.writeTopics.l1AcPowerSetpoint', section: 'advanced', subgroup: 'External ESS', category: 'critical' },
  { key: 'victron.externalEss.writeTopics.l2AcPowerSetpoint', section: 'advanced', subgroup: 'External ESS', category: 'important' },
  { key: 'victron.externalEss.writeTopics.l3AcPowerSetpoint', section: 'advanced', subgroup: 'External ESS', category: 'important' },
  { key: 'victron.writeTopics.disableCharge', section: 'advanced', subgroup: 'MQTT-Schreibthemen', category: 'critical' },
  { key: 'victron.writeTopics.disableFeedIn', section: 'advanced', subgroup: 'MQTT-Schreibthemen', category: 'critical' }
];

const requiredKeys = new Set(['battery.totalCapacityKwh']);
const electricityPriceOptions: SelectOption[] = [
  { title: 'Tibber', value: 'tibber' },
  { title: 'Octopus Deutschland (dynamicOctopus)', value: 'octopusGermany' },
  { title: 'Energy-Charts + eigener Tarifaufschlag', value: 'energyCharts' }
];
const timezoneOptions = [
  'Europe/Berlin',
  'UTC'
];
const telemetrySourceOptions: SelectOption[] = [
  { title: 'MQTT', value: 'victronMqtt' },
  { title: 'Hager API', value: 'hagerEnergyApi' }
];
const victronControlModeOptions: SelectOption[] = [
  { title: 'Normales ESS', value: 'normalEss' },
  { title: 'External ESS', value: 'externalEss' }
];
const fallbackMetadata: SettingMetadataDto[] = [
  {
    key: 'pvForecast.apiKey',
    displayName: 'Forecast.Solar API-Key',
    description: 'Optionaler API-Key für bezahlte Forecast.Solar Pläne.',
    group: 'Forecast',
    inputKind: 'password',
    unit: null,
    isSensitive: true,
    defaultValue: null
  }
];

const route = useRoute();
const activeSectionKey = ref<SectionKey>('control');
// The page's extended mode is the app-wide expert level, so the choice is made once for all views.
const showAdvanced = expertMode;
const searchQuery = ref('');
const highlightKey = ref<string | null>(null);
const recentStorageKey = 'efp-settings-recent';
const recentKeys = ref<string[]>(readRecentKeys());
const settings = ref<ControllerSettingResponseDto[]>([]);
const metadata = ref<GuiMetadataResponseDto | null>(null);
const status = ref<ControllerStatusResponseDto | null>(null);
const draftValues = ref<Record<string, string>>({});
const initialValues = ref<Record<string, string>>({});
const isLoading = ref(false);
const isSaving = ref(false);
const isStartingHagerEnergyAuthorization = ref(false);
const saveSuccess = ref(false);
const pageError = ref<UiError | null>(null);

const metadataByKey = computed(() => new Map([
  ...fallbackMetadata,
  ...(metadata.value?.settings ?? [])
].map((entry) => [entry.key, entry])));
const settingByKey = computed(() => new Map(settings.value.map((entry) => [entry.key, entry])));

const availableFields = computed(() => fieldDefinitions.filter((field) => metadataByKey.value.has(field.key)));
const visibleFields = computed(() => availableFields.value.filter(field => showAdvanced.value ||
  (isEverydaySetting(field.key) && !shouldRenderSensitive(field))));
const hiddenDirtyCount = computed(() => availableFields.value.filter(field =>
  !visibleFields.value.includes(field) && getDraftValue(field.key) !== initialValues.value[field.key]).length);

const sections = computed(() => sectionDefinitions
  .map((section) => ({
    ...section,
    fields: visibleFields.value.filter((field) => field.section === section.key)
  }))
  .filter((section) => section.fields.length > 0));

const sectionTitleByKey = new Map(sectionDefinitions.map(section => [section.key, section.title]));

// Search covers every setting, including expert ones, so nothing has to be found by clicking through sections.
const searchResults = computed(() => {
  const terms = searchQuery.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  if (!terms.length) return [];
  return availableFields.value
    .map(field => {
      const label = getFieldLabel(field).toLowerCase();
      const haystack = [label, getFieldDescription(field), field.subgroup, sectionTitleByKey.get(field.section) ?? '', field.key].join(' ').toLowerCase();
      if (!terms.every(term => haystack.includes(term))) return null;
      return { field, score: terms.reduce((sum, term) => sum + (label.includes(term) ? 2 : 1), 0) };
    })
    .filter((entry): entry is { field: FieldDefinition; score: number } => entry !== null)
    .sort((a, b) => b.score - a.score)
    .slice(0, 8)
    .map(entry => entry.field);
});

const recentFields = computed(() => recentKeys.value
  .map(key => availableFields.value.find(field => field.key === key))
  .filter((field): field is FieldDefinition => field !== undefined));

const activeSection = computed(() => sections.value.find((section) => section.key === activeSectionKey.value) ?? sections.value[0]);

const activeSubgroups = computed(() => {
  const groups = new Map<string, FieldDefinition[]>();

  for (const field of activeSection.value?.fields ?? []) {
    const existingFields = groups.get(field.subgroup) ?? [];
    existingFields.push(field);
    groups.set(field.subgroup, existingFields);
  }

  return Array.from(groups.entries()).map(([title, fields]) => ({ title, fields }));
});

const hasUnsavedChanges = computed(() => Object.keys(draftValues.value).some((key) => draftValues.value[key] !== initialValues.value[key]));
// An automatic reload after a deployment must not throw away what was typed but not saved.
watch(hasUnsavedChanges, (unsaved) => holdAppUpdate('settings-page', unsaved), { immediate: true });
onBeforeUnmount(() => holdAppUpdate('settings-page', false));

const validationErrors = computed(() => availableFields.value.flatMap(field =>
  getFieldErrors(field.key).map(error => `${getFieldLabel(field)}: ${error}`)));

const warningMessages = computed(() => {
  const warnings: string[] = [];
  const planningMaximum = getNumericDraftValue('battery.planningMaximumStateOfChargePercent');
  const keepAliveSeconds = getNumericDraftValue('victron.keepAliveSeconds');
  const staleAfterSeconds = getNumericDraftValue('victron.staleAfterSeconds');
  const decisionWorkerIntervalSeconds = getNumericDraftValue('decisionWorker.intervalSeconds');
  const victronControlMode = getDraftValue('victron.controlMode') || 'normalEss';

  if (planningMaximum !== null && planningMaximum > 98) {
    warnings.push('Das Planungsmaximum liegt über 98 %. Dadurch bleibt kaum Puffer für unerwarteten PV-Überschuss.');
  }

  if (keepAliveSeconds !== null && keepAliveSeconds < 5) {
    warnings.push('Ein sehr kurzes MQTT-KeepAlive kann unnötige Systemlast erzeugen.');
  }

  if (staleAfterSeconds !== null && staleAfterSeconds < 10) {
    warnings.push('Ein sehr kurzes Stale-Timeout kann zu häufigen Sicherheits-Fallbacks führen.');
  }

  if (victronControlMode === 'externalEss' && decisionWorkerIntervalSeconds !== null && decisionWorkerIntervalSeconds > 45) {
    warnings.push('External ESS erwartet regelmaessige Setpoints. Der Worker wird zur Laufzeit auf maximal 45 Sekunden begrenzt.');
  }

  if (victronControlMode === 'externalEss' && getDraftValue('victron.externalEss.switchModeViaMqtt') !== 'true') {
    warnings.push('External ESS ist gewaehlt, aber der Cerbo-ESS-Modus wird nicht per MQTT gesetzt. Stelle ihn manuell im Cerbo um oder aktiviere den MQTT-Umschalter.');
  }

  const provider = getDraftValue('electricityPrices.provider') || 'tibber';
  const accessKeys = provider === 'energyCharts' ? ['energyCharts.grossSurchargePerKwh'] : provider === 'octopusGermany' ? octopusAccessKeys() : ['tibber.accessToken'];
  if (accessKeys.some(key => !isSettingConfigured(key)))
    warnings.push('Zugang zur ausgewählten Strompreisquelle unvollständig. Unter Erweiterter Modus → Stromtarif & Prognosen einrichten.');
  return warnings;
});

const hagerEnergyAuthMessage = computed(() => {
  const value = typeof route.query.hagerEnergyAuth === 'string'
    ? route.query.hagerEnergyAuth
    : null;

  if (value === null) {
    return null;
  }

  if (value.startsWith('success=')) {
    return {
      type: 'success' as const,
      text: 'Hager Energy wurde autorisiert. Die Tokens wurden gespeichert.'
    };
  }

  if (value.startsWith('error=')) {
    return {
      type: 'error' as const,
      text: `Hager Energy Autorisierung fehlgeschlagen: ${decodeURIComponent(value.slice('error='.length))}`
    };
  }

  return null;
});

const canSave = computed(() => hasUnsavedChanges.value && validationErrors.value.length === 0 && !isSaving.value);

const summaryItems = computed(() => {
  const totalCapacity = getNumericDraftValue('battery.totalCapacityKwh');
  const planningMinimum = getNumericDraftValue('battery.planningMinimumStateOfChargePercent');
  const planningMaximum = getNumericDraftValue('battery.planningMaximumStateOfChargePercent');
  const targetEnd = getNumericDraftValue('battery.targetEndStateOfChargePercent');
  const usableCapacity = totalCapacity !== null && planningMinimum !== null && planningMaximum !== null
    ? totalCapacity * ((planningMaximum - planningMinimum) / 100)
    : null;

  return [
    { label: 'Mindestvorteil Akku', value: `${settingInputValue('decision.minimumSavingsPerKwh', getDraftValue('decision.minimumSavingsPerKwh')) || '–'} ct/kWh` },
    { label: 'Planungsbereich', value: planningMinimum !== null && planningMaximum !== null ? `${formatPercentValue(planningMinimum)} bis ${formatPercentValue(planningMaximum)}` : 'Nicht verfügbar' },
    { label: 'Nutzbare Planungskapazität', value: usableCapacity !== null ? `${formatDecimal(usableCapacity, 2)} kWh` : 'Nicht verfügbar' },
    { label: 'Ziel-SoC am Ende', value: targetEnd !== null ? formatPercentValue(targetEnd) : 'Nicht verfügbar' },
    { label: 'Simulationsmodus', value: getDraftValue('victron.dryRun') === 'true' ? 'Aktiv' : 'Inaktiv' },
    { label: 'Victron Steuerung', value: formatVictronControlMode(getDraftValue('victron.controlMode') || 'normalEss') },
    { label: 'ESS-Modus MQTT', value: getDraftValue('victron.externalEss.switchModeViaMqtt') === 'true' ? 'Aktiv' : 'Inaktiv' },
    { label: 'Netzquelle', value: formatTelemetrySource(getDraftValue('telemetry.sources.gridImportWatts') || 'victronMqtt') },
    { label: 'PV-Quelle', value: formatTelemetrySource(getDraftValue('telemetry.sources.pvProductionWatts') || 'victronMqtt') },
    { label: 'Stromanbieter', value: getDraftValue('electricityPrices.supplierName') || 'Nicht separat angegeben' },
    { label: 'Strompreisquelle', value: electricityPriceOptions.find(o => o.value === getDraftValue('electricityPrices.provider'))?.title ?? 'Tibber' },
    { label: 'Victron MQTT', value: status.value?.victronMqttStatus ?? 'Unbekannt' }
  ].filter(item => showAdvanced.value || ['Mindestvorteil Akku', 'Planungsbereich', 'Nutzbare Planungskapazität', 'Strompreisquelle'].includes(item.label));
});

const planningRangeStyle = computed(() => {
  const minimum = clampPercent(getNumericDraftValue('battery.minimumStateOfChargePercent') ?? 0);
  const planningMinimum = clampPercent(getNumericDraftValue('battery.planningMinimumStateOfChargePercent') ?? minimum);
  const planningMaximum = clampPercent(getNumericDraftValue('battery.planningMaximumStateOfChargePercent') ?? 100);
  const targetEnd = clampPercent(getNumericDraftValue('battery.targetEndStateOfChargePercent') ?? planningMinimum);

  return {
    '--hard-min': `${minimum}%`,
    '--planning-start': `${planningMinimum}%`,
    '--planning-width': `${Math.max(0, planningMaximum - planningMinimum)}%`,
    '--target-end': `${targetEnd}%`
  };
});

async function loadPageData(): Promise<void> {
  isLoading.value = true;
  pageError.value = null;

  try {
    const [settingsResponse, metadataResponse, statusResponse] = await Promise.all([
      fetchJson<ControllerSettingsResponseDto>('/api/settings'),
      fetchJson<GuiMetadataResponseDto>('/api/gui/metadata'),
      fetchJson<ControllerStatusResponseDto>('/api/status')
    ]);

    settings.value = settingsResponse.settings;
    metadata.value = metadataResponse;
    status.value = statusResponse;
    initializeDrafts();
    applySectionFromRoute();
    saveSuccess.value = false;
  } catch (error) {
    pageError.value = createUiError(error, 'Die Einstellungen konnten nicht geladen werden.');
  } finally {
    isLoading.value = false;
  }
}

function readRecentKeys(): string[] {
  try {
    const stored = JSON.parse(localStorage.getItem(recentStorageKey) ?? '[]') as unknown;
    return Array.isArray(stored) ? stored.filter((key): key is string => typeof key === 'string').slice(0, 6) : [];
  } catch {
    return [];
  }
}

function rememberFields(keys: string[]): void {
  recentKeys.value = [...keys, ...recentKeys.value.filter(key => !keys.includes(key))].slice(0, 6);
  try {
    localStorage.setItem(recentStorageKey, JSON.stringify(recentKeys.value));
  } catch {
    // Without storage the list only lasts for this visit.
  }
}

async function jumpToField(field: FieldDefinition): Promise<void> {
  if (!visibleFields.value.includes(field)) showAdvanced.value = true;
  activeSectionKey.value = field.section;
  searchQuery.value = '';
  rememberFields([field.key]);
  highlightKey.value = field.key;
  await nextTick();
  const element = document.getElementById(field.key);
  element?.scrollIntoView({ behavior: 'smooth', block: 'center' });
  element?.focus({ preventScroll: true });
  window.setTimeout(() => { if (highlightKey.value === field.key) highlightKey.value = null; }, 2500);
}

async function saveSettings(): Promise<void> {
  if (!canSave.value) {
    return;
  }

  isSaving.value = true;
  pageError.value = null;
  saveSuccess.value = false;

  try {
    // Credentials first: changing the selection must not race with saving the new supplier's access data.
    const changedKeys = Object.keys(draftValues.value).filter((key) => draftValues.value[key] !== initialValues.value[key])
      .sort((a, b) => Number(a === 'electricityPrices.provider') - Number(b === 'electricityPrices.provider'));
    rememberFields(changedKeys);

    for (const key of changedKeys) {
      const setting = getSettingOrFallback(key);
      const payload = createUpdatePayload(setting, draftValues.value[key]);

      if (payload === null) {
        continue;
      }

      await fetchJson<ControllerSettingResponseDto>(`/api/settings/${encodeURIComponent(key)}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
    }

    await loadPageData();
    saveSuccess.value = true;
  } catch (error) {
    pageError.value = createUiError(error, 'Die Einstellungen konnten nicht gespeichert werden.');
  } finally {
    isSaving.value = false;
  }
}

async function startHagerEnergyAuthorization(): Promise<void> {
  isStartingHagerEnergyAuthorization.value = true;
  pageError.value = null;

  try {
    const response = await fetchJson<HagerEnergyAuthorizationUrlResponseDto>('/api/hager-energy/oauth/authorize-url');
    window.location.assign(response.authorizationUrl);
  } catch (error) {
    pageError.value = createUiError(error, 'Die Hager-Energy-Autorisierung konnte nicht gestartet werden.');
  } finally {
    isStartingHagerEnergyAuthorization.value = false;
  }
}

function resetChanges(): void {
  draftValues.value = { ...initialValues.value };
  saveSuccess.value = false;
}

function setActiveSection(sectionKey: SectionKey): void {
  activeSectionKey.value = sectionKey;
}

function applySectionFromRoute(): void {
  const routeSection = typeof route.query.section === 'string'
    ? route.query.section
    : null;
  if (routeSection && sectionDefinitions.some(section => section.key === routeSection) &&
      !visibleFields.value.some(field => field.section === routeSection))
    showAdvanced.value = true;
  if (route.query.hagerEnergyAuth) {
    showAdvanced.value = true;
    activeSectionKey.value = 'sources';
  }
  const matchingSection = routeSection === null
    ? null
    : sections.value.find((section) => section.key === routeSection);

  if (matchingSection) {
    activeSectionKey.value = matchingSection.key;
    return;
  }

  ensureActiveSection();
}

function setBooleanDraft(key: string, value: boolean | null): void {
  draftValues.value[key] = value ? 'true' : 'false';
}

function getDraftValue(key: string): string {
  return draftValues.value[key] ?? '';
}

function getInputValue(field: FieldDefinition): string {
  return settingInputValue(field.key, getDraftValue(field.key));
}

function setInputValue(field: FieldDefinition, value: string | number | null): void {
  draftValues.value[field.key] = settingStoredValue(field.key, String(value ?? ''));
}

function inputPlaceholder(field: FieldDefinition): string | undefined {
  if (shouldRenderSensitive(field)) return secretPresentation(settingByKey.value.get(field.key)?.isConfigured ?? false).placeholder;
  if (field.key === 'octopus.accountNumber') return 'Kundennummer A-…';
  const defaultValue = metadataByKey.value.get(field.key)?.defaultValue;
  return defaultValue == null ? undefined : settingInputValue(field.key, defaultValue);
}

function getNumericDraftValue(key: string): number | null {
  const rawValue = getDraftValue(key).trim();

  if (rawValue === '') {
    return null;
  }

  const parsedValue = Number(rawValue.replace(',', '.'));

  return Number.isFinite(parsedValue) ? parsedValue : null;
}

// Octopus Germany signs in with e-mail and password; an API key only replaces them when it is the one configured.
function octopusAccessKeys(): string[] {
  const withApiKey = isSettingConfigured('octopus.apiKey') && !isSettingConfigured('octopus.email') && !isSettingConfigured('octopus.password');
  return withApiKey ? ['octopus.apiKey', 'octopus.accountNumber'] : ['octopus.email', 'octopus.password', 'octopus.accountNumber'];
}

function getFieldErrors(key: string): string[] {
  if (key === 'energyCharts.grossSurchargePerKwh' && !getDraftValue(key).trim() && getDraftValue('electricityPrices.provider') !== 'energyCharts') return [];
  const errors: string[] = numericControlErrors(key, getDraftValue(key));
  const numericValue = getNumericDraftValue(key);
  const provider = getDraftValue('electricityPrices.provider') || 'tibber';
  const requiredForProvider = provider === 'energyCharts' ? ['energyCharts.grossSurchargePerKwh'] : provider === 'octopusGermany'
    ? octopusAccessKeys() : ['tibber.accessToken'];
  const editingAccess = ['electricityPrices.provider', 'energyCharts.grossSurchargePerKwh', 'tibber.accessToken', 'octopus.apiKey', 'octopus.email', 'octopus.password', 'octopus.accountNumber']
    .some(accessKey => getDraftValue(accessKey) !== (initialValues.value[accessKey] ?? ''));
  if (editingAccess && requiredForProvider.includes(key) && !isSettingConfigured(key))
    errors.push('Für die ausgewählte Strompreisquelle erforderlich.');
  if (key === 'electricityPrices.provider' && !['tibber', 'octopusGermany', 'energyCharts'].includes(provider))
    errors.push('Bitte Tibber, Octopus Deutschland oder Energy-Charts auswählen.');

  if (requiredKeys.has(key) && !isSettingConfigured(key)) {
        errors.push('Diese Einstellung ist erforderlich.');
  }
  if (usesCents(key) && (numericValue === null || numericValue < 0))
    errors.push('Bitte einen gültigen, nicht negativen Preis in ct/kWh eingeben.');
  if (key === 'weishauptHotWater.minimumPriceAdvantagePerKwh' && numericValue !== null &&
      (numericValue < .01 || numericValue > 1))
    errors.push('Für Warmwasser sind 1 bis 100 ct/kWh zulässig.');

  switch (key) {
    case 'battery.totalCapacityKwh':
      if (numericValue !== null && numericValue <= 0) {
        errors.push('Die Kapazität muss größer als 0 sein.');
      }
      break;
    case 'battery.minimumStateOfChargePercent':
      if (numericValue !== null && (numericValue < 0 || numericValue > 100)) {
        errors.push('Der Minimum-SoC muss zwischen 0 und 100 liegen.');
      }
      break;
    case 'battery.planningMinimumStateOfChargePercent': {
      const minimum = getNumericDraftValue('battery.minimumStateOfChargePercent');
      if (numericValue !== null && minimum !== null && numericValue < minimum) {
        errors.push('Das Planungsminimum muss größer oder gleich dem harten Minimum sein.');
      }
      break;
    }
    case 'battery.planningMaximumStateOfChargePercent': {
      const planningMinimum = getNumericDraftValue('battery.planningMinimumStateOfChargePercent');
      if (numericValue !== null && numericValue > 100) {
        errors.push('Das Planungsmaximum darf höchstens 100 % betragen.');
      }
      if (numericValue !== null && planningMinimum !== null && numericValue <= planningMinimum) {
        errors.push('Das Planungsmaximum muss größer als das Planungsminimum sein.');
      }
      break;
    }
    case 'battery.targetEndStateOfChargePercent': {
      // Retained legacy value, deliberately independent of today's planning boundaries.
      break;
    }
    case 'battery.roundTripEfficiencyPercent':
      if (numericValue !== null && (numericValue <= 0 || numericValue > 100)) {
        errors.push('Der Wirkungsgrad muss größer als 0 und höchstens 100 % sein.');
      }
      break;
    case 'battery.maximumChargePowerWatts':
    case 'battery.maximumDischargePowerWatts':
      if (numericValue !== null && numericValue <= 0) {
        errors.push('Die Leistung muss größer als 0 sein.');
      }
      break;
  }

  if (key === 'victron.controlMode') {
    const controlMode = getDraftValue(key);
    if (controlMode !== 'normalEss' && controlMode !== 'externalEss') {
      errors.push('Der Victron-Steuermodus muss Normales ESS oder External ESS sein.');
    }
  }

  if (key === 'victron.externalEss.phaseCount' && numericValue !== null && (numericValue < 1 || numericValue > 3 || !Number.isInteger(numericValue))) {
    errors.push('External ESS Phasen muss 1, 2 oder 3 sein.');
  }

  return errors;
}

function shouldRenderSwitch(field: FieldDefinition): boolean {
  const metadataEntry = metadataByKey.value.get(field.key);
  const currentValue = getDraftValue(field.key) || metadataEntry?.defaultValue || '';

  return currentValue === 'true' || currentValue === 'false' || metadataEntry?.inputKind === 'boolean';
}

function shouldRenderNumber(field: FieldDefinition): boolean {
  return metadataByKey.value.get(field.key)?.inputKind === 'number';
}

function shouldRenderTelemetrySourceSelect(field: FieldDefinition): boolean {
  return field.key.startsWith('telemetry.sources.');
}

function shouldRenderVictronControlModeSelect(field: FieldDefinition): boolean {
  return field.key === 'victron.controlMode';
}

function shouldRenderSensitive(field: FieldDefinition): boolean {
  return metadataByKey.value.get(field.key)?.isSensitive === true || settingByKey.value.get(field.key)?.isSensitive === true;
}

function getFieldLabel(field: FieldDefinition): string {
  if (field.key === 'decision.minimumSavingsPerKwh') return 'Mindestvorteil für den Akku';
  if (field.key === 'weishauptHotWater.minimumPriceAdvantagePerKwh') return 'Mindestvorteil für Warmwasser';
  return metadataByKey.value.get(field.key)?.displayName ?? field.key;
}

function getFieldDescription(field: FieldDefinition): string {
  if (field.key === 'weishauptHotWater.minimumPriceAdvantagePerKwh') return 'Eigene Schwelle nur für Warmwasser: erforderlicher Vorteil gegenüber späterem Nachheizen, nach geschätztem Mehrverbrauch. Eingabe 1 bis 100 ct/kWh. Keine gemessene Ersparnis.';
  if (field.key === 'gridFeedIn.compensationPricePerKwh') return 'Vergütung für eingespeisten Strom in ct/kWh. Einmal passend zum Einspeisevertrag einrichten.';
  if (field.key === 'battery.targetEndStateOfChargePercent') return 'Kompatibilitätswert. Der aktuelle Optimierer hält am Ende des Prognosezeitraums keine zusätzliche Endreserve.';
  return field.helpText ?? metadataByKey.value.get(field.key)?.description ?? '';
}

function getGroupDescription(groupTitle: string): string {
  switch (groupTitle) {
    case 'Wirtschaftliche Steuerung':
      return 'Preise werden hier in Cent je kWh eingegeben. Die Akku-Schwelle ist unabhängig von der Warmwasser-Schwelle.';
    case 'Betrieb':
      return 'Zentrale Intervalle für Worker, Dashboard und Protokollierung.';
    case 'Benachrichtigungen':
      return 'Nur der Hauptschalter. SMTP-Details liegen unter Erweitert.';
    case 'Hub4-Steuerung':
      return 'Schwellenwerte für echten Victron-Stillstand ohne unbeabsichtigtes Laden oder Entladen.';
    case 'Victron Steuermodus':
      return 'Waehlt, ob Victron selbst ESS regelt oder der Controller im Cerbo-Modus Externe Steuerung die Hub4-Setpoints fuehrt.';
    case 'Live-Datenquellen':
      return 'Legt fest, aus welchem System die Steuerung Netz, PV und SoC liest.';
    case 'External ESS':
      return 'Setpoints fuer den Cerbo-ESS-Modus Externe Steuerung. Bei dreiphasigen Anlagen Phasenanzahl auf 3 setzen.';
    case 'MQTT-Lesethemen':
    case 'MQTT-Schreibthemen':
      return 'Technische Topic-Zuordnung. Normalerweise nur ändern, wenn sich das Victron-MQTT-Schema ändert.';
    case 'SMTP':
      return 'Technische Versandparameter für Worker-Fehlermails.';
    case 'Homematic':
      return 'Liest Raumklima und Ventilstellungen nur lesend aus der CCU. Kein Einfluss auf die Akkusteuerung.';
    default:
      return '';
  }
}

function formatTelemetrySource(value: string): string {
  return telemetrySourceOptions.find((option) => option.value === value)?.title ?? value;
}

function formatVictronControlMode(value: string): string {
  return victronControlModeOptions.find((option) => option.value === value)?.title ?? value;
}

function isEmphasizedGroup(groupTitle: string): boolean {
  return groupTitle === 'Betrieb' ||
    groupTitle === 'Betriebsmodus' ||
    groupTitle === 'Victron Steuermodus' ||
    groupTitle === 'Hub4-Steuerung' ||
    groupTitle === 'Live-Datenquellen' ||
    groupTitle === 'Benachrichtigungen';
}

function getSettingOrFallback(key: string): ControllerSettingResponseDto {
  const setting = settingByKey.value.get(key);
  const metadataEntry = metadataByKey.value.get(key);

  if (setting) {
    return setting;
  }

  return {
    key,
    value: null,
    isSensitive: metadataEntry?.isSensitive ?? false,
    isConfigured: false,
    updatedAtUtc: new Date().toISOString()
  };
}

function isSettingConfigured(key: string): boolean {
  const setting = settingByKey.value.get(key);
  const draftValue = getDraftValue(key).trim();

  if (!setting) {
    return draftValue !== '';
  }

  if (setting.isSensitive) {
    return setting.isConfigured || draftValue !== '';
  }

  return draftValue !== '';
}

function initializeDrafts(): void {
  const nextDrafts: Record<string, string> = {};

  for (const [key, metadataEntry] of metadataByKey.value.entries()) {
    const setting = settingByKey.value.get(key);
    const value = setting?.value ?? metadataEntry.defaultValue ?? '';
    nextDrafts[key] = setting?.isSensitive || (['octopus.accountNumber', 'electricityPrices.supplierName', 'energyCharts.grossSurchargePerKwh'].includes(key) && value === 'not-configured') ? '' : value;
  }

  draftValues.value = nextDrafts;
  initialValues.value = { ...nextDrafts };
}

function ensureActiveSection(): void {
  if (!sections.value.some((section) => section.key === activeSectionKey.value)) {
    activeSectionKey.value = sections.value[0]?.key ?? 'battery';
  }
}

async function fetchJson<TResponse>(url: string, requestInit?: RequestInit): Promise<TResponse> {
  const response = await fetch(url, requestInit);

  if (!response.ok) {
    const error = (await response.json().catch(() => null)) as SettingsErrorDto | null;
    throw new Error(createApiErrorMessage(url, response.status, error));
  }

  return (await response.json()) as TResponse;
}

function createApiErrorMessage(url: string, status: number, error: SettingsErrorDto | null): string {
  const message = error?.exceptionMessage ?? error?.message ?? `Der API-Request ist mit HTTP ${status} fehlgeschlagen.`;
  const apiMessage = error?.message && error.message !== message ? `\nAPI-Meldung: ${error.message}` : '';
  const exceptionType = error?.exceptionType ? `\nException: ${error.exceptionType}` : '';
  const traceId = error?.traceId ? `\nTraceId: ${error.traceId}` : '';

  return `${message}\nURL: ${url}\nHTTP-Status: ${status}${apiMessage}${exceptionType}${traceId}`;
}

function createUiError(error: unknown, fallbackMessage: string): UiError {
  if (!(error instanceof Error)) {
    return {
      message: fallbackMessage,
      details: fallbackMessage
    };
  }

  const [message, ...detailLines] = error.message.split('\n');

  return {
    message,
    details: detailLines.length > 0 ? detailLines.join('\n') : error.message
  };
}

function createUpdatePayload(setting: ControllerSettingResponseDto, rawValue: string): UpdateControllerSettingRequestDto | null {
  return settingUpdatePayload(setting, rawValue);
}

function formatPercentValue(value: number): string {
  return `${formatDecimal(value, 1)} %`;
}

function formatDecimal(value: number, digits: number): string {
  return new Intl.NumberFormat('de-DE', {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits
  }).format(value);
}

function clampPercent(value: number): number {
  return Math.max(0, Math.min(100, value));
}

onMounted(() => {
  void loadPageData();
});

watch(() => route.query.section, () => {
  applySectionFromRoute();
});
watch(showAdvanced, ensureActiveSection);
</script>

<template>
  <v-container class="settings-page" fluid>
    <header class="settings-header">
      <div>
        <span class="settings-header__eyebrow">Konfiguration</span>
        <h1>Einstellungen</h1>
        <p>Im Alltag Steuerungswerte anpassen. Einrichtung und Zugangsdaten bleiben im erweiterten Modus.</p>
      </div>

      <div class="settings-header__meta">
        <v-chip
          class="settings-header__state-chip"
          :class="hasUnsavedChanges ? 'settings-header__state-chip--dirty' : 'settings-header__state-chip--saved'"
          size="small"
          variant="flat"
        >
          {{ hasUnsavedChanges ? 'Ungespeichert' : 'Gespeichert' }}
        </v-chip>
        <span>Änderungen werden beim nächsten Entscheidungszyklus aktiv. Verbindungswerte können einen Reconnect erfordern.</span>
      </div>
    </header>

    <section class="settings-mode" aria-label="Umfang der Einstellungen">
      <div>
        <strong>{{ showAdvanced ? 'Erweiterter Modus' : 'Alltagssteuerung' }}</strong>
        <p>{{ showAdvanced ? 'Zusätzlich sichtbar: Einrichtung, Zugangsdaten und technische Einstellungen.' : 'Sichtbar: Ladestrategie, Batteriegrenzen und Warmwasser. Keine Einrichtung nötig, um Steuerungswerte anzupassen.' }}</p>
      </div>
      <v-switch
        v-model="showAdvanced"
        label="Erweiterter Modus"
        color="primary"
        hide-details
        inset
        :disabled="isSaving"
      />
    </section>
    <section class="settings-search" aria-label="Einstellungen durchsuchen">
      <v-text-field
        v-model="searchQuery"
        prepend-inner-icon="mdi-magnify"
        label="Einstellung suchen, z. B. Ladegrenze, Tibber, Wallbox"
        clearable
        hide-details
        density="comfortable"
        variant="outlined"
        @keydown.enter="searchResults[0] && jumpToField(searchResults[0])"
      />
      <ul v-if="searchQuery" class="settings-search__results" aria-label="Suchtreffer">
        <li v-for="field in searchResults" :key="field.key">
          <button type="button" @click="jumpToField(field)">
            <strong>{{ getFieldLabel(field) }}</strong>
            <span>{{ sectionTitleByKey.get(field.section) }} · {{ field.subgroup }}<template v-if="!isEverydaySetting(field.key)"> · Experte</template></span>
          </button>
        </li>
        <li v-if="!searchResults.length" class="settings-search__empty">Keine passende Einstellung gefunden.</li>
      </ul>
      <div v-else-if="recentFields.length" class="settings-search__recent">
        <span>Zuletzt verwendet:</span>
        <button v-for="field in recentFields" :key="field.key" type="button" @click="jumpToField(field)">{{ getFieldLabel(field) }}</button>
      </div>
    </section>

    <v-alert v-if="hiddenDirtyCount > 0" class="mb-4" type="info" variant="tonal">
      {{ hiddenDirtyCount }} Änderung(en) im erweiterten Modus sind noch ungespeichert und werden beim Speichern mit übernommen.
      <v-btn variant="text" size="small" @click="showAdvanced = true">Erweiterte Werte anzeigen</v-btn>
    </v-alert>

    <div v-if="isLoading" class="loading-panel">
      <v-progress-circular indeterminate color="primary" size="24" />
      <span>Einstellungen werden geladen...</span>
    </div>

    <v-alert v-if="pageError" class="mb-4" type="error" variant="tonal">
      {{ pageError.message }}
      <v-expansion-panels v-if="pageError.details" class="error-details" variant="accordion">
        <v-expansion-panel title="Fehlerdetails anzeigen">
          <v-expansion-panel-text>
            <pre>{{ pageError.details }}</pre>
          </v-expansion-panel-text>
        </v-expansion-panel>
      </v-expansion-panels>
    </v-alert>

    <v-alert v-if="status?.victronMqttLastError" class="mb-4" type="warning" variant="tonal">
      {{ status.victronMqttLastError }}
      <SettingQuickFix v-if="status.victronMqttMissingSettings?.length" :keys="status.victronMqttMissingSettings" @saved="loadPageData" />
    </v-alert>

    <v-alert v-if="saveSuccess" class="mb-4" type="success" variant="tonal">
      Einstellungen wurden gespeichert.
    </v-alert>

    <v-alert v-if="hagerEnergyAuthMessage" class="mb-4" :type="hagerEnergyAuthMessage.type" variant="tonal">
      {{ hagerEnergyAuthMessage.text }}
    </v-alert>

    <v-alert v-if="validationErrors.length > 0" class="mb-4" type="error" variant="tonal">
      <strong>Bitte pruefen</strong>
      <ul class="message-list">
        <li v-for="error in validationErrors" :key="error">{{ error }}</li>
      </ul>
      <v-btn v-if="!showAdvanced" variant="text" size="small" @click="showAdvanced = true">Auch erweiterte Werte prüfen</v-btn>
    </v-alert>

    <v-alert v-if="warningMessages.length > 0" class="mb-4" type="warning" variant="tonal">
      <strong>Hinweise</strong>
      <ul class="message-list">
        <li v-for="warning in warningMessages" :key="warning">{{ warning }}</li>
      </ul>
      <v-btn v-if="!showAdvanced" variant="text" size="small" @click="showAdvanced = true">Einrichtung anzeigen</v-btn>
    </v-alert>

    <div class="settings-layout" :class="{ 'settings-layout--disabled': isLoading }">
      <nav class="section-nav" aria-label="Einstellungsbereiche">
        <span class="section-nav__title">Bereiche</span>
        <button
          v-for="section in sections"
          :key="section.key"
          class="section-nav__item"
          :class="{ 'section-nav__item--active': activeSectionKey === section.key }"
          type="button"
          @click="setActiveSection(section.key)"
        >
          <strong>{{ section.title }}</strong>
        </button>
      </nav>

      <main v-if="activeSection" class="settings-content">
        <section class="section-panel">
          <div class="section-panel__header">
            <div>
              <h2>{{ activeSection.title }}</h2>
              <p>{{ activeSection.description }}</p>
            </div>
          </div>

          <div v-if="activeSection.key === 'battery'" class="planning-range" :style="planningRangeStyle">
            <div class="planning-range__labels">
              <span>Hartes Minimum {{ formatPercentValue(getNumericDraftValue('battery.minimumStateOfChargePercent') ?? 0) }}</span>
              <span>Planung {{ formatPercentValue(getNumericDraftValue('battery.planningMinimumStateOfChargePercent') ?? 0) }} - {{ formatPercentValue(getNumericDraftValue('battery.planningMaximumStateOfChargePercent') ?? 0) }}</span>
              <span v-if="showAdvanced">Endreserve-Kompatibilitätswert {{ formatPercentValue(getNumericDraftValue('battery.targetEndStateOfChargePercent') ?? 0) }}</span>
            </div>
            <div class="planning-range__track" aria-hidden="true">
              <span class="planning-range__hard-min" />
              <span class="planning-range__window" />
              <span v-if="showAdvanced" class="planning-range__target" />
            </div>
            <p>Planungsgrenzen nutzt der Forecast. Harte Grenzen gelten als Sicherheitsrahmen.</p>
          </div>

          <div v-for="group in activeSubgroups" :key="group.title" class="setting-group"
            :class="{ 'setting-group--emphasized': isEmphasizedGroup(group.title) }">
            <h3>{{ group.title }}</h3>
            <p v-if="getGroupDescription(group.title)" class="setting-group__description">
              {{ getGroupDescription(group.title) }}
            </p>

            <div v-if="showAdvanced && group.title === 'Hager Energy API'" class="setting-group__actions">
              <v-btn
                color="primary"
                prepend-icon="mdi-login"
                :loading="isStartingHagerEnergyAuthorization"
                :disabled="isStartingHagerEnergyAuthorization || hasUnsavedChanges"
                @click="startHagerEnergyAuthorization"
              >
                Mit Hager Energy verbinden
              </v-btn>
              <span>Vorher Client-ID, Discovery-URL und Redirect URI speichern.</span>
            </div>

            <div class="setting-rows">
              <div
                v-for="field in group.fields"
                :key="field.key"
                class="setting-row"
                :class="{
                  'setting-row--highlight': highlightKey === field.key,
                  'setting-row--important': field.category === 'important',
                  'setting-row--critical': field.category === 'critical'
                }"
              >
                <div class="setting-row__copy">
                  <label class="setting-row__label" :for="field.key">{{ getFieldLabel(field) }}</label>
                  <p>{{ getFieldDescription(field) }}</p>
                  <span v-if="shouldRenderSensitive(field)" class="credential-state">
                    {{ getDraftValue(field.key).trim() ? 'Neuer Wert (ungespeichert)' : settingByKey.get(field.key)?.isConfigured ? 'Gespeichert' : 'Nicht eingerichtet' }}
                  </span>
                  <small v-if="field.category === 'critical'">Sicherheitsrelevant: Bitte Wert bewusst setzen.</small>
                  <small v-else-if="field.category === 'important'">Beeinflusst die Planung und Entscheidungen.</small>
                </div>

                <div class="setting-row__input">
                  <v-switch
                    v-if="shouldRenderSwitch(field)"
                    :id="field.key"
                    :model-value="getDraftValue(field.key) === 'true'"
                    color="primary"
                    density="compact"
                    hide-details="auto"
                    inset
                    :label="getDraftValue(field.key) === 'true' ? 'Aktiv' : 'Inaktiv'"
                    @update:model-value="setBooleanDraft(field.key, $event)"
                  />

                  <v-select
                    v-else-if="field.key === 'electricityPrices.provider' || shouldRenderTelemetrySourceSelect(field)"
                    :id="field.key"
                    v-model="draftValues[field.key]"
                    :items="field.key === 'electricityPrices.provider' ? electricityPriceOptions : telemetrySourceOptions"
                    item-title="title"
                    item-value="value"
                    :error-messages="getFieldErrors(field.key)"
                    density="comfortable"
                    hide-details="auto"
                    variant="outlined"
                  />

                  <v-select
                    v-else-if="shouldRenderVictronControlModeSelect(field)"
                    :id="field.key"
                    v-model="draftValues[field.key]"
                    :items="victronControlModeOptions"
                    item-title="title"
                    item-value="value"
                    :error-messages="getFieldErrors(field.key)"
                    density="comfortable"
                    hide-details="auto"
                    variant="outlined"
                  />

                  <v-select
                    v-else-if="field.inputMode === 'timezone'"
                    :id="field.key"
                    v-model="draftValues[field.key]"
                    :items="timezoneOptions"
                    :error-messages="getFieldErrors(field.key)"
                    density="comfortable"
                    hide-details="auto"
                    variant="outlined"
                  />

                  <v-text-field
                    v-else
                    :id="field.key"
                    :model-value="getInputValue(field)"
                    @update:model-value="setInputValue(field, $event)"
                    :type="shouldRenderSensitive(field) ? 'password' : shouldRenderNumber(field) ? 'number' : 'text'"
                    :suffix="usesCents(field.key) ? 'ct/kWh' : metadataByKey.get(field.key)?.unit ?? undefined"
                    :placeholder="inputPlaceholder(field)"
                    persistent-placeholder
                    :autocomplete="shouldRenderSensitive(field) ? 'new-password' : undefined"
                    :hint="shouldRenderSensitive(field) ? secretPresentation(settingByKey.get(field.key)?.isConfigured ?? false).hint : undefined"
                    :persistent-hint="shouldRenderSensitive(field)"
                    :step="shouldRenderNumber(field) ? 'any' : undefined"
                    :error-messages="getFieldErrors(field.key)"
                    density="comfortable"
                    hide-details="auto"
                    variant="outlined"
                  />
                </div>
              </div>
            </div>
          </div>
          <FixedTariffEditor v-if="activeSection.key === 'forecast'" />
          <DynamicTariffComparison v-if="activeSection.key === 'forecast'" />
          <SiteAddressCard v-if="activeSection.key === 'forecast'" />
          <PvForecastCorrection v-if="activeSection.key === 'forecast'" />
          <PriceForecastAccuracy v-if="activeSection.key === 'forecast'" />
        </section>
      </main>

      <aside class="summary-panel">
      <div class="summary-panel__header">
        <h2>Zusammenfassung</h2>
        <p>Aktueller Planungsrahmen und Betriebsstatus.</p>
        </div>

        <div class="summary-list">
          <div v-for="item in summaryItems" :key="item.label" class="summary-item">
            <span>{{ item.label }}</span>
            <strong>{{ item.value }}</strong>
          </div>
        </div>
      </aside>
    </div>

    <div class="action-bar">
      <div class="action-bar__copy">
        <strong>{{ hasUnsavedChanges ? 'Änderungen vorhanden' : 'Alles gespeichert' }}</strong>
        <span>Speichern schreibt die Werte in die Controller-Datenbank.</span>
      </div>

      <div class="action-bar__buttons">
        <v-btn variant="text" :disabled="isSaving || !hasUnsavedChanges" @click="resetChanges">Zurücksetzen</v-btn>
        <v-btn variant="text" :disabled="isLoading || isSaving" @click="loadPageData">Neu laden</v-btn>
        <v-btn color="primary" :disabled="!canSave" :loading="isSaving" prepend-icon="mdi-content-save" @click="saveSettings">Einstellungen speichern</v-btn>
      </div>
    </div>
  </v-container>
</template>

<style scoped src="./SettingsPage.css"></style>

