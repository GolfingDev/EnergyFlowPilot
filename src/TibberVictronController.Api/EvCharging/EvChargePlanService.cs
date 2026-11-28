using System.Globalization;
using TibberVictronController.Api.JointBattery;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.EvCharging;
using TibberVictronController.Business.Models;
using TibberVictronController.Business.Services;

namespace TibberVictronController.Api.EvCharging;

public sealed record EvChargePlanView(EvChargePlan Plan, string SlotSource, EvTripPlanView Trips)
{
    public EvBaseChargeChoiceState? BaseChoice { get; init; }

    public EvCheapPriceThreshold? CheapThreshold { get; init; }

    /// <summary>From here on the plan works with forecast exchange prices (energyforecast.de); null without forecast.</summary>
    public DateTimeOffset? ForecastFromUtc { get; init; }
}

/// <summary>
/// Collects the inputs of the car charging plan. Prices and PV surplus come from the joint battery plan: its slots
/// already hold price, PV and consumption forecasts and the planned home battery charging, so the car only gets PV
/// that would otherwise be fed in. Without a current joint plan the plain price forecast is used (no PV surplus).
/// </summary>
public sealed class EvChargePlanService(
    EvTripPlanningService trips,
    JointBatteryRuntimeState joint,
    IServiceProvider services,
    IControllerSettingStore settings,
    EvChargeLoadForecast carLoad,
    IUtcClock clock)
{
    private static readonly TimeSpan JointPlanMaximumAge = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PriceHorizon = TimeSpan.FromHours(36);

    public async Task<EvChargePlanView> GetAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var tripView = await trips.GetPlanAsync(cancellationToken);
        var (published, source) = await SlotsAsync(now, cancellationToken);
        var extension = await ExtendWithForecastAsync(published, now, cancellationToken);
        var slots = extension.Slots;
        if (extension.ForecastFromUtc is not null) source += " + Preisprognose (energyforecast.de)";
        var car = services.GetRequiredService<ICarStatusSource>().Car;
        var choice = await services.GetRequiredService<EvBaseChargeChoiceService>().GetAsync(cancellationToken);
        var cheap = await services.GetRequiredService<EvCheapPriceThresholdCache>().GetAsync(services, cancellationToken);
        var plan = EvChargePlanner.Plan(new EvChargePlanInput(
            now,
            car.StateOfChargeEstimatePercent(tripView.Car.UsableCapacityKwh),
            car.TargetStateOfChargePercent,
            tripView.Car,
            await NumberAsync(ControllerSettingDefaults.EvCarBaseSocKey, cancellationToken),
            await NumberAsync(ControllerSettingDefaults.GridFeedInCompensationPricePerKwhKey, cancellationToken),
            slots,
            tripView.Plan.Trips)
        {
            BaseMode = choice.Mode,
            ImmediateTargetSocPercent = choice.ImmediateTargetPercent,
            FutureValuePerKwh = cheap.PricePerKwh
        });
        return new EvChargePlanView(plan, source, tripView) { BaseChoice = choice, CheapThreshold = cheap, ForecastFromUtc = extension.ForecastFromUtc };
    }

    // Before the next day's prices are published (about 13:00) the known prices end at midnight. The stored price forecast
    // fills the rest of the usual horizon, so a cheap night is planned for and an expensive one is not waited for.
    // A failing forecast only means planning on published prices as before.
    private async Task<EvForecastExtension> ExtendWithForecastAsync(IReadOnlyList<EvChargeSlotInput> slots, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (services.GetService<IPriceForecastSnapshotRepository>() is not { } repository) return new(slots, null);
        var horizonEnd = JointPlanInputFallback.QuarterStart(now) + PriceHorizon;
        try
        {
            var snapshots = RetailPriceForecast.Fresh(await repository.GetAsync(JointPlanInputFallback.QuarterStart(now), horizonEnd, cancellationToken), now);
            return EvPriceForecastExtension.Extend(slots, snapshots, horizonEnd);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new(slots, null);
        }
    }

    private async Task<(IReadOnlyList<EvChargeSlotInput> Slots, string Source)> SlotsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (joint.Current.Plan is { } plan && now - plan.CalculatedAtUtc <= JointPlanMaximumAge && plan.Slots.Count > 0)
            return (ToCarSlots(plan, carLoad.KwhFor, services.GetService<IEvChargerStatusSource>()?.Current.PowerWatts ?? 0), "Akkuplan");

        var start = JointPlanInputFallback.QuarterStart(now);
        IReadOnlyList<TibberPriceForecastSlot> prices;
        try
        {
            prices = await services.GetRequiredService<IElectricityPriceForecastProvider>().GetPriceForecastAsync(start, start + PriceHorizon, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            prices = services.GetService<JointBatteryInputCache>()?.Prices.Items ?? [];
        }

        return (prices.Select(price => new EvChargeSlotInput(price.TimeSlot.StartsAtUtc, price.TimeSlot.EndsAtUtc, (double)price.TotalPricePerKwh,
            price.IsEstimated, 0)).ToArray(), "Preisprognose");
    }

    /// <summary>
    /// The joint plan's slots as the car sees them. Its first slot is the quarter hour it was calculated in, and there
    /// the consumption is the live net load (BatteryForecastService.ApplyCurrentNetLoad), which holds what the car
    /// really draws, not what it was planned to draw. Adding the planned energy back there turned a car that did not
    /// take its current (asleep, SuspendedEV) into phantom PV surplus: the running quarter hour became "PV only" and
    /// the control paused it five minutes after it started (operator 2026-11-28). So that slot adds back the
    /// wallbox's measured power instead.
    /// </summary>
    public static IReadOnlyList<EvChargeSlotInput> ToCarSlots(JointBatteryPlan plan, Func<DateTimeOffset, double> plannedCarKwh,
        double liveCarWatts) =>
        plan.Slots.Select((slot, index) => ToCarSlot(slot, index == 0
            ? Math.Max(0, liveCarWatts) / 1000d * slot.TimeSlot.Duration.TotalHours
            : plannedCarKwh(slot.TimeSlot.StartsAtUtc))).ToArray();

    /// <summary>
    /// Splits the PV of a joint plan slot for the car: what would be fed in (free surplus) and what the home batteries
    /// would store (the car takes that only for a coming trip, operator 2026-11-06). The joint plan's consumption
    /// already contains the car's own planned charging; it is added back so the car does not plan against itself and
    /// the two plans do not oscillate.
    /// </summary>
    public static EvChargeSlotInput ToCarSlot(JointBatterySlot slot, double plannedCarKwh)
    {
        var hours = slot.TimeSlot.Duration.TotalHours;
        var pvAfterHouse = Math.Max(0, (double)(slot.ExpectedPvKwh - slot.ExpectedConsumptionKwh) + plannedCarKwh);
        var batteryChargeKwh = slot.Targets.Where(target => target.SignedPowerWatts > 0).Sum(target => target.SignedPowerWatts) / 1000d * hours;
        return new EvChargeSlotInput(slot.TimeSlot.StartsAtUtc, slot.TimeSlot.EndsAtUtc, (double)slot.PricePerKwh, slot.IsPriceEstimated,
            Math.Max(0, pvAfterHouse - batteryChargeKwh))
        {
            BatteryPvKwh = Math.Min(batteryChargeKwh, pvAfterHouse)
        };
    }

    private async Task<double> NumberAsync(string key, CancellationToken cancellationToken) =>
        double.TryParse((await settings.GetSettingAsync(key, cancellationToken))?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new MissingSettingException($"Die Einstellung {key} fehlt oder ist keine Zahl.", key);
}
