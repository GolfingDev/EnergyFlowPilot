namespace TibberVictronController.Business.Models;

public sealed record JointBatteryElectricalLimits(IReadOnlyList<int> PhaseImportWatts, int VictronAcInputWatts,
    int VictronPhaseCount, int TotalImportWatts);
public sealed record JointBatteryLiveSnapshot(DateTimeOffset MeasuredAtUtc, IReadOnlyList<JointBatteryUnit> Batteries,
    IReadOnlyList<int> PhaseGridWatts, IReadOnlyList<int> AcOutWatts, int PrimaryAcBatteryWatts,
    int E3dcOperatingMode, JointBatteryElectricalLimits Limits);
public sealed record JointBatteryCommand(int VictronWatts, int E3dcWatts, BatteryChargeSource? ChargeSource,
    DateTimeOffset ValidUntilUtc, string Reason)
{
    /// <summary>
    /// Discharge only: the watts are the plan's shares, and the live limiter may raise them in that proportion up to
    /// the measured house demand and each battery's own limits. A battery with 0 W stays at 0 W.
    /// </summary>
    public bool FollowsDemand { get; init; }

    /// <summary>
    /// Circuit test: both batteries stay at 0 W whatever the site does (no PV storage, no feed-in stop), so every
    /// load step the operator causes shows in full on the grid meter and in the house consumption.
    /// </summary>
    public bool HoldsBothBatteries { get; init; }
}
public sealed record JointBatteryExecutionSnapshot(string Status, string Message, DateTimeOffset UpdatedAtUtc,
    bool OwnsControl, int VictronTargetWatts = 0, int E3dcTargetWatts = 0,
    int VictronMeasuredWatts = 0, int E3dcMeasuredWatts = 0, DateTimeOffset? ValidUntilUtc = null)
{
    /// <summary>Settings a blocker is missing; the page offers to enter them.</summary>
    public IReadOnlyList<string> MissingSettings { get; init; } = [];
}

/// <summary>Process-local state is shared between execution scopes; the recovery obligation is also persisted separately.</summary>
public sealed class JointBatteryExecutionState
{
    private JointBatteryExecutionSnapshot current = new("Disabled", "Gemeinsame Hardwareausfuehrung deaktiviert.", DateTimeOffset.MinValue, false);
    public JointBatteryExecutionSnapshot Current => Volatile.Read(ref current);
    public void Set(JointBatteryExecutionSnapshot snapshot) => Interlocked.Exchange(ref current, snapshot);
    public int Direction { get; set; }
    public int NeutralSamples { get; set; }
    public DateTimeOffset? SettlingSinceUtc { get; set; }
    public DateTimeOffset? BlockedUntilUtc { get; set; }

    /// <summary>Tolerated read misses since the last successful read; see JointBatteryExecutionCoordinator.MayKeepSetpoints.</summary>
    public int ConsecutiveReadMisses { get; set; }
    /// <summary>Device message of the last tolerated read miss, for the operational event.</summary>
    public string? LastReadMissDetail { get; set; }

    /// <summary>Outcome of the last finished manual charge, shown on the dashboard until the next one starts.</summary>
    public string? ManualChargeResult { get; set; }

    /// <summary>Outcome of the last finished circuit test, shown on the control page until the next one starts.</summary>
    public string? CircuitTestResult { get; set; }

    /// <summary>Last outcome of pausing or resuming the heat pump's heating circuits for a circuit test.</summary>
    public string? CircuitTestHeatingMessage { get; set; }

    private JointBatterySlot? committedSlot;
    /// <summary>Basic action fixed for its quarter hour; fresh plans may update watts and battery allocation within that action.</summary>
    public JointBatterySlot? CommittedSlot { get => Volatile.Read(ref committedSlot); set => Volatile.Write(ref committedSlot, value); }

    private JointBatteryLiveSnapshot? lastLive;
    /// <summary>Most recent live reading of both batteries; lets a manual charge measure its progress without an extra device read.</summary>
    public JointBatteryLiveSnapshot? LastLive { get => Volatile.Read(ref lastLive); set => Volatile.Write(ref lastLive, value); }
}
