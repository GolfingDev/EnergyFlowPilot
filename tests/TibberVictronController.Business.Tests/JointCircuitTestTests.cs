using TibberVictronController.Business.Decisions;

namespace TibberVictronController.Business.Tests;

public sealed class JointCircuitTestTests
{
    private static readonly DateTimeOffset Marker = new(2026, 11, 28, 22, 0, 0, TimeSpan.Zero);

    private static IEnumerable<(DateTimeOffset, decimal)> Steady(int fromSecond, int toSecond, decimal watts) =>
        Enumerable.Range(fromSecond, toSecond - fromSecond + 1).Select(s => (Marker.AddSeconds(s), watts));

    [Theory]
    [InlineData(-10)]
    [InlineData(10)]
    public void SwitchingShortlyBeforeOrAfterTheMarkerGivesTheFullStep(int switchSecond)
    {
        var samples = Steady(-60, switchSecond - 1, 1450m).Concat(Steady(switchSecond, 60, 950m));
        var step = JointCircuitTest.MeasureStep(samples, Marker, Marker.AddMinutes(1));
        Assert.Equal(1450m, step.BeforeWatts);
        Assert.Equal(950m, step.AfterWatts);
        Assert.Equal(-500m, step.StepWatts);
        Assert.False(step.Pending);
    }

    [Fact]
    public void ResultIsPendingUntilTheWindowAfterTheMarkerIsComplete()
    {
        var samples = Steady(-60, 20, 500m).ToArray();
        var step = JointCircuitTest.MeasureStep(samples, Marker, Marker.AddSeconds(20));
        Assert.True(step.Pending);
        Assert.Equal(500m, step.BeforeWatts);
        Assert.Null(step.AfterWatts);
        Assert.Null(step.StepWatts);
    }

    [Fact]
    public void AGapInTheSamplesGivesNoValueInsteadOfAGuess()
    {
        var samples = Steady(-60, -40, 500m).Concat(Steady(15, 60, 300m));
        var step = JointCircuitTest.MeasureStep(samples, Marker, Marker.AddMinutes(2));
        Assert.Null(step.BeforeWatts);
        Assert.Equal(300m, step.AfterWatts);
        Assert.Null(step.StepWatts);
    }

    [Theory]
    [InlineData(60, 23)]   // 1.0 h
    [InlineData(61, 22)]   // rounded up to 1.5 h
    [InlineData(5, 24)]    // shortest pause 0.5 h
    [InlineData(180, 19)]  // 3.0 h
    [InlineData(900, 1)]   // never longer than the device's 12 h
    public void HeatingPauseCoversTheRemainingTestInHalfHourSteps(int minutes, int expected) =>
        Assert.Equal(expected, JointCircuitTest.HeatingPauseValue(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void OnlyAutomaticCircuitsArePausedAndOnlyStillPausedOnesResumed()
    {
        var reading = new TibberVictronController.Business.Abstractions.WeishauptHeatingPauseReading("wbb", [new(1, 25), new(3, 30)]);
        Assert.Equal([1], JointCircuitTest.CircuitsToPause(reading));

        var later = new TibberVictronController.Business.Abstractions.WeishauptHeatingPauseReading("wbb", [new(1, 23), new(3, 25)]);
        // Circuit 3 is already back on Automatik (device or operator): nothing to write there.
        Assert.Equal([1], JointCircuitTest.CircuitsToResume(later, [1, 3]));
        // A party the operator started meanwhile is not a pause and stays.
        Assert.Empty(JointCircuitTest.CircuitsToResume(new("wbb", [new(1, 30)]), [1]));
    }

    [Fact]
    public void HoldCommandIsShortLivedAndMarkedAsHold()
    {
        var hold = JointCircuitTest.HoldCommand(Marker);
        Assert.True(hold.HoldsBothBatteries);
        Assert.Equal((0, 0), (hold.VictronWatts, hold.E3dcWatts));
        Assert.Equal(Marker.AddSeconds(15), hold.ValidUntilUtc);
    }
}
