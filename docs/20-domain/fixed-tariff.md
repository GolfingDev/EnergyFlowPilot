# Fixed electricity tariff

Operator request 2026-12-04. A time-limited contract with one gross work price per kWh replaces the dynamic
supplier's prices for its validity. Outside every fixed-tariff period the dynamic supplier's prices and rules apply
again automatically; the dynamic provider configuration (`electricityPrices.provider` and its access data) stays as it
is and is never switched.

## Setting and editing

- Stored in `electricityTariff.fixedPeriods` (JSON list, default `[]`). The key is internal: it is not part of the
  generic settings list and `PUT /api/settings/{key}` refuses it. It is edited only through:
  - `GET /api/electricity-prices/fixed-tariffs` (every signed-in user): periods with state (`active`, `planned`,
    `ended`), the active and the next period, the current grid-charge lock reason and the recalculation status;
  - `POST /api/electricity-prices/fixed-tariffs/preview` (admin): validates a proposed list and describes its effect
    without saving;
  - `PUT /api/electricity-prices/fixed-tariffs` (admin): validates, saves and signals the background recalculation.
- Page: Einstellungen > "Stromtarif & Prognosen" > card "Festtarif" (`FixedTariffEditor.vue`). A change is always
  previewed before it can be saved; the preview lists the changed day ranges (old -> new price), the measured import
  cost before and after for days that already passed, and how many stored battery savings days will be recalculated.
- One period: contract name or supplier (1-80 characters), gross work price in EUR/kWh (> 0, at most 2 EUR; the page
  takes ct/kWh), start date, optional end date. Dates are local days of Europe/Berlin, both inclusive: a period
  `01.12.2026 - 31.12.2026` starts at local midnight of 1 December and ends at local midnight after 31 December. Without
  an end date the period is open-ended. At most 50 periods; periods must not overlap (also not on one shared day, and an
  open-ended period followed by another one overlaps). The error names both contracts.
- The contract price is final: no surcharge, VAT or base fee is added. Base fee and feed-in compensation stay in the
  tariff periods `electricityTariff.periods` (page "Stromkosten & Verbrauch"), which already model them per period;
  no second base fee setting exists.
- An unreadable stored value counts as "no fixed tariff" (dynamic prices) and is flagged on the page; it never throws.

Code: `Business/Prices/FixedTariffs.cs` (schedule and rules), `FixedTariffService.cs` (preview, save),
`FixedTariffRevaluation.cs` (savings recalculation), `Api/Prices/FixedTariffEndpoints.cs`,
`Api/Prices/FixedTariffRevaluationBackgroundService.cs`.

## Price determination

All consumers read prices through the one scoped `IElectricityPriceForecastProvider`
(`Dal/Prices/SelectedElectricityPriceForecastProvider`), which composes the fixed tariff:

- Every quarter hour inside a period gets the contract price and `IsFixedTariff = true`; quarter hours outside keep the
  supplier's price. A range can cross several boundaries (dynamic -> fixed -> dynamic -> fixed); local midnights are
  whole UTC hours, so the boundaries are quarter-hour aligned also on daylight saving days (92 or 100 quarter hours).
- A range entirely inside fixed tariffs does not call the supplier at all, so a failing supplier API changes nothing.
  When the supplier fails and the range starts inside a fixed tariff, the fixed part is returned (a shorter horizon,
  like an unpublished next day); a range starting with dynamic prices fails as before. Dynamic prices are never invented.
- `ElectricityPriceProvider` in decision input logs is `fixedTariff` while a fixed tariff applies. The supplier price
  history (comparable-day estimates, continuation value, price forecast fit) filters by supplier and therefore never
  learns contract prices as market prices; fixed slots are also never written to `PublishedPriceSlots`.
- The joint plan overlays the cached prices once more (`JointBatteryPlanCalculation`), the price timeline overlays its
  past and cached upcoming slots (`PriceTimelineService`, slots carry `isFixedTariff`, shown as "Festpreis").
- Dashboard summary: during a fixed tariff the current price is the contract price, `priceSource = fixedTariff`,
  `supplierName` = contract name and `fixedTariff` carries name, price and validity; plan slots carry `isFixedTariff`.
  The status snapshot has `activeFixedTariff` (Leitstand status list). All templates (Zentrale, Leitstand, Horizont,
  Orbit, Workspace, classic dashboard) show this compactly; there is no extra rule list on the dashboard.

## Battery control during a fixed tariff

Within one fixed tariff no quarter hour is cheaper than another, so energy bought from the grid only adds conversion
losses and wear. Rules (both decision paths unless stated):

| Rule | Where it is enforced |
|---|---|
| No automatic grid charging of Victron or E3/DC | joint: `JointBatteryPlanner` forbids grid charging in `IsFixedTariff` slots; single battery: `BatterySocOptimizer` (`CanGridCharge`) |
| A committed or newly planned grid-charge quarter hour is not executed | `JointBatteryTickSelector` (input `GridChargeLockReason`): the committed grid slot is dropped at once, not at the end of its quarter hour, and the tick runs self-consumption with the lock as cause |
| Last guard before the hardware | joint: `JointBatteryTickSelector.WithoutGridCharging` in `JointBatteryExecutionBackgroundService.TickAsync` right before the coordinator (settings read fresh in that tick); single battery: `CurrentBatteryDecisionService.SaveDecisionAsync` turns every grid charge into idle with rule `FIXED_TARIFF_GRID_CHARGE_BLOCKED`, and `SupplementaryGridChargeSafety` (used by `MqttVictronSetpointPublisher` and the setpoint refresh) stops a running Victron grid charge between decision cycles |
| Manual grid charge is refused | `POST /api/joint-battery/manual-charge` and `POST /api/manual-charge` answer with the German lock reason (409 for the single-battery endpoint); both status DTOs carry `blockedReason`, every start button is disabled with that text |
| A running manual charge ends at the tariff start | joint: the execution tick stops it (event `JointBatteryManualCharge`, `ManualChargeResult`); single battery: the decision service clears the manual setting. It is ended for good and never resumes when the tariff ends |
| PV surplus is still stored, the house is still supplied from the batteries | unchanged; reserves, efficiencies, power and phase limits, ownership, neutral direction changes, watchdog and release stay as they are |
| No price-based holding within the same tariff | joint planner: a tiny time preference (1e-6 EUR/kWh per remaining slot) on fixed import prices breaks the tie between "discharge now" and "hold for a later slot of the same price"; the continuation value of energy left at a horizon end inside a fixed tariff is capped at 85 % of the contract price (`JointBatteryContinuationEstimator.WithinFixedTariff`) |
| Known future tariff changes are used | the horizon contains the real prices after the change (dynamic or another fixed price); holding energy for a dearer period after the tariff stays possible |

Device switches (`victron.dryRun`, `jointBattery.executionEnabled`, ...) are unchanged and still checked by the callers.

## Retroactive costs and battery savings

A change can reach back into the past (start date before today). Measurements, decision logs, observation logs and
the price archive are never changed.

- **Electricity costs** (report, day detail, cost split, partner API): `EnergyCostReportService.GetPricedAsync` applies
  the contract price to the stored quarter hours when they are read (`FixedTariffSchedule.Apply`); inside a fixed
  tariff a quarter hour is priced completely, also where no supplier price was recorded. Stored quarter hours keep the
  observed price, so a later change or removal takes effect immediately and can be undone. Feed-in compensation and
  base fee stay separate (tariff periods). There is no cost cache to invalidate; every period is summed from quarter
  hours on request.
- **Battery savings** (`BatterySavingsByBattery`, Victron and E3/DC per day; the joint sum and week, month, year and
  total values are always summed from these rows when read, so there is no aggregate to invalidate and no double
  counting). Each row stores its price basis in `FixedPricePerKwh` (null = dynamic prices). A row is stale when that
  basis differs from the price that now applies to its day. `FixedTariffRevaluationBackgroundService` brings stale rows
  in line: 1 minute after the start, after every save and hourly, never inside an HTTP request.
  - Day inside a fixed tariff: revalued exactly from the stored daily energies: grid-charge cost = grid-charged kWh x
    price, avoided cost = discharged kWh x price, net = avoided - grid-charge cost - PV opportunity cost (feed-in
    based, unchanged). No raw samples needed; works for every stored day.
  - Day back to dynamic prices (fixed tariff removed or shortened): recalculated from the raw live samples with the
    archived applied supplier prices (`IPublishedPriceArchive.GetAppliedAsync`), with the usual rule that a stored day
    is only replaced by an at least as complete one. Raw samples are deleted after `telemetry.liveSampleRetentionDays`;
    older days keep their stored value and are reported as "nicht neu berechenbar" with the reason (missing prices or
    missing samples) and the price they are still valued with.
  - Every run replaces whole rows, so an interrupted run resumes by itself and a repeated run changes nothing.
- The page shows the recalculation status (running, affected days, last run, not recalculable days, error text).

## Limitations

- The car's cheap-price threshold and the hot-water automation see a flat price during a fixed tariff; their own rules
  are unchanged (no extra grid charging of the batteries results from them).
- Savings days that were never stored are not created retroactively; the existing accounting creates rows only from raw
  samples.
- A battery movement that a sample interval carries across the local midnight at a tariff boundary is valued with the
  price of the day its sample belongs to (same as for supplier changes).
- Grid-charge losses of earlier dynamic days are not reassigned; only the price changes.
