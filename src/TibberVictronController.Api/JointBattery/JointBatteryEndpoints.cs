using Microsoft.AspNetCore.Http.HttpResults;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Api.JointBattery;

public static class JointBatteryEndpoints
{
    public static IEndpointRouteBuilder MapJointBatteryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Historical route name: returns the current joint plan and the execution state, also while execution is live.
        // IsShadow in the response means "execution is not live" (switched off or global dry run).
        endpoints.MapGet("/api/joint-battery/shadow", async (JointBatteryRuntimeState state, JointBatteryExecutionState executionState,
            IUtcClock clock, IControllerSettingStore settings, JointManualChargeService manualCharge, CancellationToken cancellationToken) =>
        {
            var manualChargeStatus = await manualCharge.GetStatusAsync(cancellationToken);
            var recoveryPending = bool.TryParse((await settings.GetSettingAsync(ControllerSettingDefaults.JointBatteryRecoveryPendingKey, cancellationToken))?.Value,
                out var pending) && pending;
            var current = state.Current;
            var expired = clock.UtcNow - current.UpdatedAtUtc > TimeSpan.FromSeconds(75) && current.Status != "Disabled";
            var plan = expired ? null : current.Plan;
            var local = current.LocalTelemetry;
            var execution = executionState.Current;
            var live = execution.Status is not ("Disabled" or "Shadow");
            var executionStale = execution.OwnsControl && clock.UtcNow - execution.UpdatedAtUtc > TimeSpan.FromSeconds(5);
            return TypedResults.Ok(new JointBatteryShadowDto(!live, executionStale ? "StaleExecution" : live ? execution.Status : expired ? "Stale" : current.Status,
                executionStale ? "Die Ausfuehrungsrueckmeldung ist veraltet. Angezeigte Sollwerte sind nur der letzte bekannte Stand." : live ? execution.Message : expired ? "Die gemeinsame Vorschau ist veraltet; es liegen keine gueltigen Sollwerte vor." : current.Message,
                current.UpdatedAtUtc,
                local is null ? null : new E3dcLocalDto(local.MeasuredAtUtc, local.SocPercent, local.BatteryPowerWatts,
                    local.UsableCapacityKwh, local.ReserveKwh, local.MaximumChargeWatts, local.MaximumDischargeWatts,
                    local.EffectiveChargeLimitWatts, local.EffectiveDischargeLimitWatts, local.OperatingMode, local.WeatherRegulationEnabled),
                plan?.CalculatedAtUtc, plan?.MaximumGridImportWatts,
                plan?.Warnings ?? [], plan?.Batteries.Select(b => new JointBatteryUnitDto(b.Id,
                    b.State.StateOfChargePercent, b.Configuration.TotalCapacityKwh,
                    b.Configuration.TotalCapacityKwh * b.Configuration.MinimumStateOfChargePercent / 100m,
                    b.Configuration.MaximumChargePowerWatts, b.Configuration.MaximumDischargePowerWatts,
                    b.MeasuredPowerWatts)).ToArray() ?? [],
                plan?.Slots.Select(ToDto).ToArray() ?? [],
                new(execution.Status, execution.UpdatedAtUtc, execution.OwnsControl, execution.VictronTargetWatts, execution.E3dcTargetWatts,
                    execution.VictronMeasuredWatts, execution.E3dcMeasuredWatts, execution.ValidUntilUtc), recoveryPending, manualChargeStatus,
                JointBatterySlotCommitment.Active(executionState.CommittedSlot, clock.UtcNow) is { } committed ? ToDto(committed) : null)
            {
                MissingSettings = executionStale || expired && !live ? [] : live ? execution.MissingSettings : current.MissingSettings
            });
        }).WithTags("JointBattery");

        endpoints.MapPost("/api/joint-battery/manual-charge", async Task<Results<Ok<JointManualChargeDto>, Conflict<JointBatteryMessageDto>>> (
            JointManualChargeRequestDto request, JointManualChargeService manualCharge, CancellationToken cancellationToken) =>
        {
            var rejection = await manualCharge.TryStartAsync(request, cancellationToken);
            return rejection is null
                ? TypedResults.Ok(await manualCharge.GetStatusAsync(cancellationToken))
                : TypedResults.Conflict(new JointBatteryMessageDto(rejection));
        }).WithTags("JointBattery");

        endpoints.MapDelete("/api/joint-battery/manual-charge", async (JointManualChargeService manualCharge, CancellationToken cancellationToken) =>
        {
            await manualCharge.StopAsync(cancellationToken);
            return TypedResults.Ok(await manualCharge.GetStatusAsync(cancellationToken));
        }).WithTags("JointBattery");

        // Circuit test: both batteries at 0 W while the operator switches circuit breakers (writes need the admin role).
        endpoints.MapGet("/api/joint-battery/circuit-test", async (JointCircuitTestService circuitTest, CancellationToken cancellationToken) =>
            TypedResults.Ok(await circuitTest.GetStatusAsync(cancellationToken))).WithTags("JointBattery");

        endpoints.MapPost("/api/joint-battery/circuit-test", async Task<Results<Ok<JointCircuitTestDto>, Conflict<JointBatteryMessageDto>>> (
            JointCircuitTestRequestDto request, JointCircuitTestService circuitTest, CancellationToken cancellationToken) =>
        {
            var rejection = await circuitTest.TryStartAsync(request, cancellationToken);
            return rejection is null
                ? TypedResults.Ok(await circuitTest.GetStatusAsync(cancellationToken))
                : TypedResults.Conflict(new JointBatteryMessageDto(rejection));
        }).WithTags("JointBattery");

        endpoints.MapDelete("/api/joint-battery/circuit-test", async (JointCircuitTestService circuitTest, CancellationToken cancellationToken) =>
        {
            await circuitTest.StopAsync(cancellationToken);
            return TypedResults.Ok(await circuitTest.GetStatusAsync(cancellationToken));
        }).WithTags("JointBattery");

        endpoints.MapPost("/api/joint-battery/circuit-test/markers", async Task<Results<Ok<JointCircuitTestDto>, Conflict<JointBatteryMessageDto>>> (
            JointCircuitTestMarkerRequestDto request, JointCircuitTestService circuitTest, CancellationToken cancellationToken) =>
        {
            var rejection = await circuitTest.TryAddMarkerAsync(request, cancellationToken);
            return rejection is null
                ? TypedResults.Ok(await circuitTest.GetStatusAsync(cancellationToken))
                : TypedResults.Conflict(new JointBatteryMessageDto(rejection));
        }).WithTags("JointBattery");

        // Manual confirmation for a release the controller cannot complete itself (device permanently unreachable).
        endpoints.MapPost("/api/joint-battery/recovery/confirm", async Task<Results<Ok<JointBatteryMessageDto>, Conflict<JointBatteryMessageDto>>> (
            JointBatteryRecoveryOverride recovery, CancellationToken cancellationToken) =>
        {
            var rejection = await recovery.ConfirmAsync(cancellationToken);
            return rejection is null
                ? TypedResults.Ok(new JointBatteryMessageDto("Ruecknahme manuell bestaetigt; Einzelakku-Steuerung ist wieder freigegeben."))
                : TypedResults.Conflict(new JointBatteryMessageDto(rejection));
        }).WithTags("JointBattery");
        return endpoints;
    }

    private static JointBatterySlotDto ToDto(JointBatterySlot s) => new(s.TimeSlot.StartsAtUtc, s.TimeSlot.EndsAtUtc,
        s.PricePerKwh, s.Currency, s.IsPriceEstimated, s.ChargeSource?.ToString() ?? "None", s.TargetLimited, s.Reason,
        s.Targets.Select(t => new JointBatteryTargetDto(t.Id, t.SignedPowerWatts, t.SocBeforePercent, t.SocAfterPercent)).ToArray());
}

public sealed record JointBatteryShadowDto(bool IsShadow, string Status, string Message, DateTimeOffset UpdatedAtUtc,
    E3dcLocalDto? LocalTelemetry, DateTimeOffset? CalculatedAtUtc, int? MaximumGridImportWatts,
    IReadOnlyList<string> Warnings, IReadOnlyList<JointBatteryUnitDto> Batteries, IReadOnlyList<JointBatterySlotDto> Slots, JointBatteryExecutionDto Execution,
    bool RecoveryPending, JointManualChargeDto ManualCharge, JointBatterySlotDto? CommittedSlot)
{
    /// <summary>Settings the preview or the execution is missing; the page offers to enter them.</summary>
    public IReadOnlyList<string> MissingSettings { get; init; } = [];
}
public sealed record JointBatteryMessageDto(string Message);
public sealed record JointBatteryExecutionDto(string Status, DateTimeOffset UpdatedAtUtc, bool OwnsControl,
    int VictronTargetWatts, int E3dcTargetWatts, int VictronMeasuredWatts, int E3dcMeasuredWatts, DateTimeOffset? ValidUntilUtc);
public sealed record E3dcLocalDto(DateTimeOffset MeasuredAtUtc, decimal SocPercent, int BatteryPowerWatts,
    decimal UsableCapacityKwh, decimal ReserveKwh, int MaximumChargeWatts, int MaximumDischargeWatts,
    int EffectiveChargeLimitWatts, int EffectiveDischargeLimitWatts, int OperatingMode, bool WeatherRegulationEnabled);
public sealed record JointBatteryUnitDto(string Id, decimal SocPercent, decimal CapacityKwh, decimal ReserveKwh,
    int MaximumChargeWatts, int MaximumDischargeWatts, int MeasuredPowerWatts);
public sealed record JointBatterySlotDto(DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, decimal PricePerKwh,
    string Currency, bool IsPriceEstimated, string ChargeSource, bool TargetLimited, string Reason,
    IReadOnlyList<JointBatteryTargetDto> Targets);
public sealed record JointBatteryTargetDto(string Id, int SignedPowerWatts, decimal SocBeforePercent, decimal SocAfterPercent);
