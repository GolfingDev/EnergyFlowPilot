using TibberVictronController.Business.EvCharging;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Tests;

/// <summary>
/// The car that does not take its current (2026-11-28: a BMW i4 answered every 16 A offer with SuspendedEV after a
/// night at 0 A and charged nothing for eleven hours).
/// </summary>
public sealed class EvCarNotDrawingWatchTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 5, 15, 0, TimeSpan.Zero);
    private readonly EvCarNotDrawingWatch watch = new();

    [Fact]
    public void RefusedOfferIsReportedAfterFiveMinutesAndNotifiedOnce()
    {
        Assert.Null(Observe(Start).SinceUtc);
        Assert.Null(Observe(Start.AddMinutes(4.5)).SinceUtc);

        var reported = Observe(Start.AddMinutes(5));
        var later = Observe(Start.AddMinutes(10));

        Assert.Equal(Start, reported.SinceUtc);
        Assert.True(reported.Notify);
        Assert.Equal(Start, later.SinceUtc);
        Assert.False(later.Notify);
    }

    [Fact]
    public void PausedWallboxIsNoRefusal()
    {
        // Overnight the plan paused at 0 A; the wallbox then reports SuspendedEVSE, but even SuspendedEV is no
        // refusal while nothing is offered.
        Observe(Start, amps: 0, status: EvConnectorStatus.SuspendedEvse);
        Assert.Null(Observe(Start.AddHours(1), amps: 0, status: EvConnectorStatus.SuspendedEvse).SinceUtc);
        Assert.Null(Observe(Start.AddHours(2), amps: 0).SinceUtc);
    }

    [Fact]
    public void WallboxAtItsOwnFullSettingCountsAsOffered()
    {
        Observe(Start, amps: null);

        Assert.Equal(Start, Observe(Start.AddMinutes(5), amps: null).SinceUtc);
    }

    [Fact]
    public void CarAtItsOwnTargetRightlyTakesNothing()
    {
        Observe(Start, soc: 80, target: 80);

        Assert.Null(Observe(Start.AddMinutes(30), soc: 79.5, target: 80).SinceUtc);
    }

    [Fact]
    public void PauseOfThePlanRestartsTheTime()
    {
        Observe(Start);
        Observe(Start.AddMinutes(4), amps: 0, status: EvConnectorStatus.SuspendedEvse);
        Observe(Start.AddMinutes(6));

        Assert.Null(Observe(Start.AddMinutes(10)).SinceUtc);
        Assert.Equal(Start.AddMinutes(6), Observe(Start.AddMinutes(11)).SinceUtc);
    }

    [Fact]
    public void PauseAfterTheMessageDoesNotRepeatIt()
    {
        Observe(Start);
        Assert.True(Observe(Start.AddMinutes(5)).Notify);
        Observe(Start.AddMinutes(10), amps: 0, status: EvConnectorStatus.SuspendedEvse);
        Observe(Start.AddMinutes(20));

        Assert.False(Observe(Start.AddMinutes(25)).Notify);
    }

    [Fact]
    public void ChargingInBetweenMakesALaterRefusalNewsAgain()
    {
        Observe(Start);
        Assert.True(Observe(Start.AddMinutes(5)).Notify);
        Assert.Null(Observe(Start.AddMinutes(6), status: EvConnectorStatus.Charging).SinceUtc);
        Observe(Start.AddMinutes(30));

        Assert.True(Observe(Start.AddMinutes(35)).Notify);
    }

    [Fact]
    public void PluggingInAgainStartsAfresh()
    {
        Observe(Start);
        Assert.True(Observe(Start.AddMinutes(5)).Notify);
        Observe(Start.AddMinutes(6), transaction: 15);

        Assert.Null(Observe(Start.AddMinutes(10), transaction: 15).SinceUtc);
        Assert.True(Observe(Start.AddMinutes(11), transaction: 15).Notify);
    }

    [Fact]
    public void WithoutSessionOrConnectionNothingIsReported()
    {
        Observe(Start, transaction: null);
        Assert.Null(Observe(Start.AddMinutes(10), transaction: null).SinceUtc);

        Observe(Start.AddMinutes(11), connected: false);
        Assert.Null(Observe(Start.AddMinutes(20), connected: false).SinceUtc);
    }

    private EvCarNotDrawingState Observe(DateTimeOffset now, double? amps = 16, EvConnectorStatus status = EvConnectorStatus.SuspendedEv,
        int? transaction = 14, bool connected = true, double? soc = 15, double? target = 100) =>
        watch.Observe(new EvCarNotDrawingInput(now,
            new EvChargerSnapshot { IsConnected = connected, ConnectorStatus = status, ActiveTransactionId = transaction }, amps, soc, target));
}
