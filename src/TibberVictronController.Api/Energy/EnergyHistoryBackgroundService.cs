using System.Globalization;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Energy;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Api.Energy;

/// <summary>
/// Keeps the permanent quarter-hour energy history up to date: once a backfill from the oldest decision log entry,
/// one UTC day at a time with pauses (the Pi must not stall; progress survives restarts), then every 15 minutes the
/// last hours and once per day the whole previous day. Raw data is deleted after a while; the stored history stays.
/// </summary>
public sealed class EnergyHistoryBackgroundService(IServiceScopeFactory scopes, IUtcClock clock, ILogger<EnergyHistoryBackgroundService> logger)
    : BackgroundService
{
    private static readonly TimeSpan RecentWindow = TimeSpan.FromHours(3);
    private static readonly TimeSpan BackfillPause = TimeSpan.FromSeconds(5);
    // The telemetry keeps 400 days by default; older samples do not exist any more.
    private static readonly TimeSpan HeatPumpBackfillWindow = TimeSpan.FromDays(400);
    private static readonly TimeSpan HeatPumpChunk = TimeSpan.FromDays(7);
    private DateOnly finalizedDay;
    private DateTimeOffset? heatPumpCheckedUntil;

    /// <summary>Wait before the first run, so the start-up (database, MQTT) settles first.</summary>
    public TimeSpan StartupDelay { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Pause between two runs; also kept after a failed run.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(StartupDelay, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await BackfillAsync(stoppingToken);
                var now = clock.UtcNow;
                await RecalculateAsync(now - RecentWindow, now, stoppingToken);
                var today = DateOnly.FromDateTime(now.UtcDateTime);
                if (finalizedDay != today)
                {
                    var dayStart = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
                    await RecalculateAsync(dayStart.AddDays(-1), dayStart, stoppingToken);
                    finalizedDay = today;
                }

                await UpdateHeatPumpAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // Includes cancellations that are not the shutdown (timeouts): leaving ExecuteAsync with them would
                // make the host stop the whole process, including the battery control.
                logger.LogWarning(exception, "Energieverlauf konnte nicht berechnet werden.");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private async Task BackfillAsync(CancellationToken cancellationToken)
    {
        var todayStart = new DateTimeOffset(DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        DateTimeOffset day;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<IControllerSettingStore>();
            var stored = (await settings.GetSettingAsync(ControllerSettingDefaults.EnergyHistoryBackfilledThroughKey, cancellationToken))?.Value;
            if (DateTimeOffset.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var through))
                day = through.ToUniversalTime();
            else if (await scope.ServiceProvider.GetRequiredService<IEnergyMeasurementReader>().GetFirstMeasurementAtUtcAsync(cancellationToken) is { } first)
                day = new DateTimeOffset(first.UtcDateTime.Date, TimeSpan.Zero);
            else
                return;
        }

        if (day >= todayStart) return;
        logger.LogInformation("Energieverlauf: Nachberechnung ab {Day:yyyy-MM-dd} (UTC).", day);
        var days = 0;
        for (; day < todayStart; day = day.AddDays(1))
        {
            var count = await RecalculateAsync(day, day.AddDays(1), cancellationToken);
            await using (var scope = scopes.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IControllerSettingStore>().SaveSettingAsync(new ControllerSetting(
                    ControllerSettingDefaults.EnergyHistoryBackfilledThroughKey, day.AddDays(1).ToString("O", CultureInfo.InvariantCulture),
                    ControllerSettingSensitivity.Normal, clock.UtcNow), cancellationToken);
            if (++days % 10 == 0)
                logger.LogInformation("Energieverlauf: bis {Day:yyyy-MM-dd} nachberechnet ({Count} Viertelstunden am letzten Tag).", day, count);
            await Task.Delay(BackfillPause, cancellationToken);
        }

        logger.LogInformation("Energieverlauf: Nachberechnung abgeschlossen ({Days} Tage).", days);
    }

    /// <summary>
    /// Hourly heat pump consumption for the cost split. After a start, one pass from the latest stored hour (or, the first
    /// time, over the whole telemetry retention) in chunks; then only the last hours, so a missing heat pump costs little.
    /// </summary>
    private async Task UpdateHeatPumpAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        DateTimeOffset from;
        if (heatPumpCheckedUntil is { } checkedUntil)
            from = checkedUntil - RecentWindow;
        else
        {
            await using var scope = scopes.CreateAsyncScope();
            var latest = await scope.ServiceProvider.GetRequiredService<HeatPumpEnergyHistoryService>().GetLatestHourAsync(cancellationToken);
            from = latest is { } hour ? hour - RecentWindow : now - HeatPumpBackfillWindow;
        }

        for (var start = from; start < now; start += HeatPumpChunk)
        {
            var end = start + HeatPumpChunk < now ? start + HeatPumpChunk : now;
            int written;
            await using (var scope = scopes.CreateAsyncScope())
                written = await scope.ServiceProvider.GetRequiredService<HeatPumpEnergyHistoryService>().RecalculateAsync(start, end, cancellationToken);
            if (written > 0 && end < now) await Task.Delay(BackfillPause, cancellationToken);
        }

        heatPumpCheckedUntil = now;
    }

    private async Task<int> RecalculateAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<EnergyHistoryService>().RecalculateAsync(fromUtc, toUtc, cancellationToken);
    }
}
