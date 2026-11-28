using System.Buffers.Binary;
using System.Net.Sockets;
using TibberVictronController.Business.Abstractions;

namespace TibberVictronController.Dal.Weishaupt;

/// <summary>
/// Only the holding registers "Pause/Party" of heating circuits 1 to 3 (41104, 41204, 41304) are writable here.
/// Register numbers and meanings come from the community list hpconst.py (OStrama/weishaupt_modbus), read-checked on the
/// installed WBB on 2026-11-28: configuration 41x01 (0 = circuit not configured) and pause 41x04 (25 = Automatik).
/// </summary>
public sealed class WeishauptHeatingPauseModbusControl(DatabaseWeishauptBiblockModbusSettingsProvider settingsProvider)
    : IWeishauptHeatingPauseControl
{
    private const int Circuits = 3;
    private static ushort ConfigurationAddress(int circuit) => (ushort)(41001 + circuit * 100);
    private static ushort PauseAddress(int circuit) => (ushort)(41004 + circuit * 100);

    public async Task<WeishauptHeatingPauseReading> ReadAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var settings = await GetSettingsAsync(timeout.Token);
        using var client = new TcpClient();
        await client.ConnectAsync(settings.Host, settings.Port, timeout.Token);
        var stream = client.GetStream();
        var circuits = new List<WeishauptHeatingCircuitPause>();
        ushort transaction = 1;
        for (var circuit = 1; circuit <= Circuits; circuit++)
        {
            if (await ReadAsync(stream, settings.SlaveId, transaction++, ConfigurationAddress(circuit), timeout.Token) == 0) continue;
            circuits.Add(new(circuit, await ReadAsync(stream, settings.SlaveId, transaction++, PauseAddress(circuit), timeout.Token)));
        }
        return new(Identity(settings), circuits);
    }

    public async Task SetAsync(WeishauptHeatingPauseReading expected, int circuit, ushort value, CancellationToken cancellationToken)
    {
        // 1-24 pause (12 h down to 0.5 h), 25 automatic. Party (26-49) is never set by the controller.
        if (value is < 1 or > 25)
            throw new ArgumentOutOfRangeException(nameof(value), "Heizkreis-Pause muss zwischen 1 und 25 liegen.");
        var before = expected.Circuits.SingleOrDefault(c => c.Circuit == circuit)
            ?? throw new InvalidOperationException($"Heizkreis {circuit} ist nicht konfiguriert.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var settings = await GetSettingsAsync(timeout.Token);
        if (expected.DeviceIdentity != Identity(settings))
            throw new InvalidOperationException("Weishaupt-Verbindung wurde vor dem Schreiben geaendert.");
        using var client = new TcpClient();
        await client.ConnectAsync(settings.Host, settings.Port, timeout.Token);
        var stream = client.GetStream();
        var current = await ReadAsync(stream, settings.SlaveId, 1, PauseAddress(circuit), timeout.Token);
        if (current != before.Value)
            throw new InvalidOperationException($"Heizkreis {circuit} wurde zwischenzeitlich am Geraet geaendert; Schreibvorgang abgebrochen.");
        if (current == value) return;

        var request = CreateRequest(2, settings.SlaveId, 0x06, PauseAddress(circuit), value);
        var response = await ExchangeAsync(stream, request, timeout.Token);
        if (!response.AsSpan().SequenceEqual(request))
            throw new InvalidOperationException($"Weishaupt hat den Schreibvorgang fuer Heizkreis {circuit} nicht korrekt bestaetigt.");
        if (await ReadAsync(stream, settings.SlaveId, 3, PauseAddress(circuit), timeout.Token) != value)
            throw new InvalidOperationException($"Pause von Heizkreis {circuit} stimmt beim Ruecklesen nicht mit der Vorgabe ueberein.");
    }

    private async Task<WeishauptBiblockModbusSettings> GetSettingsAsync(CancellationToken ct)
    {
        var settings = await settingsProvider.GetSettingsAsync(ct);
        // Ending a pause must remain possible after the telemetry or pause switch is turned off.
        if (string.IsNullOrWhiteSpace(settings.Host) || settings.Port is < 1 or > 65535 || settings.SlaveId is < 1 or > 247)
            throw new InvalidOperationException("Weishaupt-Modbus-Verbindung ist ungueltig.");
        return settings;
    }

    private static string Identity(WeishauptBiblockModbusSettings s) => $"{s.Host.Trim().ToLowerInvariant()}:{s.Port}/{s.SlaveId}";

    private static byte[] CreateRequest(ushort transaction, byte slave, byte function, ushort address, ushort value)
    {
        var bytes = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, transaction);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), 6);
        bytes[6] = slave;
        bytes[7] = function;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(8), address);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), value);
        return bytes;
    }

    private static async Task<ushort> ReadAsync(NetworkStream stream, byte slave, ushort transaction, ushort address, CancellationToken ct)
    {
        var response = await ExchangeAsync(stream, CreateRequest(transaction, slave, 0x03, address, 1), ct);
        if (response.Length != 11 || response[8] != 2)
            throw new InvalidOperationException($"Ungueltige Weishaupt-Antwort fuer Register {address}.");
        return BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(9));
    }

    private static async Task<byte[]> ExchangeAsync(NetworkStream stream, byte[] request, CancellationToken ct)
    {
        await stream.WriteAsync(request, ct);
        var header = new byte[6];
        await stream.ReadExactlyAsync(header, ct);
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (length is < 3 or > 254)
            throw new InvalidOperationException("Ungueltige Weishaupt-Modbus-Antwortlaenge.");
        var response = new byte[6 + length];
        header.CopyTo(response, 0);
        await stream.ReadExactlyAsync(response.AsMemory(6), ct);
        if (!response.AsSpan(0, 4).SequenceEqual(request.AsSpan(0, 4)) || response[6] != request[6])
            throw new InvalidOperationException("Weishaupt-Modbus-Antwort gehoert nicht zur Anfrage.");
        if (response[7] == (request[7] | 0x80))
            throw new InvalidOperationException($"Weishaupt-Modbus-Ausnahme: 0x{response[8]:X2}.");
        if (response[7] != request[7])
            throw new InvalidOperationException("Unerwarteter Weishaupt-Modbus-Funktionscode.");
        return response;
    }
}
