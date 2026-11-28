using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.EvCharging;

/// <summary>
/// One control cycle as the watch sees it. OfferedAmps: the current the wallbox is told to give (null: no limit, i.e.
/// its own full setting; 0: paused).
/// </summary>
public sealed record EvCarNotDrawingInput(
    DateTimeOffset NowUtc,
    EvChargerSnapshot Wallbox,
    double? OfferedAmps,
    double? CarSocPercent,
    double? CarTargetSocPercent);

/// <summary>SinceUtc: since when the car refuses an offered current (null: no problem). Notify: send the push now.</summary>
public sealed record EvCarNotDrawingState(DateTimeOffset? SinceUtc, bool Notify)
{
    public static readonly EvCarNotDrawingState None = new(null, false);
}

/// <summary>
/// Notices a car that does not take the current the wallbox offers. A BMW i4 that waited long at 0 A (several failed
/// starts during the night) stopped trying and answered every later offer with SuspendedEV; nothing the wallbox
/// could send woke it, only plugging in again or starting the charge in the BMW app (operator 2026-11-28: no charge
/// for eleven hours, noticed only when the car was needed). OCPP has no command that reliably wakes a car, so the
/// driver is told, once per charging session, while there is still time.
/// </summary>
public sealed class EvCarNotDrawingWatch
{
    // A car that is awake starts within seconds; the BMW reported SuspendedEV five seconds after each offer.
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);
    // A car at its own target state of charge rightly takes nothing; one percent covers BMW's rounding.
    private const double FullTolerancePercent = 1;

    private DateTimeOffset? refusingSinceUtc;
    private int? transaction;
    private bool notified;

    public EvCarNotDrawingState Observe(EvCarNotDrawingInput input)
    {
        var wallbox = input.Wallbox;
        if (wallbox.ActiveTransactionId != transaction)
        {
            // A new session (plugged in again) starts afresh, including the one message.
            (transaction, refusingSinceUtc, notified) = (wallbox.ActiveTransactionId, null, false);
        }

        if (wallbox.ConnectorStatus == EvConnectorStatus.Charging)
        {
            // It charged again, so a later refusal is news worth another message.
            (refusingSinceUtc, notified) = (null, false);
            return EvCarNotDrawingState.None;
        }

        var offered = input.OfferedAmps is null || input.OfferedAmps >= EvChargingDecider.MinimumAmps;
        var full = input is { CarSocPercent: { } soc, CarTargetSocPercent: { } target } && soc >= target - FullTolerancePercent;
        if (!wallbox.IsConnected || transaction is null || !offered || full || wallbox.ConnectorStatus != EvConnectorStatus.SuspendedEv)
        {
            // A pause of the plan is no refusal; the time counts again from the next offer.
            refusingSinceUtc = null;
            return EvCarNotDrawingState.None;
        }

        refusingSinceUtc ??= input.NowUtc;
        if (input.NowUtc - refusingSinceUtc < Patience) return EvCarNotDrawingState.None;
        var notify = !notified;
        notified = true;
        return new EvCarNotDrawingState(refusingSinceUtc, notify);
    }

    public void Reset() => (refusingSinceUtc, transaction, notified) = (null, null, false);
}
