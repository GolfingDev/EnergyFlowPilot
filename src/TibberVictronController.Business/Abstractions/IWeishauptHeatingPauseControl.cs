namespace TibberVictronController.Business.Abstractions;

/// <summary>Pause/party register of one configured heating circuit (1 to 3).</summary>
public sealed record WeishauptHeatingCircuitPause(int Circuit, ushort Value);

/// <param name="DeviceIdentity">Host, port and slave id at read time; a write to another device is refused.</param>
public sealed record WeishauptHeatingPauseReading(string DeviceIdentity, IReadOnlyList<WeishauptHeatingCircuitPause> Circuits);

/// <summary>
/// The heating circuits' "Pause/Party" registers of the Weishaupt heat pump, used only by the circuit test. No other
/// register is writable through this boundary.
/// </summary>
public interface IWeishauptHeatingPauseControl
{
    /// <summary>Reads the pause registers of all configured heating circuits; writes nothing.</summary>
    Task<WeishauptHeatingPauseReading> ReadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes one circuit's pause register if it still holds the value of <paramref name="expected"/>, then reads it back.
    /// </summary>
    Task SetAsync(WeishauptHeatingPauseReading expected, int circuit, ushort value, CancellationToken cancellationToken);
}
