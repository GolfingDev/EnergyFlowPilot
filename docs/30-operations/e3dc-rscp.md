# Lokalen E3/DC-Zugriff prüfen

Die bestehende Hager-Cloud-Anbindung liest Telemetrie. Ein OAuth-Token für die Cloud bestätigt keinen lokalen RSCP-Zugang und keine Schreibrechte.

## Akkuwerte in den Live-Samples

Leistung und Ladestand des E3/DC-Akkus in jedem gespeicherten Live-Sample (Dashboard, Rückblick, Ersparnis) stammen aus der neuesten vorhandenen Messung, höchstens 5 Minuten alt:

- **lokale RSCP-Messung der gemeinsamen Ausführung:** jede Sekunde, solange sie steuert;
- **lokale RSCP-Messung der gemeinsamen Vorschau:** alle 30 s;
- **Hager-Cloud:** standardmäßig alle 60 s.

Die Cloud allein zeigte ein beendetes Laden bis zu einer Minute lang weiter als Laden (Abnahme vom 2026-11-04). Der Speicherpfad liest dafür nur bereits vorliegende Messungen und spricht den E3/DC nie selbst an. Die PV-Erzeugung des E3/DC und der aus dem Netz geladene Anteil im Verbrauchsprofil kommen weiterhin aus der Cloud.

Die Open-Source-Projekte [python-e3dc](https://github.com/fsantini/python-e3dc) und [E3DC-Control](https://github.com/Eba-M/E3DC-Control) implementieren lokale RSCP-Steuerbefehle, unter anderem Leistungsgrenzen und Betriebsmodi. Das ist ein Beleg für Protokollfunktionen, keine Kompatibilitätszusage für das installierte Gerät oder dessen Firmware.

## Voraussetzungen vor Ort

- E3/DC-Modell und Firmware ermitteln.
- Lokale Geräteadresse und aktivierten RSCP-Zugang prüfen; typischer TCP-Port ist 5033.
- RSCP-Passwort bzw. Verschlüsselungsschlüssel und Benutzerzugang lokal bereitstellen. Keine Zugangsdaten in Chat, Diagnoseausgabe oder Git ablegen.

Auf dem Raspberry Pi im selben Netz lässt sich zunächst ausschließlich die TCP-Erreichbarkeit prüfen:

```bash
python3 scripts/diagnostics/check-e3dc-rscp.py <lokale-e3dc-adresse>
```

Die Prüfung öffnet und schließt nur eine TCP-Verbindung, ohne Anwendungsdaten zu senden. Ein erfolgreicher TCP-Verbindungsaufbau bestätigt weder RSCP-Anmeldung noch Schreibfähigkeit. Danach sind zunächst authentifizierte Leseabfragen von Gerätedaten, Betriebsmodus und Leistungsgrenzen erforderlich. Das Skript führt diese nicht aus.

## Noch ausstehende Schreibprüfung

Am 23.10.2026 wurde ein authentifizierter lokaler RSCP-Lesezugriff auf die physische Anlage erfolgreich durchgeführt. Status, Firmware, Systemeigenschaften, Leistungsgrenzen und Notstromreserve konnten gelesen werden. Zugangsdaten werden hier nicht dokumentiert. Die ersten ausdrücklich beauftragten Ladetests wurden wegen ausbleibender E3/DC-Ladung abgebrochen. Ein weiterer Test bestätigte anschließend gleichzeitige Ladung beider Speicher, endete jedoch vorzeitig wegen eines Kommunikationsfehlers (siehe unten). Die spaeter implementierte gemeinsame Steuerung ist unten beschrieben; ihr aktueller Betriebszustand steht im Abschnitt „Betriebszustand“ am Ende.

Ausgelesener Stand (Momentaufnahme, vor Steuerung erneut prüfen):

- Firmware: `S10_2026_027`.
- Installierte Batteriekapazität laut Systemeigenschaften: 16.632 Wh. Die zunächst genannten 12 kWh wurden anschließend durch eine detaillierte Leseabfrage ergänzt (siehe unten); installierte Kapazität und nutzbare Energie sind zu unterscheiden.
- Gemeldete maximale Lade- und Entladeleistung: jeweils 3.000 W.
- Gespeicherte Lade- und Entladegrenzen: jeweils 1.500 W; `EMS_POWER_LIMITS_USED` ist jedoch `false`. Die gespeicherten Werte sind deshalb keine bestätigten aktiven Grenzen.
- Wetterbasierte Ladung und Stromsparfunktion sind aktiviert.
- Notstromreserve: 1.513 Wh; der vom Gerät gemeldete Prozentwert liegt bei etwa 10,8 %. Dessen Bezugsgröße ist gerätespezifisch und darf nicht ungeprüft auf die 12 kWh Planungskapazität übertragen werden.

### Detaillierte Kapazitätsabfrage am 23.10.2026, 19:01 Uhr (Europe/Berlin)

- Batterieindex 0: `BJ-DCB06B-AA`, drei DCB-Module.
- `BAT_DESIGN_CAPACITY`: 330 Ah; `BAT_DESIGN_VOLTAGE`: 50,4 V. Das ergibt die gemeldeten 16.632 Wh installierte Nennenergie.
- `BAT_USABLE_CAPACITY`: 278,0607 Ah. Mit der Nennspannung ergibt sich rechnerisch eine nutzbare Energie von **14.014,26 Wh**; dieser Wert stimmt mit `SE_PARAM_EP_RESERVE_MAX_W` überein.
- Abzüglich der unverändert eingestellten Notstromreserve von 1.513 Wh verbleiben rechnerisch **12.501,26 Wh** für den regulären Betrieb zwischen Reserve und Vollladung. Das ist ein aus Gerätemeldungen berechneter Energieumfang, keine gemessene AC-Entladeenergie; Umwandlungsverluste sind zusätzlich zu berücksichtigen.
- `BAT_RSOC`: 10,8864 %, EMS-Anzeige: 10 %. `BAT_USABLE_REMAINING_CAPACITY`: 30,2707 Ah. Der Speicher liegt damit ungefähr an der Notstromreserve; die 12,50 kWh sind nicht die momentan verfügbare Restenergie.
- Batteriemodul-Spezifikation: 4.500 W Lade-/Entladeleistung; EMS-Systemgrenzen bestätigen jedoch jeweils **3.000 W**. Für Steuerbefehle gilt die kleinere Systemgrenze, nicht die höhere Modulspezifikation.

Für die gemeinsame Planung sollen Kapazität, Reserve und gültige Leistungsgrenzen aus aktuellen Gerätewerten übernommen werden. Entweder werden 14,014 kWh mit separater Reserve von 1,513 kWh modelliert oder rund 12,501 kWh oberhalb der Reserve; die Reserve darf nicht doppelt abgezogen werden. Die bisherige pauschale Angabe von 12 kWh ist kein fest hinterlegter Geräteparameter.

### Abgebrochener Ladetest am 23.10.2026, 19:08 Uhr (Europe/Berlin)

Beauftragt waren fünf Minuten Netzladung mit jeweils 500 W für beide Akkus. Vorher waren beide Batterieleistungen 0 W und keine manuelle Victron-Ladung aktiv. Der laufende Controller wurde über seine vorhandene HTTP-API erreicht; der Victron-MQTT-Zugang lieferte nach einer Keepalive-Abfrage frische Messwerte.

Zuerst wurde ausschließlich E3/DC über `EMS_REQ_SET_POWER` mit temporärem Modus 4 (`grid_charge`) und 500 W angesprochen. Datentypen: Modus `UChar8`, Leistung `Int32`. Der Befehl wurde während einer Anlaufbeobachtung etwa alle zwei Sekunden erneuert. Die Antwort war `EMS_SET_POWER`, `Uint32`, Wert 97; die gemessene Batterieleistung blieb über etwa 18 Sekunden bei 0 W. Diese Antwort bestätigt keine tatsächlich umgesetzte 500-W-Ladung.

Deshalb wurde vor dem Start der manuellen Victron-Ladung abgebrochen. Beide Akkus wurden nicht fünf Minuten gemeinsam geladen. Anschließend bestätigte E3/DC den temporären Automatikbefehl (Modus 0, Leistung 0) mit Antwortwert 0. Rücklesung bestätigte unveränderte Leistungs-/Wetterregelungseinstellungen und Notstromreserve. Beide Batterieleistungen lagen danach bei 0 W; keine manuelle Victron-Ladung war aktiv.

Die anschließende reine Leseprüfung meldete `EMS_USED_CHARGE_LIMIT = 97 W`, Batterie- und DC/DC-Ladegrenzen jeweils 3.000 W, gespeicherte Benutzerladegrenze 1.500 W und deaktivierte Sperrzeiten. Die Ursache der effektiven 97-W-Grenze und des ausbleibenden Ladestarts ist noch nicht geklärt. Wetterregelung, dauerhafte Leistungsgrenzen und Reserven wurden für den Test nicht geändert. Vor weiterer Inbetriebnahme sind die effektive Begrenzung und die für diese Firmware passende Netzladefunktion zu klären.

Nach der vom Betreiber gemeldeten AI360-Abschaltung zeigte die Leseprüfung weiterhin 97 W effektive Ladegrenze und aktivierte wetterbasierte Ladung. Auf ausdrücklichen Wunsch wurde der Test am 23.10.2026 um 19:11 Uhr wiederholt. Der gleiche temporäre 500-W-Netzladebefehl ergab erneut Antwortwert 97; nach rund zwölf Sekunden wurde wegen gemessener Batterieleistung von -69 W abgebrochen. Die Victron-Testladung wurde nicht gestartet. Rückkehr auf E3/DC-Automatik wurde mit Antwortwert 0 bestätigt; Einstellungen und Reserve blieben laut Rücklesung unverändert. Um 19:11:28 Uhr lagen beide Batterieleistungen bei 0 W und keine manuelle Victron-Ladung war aktiv. Eine Ursache durch AI360 ist damit weder belegt noch ausgeschlossen.

Die nachträgliche Prüfung des Testskripts gegen [hacs-e3dc](https://github.com/torbennehmer/hacs-e3dc/blob/main/custom_components/e3dc_rscp/e3dc_proxy.py) und die [RSCP-Tagdefinitionen von ioBroker](https://github.com/git-kick/ioBroker.e3dc-rscp/blob/master/lib/RscpTags.json) bestätigt die verwendeten Felder und Datentypen: Netzlademodus 4 (`UChar8`) und positiver Leistungswert 500 (`Int32`). Negative Werte von `EMS_POWER_BAT` bedeuten Entladung. Ein vertauschtes Leistungsvorzeichen oder expliziter Entlademodus ist im Testskript nicht erkennbar. Allerdings wurde `EMS_REQ_MODE` während des Testbefehls nicht zurückgelesen. Der Antwortwert 97 ist keine Bestätigung des gewünschten 500-W-Zustands. Vor einem weiteren Test müssen Antwort, tatsächlich aktiver Betriebsmodus, effektive Grenzen und gemessene Leistung gemeinsam protokolliert werden; die kleine Entladung allein belegt weder eine umgekehrte Befehlswirkung noch deren Ursache.

### Gleichzeitige Ladung nachgewiesen, Kommunikationsfehler kurz vor Testende

Auf ausdrückliche Freigabe wurde am 23.10.2026 ab 19:15 Uhr erneut getestet, diesmal mit bis zu 90 Sekunden Anlaufbeobachtung und zusätzlicher zyklischer Rücklesung von `EMS_MODE` und `EMS_USED_CHARGE_LIMIT`. Die flüchtigen E3/DC-Befehlsfelder blieben identisch. Bereits vor dem ersten Schreibbefehl meldete die Anlage jetzt 3.000 W effektive Ladegrenze. Die Antwort auf 500 W lautete diesmal 500, der zurückgelesene Betriebsmodus wechselte von 1 auf 2 und die Batterieleistung wurde nach etwa zwei Sekunden positiv (366 W). Nach drei passenden Messungen wurde die Victron-Ladung über die bestehende manuelle API für fünf Minuten mit 0,5 kW angefordert. Der lange Anlaufzeitraum wurde nicht benötigt. Die zeitliche Ursache der geänderten Begrenzung ist damit weiterhin nicht belegt.

Gemeinsame Testphase ab 19:15:39,99 Uhr (Europe/Berlin):

- 139 Messpunkte über 282,5 Sekunden, bis 19:20:22,44 Uhr.
- E3/DC nach den ersten 20 Sekunden: 495 bis 498 W, Mittelwert 495,9 W.
- Victron nach den ersten 20 Sekunden: 338 bis 472 W, Mittelwert 448,4 W bei 500 W Sollwert. Die Messwerte belegen keine exakt eingehaltene 500-W-DC-Ladeleistung des Victron.
- Aus den erfassten Leistungswerten zeitlich integriert: etwa 38,9 Wh E3/DC und 33,1 Wh Victron. Die Werte sind Näherungen aus Telemetrie, keine geeichten Energiemessungen.
- Beide EMS-Ladestandsanzeigen stiegen von 10 auf 11 %. Diese gerundeten Anzeigen ersetzen keine Energiemessung.

Um 19:20:24,50 Uhr, rund 15 Sekunden vor dem geplanten Ende, meldete der RSCP-Client einen `CommunicationError`. Das Skript brach ab, entfernte um 19:20:25,04 Uhr die manuelle Victron-Ladung und stellte nach Wiederverbindung um 19:20:25,12 Uhr E3/DC auf Automatik (Antwortwert 0). Rücklesung bestätigte unveränderte E3/DC-Einstellungen und Notstromreserve sowie inaktive manuelle Victron-Ladung. Abschließende Messwerte um 19:20:33 Uhr: E3/DC 0 W, Victron -319 W nach Rückgabe an die vorherige automatische Regelung.

Damit sind die kurzfristige RSCP-Netzladung und gleichzeitige Ladung beider Akkus nachgewiesen. Ein unterbrechungsfreier Fünf-Minuten-Test und robuste Behandlung von Kommunikationsfehlern sind weiterhin offen. Der Test ist keine Freigabe für unbeaufsichtigte gemeinsame Steuerung.

Vor einem späteren kontrollierten Schreibtest müssen die ursprünglichen Einstellungen gelesen und für die Wiederherstellung gesichert werden. Zu prüfen sind insbesondere, ob die Firmware eine Entladesperre unterstützt, ob sie diese per Rücklesung bestätigt und wie sie sich bei Verbindungsabbruch oder Prozessende verhält. Eine bestätigte Begrenzung und deren Wiederherstellung gehören zur Steuerung; ein offener TCP-Port reicht dafür nicht.

Für koordinierte Netzladung wäre die Reihenfolge: E3/DC-Entladung sperren, Bestätigung abwarten, Victron-Netzladung freigeben, Victron-Netzladung beenden und ursprüngliche E3/DC-Einstellungen wiederherstellen. Bei fehlender Bestätigung darf die Netzladung nicht starten. Kein zweiter unabhängiger Optimierer darf gleichzeitig dieselben Einstellungen verändern. Der bestehende Konfliktschutz bleibt bis zur nachgewiesenen Koordination aktiv.

## Implementierte gemeinsame Steuerung (standardmaessig deaktiviert)

Der native .NET-Adapter verwendet RSCP mit Rijndael-CBC (256-Bit-Blockgroesse) ueber `BouncyCastle.Cryptography`. Lesen und Schreiben verwenden getrennte CBC-Zustaende, vollstaendige Rahmen, CRC-Pruefung, erwartete Tags und gepruefte Anmeldung. Fragmentierte und zusammen ankommende TCP-Rahmen sind durch unabhaengig erzeugte Testdaten abgedeckt. Das beweist noch keine Behebung jeder Ursache des frueheren Kommunikationsfehlers. Lesezugriffe haben zehn Sekunden Frist, temporaere Schreibbefehle zwei Sekunden, jeweils zusaetzlich durch den Aufrufer begrenzt.

Lesen und Schreiben teilen sich eine angemeldete RSCP-Verbindung (`E3dcRscpSession`), statt sich pro Befehl neu anzumelden; bei gemeinsamer Steuerung waeren das sonst rund zwei Anmeldungen pro Sekunde. Anfragen werden strikt nacheinander ausgefuehrt. Nach jedem Fehler oder Abbruch wird die Verbindung verworfen, weil die CBC-Kette dann undefiniert ist. Schliesst die Anlage eine wiederverwendete Verbindung, folgt genau eine neue Anmeldung mit derselben (idempotenten) Anfrage. Aendern sich Adresse oder Zugangsdaten, wird neu verbunden.

### Konfiguration und Freigabe

1. Unter lokalem E3/DC-Zugang Adresse, Port 5033, Benutzer, Passwort und RSCP-Schluessel eintragen. Zugangsdaten werden nicht vorbelegt. `e3dc.rscp.enabled=true` aktiviert lokale Messwerte.
2. `jointBattery.maximumGridImportWatts=0` bedeutet gemaess Betreiberwunsch **keine zusaetzliche Gesamtleistungsgrenze**. Positive Werte begrenzen Haus und beide Ladevorgaenge gemeinsam. Geraetegrenzen und elektrische Anschlussgrenzen gelten weiterhin.
3. `jointBattery.shadowEnabled=true` aktiviert die Vorschau ohne Hardwarebefehle. Derselbe Planer (`JointBatteryPlanningBackgroundService`/`JointBatteryPlanCalculation`) liefert bei aktiver Ausfuehrung den Plan fuer die realen Befehle; Route `/api/joint-battery/shadow` und Statuswert `Shadow` behalten den historischen Namen. Zwei getrennte Energiezustaende werden mit dynamischer Programmierung und interpolierten Folgekosten geplant; das ist eine numerische Naeherung. Reserve, Kapazitaet und wirksame E3/DC-Leistungsgrenzen stammen aus lokalen Messwerten. Wirkungsgrad bleibt eine sichtbare, konfigurierbare Annahme. Geschaetzte Preise erlauben keine Netzladung.
4. Vor realer Ausfuehrung sind `jointBattery.phase1MaximumImportWatts`, `phase2MaximumImportWatts`, `phase3MaximumImportWatts` sowie `jointBattery.victronMaximumAcInputWatts` (je gesteuerter Phase) mit bestaetigten Anschlussgrenzen zu belegen. Default 0 blockiert reale Aktionen. Eine gemeldete Victron-Stromgrenze ist kein Nachweis der Leitungsabsicherung. Frische Netzleistungen aller drei Phasen sowie AC-in/AC-out werden benoetigt. Die E3/DC-AC-Leistung wird fuer diese dreiphasige S10-Anlage symmetrisch angesetzt; die laufenden Phasenmessungen und Sicherheitsabstaende begrenzen die Ladung.
5. Die aktualisierten Linux-Deploymentskripte installieren systemd `Type=notify`, `WatchdogSec=15`, `WatchdogSignal=SIGKILL` und separate `--joint-stop`-Helfer vor Start und nach Stop. Der Ausfuehrungsworker selbst sendet den Watchdog-Impuls. Jeder Zyklus hat ein festes Zeitbudget (6 s Zyklus, 6 s Fehlerbehandlung); das Warten auf die mit der Einzelakku-Steuerung geteilte Schreibsperre ist darin enthalten und laesst bei Zeitueberschreitung nur einen Takt aus. Impulse liegen damit hoechstens etwa 7 s auseinander, sodass langsame Geraete oder Netzwerke den Dienst nicht beenden. Ein echter Prozessstillstand wird ausserhalb des Prozesses erkannt; die Ruecknahme versucht ein separater Prozess. Ein fehlgeschlagener Helfer vor dem Start (`ExecStartPre=-`) blockiert den Dienst nicht mehr: Der gestartete Prozess haelt die Einzelakku-Steuerung gesperrt und setzt die Ruecknahme fort. Unter Windows oder ohne Watchdog von hoechstens 15 s bleibt reale Ausfuehrung gesperrt. Seit 2026-11-11 liest ein Takt jede Einstellung hoechstens einmal (und entschluesselt RSCP-Zugangsdaten hoechstens einmal), statt dutzendfach einzeln aus SQLite (`CachingControllerSettingStore`, nur im Scope des Takts eingeschaltet). Die Geraeteschalter `jointBattery.executionEnabled`, `jointBattery.recoveryPending` und `victron.dryRun` werden weiterhin bei jedem Zugriff frisch gelesen; andere Aenderungen wirken spaetestens im naechsten Takt.
6. Erst nach der kontrollierten Hardwareabnahme `jointBattery.executionEnabled=true` und `victron.dryRun=false` setzen. Die gemeinsame Planung laeuft dann auch ohne separates Shadow-Flag. Globaler Dry-run und deaktivierte Ausfuehrung senden keine neuen Lade-/Entladebefehle; bereits bestehende Wiederherstellungspflichten werden abgearbeitet.

### Ausfuehrung und Wiederherstellung

Ein gemeinsamer Besitzer sperrt Einzelakku-Publisher, deren Refresh und manuelle Ladestarts. Der Sperrstatus ueberlebt Neustarts als internes `jointBattery.recoveryPending`; die Einstellungs-API darf ihn nicht loeschen. Geraeteadressen und Zugangseinstellungen sind bei aktiver Steuerung oder ausstehender Ruecknahme gegen Aenderungen gesperrt.

Die Steuerung wird erst uebernommen, wenn alle Startbedingungen ohne Hardwarezugriff erfuellt sind: Watchdog, aktivierter und vollstaendig konfigurierter RSCP-Zugang, Victron im External-ESS-Modus, alle Anschlussgrenzen groesser 0 und ein aktueller Plan mit gueltigem Zeitabschnitt. Fehlt eine Bedingung, zeigt das Dashboard den Status `Blocked` mit Grund. Es entsteht keine Wiederherstellungspflicht, und es wird nichts geschrieben. So kann eine unerfuellbare Ruecknahme nicht die Einstellungen sperren, die zur Behebung noetig waeren.

Bleibt eine Ruecknahme dauerhaft unbestaetigt (z. B. E3/DC nicht erreichbar), gibt es einen Notausgang: gemeinsame Steuerung deaktivieren, beide Speicher vor Ort pruefen und im Dashboard „Ruecknahme manuell bestaetigen“ waehlen (`POST /api/joint-battery/recovery/confirm`). Das loescht die Wiederherstellungspflicht unter derselben Sperre wie die Ausfuehrung und gibt die Einzelakku-Steuerung frei. Der Vorgang wird als Betriebsereignis `JointBatteryRecoveryOverride` protokolliert. Ein nicht erneuerter E3/DC-Leistungsbefehl faellt laut RSCP-Spezifikation nach spaetestens 30 Sekunden selbst in den Normalbetrieb zurueck.

Die Ausfuehrung laeuft im Sekundentakt mit begrenztem Zyklusbudget. Vor einem Richtungswechsel werden beide Speicher neutral gestellt; zwei neutrale Rueckmeldungen sind Voraussetzung fuer die naechste Aktion. E3/DC wird zuerst angesprochen, Leistungs-Echo und Betriebsmodus werden geprueft, erst dann darf Victron folgen. Modusverzoegerungen haben eine eigene Anlauffrist; Victron bleibt bis zur Bestaetigung neutral. Leistungsanstiege erfolgen mit 250 W je Zyklus, Reduktionen sofort. Messwerte, Reserve, aktuelle Geraetegrenzen, Hausbedarf, AC-out-Last und Phasengrenzen begrenzen jedes Ziel erneut. Netzeinspeisung bei Akkuentladung fuehrt zum Stopp. Seit 2026-11-15 folgt eine geplante Entladung, die den gesamten geplanten Bedarf deckt, dem gemessenen Hausbedarf auch nach oben (Abschnitt „Planned discharge follows the measured house demand").

Geschrieben wird ausschliesslich der fluechtige RSCP-Leistungsbefehl: Modus 1 neutral, 4 Netzladung, 3 PV-Ladung, 2 Entladung, 0 Automatik. Keine dauerhafte Wetterregelung, Reserve oder Leistungseinstellung wird veraendert. Die Rueckleseskala `EMS_MODE` ist eine andere als die Befehlsskala: 0 IDLE, 1 DISCHARGE, 2 CHARGE (Quelle: ioBroker.e3dc-rscp, `rscpEmsMode`). Erwartet werden daher 0 neutral, 1 Entladung und 2 fuer Netz- **und** PV-Ladung. Die fruehere Annahme „1 bei PV-Ladung“ war falsch und haette jede PV-Ladung nach 90 Sekunden abgebrochen. Netzladung mit Rueckmeldung 2 ist am 23.10.2026 beobachtet worden; PV-/Entlademodi und ihre Rueckmeldung muessen auf dieser Firmware noch physisch abgenommen werden.

Bei Fehlern, abgelaufenen Plaenen oder Abschaltung stoppt zuerst Victron, danach E3/DC (was als Fehler gilt und die eine Ausnahme fuer einen ausgebliebenen Victron-Messwert: Abschnitt „What counts as a fault in the execution tick“). Erst neutrale Messwerte beider Speicher erlauben die Rueckgabe von E3/DC an Automatik und das Loeschen der Wiederherstellungspflicht. Scheitert dies, bleiben Einzelakku-Schreiber gesperrt. Nach Fehlern gilt eine Wiederanlaufsperre von 30 Sekunden. Beim Neustart erfolgt zuerst die ausstehende Ruecknahme; scheitert sie, startet der Dienst trotzdem mit gesperrter Einzelakku-Steuerung. Ist die Hardware nicht erreichbar, kann auch der separate Helfer keinen sicheren physikalischen Zustand garantieren; ein vollstaendiger Netzwerkausfall ist damit nicht als beherrscht nachgewiesen.

### Planned discharge follows the measured house demand (2026-11-15)

**Before.** The plan is recalculated about every 30 seconds, and its current quarter hour uses the net house load measured at that moment. The execution took the planned watts as the upper bound of a discharge: the live limiter could only lower them to the measured demand. When the plan had seen 300 W and the oven or the heat pump added 2.5 kW ten seconds later, the batteries stayed at 300 W and the rest came from the grid until the next plan arrived (30 s pause plus loading the inputs plus the optimiser), although the decision for the quarter hour was to cover the house from the batteries. A falling load was followed at once. With cycling loads the batteries covered only part of the demand, typically in expensive hours.

**Now.** The planner marks a quarter hour as demand-following (`JointBatterySlot.FollowsDemand`) when its planned discharge covers the whole net demand it assumed for that quarter hour, i.e. the chosen action leaves no planned grid import (tolerance 1 W). For such a quarter hour the decision is "cover the house demand", and the planned watts are only the shares of the two batteries:

- Every second the live limiter raises the batteries the plan discharges, in the planned proportion, until their sum is the measured base load (site balance without both batteries) minus the 100 W margin. This is the bound that has always applied to a discharge and that the self-consumption fallback uses; the batteries still never export.
- A battery the plan leaves at 0 W stays at 0 W. A battery at its reserve has no share.
- Each battery stays within its maximum discharge power, the active E3/DC limit (reported or own limit) and the energy above its reserve. What a battery cannot deliver beyond its limit is not moved to the other battery; the next plan redistributes. Until then the remainder comes from the grid.
- Increases run through the unchanged ramp of 250 W per second and battery; reductions are immediate. The feed-in stop, the readback and overshoot checks, the neutral transitions and the fault handling are unchanged.
- The message on the dashboard card and in the decision log ends with "Die Akkus folgen dabei dem gemessenen Hausbedarf."

**Not marked, behaviour unchanged:** hold, grid charging, PV charging, and every discharge that leaves planned grid import. That is the deliberate partial discharge (stored energy is worth more later) and equally a discharge that falls short because a battery is at its power limit or runs into its reserve within the quarter hour: the planner does not record why demand stays uncovered, so these quarter hours keep the planned watts as their upper bound.

**Committed quarter hour.** "Cover the demand" is part of the committed decision; the watts follow the measurement like they follow any other live limit.

- A fresh plan with the same basic action replaces watts, shares and the mark as before (`UpdatedTargets`). If the fresh plan, which now sees the higher load, covers only part of it, following ends with that plan and its watts apply.
- Without a usable plan (missing, older than 75 s, or without this quarter hour) the committed quarter hour keeps following until its end.
- A usable fresh plan that proposes hold or charge for the running quarter hour does not cancel the started discharge (unchanged), but following stops: the committed watts are again the upper bound, exactly as before 2026-11-15. This is a cautious choice made with the change, not an operator decision; it is implemented in `JointBatterySlotCommitment.KeepsFollowingDemand`.
- A vanished PV surplus is still replaced through the fresh plan (`NetDemandReplacement`); when that plan covers the demand, the replacement follows as well. That mechanism turns hold into discharge once a new plan exists; demand-following raises an existing discharge between two plans. They do not overlap.

**Energy.** Following a higher load takes more energy than the plan assumed. Every plan starts from the measured state of charge and the measured load, so the following plan corrects the schedule; nothing else reads the planned watts of the running quarter hour for accounting (dashboard and decision log use the executed targets, savings use measurements). The forecast chart shows the planned watts as before.

**Worst case.** In a marked quarter hour both batteries can discharge up to their discharge limits (on this site 3 kW E3/DC plus the configured Victron maximum) where they were bound to the planned watts before, for at most the rest of the quarter hour if no new plan arrives. Bounds: measured base load minus 100 W every second, limits and reserve per battery, 250 W per second upwards. When a large load switches off, the batteries are still delivering it at the next measurement: the existing feed-in stop then takes both to neutral in that tick (more than 150 W export), followed by the usual neutral transition of a few seconds before the discharge resumes. Short export of up to the followed power for about one tick per switch-off was possible before whenever the plan itself had seen the high load; it now also happens after a load rise between two plans. A tolerated missed read (above) leaves the raised setpoints in place for that tick.

**Not verified on the devices:** how fast Victron and E3/DC follow setpoints that change every second in both directions, how often cycling loads trigger the feed-in stop and its neutral transition, and whether a quick series of reductions can trip the overshoot check while the measured power lags behind (the check is suspended for 90 s after a change of more than 500 W, not after smaller ones).

### What counts as a fault in the execution tick (2026-11-15)

Field data of four days showed 38 stops ("Gemeinsame Steuerung nach Fehler gestoppt"). Three changes follow from it; everything not named here still stops both batteries, hands back and blocks the restart for 30 seconds.

**One timestamp per tick.** The tick selects its command at one instant and the validity of that command (end of the quarter hour, 15 s for manual charge and self-consumption fallback) is judged against that instant. Before, the validity was checked again after both devices had been read, a few hundred milliseconds later: every tick that straddled a quarter-hour boundary failed with "Gemeinsamer Sollwert oder Messwerte sind abgelaufen." (15 of the 38 stops, all logged at exactly hh:00, hh:15, hh:30 or hh:45). The next tick selects the new quarter hour. Unchanged: measurements older than 5 s against the current time are a fault, and a command that is already over when it is selected is a fault. A selected command is additionally refused when more than 10 s have passed since its selection (above the 6 s cycle budget), so it can never be reused by a later tick.

**One missed Victron read is skipped.** If the Victron values of a tick do not arrive within the 2.5 s read limit, the tick is skipped: nothing is written, the setpoints confirmed by the previous tick stay in place, the dashboard status is unchanged, and the next tick continues from them without neutral transition and without restarting the ramp. The signal is a typed exception (`JointBatteryReadMissException`) thrown only by the measurement refresh in `JointBatteryHardware.ReadAsync`; the decision is made in `JointBatteryExecutionCoordinator.MayKeepSetpoints` and only for the read that precedes all writes of a step. All of the following must hold, otherwise the tick fails as before:

- The previous tick ended in status `Active`, i.e. both setpoints were written and the Victron readback matched. Never during a neutral transition, during the E3/DC start-up (`Starting`), during release or restore, or after a fault.
- Those setpoints are at most 6 s old (the cycle budget of one tick) and the command they came from has not expired.
- The command of the skipped tick asks for the same direction as the running action. A planned stop or direction change is never postponed. Consequence: while PV surplus is stored although the plan says hold or discharge, a missed read still stops as before.
- It is the first miss since the last successful read. The 6 s age limit makes a second consecutive skip impossible in practice anyway (a miss costs at least 2.5 s plus the 1 s pause).

Still a fault in every case: an E3/DC read error, a missing or implausible value, Victron not confirming External ESS, a read timeout inside a write path (the AC-out refresh before a setpoint write), a readback mismatch, an implausible E3/DC echo, a rejected E3/DC command, overshoot, opposite directions, missing limits, and an exceeded cycle budget.

Worst case of a skipped tick, by design: the tick returns within its 6 s budget without any additional waiting, so the watchdog pulses stay at most about 7 s apart (limit 15 s). The following tick must read successfully or it fails as before. New setpoints or the start of the stop therefore follow at most 6 s + 1 s + 6 s = 13 s after the last confirmed write (typically 5 to 8 s). 13 s is what the design already allowed until a failed tick had stopped both batteries (1 s pause, 6 s cycle budget, 6 s failure budget); the absolute worst case until the stop has completed grows from 13 s to 19 s. Both are inside the about 30 s after which the E3/DC drops an unrefreshed power command by itself (RSCP specification, not tested on this device). During the skipped tick the batteries follow setpoints computed from the previous tick's measurements: a load change in that window can cause a few seconds of grid export while discharging or of additional import while charging, as a slow tick already could. What the Victron does with an External ESS setpoint that is not rewritten for several seconds has not been tested on the device; the single-battery path refreshes it every 5 s, and the skip stays within about that interval in the typical case. A skipped tick is logged as warning event `JointBatteryExecution` ("Messwerte fuer einen Takt nicht rechtzeitig erhalten ..."), at most one per five minutes with the number of repeats.

**Error events are throttled.** A persistent fault (for example an unconfirmed release) fails once per second, and each failure wrote one `Error` event: on the order of a thousand rows per hour on the SD card. Now the first occurrence of a cause is written at once, afterwards at most one event per cause every five minutes, carrying `SuppressedRepeats` in the details and the count in the message. A cause is status, exception type and message text with numbers masked (measured watts differ from tick to tick); a different cause is written immediately. The stop itself, the dashboard status and the journal warning are not throttled. The table is kept in memory (32 causes); after a restart every cause is new.

#### E3/DC rejects the power command with error 8 (ALREADY_IN_USE)

Still open as to its cause; one suspected amplifier is removed since 2026-11-26.

Field data 15.11. to 25.11.2026 (with the sent command in the message since 15.11.):

- 67 error events with "Die E3/DC-Anlage hat die RSCP-Abfrage 0x01000030 abgelehnt (Fehler 8 ALREADY_IN_USE)", 1 to 15 per day (events are throttled, so the device rejected more often than that). 0 stops at quarter-hour boundaries ("abgelaufen") after the fix of 15.11.
- A series begins with a rejected charge/discharge command, usually the first one after the neutral transition and typically within seconds of a quarter-hour start (e.g. 24.11. 21:00:04, 25.11. 07:15:03, 17:29:08), and at every service start. The release that follows (`Idle, 0 W`) is rejected as well. The series repeats in the 30 s restart rhythm for one to several minutes and then ends by itself.
- So during a series the device refuses every SET_POWER, also the neutral one: it treats power control as taken by someone else. No other RSCP client of this installation is known; the old service `tibber-victron.service` on the Pi is disabled, and the API holds one RSCP connection.

What was changed: until 2026-11-26 `E3dcRscpSession` dropped the connection after **every** failed exchange, including a well-formed rejection, logged in again, repeated the command, and on the second rejection dropped that connection too. Every rejection therefore cost two new logins. If the device binds power control to the connection that last set it (not documented, not tested; it would explain why rejections start right after a fresh connection, e.g. after a service start whose `--joint-stop` helper had just sent a command over its own connection), that churn would keep the "foreign" owner alive. Now a rejection (`RscpDeviceError`, carried as inner exception of the usual `InvalidDataException`) keeps the connection and is not repeated on a new login; only transport, frame and timeout failures drop it. The execution handles the rejection as before (fault, release, 30 s block).

Every login (`RSCP-Anmeldung am E3/DC (Anmeldung n seit dem Start)`) and every dropped connection with its reason (`RSCP-Verbindung zum E3/DC wird verworfen. Grund=...`) is now logged. To check on site: whether a series still starts, and whether a dropped connection or a new login precedes it. If series continue without any reconnect before them, the cause lies in the device (for example its own power management at quarter-hour boundaries) and the next step would be to treat ALREADY_IN_USE during a release as "keep neutral and retry" instead of a fault.

#### Open: Victron readback differs by a few watts

One stop was "soll 1586, ist 1582". The readback in `JointBatteryHardware.SetVictronAsync` compares for exact equality for up to 2 s, re-requesting the value every 0.5 s. Exact comparison is correct for a value the controller wrote itself, and nothing recomputes the setpoint between write and readback: the AC-out load is added once before the write, and the 5 s refresh of the single-battery path is locked out while joint control owns the site. The setpoint changes by a few watts from tick to tick because the AC-out load does, so "1582" is most likely the value written one tick earlier, with the Victron's change message for the new value late or lost for more than 2 s (a stale first answer is known: "wrote 218, read 216"). A watt tolerance would hide that case but also a write that really did not arrive; it was not added. If it recurs, logging the previously written value next to "soll/ist" would confirm the explanation.

### Fehlende Prognosen und Daten

Betreiberregel vom 29.10.2026: Eine fehlende Prognose oder Datenquelle darf nie dazu fuehren, dass in der laufenden Viertelstunde nichts passiert. Anlass: Forecast.Solar fiel ueber eine Stunde aus, jede gemeinsame Planung wurde verworfen und die Akkus standen still.

- **Strompreise:** Fehlen aktuelle Preise oder decken sie die laufende Viertelstunde nicht ab, werden die zuletzt geladenen verwendet (Day-Ahead-Preise aendern sich nicht). Eine spaetere Luecke verkuerzt nur den Planungshorizont.
- **PV-Prognose:** Faellt sie aus, wird die letzte erfolgreiche Prognose verwendet, nach einem Neustart die gespeicherte Prognose (hoechstens 24 Stunden alt, seit 15.11.2026); erst Viertelstunden ohne jede Prognose werden mit 0 kWh angesetzt (Regeln: `docs/20-domain/battery-decision-engine.md`, „Planning inputs of the joint path"). Realer PV-Ueberschuss wird live trotzdem gespeichert.
- **Verbrauchshistorie, Temperatur, Restenergiebewertung:** Bei Ausfall gelten Ersatzprofil bzw. Planung ohne den jeweiligen Zusatz.
- Jede Ersetzung steht als Hinweis auf der Dashboard-Karte.
- **Viertelstundengrenze:** Dauert das Laden der Prognosedaten ueber eine Viertelstundengrenze hinweg (auf dem Pi 25–30 s), wird ab der jetzt laufenden Viertelstunde geplant statt verworfen.
- **Kein gueltiger Plan:** Laesst sich trotzdem kein Plan berechnen (z. B. ueberhaupt kein Preis fuer die laufende Viertelstunde), laeuft der **Notbetrieb Eigenverbrauch**: Hausbedarf aus beiden Akkus decken (nie Einspeisung, Reserven bleiben), PV-Ueberschuss speichern, keine Netzladung. Er wird als Betriebsereignis `JointBatteryFallback` mit Ursache protokolliert und endet automatisch, sobald wieder ein Plan vorliegt. Eine laufende festgeschriebene Viertelstunde wird bis zu ihrem Ende weiter ausgefuehrt.
- **Grenze:** Ohne aktuelle Live-Messwerte beider Akkus wird nicht gesteuert (ein einzelner ausgebliebener Victron-Messwert laesst die bestaetigten Sollwerte einen Takt lang stehen, siehe oben), weil sonst Phasen-, Reserve- und Einspeisegrenzen nicht geprueft werden koennen. Die Victron-Abfrage fragt deshalb nur noch veraltete Werte (aelter als 3 s) explizit an, wiederholt verlorene Anfragen und wartet bis 2,5 s; die Sollwert-Ruecklesung nutzt zuerst die vom Victron ohnehin gemeldeten Werte (vorher rund 200 Lese-Timeouts pro Tag).

### Festgeschriebene Viertelstunde

Betreiberentscheidung vom 24.10.2026: Sobald die Ausfuehrung eine Viertelstunde beginnt, wird deren Planentscheidung (Sollwerte beider Akkus und Ladequelle) bis zum Ende dieser Viertelstunde festgeschrieben. Die alle 30 Sekunden neu berechneten Plaene aendern sie nicht mehr; auch ein fehlender oder veralteter Plan unterbricht sie nicht. Anlass: Eine begonnene Netzladung wurde mitten in der Viertelstunde durch einen neu berechneten Plan verworfen.

- Abweichungen entstehen nur durch eingestellte Grenzen, die in jedem Takt live geprueft werden: Planungsmaximum und Reserve je Akku, Phasen- und Victron-Zuleitungsgrenzen, Geraetegrenzen und keine Einspeisung durch Akkuentladung. Sie begrenzen die festgeschriebene Entscheidung, ersetzen sie aber nicht.
- Since 2026-11-15: if the committed decision is a discharge that covers the whole planned demand, the decision is "cover the house demand" and the watts follow the measured demand upwards as well as downwards (section "Planned discharge follows the measured house demand").
- **PV-Ueberschuss wird immer gespeichert** (Betreiberhinweis 24.10.2026: Bei „Halten“ stand der E3/DC auf neutral, wodurch auch seine eigene PV-Ladung stoppte; der Ueberschuss ging ins Netz). Zeigt die Bilanz ohne beide Akkus mehr als 200 W Einspeisung, laden die Akkus diesen Ueberschuss (abzueglich 100 W Sicherheitsabstand), verteilt nach freiem Platz bis 100 %. Das gilt bei „Halten“, geplantem PV-Laden und geplantem Entladen, auch innerhalb einer festgeschriebenen Viertelstunde. Geplantes Netzladen und die manuelle Ladung bleiben unveraendert. Exception: the circuit test holds both batteries at 0 W even with PV surplus (section "Circuit test").
- Eine manuelle Ladung hat Vorrang (a running circuit test before it). Ausschalten der gemeinsamen Steuerung oder der Shadow-Modus verwerfen die Festschreibung.
- Festschreibung und ein spaeter abweichender Plan werden je Viertelstunde einmal als Betriebsereignis `JointBatteryPlanCommitment` protokolliert. Die Dashboard-Karte zeigt „Festgelegt bis …“.
- Die Festschreibung liegt im Arbeitsspeicher. Ein Neustart mitten in der Viertelstunde schreibt die Entscheidung des danach ersten Plans fest.

### Gemeldete E3/DC-Leistungsgrenze (97 W)

An der Notstromreserve meldet der E3/DC als wirksame Lade- und Entladegrenze (`EMS_USED_CHARGE_LIMIT`/`EMS_USED_DISCHARGE_LIMIT`) zeitweise nur ±97 W, obwohl seine Systemgrenze 3 kW betraegt. Die Ursache ist nicht geklaert; vermutet wird die aktive Stromsparfunktion. Betreiberentscheidung vom 23.10.2026: ausprobieren, was das Geraet bei hoeherer Anforderung macht.

- Standard (`jointBattery.e3dc.respectReportedLimits=false`): Planung und Ausfuehrung fordern bis zur Systemgrenze an. Die Anforderung steigt wie ueblich in 250-W-Schritten, jeweils ausgehend von der zuletzt **gewaehrten** Leistung.
- Die Leistungsquittung von `EMS_SET_POWER` gilt als tatsaechlich gewaehrte Leistung. Weniger als angefordert ist kein Fehler: Die Steuerung rechnet mit dem gewaehrten Wert weiter, und die Karte zeigt „E3/DC gibt nur X von Y W frei“. Mehr als angefordert gilt als unplausibel und stoppt die Ausfuehrung. Phasen- und Zuleitungsgrenzen werden immer fuer die volle Anforderung berechnet, daher ist eine kleinere Freigabe unkritisch.
- Gewaehrt der E3/DC 0 W, wird nicht auf seinen Betriebsmodus gewartet; der Victron arbeitet weiter.
- Nach der 90-Sekunden-Anlaufphase gilt nur noch eine deutliche Ueberschreitung oder die Gegenrichtung als Fehler. Massstab ist der groessere von vorherigem und neuem Sollwert (die Messung stammt aus der Zeit vor dem neuen Sollwert), mit 20 % Zuschlag fuer Wandlerverluste beim Entladen plus 500 W. Vorher gab es Fehlalarme wie „Soll -3729 W, gemessen -4318 W“ (29.10.2026). Liefert ein Akku weniger als 40 % des Sollwerts (am Geraet beobachtet: E3/DC quittiert die Leistung, laedt aber deutlich weniger), steht das als „… folgt nur teilweise: Soll X W, gemessen Y W“ auf der Karte, ohne die Steuerung zu stoppen.
- Mit `true` gilt wieder die gemeldete Grenze als Obergrenze. Die gemeldete Grenze steht auf der Dashboard-Karte.

### Manuelle Ladung beider Akkus

Bei eingeschalteter gemeinsamer Steuerung (ohne globalen Shadow-Modus) kann im Dashboard eine Lademenge in kWh vorgegeben werden, optional mit einer Hoechstleistung (`POST`/`DELETE /api/joint-battery/manual-charge`). Betreiberentscheidung vom 23.10.2026:

- Gemessen wird die **im Akku gespeicherte** Energie: Zuwachs von Ladestand x Kapazitaet beider Akkus seit Beginn. Ladeverluste zaehlen nicht mit. Der Ausgangswert wird gespeichert, sodass ein Neustart die Ladung nicht verfaelscht.
- Beide Akkus laden gleichzeitig, aufgeteilt nach freiem Platz und aktuellen Leistungsgrenzen (beim E3/DC die gemeldete wirksame Grenze). Ist einer voll, laedt der andere weiter.
- Ohne Hoechstleistung wird so schnell geladen, wie Geraete-, Phasen- und Victron-Zuleitungsgrenzen erlauben; mit Angabe wird die Summe beider Akkus begrenzt.
- Obergrenze ist das Planungsmaximum je Akku, wie bei geplanter Netzladung.
- Die Ladung ersetzt waehrend ihrer Dauer den wirtschaftlichen Plan und laedt unabhaengig vom Preis. Sie endet bei erreichter Menge, wenn beide Akkus ihr Planungsmaximum erreicht haben, nach einer Sicherheitsfrist von 6 Stunden, per Stopp im Dashboard oder beim Ausschalten der gemeinsamen Steuerung bzw. Aktivieren des Shadow-Modus. Danach uebernimmt im selben Takt wieder der Plan. Der Plan kann die geladene Energie spaeter wirtschaftlich wieder nutzen.
- Der Zustand liegt in den internen Einstellungen `jointBattery.manualCharge.*`, die die Einstellungs-API nicht aendern darf. Ende und Grund werden als Betriebsereignis `JointBatteryManualCharge` protokolliert.

### Circuit test (both batteries held at 0 W)

Operator request 2026-11-28: find the permanent base load (about 450 W at night) by switching circuit breakers one by one,
without the batteries covering or absorbing the change. Card "Sicherungstest" on the control page, tab "Akkus" (admins only);
`GET`/`POST`/`DELETE /api/joint-battery/circuit-test`, markers via `POST /api/joint-battery/circuit-test/markers`.

- Needs live joint control (`jointBattery.executionEnabled=true`, `victron.dryRun=false`) and no running manual charge; a
  manual charge cannot start during the test. Duration 5 to 180 minutes (default 60).
- While it runs, every execution tick commands Victron 0 W and E3/DC idle (the same neutral state as before a direction
  change). The live limiter returns 0/0 for this command: **no PV storage and no feed-in stop**, unlike "Halten". It is
  meant for the evening or night; PV surplus during a daytime test goes to the grid. Freshness and limit checks still
  apply, so a hold without current measurements stops the tick as usual. The hold is logged as decision
  `JointBattery.Active` with reason "Sicherungstest: ...".
- It ends after its duration, by "Test beenden", or when joint control is switched off or set to dry run; the plan takes
  over in the same tick. The end and its reason are logged as operational event `JointBatteryCircuitTest`. The state lives
  in the internal settings `jointBattery.circuitTest.*` (end time, markers as JSON), which the settings API refuses. A
  restart neither extends nor ends a test.
- Markers (up to 100, text up to 60 characters, only during a test): for each marker the server takes the median of the
  stored house consumption 45 to 15 s before and 15 to 45 s after the marker. The operator sets the marker and switches
  within about 10 s, in either order. With fewer than 10 samples in a window (gap in the live samples) no value is shown.
  The result is shown as "misst ..." until 45 s after the marker.
- Heat pump (operator decision 2026-11-28): the card offers "Heizkreise der Waermepumpe pausieren". This writes the
  heating circuits' pause registers (`docs/30-operations/weishaupt-warmwasser.md`, "Heating pause for the circuit test");
  hot water can still start the compressor.

### Anzeige, Verbrauchsmodell und Geheimnisse

Das Dashboard und `GET /api/joint-battery/shadow` zeigen getrennte Messwerte, geplante Ziele, letzte Ausfuehrungsvorgaben und deren Alter. Veraltete Plaene liefern keine gueltigen Ziele. Der bestehende Victron-Forecast und die Live-Entscheidung werden bei gemeinsamer Steuerung aus demselben Plan bzw. Ausfuehrungszustand projiziert; ein zweiter Optimierer steuert dann nicht parallel.

Das gemeinsame Verbrauchsprofil wird aus Rohmessungen als `Netzleistung - Victron-Akkuleistung - E3/DC-Akkuleistung + E3/DC-PV - Wallboxleistung` rekonstruiert. Seit 15.11.2026 werden beide Akkuleistungen dafuer mit dem Wirkungsgrad einer Richtung auf die AC-Seite umgerechnet (`BatteryAcPower`), und Messwerte mit unbekannter Wallboxleistung bleiben aussen vor (Regeln: `docs/20-domain/battery-decision-engine.md`, „Planning inputs of the joint path"). Ob der E3/DC-Wert `EMS_POWER_BAT` tatsaechlich DC-seitig ist, ist vor Ort nicht gemessen. Alte Tagessummen mit unabhaengigem E3/DC-Betrieb werden nicht wiederverwendet. Temperaturkorrektur nutzt geeignete Daten der letzten 14 Tage; bei fehlenden Daten wird das Ersatzprofil sichtbar gekennzeichnet. Das gelernte Profil wird wie im Einzelakku-Pfad hoechstens stuendlich neu berechnet (`JointConsumptionProfileCache`), frueher bei neuem lokalem Tag, geaenderter Zeitzone, Wechsel der Temperaturverfuegbarkeit oder wenn neue Day-Ahead-Preise den Horizont ueber die gelernten Temperaturtage hinaus verlaengern. Bis 2026-11-11 las jeder Planungslauf (etwa alle 30 s) die 14-taegige Rohhistorie neu; das Laden der Eingaben dauerte auf dem Pi 25-30 s bei 75 s Plangueltigkeit. Die aktuelle Viertelstunde nutzt weiterhin den gemessenen Nettobedarf. Nach einem Lesefehler wird das Ersatzprofil nicht zwischengespeichert. Dauert das Laden laenger als 20 s, nennt der Plan das als Warnung. Langfristige gemeinsame Verbrauchstagessummen sind noch nicht migriert.

Shadow-Vorschlaege und gemeinsame Ausfuehrungszustaende werden als getrennte Betriebsereignisse protokolliert. Die vorhandene Victron-Historie erhaelt die ausgefuehrten gemeinsamen Victron-Ziele. Die bestehende Ersparnisabrechnung bleibt Victron-bezogen und ist keine gemeinsame abrechnungsgenaue Energiebilanz.

Die drei RSCP-Zugangsfelder werden mit ASP.NET Core Data Protection verschluesselt. Der Schluesselbund liegt im Ordner `data-protection-keys` neben der SQLite-Datenbank (auf dem Pi unter `/var/lib/<app>/`) und muss zusammen mit ihr gesichert werden. Ohne passende Schluessel sind die Werte unlesbar. Sie gelten dann als nicht konfiguriert, eine Warnung wird protokolliert, und RSCP bleibt gesperrt, bis die Zugangsdaten neu eingetragen sind. Die uebrigen Einstellungen bleiben lesbar. Vor dieser Aenderung gespeicherte RSCP-Zugangsdaten (Schluessel im Benutzerprofil) muessen einmal neu eingegeben werden. Andere bestehende Zugangsfelder werden nicht migriert; Frontend-Leseantworten enthalten keine geheimen Werte.

### Betriebszustand

Dieser Abschnitt ist die einzige Quelle fuer den Betriebszustand der gemeinsamen Steuerung; andere Dokumente verweisen hierher.

- **Stand 2026-11-11 (Betreiberbestaetigung):** Die gemeinsame Ausfuehrung ist auf dem Raspberry Pi dauerhaft aktiv (`jointBattery.executionEnabled=true`, `victron.dryRun=false`). Jede Aenderung an `Api/JointBattery/`, `Business/Decisions/JointBattery*` oder den RSCP-/Victron-Adaptern wirkt nach dem naechsten Auto-Update auf reale Hardware.
- Im Code bleibt der Standard deaktiviert; eine neue Installation steuert nicht ohne bewusste Freigabe.
- Teilweise vor Ort abgenommen am 2026-11-04 (`docs/40-delivery/acceptance-zentrale.md`). Nicht dokumentiert ist, ob Kommunikationsverlust, harter Prozessabbruch und Neustart gezielt geprueft wurden; ein vollstaendiger Netzwerkverlust ist nicht als physisch abgesichert nachgewiesen.
