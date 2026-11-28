using System.Globalization;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Decisions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Api.JointBattery;

/// <summary>
/// Pauses the heat pump's heating circuits while a circuit test runs and sets them back to "Automatik" afterwards.
/// Runs apart from the one-second battery tick: a Modbus exchange may take seconds and must never delay the batteries.
/// </summary>
public sealed class JointCircuitTestHeatingPauseBackgroundService(IServiceScopeFactory scopes, JointBatteryExecutionState state,
    ILogger<JointCircuitTestHeatingPauseBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    // A resume that keeps failing is given up after about five minutes; the device ends the pause by itself at the
    // latest half an hour after the planned test end (the pause is rounded up to half hours).
    private const int MaximumResumeAttempts = 30;
    private int failedResumes;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try { await TickAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning("Heizkreis-Pause des Sicherungstests: Takt fehlgeschlagen. Fehlertyp={ErrorType}", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task TickAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var settings = services.GetRequiredService<IControllerSettingStore>();
        var clock = services.GetRequiredService<IUtcClock>();
        var store = new JointCircuitTestStore(settings, clock);
        var now = clock.UtcNow;
        var endsAt = await store.ReadEndAsync(token);
        var active = endsAt is { } end && now < end;
        var paused = await store.ReadPausedCircuitsAsync(token);

        // Resuming needs no switch: it must stay possible after the pause or Modbus switch has been turned off.
        if (!active && paused.Count > 0)
        {
            await ResumeAsync(services, store, paused, token);
            return;
        }
        if (!active || paused.Count > 0 || !await store.ReadPauseHeatingAsync(token)) return;

        // The request is carried out once: cleared before any write, so a failure never leads to repeated writes.
        await store.SavePauseHeatingAsync(false, token);
        async Task<bool> Flag(string key) => bool.TryParse((await settings.GetSettingAsync(key, token))?.Value, out var value) && value;
        if (!await Flag(ControllerSettingDefaults.WeishauptHeatingPauseEnabledKey) || !await Flag(ControllerSettingDefaults.WeishauptBiblockModbusEnabledKey))
        {
            await ReportAsync(services, "Warning", "Heizkreis-Pause nicht gesetzt: Sie ist in den Einstellungen nicht freigegeben oder Modbus ist aus.", token);
            return;
        }

        var control = services.GetRequiredService<IWeishauptHeatingPauseControl>();
        var reading = await control.ReadAsync(token);
        var circuits = JointCircuitTest.CircuitsToPause(reading);
        if (circuits.Count == 0)
        {
            await ReportAsync(services, "Warning", "Keine Heizkreis-Pause gesetzt: Kein Heizkreis steht auf Automatik.", token);
            return;
        }
        var value = JointCircuitTest.HeatingPauseValue(endsAt!.Value - now);
        // Recorded before the first write: after a crash between two writes the resume still covers every circuit.
        await store.SavePausedCircuitsAsync(circuits, token);
        var written = new List<int>();
        try
        {
            foreach (var circuit in circuits)
            {
                await control.SetAsync(reading, circuit, value, token);
                written.Add(circuit);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            await ReportAsync(services, "Error", $"Heizkreis-Pause fehlgeschlagen: {error.Message} Pausiert: {List(written)}. " +
                "Testende setzt pausierte Heizkreise auf Automatik zurueck.", token);
            return;
        }
        var hours = (JointCircuitTest.HeatingAutomatic - value) / 2m;
        await ReportAsync(services, "Information", string.Format(CultureInfo.GetCultureInfo("de-DE"),
            "Heizkreis {0} fuer hoechstens {1:0.0} h pausiert; das Testende setzt auf Automatik zurueck.", List(written), hours), token);
    }

    private async Task ResumeAsync(IServiceProvider services, JointCircuitTestStore store, IReadOnlyList<int> paused, CancellationToken token)
    {
        try
        {
            var control = services.GetRequiredService<IWeishauptHeatingPauseControl>();
            var reading = await control.ReadAsync(token);
            var resume = JointCircuitTest.CircuitsToResume(reading, paused);
            foreach (var circuit in resume)
                await control.SetAsync(reading, circuit, JointCircuitTest.HeatingAutomatic, token);
            await store.SavePausedCircuitsAsync([], token);
            failedResumes = 0;
            await ReportAsync(services, "Information", resume.Count == 0
                ? $"Heizkreis {List(paused)} war schon nicht mehr pausiert; nichts zurueckgesetzt."
                : $"Heizkreis {List(resume)} wieder auf Automatik.", token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (++failedResumes < MaximumResumeAttempts)
            {
                if (failedResumes == 1)
                    logger.LogWarning("Heizkreis-Pause konnte nicht aufgehoben werden; neuer Versuch alle 10 Sekunden. Fehler={Error}", error.Message);
                return;
            }
            failedResumes = 0;
            await store.SavePausedCircuitsAsync([], token);
            await ReportAsync(services, "Error", $"Heizkreis-Pause konnte nicht aufgehoben werden ({error.Message}); " +
                "die Waermepumpe beendet sie spaetestens eine halbe Stunde nach dem geplanten Testende selbst.", token);
        }
    }

    private async Task ReportAsync(IServiceProvider services, string severity, string message, CancellationToken token)
    {
        state.CircuitTestHeatingMessage = message;
        logger.LogInformation("{Message}", message);
        await services.GetRequiredService<IOperationalEventRepository>().SaveEventAsync(new OperationalEvent(Guid.NewGuid(),
            services.GetRequiredService<IUtcClock>().UtcNow, "JointBatteryCircuitTestHeating", severity, message, "{}"), token);
    }

    private static string List(IReadOnlyCollection<int> circuits) => circuits.Count == 0 ? "keiner" : string.Join(" und ", circuits);
}
