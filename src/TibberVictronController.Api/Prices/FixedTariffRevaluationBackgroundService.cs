using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Prices;

namespace TibberVictronController.Api.Prices;

/// <summary>Signals the revaluation after the fixed tariffs were saved; repeated signals collapse into one run.</summary>
public sealed class FixedTariffRevaluationTrigger
{
    private readonly SemaphoreSlim signal = new(0, 1);

    public void Signal()
    {
        try { signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => signal.WaitAsync(timeout, cancellationToken);
}

/// <summary>Status of the background revaluation for the settings page (in memory; staleness itself is in the data).</summary>
public sealed record FixedTariffRevaluationStatus(bool IsRunning, int? PendingDays, DateTimeOffset? LastRunAtUtc,
    FixedTariffRevaluationResult? LastResult, string? LastError);

public sealed class FixedTariffRevaluationState
{
    private readonly object gate = new();
    private FixedTariffRevaluationStatus current = new(false, null, null, null, null);

    public FixedTariffRevaluationStatus Current { get { lock (gate) return current; } }

    public void Update(Func<FixedTariffRevaluationStatus, FixedTariffRevaluationStatus> change) { lock (gate) current = change(current); }
}

/// <summary>
/// Revalues stored battery savings days after a change of the fixed tariffs, away from HTTP requests (operator
/// 2026-12-04). Runs shortly after the start (resumes whatever an interrupted run left stale), after every save and
/// hourly; a run only touches days whose price basis differs from the current tariffs.
/// </summary>
public sealed class FixedTariffRevaluationBackgroundService(IServiceScopeFactory scopes, FixedTariffRevaluationTrigger trigger,
    FixedTariffRevaluationState state, ILogger<FixedTariffRevaluationBackgroundService> logger) : BackgroundService
{
    public TimeSpan StartupDelay { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan PauseBetweenRawDays { get; init; } = TimeSpan.FromSeconds(2);

    private string? knownTariffs;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await trigger.WaitAsync(StartupDelay, stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            try { await trigger.WaitAsync(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        state.Update(status => status with { IsRunning = true });
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var tariffs = (await services.GetRequiredService<IControllerSettingStore>()
                .GetSettingAsync(Business.Models.ControllerSettingDefaults.FixedTariffPeriodsKey, cancellationToken))?.Value;
            // Days that could not be recalculated stay so while the tariffs are unchanged; do not read their samples again.
            var known = tariffs == knownTariffs ? state.Current.LastResult?.NotRecalculable : null;
            var revaluation = services.GetRequiredService<FixedTariffRevaluationService>();
            state.Update(status => status with { PendingDays = null });
            var pending = (await revaluation.GetStaleDaysAsync(cancellationToken)).Count;
            state.Update(status => status with { PendingDays = pending });
            var result = await revaluation.RunAsync(token => Task.Delay(PauseBetweenRawDays, token), known, cancellationToken);
            knownTariffs = tariffs;
            if (result.RevaluedDays + result.RecalculatedDays > 0)
                logger.LogInformation("Festtarif: {Revalued} Ersparnis-Tage neu bewertet, {Recalculated} aus Rohdaten neu berechnet, {Missing} nicht neu berechenbar.",
                    result.RevaluedDays, result.RecalculatedDays, result.NotRecalculable.Count);
            state.Update(_ => new FixedTariffRevaluationStatus(false, result.NotRecalculable.Count, result.FinishedAtUtc, result, null));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            state.Update(status => status with { IsRunning = false });
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Neuberechnung nach Festtarif-Aenderung fehlgeschlagen; naechster Versuch spaeter.");
            state.Update(status => status with { IsRunning = false, LastError = $"Neuberechnung fehlgeschlagen ({exception.GetType().Name}); nächster Versuch in spätestens einer Stunde." });
        }
    }
}
