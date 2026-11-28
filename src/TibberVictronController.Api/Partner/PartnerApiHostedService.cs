using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Energy;

namespace TibberVictronController.Api.Partner;

/// <summary>
/// Settings of the read-only partner API for FinancePilot (operator request 2026-11-27), from the environment
/// (<c>PartnerApi__ListenUrl</c>, <c>PartnerApi__Key</c> in /etc/energyflowpilot/api.env), never from the settings table.
/// </summary>
public sealed record PartnerApiOptions(string? ListenUrl, string? Key)
{
    public const int MinimumKeyLength = 32;

    /// <summary>The listen address when the API may run; otherwise null and the German reason.</summary>
    public (Uri? Url, string? Problem) Validate()
    {
        if (string.IsNullOrWhiteSpace(Key) && string.IsNullOrWhiteSpace(ListenUrl)) return (null, null);
        if (string.IsNullOrWhiteSpace(Key) || Key.Trim().Length < MinimumKeyLength)
            return (null, $"Partner-API aus: der Schlüssel fehlt oder ist kürzer als {MinimumKeyLength} Zeichen.");
        if (!Uri.TryCreate(ListenUrl?.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttp
            || !IPAddress.TryParse(url.Host, out var address) || url.IsDefaultPort || url.AbsolutePath != "/")
            return (null, "Partner-API aus: PartnerApi__ListenUrl muss http://<feste IP-Adresse>:<Port> sein.");
        // Only an internal network address: loopback is reachable through nginx and the Tailscale Funnel of the host,
        // "any" would also open the LAN.
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return (null, "Partner-API aus: Loopback und 0.0.0.0 sind als Adresse nicht zulässig.");
        if (url.Port == 5094) return (null, "Partner-API aus: Port 5094 gehört der Hauptanwendung.");
        return (url, null);
    }
}

/// <summary>
/// Read-only partner API for FinancePilot: the monthly cost split of a year. It runs on its own Kestrel listener at a
/// fixed internal address (the host's address on FinancePilot's Docker network <c>finance-partner</c>), separate from
/// the main application: when the address is missing (FinancePilot not started) it retries every minute and never
/// stops or delays the battery control. Only <c>GET /internal/v1/cost-split?year=JJJJ</c> with the key exists there.
/// </summary>
public sealed class PartnerApiHostedService(PartnerApiOptions options, IServiceScopeFactory scopes, IUtcClock clock,
    ILogger<PartnerApiHostedService> logger) : BackgroundService
{
    public const string Path = "/internal/v1/cost-split";

    public static byte[] KeyHash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim()));
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var (url, problem) = options.Validate();
        if (problem is not null) logger.LogWarning("{Problem}", problem);
        if (url is null) return;

        var keyHash = KeyHash(options.Key!);
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            WebApplication? app = null;
            try
            {
                // An empty builder: no appsettings, no ASPNETCORE_URLS, no Kestrel endpoints of the main application.
                var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
                builder.WebHost.UseKestrelCore().UseUrls(url.GetLeftPart(UriPartial.Authority));
                app = builder.Build();
                app.Run(context => HandleAsync(context, keyHash));
                await app.StartAsync(stoppingToken);
                logger.LogInformation("Partner-API für FinancePilot hört auf {Url}.", url);
                failures = 0;
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // Typically "Cannot assign requested address" while FinancePilot's network does not exist.
                if (failures++ % 60 == 0)
                    logger.LogWarning("Partner-API kann nicht auf {Url} starten: {Reason} Neuer Versuch jede Minute.", url, exception.Message);
            }
            finally
            {
                if (app is not null)
                {
                    try { await app.StopAsync(CancellationToken.None); } catch (Exception) { /* already stopped */ }
                    await app.DisposeAsync();
                }
            }

            try { await Task.Delay(RetryInterval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>The only request handler of the partner listener (public for tests).</summary>
    public async Task HandleAsync(HttpContext context, byte[] keyHash)
    {
        if (!HttpMethods.IsGet(context.Request.Method) || !string.Equals(context.Request.Path.Value, Path, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var keys = context.Request.Headers["X-Api-Key"];
        if (keys.Count != 1 || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(keys[0] ?? string.Empty)), keyHash))
        {
            logger.LogWarning("Partner-API: Anfrage ohne gültigen Schlüssel von {Remote}.", context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        if (!int.TryParse(context.Request.Query["year"], NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year < 2020 || year > today.Year)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { message = $"Ungültiges Jahr; erwartet year=JJJJ zwischen 2020 und {today.Year}." });
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var split = scope.ServiceProvider.GetRequiredService<EnergyCostSplitService>();
            var period = EnergyPeriods.Containing(EnergyPeriodKind.Year, new DateOnly(year, 1, 1));
            var report = await split.GetAsync(period, context.RequestAborted);
            var config = await split.GetConfigAsync(context.RequestAborted);
            var zone = await scope.ServiceProvider.GetRequiredService<EnergyCostReportService>().ZoneAsync(context.RequestAborted);
            await context.Response.WriteAsJsonAsync(CostSplitPartnerMapper.Map(year, report, config, zone, clock.UtcNow), context.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Partner-API: Kostenaufteilung {Year} konnte nicht berechnet werden.", year);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new { message = "Die Kostenaufteilung konnte nicht berechnet werden." });
        }
    }
}
