using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;
using TibberVictronController.Business.Prices;
using TibberVictronController.Dal.Battery;
using TibberVictronController.Dal.HagerEnergy;

namespace TibberVictronController.Api.Configuration;

public interface ISupplementaryGridChargeSafety
{
    Task<BatteryDecisionReason?> CheckAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Rechecks at the hardware boundary, including between decision cycles, whether a Victron grid charge may continue:
/// the current E3/DC snapshot and a fixed tariff (which forbids grid charging; operator 2026-12-04).
/// </summary>
public sealed class SupplementaryGridChargeSafety(
    HagerEnergyTelemetrySnapshotStore snapshots, DatabaseHagerEnergySettingsProvider settings,
    SupplementaryGridChargeGuard guard, IUtcClock clock,
    ILogger<SupplementaryGridChargeSafety> logger, IControllerSettingStore? settingStore = null) : ISupplementaryGridChargeSafety
{
    public async Task<BatteryDecisionReason?> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            // A failure to read the fixed tariff stops the charge below, like a missing E3/DC reading.
            if ((await FixedTariffSettings.ReadAsync(settingStore, cancellationToken)).GridChargeLockReason(clock.UtcNow) is { } locked)
                return new BatteryDecisionReason(CurrentBatteryDecisionRuleIds.FixedTariffGridChargeBlocked, locked);
            var snapshot = snapshots.Current;
            var required = snapshot is not null || await settings.IsConfiguredAsync(cancellationToken);
            return guard.Evaluate(SelectedCurrentSiteTelemetryProvider.WithSupplementaryTelemetry(
                new CurrentSiteTelemetry(0, 0, clock.UtcNow), snapshot, required), clock.UtcNow);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "E3/DC-Transfersperre konnte nicht geprueft werden. Netzladung wird sicherheitshalber gestoppt.");
            return guard.Evaluate(new CurrentSiteTelemetry(0, 0, clock.UtcNow)
                { SupplementaryBatteryMonitoringRequired = true }, clock.UtcNow);
        }
    }
}
