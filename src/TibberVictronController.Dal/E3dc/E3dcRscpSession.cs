using Microsoft.Extensions.Logging;
using TibberVictronController.Business.Abstractions;

namespace TibberVictronController.Dal.E3dc;

/// <summary>
/// Shares one authenticated RSCP connection between telemetry reads and power commands.
/// A new login per command (about two per second during joint control) overloads the device's few session slots.
/// </summary>
public sealed class E3dcRscpSession(ILogger<E3dcRscpSession>? logger = null) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private E3dcRscpConnection? connection;
    private string? fingerprint;
    private bool disposed;

    /// <summary>Logins since the start of the process; each one is also logged, so reconnects can be counted in the journal.</summary>
    public int Logins { get; private set; }

    internal async Task<T> ExecuteAsync<T>(IControllerSettingStore settings,
        Func<RscpProtocol, CancellationToken, Task<T>> exchange, CancellationToken token)
    {
        // RSCP is strictly request/response with chained CBC state, so exchanges must never interleave.
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var access = await E3dcRscpAccess.LoadAsync(settings, token);
            if (connection is not null && fingerprint != access.Fingerprint) Reset();
            if (connection is not null)
            {
                try { return await exchange(connection.Protocol, token); }
                catch (Exception error) when (!token.IsCancellationRequested && RscpDeviceError.Of(error) is null)
                {
                    // The device may have closed an idle session. One fresh login is allowed; the
                    // repeated request is idempotent (reads, or the same ephemeral power command).
                    Reset(error);
                }
            }
            connection = await E3dcRscpConnection.OpenAsync(access, token);
            fingerprint = access.Fingerprint;
            Logins++;
            logger?.LogInformation("RSCP-Anmeldung am E3/DC (Anmeldung {Login} seit dem Start).", Logins);
            return await exchange(connection.Protocol, token);
        }
        catch (Exception error) when (RscpDeviceError.Of(error) is not null)
        {
            // The device rejected a request with a complete, well-formed reply: the CBC chain is intact, so the
            // connection is kept and the request is not repeated on a new login. Before 2026-11-26 every rejection
            // dropped the connection and logged in twice; with "8 ALREADY_IN_USE" on the power command that came in
            // series lasting minutes, which fits a device that binds the power command to the connection that set it.
            throw;
        }
        catch (Exception error)
        {
            // A partially completed exchange leaves the CBC chain undefined; the next call must log in again.
            Reset(error);
            throw;
        }
        finally { gate.Release(); }
    }

    private void Reset(Exception? reason = null)
    {
        if (connection is not null && reason is not null)
            logger?.LogWarning("RSCP-Verbindung zum E3/DC wird verworfen. Grund={ErrorType}: {Reason}", reason.GetType().Name, reason.Message);
        connection?.Dispose();
        connection = null;
        fingerprint = null;
    }

    public void Dispose()
    {
        disposed = true;
        Reset();
    }
}
