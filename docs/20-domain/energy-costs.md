# Electricity costs and consumption

Operator request 2026-11-08: a page "Stromkosten & Verbrauch" that shows how much electricity the house uses, what is
really paid for grid power and how both develop. This document describes the calculation; it is extended with every
delivery step.

## Measured quarter hours (step 1)

Every UTC quarter hour is stored permanently in `EnergyQuarterHours`, so evaluations survive the deletion of raw data
(raw live samples are kept `telemetry.liveSampleRetentionDays` days: default 14, raised to 60 on site on 2026-11-08).

| Group | Values | Source |
|---|---|---|
| Grid | import, export (kWh) | live samples (every second, since 2026-10-25) or decision log (about every 11 s, since 2026-05-05), whichever covers more of the quarter hour |
| Balance | house consumption, PV, Victron and E3/DC battery charge/discharge (kWh) | live samples only |
| Wallbox | car charging (kWh, part of the house consumption) | live samples only |
| Price | retail work price valid in the quarter hour (EUR/kWh) | published price archive (`PublishedPriceSlots`, whole quarter hour, since 2026-11-11), otherwise decision log (`TibberPricePerKwh`, the price of the selected supplier at that time) |

- **Integration:** a measured value holds until the next one, at most 10 s (live samples) or 2 minutes (decision
  log). Longer gaps are not interpolated; each group stores its coverage in seconds (0 to 900).
- **House consumption** is the complete balance `grid + PV - Victron battery - E3/DC battery` (batteries positive =
  charging, grid positive = import), only for moments where all four are measured. All PV of the site is at the E3/DC
  (internal and external inverter); battery power is DC without loss correction (a few percent). The value stored
  in `LiveConsumptionSamples.HouseConsumptionWatts` is not used: it is made for the consumption forecast and leaves the
  E3/DC battery effect in on purpose.
- **Import cost** = measured grid import × valid price of the quarter hour; negative prices give negative cost. Grid
  charging of the batteries is paid at import time; their later discharge costs nothing again. Without a price the cost
  stays unknown (never 0).
- **Recalculation** is idempotent and keeps per group the more complete value: a recalculation from partly deleted raw
  data never replaces better stored values.
- **Background job** (`EnergyHistoryBackgroundService`): once a backfill from the oldest decision log entry, one UTC
  day at a time with 5 s pauses (progress in `energyHistory.backfilledThroughUtc`), then every 15 minutes the last three
  hours and once per day the previous day.

## Tariff periods (step 2)

`electricityTariff.periods` (JSON list, edited on the page, admins only): valid from a local day until the next
period, supplier, monthly base fee (everything billed per month: supplier, grid, metering) and feed-in compensation
per kWh. A missing value means unknown and is shown as "nicht hinterlegt", never as 0 EUR; nothing is applied silently
to earlier periods.

- **Base fee:** the monthly fee spread evenly over the days of that month, and per day over its real length
  (23 or 25 hours on daylight saving days); a running period gets the elapsed share.
- **Feed-in:** measured export x the compensation of the period valid on the local day of the quarter hour.
- **Total after compensation** = import cost + base fee - feed-in compensation; complete only when all parts are known.

## Fixed tariff (2026-12-04)

Inside a fixed-tariff period (`docs/20-domain/fixed-tariff.md`) every quarter hour is billed with the contract price,
also retroactively: `EnergyCostReportService.GetPricedAsync` applies it when the quarter hours are read (report, day
detail, cost split, partner API); the stored quarter hours keep the observed price. Base fee and feed-in compensation
still come from the tariff periods above.

## Periods, key figures and comparison (step 3)

`EnergyCostReportBuilder` (Business) builds the report; the endpoints only map DTOs.

- **Periods:** day, week (Monday to Sunday), month, quarter, year and free (at most three years), in local calendar
  days of Europe/Berlin; UTC bounds via the time zone, so DST days have 23 or 25 hours.
- **Coverage:** shares of the evaluated time with measured grid (and balance). A day or window is "measured" from 95 %.
  Import cost is complete only with sufficient grid coverage and a price for every imported kWh, otherwise it is
  marked as partial cost.
- **Daily averages** use only whole days: house consumption over days with 95 % balance coverage, import energy over
  days with 95 % grid coverage, import cost over days with complete cost. Excluded days are listed with the reason.
- **Weighted purchase price** = import cost / priced import energy.
- **Comparison** with the previous period of the same kind; for a running period the same elapsed part (same local
  wall-clock offset from the start, e.g. the 1st to the 8th, 16:00). A change is only shown when both sides are
  sufficiently measured.
- **Buckets:** time series per quarter hour (one day), hour (up to a week), day (up to 400 days) or month; cost bars
  and table per hour (one day), day (up to 62 days), month (up to two years) or quarter.
- **CSV:** the table rows plus a sum row, semicolon separated with decimal comma, units in the header, empty cells for
  unknown values, coverage per row.
- **API:** `GET /api/energy-costs/report?kind=day|week|month|quarter|year&date=YYYY-MM-DD` or
  `kind=custom&from=...&to=...`, `GET /api/energy-costs/report.csv` (same parameters), `GET /api/energy-costs/day?date=...`
  (quarter hours of one day), `GET/PUT /api/energy-costs/tariffs` (PUT admins only).

## Page (step 4)

Route `/energy-costs` ("Stromkosten" in every navigation: Zentrale sidebar and phone bar, classic top navigation,
executive sidebar and the phone navigation row). The page uses the shared Zentrale building blocks and the colours of
the selected design; charts use chart.js.

- **Period bar:** day, week, month, quarter, year, free; previous/next, "Aktuell". The selection lives in the URL
  (`?kind=month&date=...`), so a view can be shared.
- **Key figures:** house consumption (with daily average), grid import (with export), import cost (with weighted
  purchase price and cost per day, "Teilkosten" when incomplete), total after compensation (base fee and feed-in, or
  "nicht hinterlegt"); each with the change against the previous period.
- **Charts** (one y-axis each, fixed colours per quantity, validated palette for light and dark designs):
  consumption and supply (house, grid import, PV; both batteries on demand as net charging), cost bars (import cost,
  base fee, feed-in compensation negative; a day bar opens the day detail), comparison (energy and cost, current
  against previous or the same elapsed part), day detail (import, retail price and import cost per quarter hour as
  three aligned charts instead of a dual axis).
- **Collapsed details:** table with all columns, coverage and CSV download; excluded days with reason; tariff periods
  (admins edit); a short calculation note.
- **Navigation fixes found while checking the page:** the classic phone navigation row stacks icon and label below
  520 px, the classic top navigation drops its subtitles below 1700 px and its tagline below 1500 px and hands over to
  the navigation row below 1160 px, the Zentrale phone bar shrinks its labels below 420 px; otherwise five or six
  entries overlapped or widened the page.

## Cost split onto consumers and parties (step 5)

Operator request 2026-11-26: split the electricity onto heat pump, cars and the rest without extra meters, price it by
consumption and aggregate it per period, so the cost can be shared among the people living in the house. Operator
decisions (2026-11-26): price by source mix; PV consumed directly also at the feed-in compensation; one key for all
shared costs; history before the house balance from the E3/DC via RSCP (next step).

- **Consumers:** cars = wallbox energy per quarter hour (`EnergyQuarterHours.EvChargingKwh`); heat pump = hourly
  difference of its internal counter (`HeatPumpEnergyHours`, whole kWh, not calibrated); household rest = house
  consumption − cars − heat pump (includes conversion losses and measurement differences, can be slightly negative in
  a single hour).
- **Price of a quarter hour** (only where the house balance is measured): the house takes PV first, then battery
  energy, then grid; export is PV surplus first, then battery; battery charging takes the remaining PV, then grid.
  Grid import costs the dynamic price of the quarter hour, without one the fallback price (`costSplit.config`,
  initially 0.29 EUR/kWh). PV costs the feed-in compensation of the tariff period (fallback
  `gridFeedIn.compensationPricePerKwh`): what the PV owner gives up. Battery energy costs the average price of what is
  stored (both batteries as one store; PV charged at the feed-in compensation, grid charged at its price). Measured
  charging and discharging of the same quarter hour (transfer between the batteries) cancel out. Energy discharged that
  the ledger never saw being charged is priced like grid power of that quarter hour.
- **Charging losses:** battery power is measured on the DC side, so conversion losses are part of the house
  consumption. Losses inside the batteries make the stored energy smaller than what was charged: the stored energy is
  capped at the storage capacity of both batteries (`costSplit.config`, default 24 kWh = Victron about 10 + E3/DC
  about 14) while its cost stays, so the losses raise the price of the energy that comes out again.
- **Ledger:** it runs from the first measured house balance (2026-10-25) through the evaluated period, so a period
  gives the same result however it is viewed (a month equals the sum of its days).
- **Assignment:** a car pays the price mix of the quarter hour it charged in; the heat pump the mix of its UTC hour;
  the household rest the remaining house cost. Car or heat pump energy in time without a measured house balance is
  priced at the mean mix of its local calendar month ("Mittelwert der Zeiteinheit") and listed separately; without
  any measured quarter hour in that month the fallback price applies. Sum of all consumers = house cost + that energy.
- **Base fee:** shown separately (tariff periods, as in step 2), split by the key.
- **Parties:** up to 10 parties with shares that add up to 100 %. A car is recognised by the RFID card (OCPP id tag)
  of the charging session covering most of the quarter hour; each card can be assigned to one party, which pays that
  car's cost. Heat pump, household rest, cars without an assigned card and the base fee are split by the shares. The
  feed-in compensation for exported energy is not part of the split (it belongs to the PV owner).
- **Settings** (`costSplit.config`, JSON, admins edit it on the page, not through the generic settings API): fallback
  price, storage capacity, parties, cars. RFID card ids are only shown to admins; the split shows cards that are not
  assigned with their last four characters.
- **API:** `GET /api/energy-costs/split` and `GET /api/energy-costs/split.csv` (same period parameters as the report;
  rows per hour/day/month/quarter as the cost table, party totals as columns), `GET/PUT /api/energy-costs/split-config`
  (admins; GET also lists the cards the wallbox has reported).
- **Page:** card "Aufteilung nach Verbrauchern" on `/energy-costs` below the charts: source mix of the house, consumer
  table (consumption, average price, cost, who pays), base fee, total, party table, course per row with CSV, a short
  calculation note; admins open the key editor from the card.
- **History before the live measurement (one-time import, 2026-11-26, operator: "einmaliger Import, danach nicht mehr
  gebraucht"):** see "E3/DC history import" below. No RSCP history query was built.

## E3/DC history import (2026-11-26)

A one-time script (not part of the application) read the E3/DC history from the Hager Energy API
(`GET /v1/installations/{id}/energy/monthly/{YYYY-MM}?resolution=quarterHourly&timezone=Europe/Berlin`, values in Wh,
with the controller's client credentials) and wrote it into the database on the Pi:

- **EnergyQuarterHours, 2026-01-01 00:00 local to 2026-10-25 15:00 UTC (first live balance):** 12,064 new rows with
  `GridSource = HagerImport` (grid import `gridConsumption`, export `gridFeedIn`), and the balance group of 16,512
  existing decision-log rows (their grid values and prices stayed). Balance: PV = `production` (internal and external
  inverter), E3/DC battery = `batteryCharge`/`batteryDischarge`, Victron battery 0 (not known; its charging and
  discharging is part of the house consumption there), house = grid import − export + PV − battery charge + battery
  discharge, coverage 900 s. No wallbox values: car charging before 2026-10-25 is part of the household rest.
- **Check against the live measurement (1 to 26 November):** Hager grid import 1,366 kWh against 1,371 kWh measured,
  PV 347 against 348 kWh, export 10.8 against 10 kWh, house consumption 1,699 (balance formula) against 1,687 kWh.
- **2025 (imported 2026-11-28, same rules, script `import_year.py`):** all 35,040 quarter hours of 2025 (none existed),
  house consumption 18,893 kWh. No prices, heat pump or wallbox values exist for 2025: the split prices 2025 with the
  fallback price and counts heat pump and car in the household rest. The battery ledger of the split now starts on
  2025-01-01.
- **HeatPumpEnergyHours before 2026-10-20 16:00 UTC:** the year counter at the first reading of the first measured hour
  (5,723 kWh) is exactly the consumption since 1 January; it was spread over the 7,023 hours in proportion to the
  imported house consumption. Year total exact (6,691 kWh on 2026-11-26), monthly values before 20 October estimated.
- **Car charging before the wallbox measurement (BMW CarData, operator request 2026-11-26):** admins start it once in the
  key editor ("BMW-Ladehistorie": "Prüfen" shows what would be written, "Übernehmen" writes).
  `POST /api/energy-costs/ev-history-import?write=false|true[&from=&to=]` (default 1 January of this year until today)
  reads `GET /customers/vehicles/{vin}/chargingHistory` in windows of 30 days up to now, newest first (one request over
  the whole year was rejected with HTTP 400 on 2026-11-26; an older window that fails ends the import with what the newer
  ones returned), through the controller's own BMW sign-in (a separate client
  would renew the BMW tokens and end that sign-in), at most 24 requests, counted against the daily query limit. BMW's
  error code is shown with a rejection. A session
  counts as home when its map-matched position is within 300 m of the site coordinates (`site.address` with
  `pvForecast.latitude/longitude`); sessions without a position count as unknown and are skipped. Its grid energy
  (`energyConsumedFromPowerGridKwh`, AC side) is spread over the quarter hours along its charging blocks
  (`averagePowerGridKw`), otherwise evenly between start and end, and written only into quarter hours with a house
  balance and without a wallbox measurement (`EvCoveredSeconds = 0`); measured values are never replaced. Field names
  follow a community copy of BMW's customer API specification (BMW's own page could not be read); the parser accepts
  epoch seconds, epoch milliseconds and ISO times. These sessions have no RFID card: the key setting "Ladungen ohne
  Ladekarte gehören zu" assigns them to a car (`chargingWithoutCardVehicle`, its card id) or, without a car, to a party
  (`chargingWithoutCardParty`); otherwise they are split by the key. **One row per car** (operator 2026-11-28: "Ein Auto
  sollte immer nur einmal auftauchen"): the split adds up all cards of a car (same name and party) and the charging
  without a card assigned to it. A configuration stored with only a party is read with that party's car when it has
  exactly one.
  Result 2026-11-27: BMW's API only returns about the last 30 days (older windows: `CU-401 Parameter invalid`), all of
  them already measured by the wallbox, so nothing was written this way.
- **Car charging from the BMW export (2026-11-28, one-time script):** the operator exported the charging history from
  BMW month by month (xlsx: plug-in and unplug time, energy in whole kWh, charging duration, address). 102 sessions at
  the site address (house numbers 1 to 3 of the street: BMW's map matching varies) were used, 13 of them already
  measured by the wallbox (from 2026-11-01 09:00 UTC, the first quarter hour with `EvCoveredSeconds > 0`) skipped. The
  export does not say when inside the plug-in window the car charged; the charging shows in the house consumption, so
  the energy went into the quarter hours of the window with the highest house consumption (as many as the charging
  duration covers), in proportion to their consumption above the window's lower quartile, at most the house
  consumption and 2.75 kWh per quarter hour. 1,944 kWh in 2,090 quarter hours (January to October), 17.9 kWh found no
  room. Undo: set `EvCoveredSeconds = 0`, `EvChargingKwh = NULL` for the quarter hours before 2026-11-01 09:00 UTC.
  2025 (exports September to December, imported 2026-11-28 the same way): 24 sessions at the site, 712.7 kWh in 721
  quarter hours, 0.3 kWh found no room.
- **No price before 2026-05-05:** the cost report shows partial cost there; the cost split uses the fallback price.
- **Undo:** delete `EnergyQuarterHours` rows with `GridSource = 'HagerImport'`, reset the balance group of the rows
  before 2026-10-25 15:00 UTC (coverage 0, values NULL) and delete `HeatPumpEnergyHours` before 2026-10-20 16:00 UTC.

## Available history (2026-11-08)

| Quantity | From | Source |
|---|---|---|
| Grid import/export, import cost | 2026-05-05 | decision log (coverage above 98 % per month) |
| House consumption, PV, batteries, car | 2026-10-25 | live samples |

Monthly import cost computed from the decision log for the operator on 2026-11-08 (without base fee): May (from the
5th) 249.1 kWh / 68.30 EUR (13.1 kWh without price), June 45.0 kWh / 10.99 EUR, July 79.4 kWh / 22.87 EUR, August
65.8 kWh / 19.49 EUR, September 93.3 kWh / 29.30 EUR, October 747.8 kWh / 222.45 EUR, November to the 8th 370.9 kWh /
157.73 EUR; check 1 to 7 November: decision log 326.1 kWh against live samples 324.2 kWh (0.6 %). The live samples
were also exported to `backups/LiveConsumptionSamples-20261108-1622.csv.gz` on the Pi before the retention was raised.

## Limitations

- Battery power is measured on the DC side without loss correction; the house balance can be a few percent off.
- The E3/DC values (PV, battery) come from the Hager API about every 30 s; within that time the balance holds the
  last value.
- All PV is assumed behind the E3/DC (internal and external inverter); the Victron has no PV of its own.
- The price is the work price the decision log recorded for the quarter hour (the selected supplier at that time);
  where the controller did not run, there is no price and the cost is partial. Inside a fixed tariff the contract
  price applies to every quarter hour instead. Tibber's base fee has no history in the
  controller; it has to be entered as a tariff period.
- Octopus (from 2026-11-12) prices on the intraday auction IDA1; the stored price is Octopus' own, so costs stay
  correct.

## Checks

- Cost split (step 5, unit tests): source pricing and the battery ledger, cap at the storage capacity, car per quarter
  hour and heat pump per hour with the rest taking the remainder, fallback price, monthly mean outside the balance,
  party shares with assigned and unassigned cards, buckets adding up to the period, key validation, hourly heat pump
  history never overwritten after the samples are gone. The page was type-checked, not yet looked at in a browser.

- Unit tests (Business): integration and quarter-hour split, gaps without interpolation, house balance with all flows
  and only when complete, negative and missing prices, per-group merge (no downgrade) and idempotent recalculation,
  calendar periods with Monday weeks, month and quarter boundaries, DST days (23/25 hours, base fee share), same
  elapsed part across summer/winter time, tariff change within a period, partial cost and excluded days, comparison
  only when both sides are measured, CSV format, tariff validation.
- Page checked in headless Chrome with synthetic data in the Zentrale (dark and light) and classic designs at
  1440, 1280 and 1100 px and at 390 px phone width (DevTools device emulation): no horizontal overflow, aligned day
  charts, readable navigation.

## Partner API for FinancePilot (step 6)

Operator request 2026-11-27: FinancePilot (separate app on the same Pi, Docker) takes the monthly cost split and puts
it together with bank bookings flagged as shared costs into an annual statement per party. Operator decisions: read-only
API with key provided by EnergyFlowPilot; flagged bookings are split by the same key; no settlement of payments; page
and PDF per party in FinancePilot.

- **Listener:** `PartnerApiHostedService` starts its own Kestrel listener at `PartnerApi__ListenUrl`
  (`http://172.31.249.1:5095`: the host's address on FinancePilot's internal Docker network `finance-partner`), separate
  from the main application on 127.0.0.1:5094 and not proxied by nginx. Only a fixed IP address with an explicit port is
  accepted, never loopback (reachable through nginx and the Funnel) or 0.0.0.0. When the address does not exist (network
  down) it retries every minute; it never stops or delays the main application and the battery control.
- **Key:** `PartnerApi__Key` (at least 32 characters) in `/etc/energyflowpilot/api.env`, compared in constant time
  over SHA-256; FinancePilot sends it as `X-Api-Key`. Without key and address the listener stays off. Missing or wrong
  key: 401 without body and a warning with the sender address. `scripts/deploy/financepilot-partner-key.sh` (sudo on
  the Pi) creates a key and writes it into both environment files without showing it.
- **Contract:** `GET /internal/v1/cost-split?year=JJJJ` (2020 to the current year, otherwise 400 with German message);
  everything else on that port is 404. Response (camelCase, amounts in euro cents, energy in kWh): `year`,
  `generatedAtUtc`, `evaluatedUntilUtc`, `yearComplete`, `currency`, `parties` (name, sharePercent), `months` (from
  the cost split's month rows: `month` "JJJJ-MM", `complete`, and the split fields) and `total` for the year so far with
  `energyCostCents`, `baseFeeCents`, `baseFeeComplete`, `totalCents`, `heatPump`/`household` (kWh, costCents),
  `feedIn` (kWh sold to the grid and `revenueCents` = export x feed-in compensation of the day, added 2026-12-04;
  FinancePilot splits it onto the PV owners, not onto all parties),
  `vehicles` (label, party, kWh, costCents), `sharedEnergyCostCents`, `parties` (name, sharePercent, vehicleCostCents,
  sharedEnergyCostCents, baseFeeCents, totalCents), `houseCoveragePercent`, `heatPumpCoveragePercent`; `notes` (German).
  Fields are only added, never renamed (FinancePilot depends on them). Mapping: `CostSplitPartnerMapper`.
