using TibberVictronController.Api.EvCharging;
using TibberVictronController.Business.EvCharging;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Api.Tests;

/// <summary>
/// The car's view of the joint battery plan. Regression of 2026-11-28: the car (asleep, SuspendedEV) did not take the
/// 16 A of its planned quarter hour; the joint plan's running quarter hour holds the live net load, so adding the
/// planned car energy back made phantom PV surplus, and five minutes into every planned quarter hour the control
/// paused until the next one.
/// </summary>
public sealed class EvChargePlanServiceSlotTests
{
    private static readonly DateTimeOffset QuarterStart = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly EvCarParameters Car = new(67, 18, 15, 5, 11000);
    // Joint plan calculated at 08:04: house 400 W measured live, car drawing nothing, almost no PV in November morning.
    private const decimal LiveHouseKwh = 0.1m;
    private const decimal PvKwh = 0.02m;
    private const decimal LaterPvKwh = 1.0m;
    private const double PlannedCarKwh = 2.75;

    [Fact]
    public void RunningQuarterHourAddsBackTheMeasuredCarPowerNotThePlannedEnergy()
    {
        var slots = EvChargePlanService.ToCarSlots(JointPlan(), _ => PlannedCarKwh, liveCarWatts: 0);

        Assert.Equal(0, slots[0].SurplusKwh, 3);
        // Later quarter hours hold the planned car energy in their consumption forecast; adding it back leaves the
        // forecast surplus of PV over the house (1.0 - 0.3 kWh).
        Assert.Equal(0.7, slots[1].SurplusKwh, 3);
    }

    [Fact]
    public void ChargingCarIsNotMistakenForSurplusInTheRunningQuarterHour()
    {
        // While the car takes 11 kW, the live net load contains it; adding it back leaves the real (here: no) surplus.
        var slots = EvChargePlanService.ToCarSlots(JointPlan(liveNetLoadKwh: LiveHouseKwh + 2.75m), _ => PlannedCarKwh, liveCarWatts: 11000);

        Assert.Equal(0, slots[0].SurplusKwh, 3);
    }

    [Fact]
    public void CarThatDoesNotTakeItsCurrentKeepsItsPlannedQuarterHour()
    {
        var now = QuarterStart.AddMinutes(5);
        var slots = EvChargePlanService.ToCarSlots(JointPlan(), _ => PlannedCarKwh, liveCarWatts: 0);
        var plan = EvChargePlanner.Plan(new EvChargePlanInput(now, 15, 100, Car, 30, 0.08, slots, [])
        {
            BaseMode = EvBaseChargeMode.Immediate,
            ImmediateTargetSocPercent = 35,
            FutureValuePerKwh = 0.25
        });

        var decision = EvChargingDecider.Decide(new EvChargingDecisionInput(now, plan, null, 0));

        Assert.Equal(EvChargingMode.Plan, decision.Mode);
        Assert.Equal(16, decision.Amps);
    }

    // The first slot is the quarter hour the joint plan was calculated in: its consumption is the live net load plus the
    // forecast PV (BatteryForecastService.ApplyCurrentNetLoad). The other slots carry house plus planned car energy.
    private static JointBatteryPlan JointPlan(decimal liveNetLoadKwh = LiveHouseKwh)
    {
        var slots = Enumerable.Range(0, 16).Select(index =>
        {
            var start = QuarterStart.AddMinutes(15 * index);
            var pv = index == 0 ? PvKwh : LaterPvKwh;
            var consumption = index == 0 ? liveNetLoadKwh + PvKwh : 0.3m + (decimal)PlannedCarKwh;
            return new JointBatterySlot(new ForecastTimeSlot(start, start.AddMinutes(15)), 0.39m, "EUR", false, null, [], "Testplan", false,
                pv, consumption);
        }).ToArray();
        return new JointBatteryPlan(QuarterStart.AddMinutes(4), [], slots, 0, []);
    }
}
