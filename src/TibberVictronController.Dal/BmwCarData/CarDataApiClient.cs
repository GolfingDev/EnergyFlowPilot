using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Globalization;
using TibberVictronController.Business.Energy;

namespace TibberVictronController.Dal.BmwCarData;

/// <summary>BMW refused a request because the daily quota (about 50 calls) is used up.</summary>
public sealed class CarDataQuotaExceededException(string message) : Exception(message);

/// <summary>
/// BMW CarData REST API (read-only): vehicle mappings, the controller's own data container and the last known values
/// of its descriptors. Used when the stream stays silent; every call counts against BMW's daily quota.
/// </summary>
public sealed class CarDataApiClient(HttpClient httpClient)
{
    public const string BaseUrl = "https://api-cardata.bmwgroup.com";
    // A new name when the descriptor list changes makes the controller create a fitting new container.
    public const string ContainerName = "EnergyFlowPilot v3";
    private const string ContainerPurpose = "Ladeplanung des Autos";

    /// <summary>VIN of the car the account is primary user of (CarData data access needs that role).</summary>
    public async Task<string?> GetPrimaryVinAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var document = await SendAsync(HttpMethod.Get, "/customers/vehicles/mappings", accessToken, null, cancellationToken);
        var items = Items(document.RootElement, "mappings");
        var primary = items.FirstOrDefault(item => Text(item, "mappingType") == "PRIMARY");
        return Text(primary.ValueKind == JsonValueKind.Object ? primary : items.FirstOrDefault(), "vin");
    }

    /// <summary>Returns the id of the controller's container, creating it with the given descriptors if it is missing.</summary>
    public async Task<string> EnsureContainerAsync(string accessToken, IReadOnlyList<string> descriptors, CancellationToken cancellationToken)
    {
        using (var list = await SendAsync(HttpMethod.Get, "/customers/containers", accessToken, null, cancellationToken))
        {
            var existing = Items(list.RootElement, "containers").FirstOrDefault(item => Text(item, "name") == ContainerName);
            if (Text(existing, "containerId") is { } id) return id;
        }

        using var created = await SendAsync(HttpMethod.Post, "/customers/containers", accessToken,
            new { name = ContainerName, purpose = ContainerPurpose, technicalDescriptors = descriptors }, cancellationToken);
        return Text(created.RootElement, "containerId")
            ?? throw new InvalidOperationException("BMW hat den Daten-Container nicht angelegt (keine containerId in der Antwort).");
    }

    /// <summary>
    /// Last known values as a stream-shaped message ({"vin": ..., "data": {descriptor: {value, unit, timestamp}}}),
    /// so the same parser handles stream and query.
    /// </summary>
    public async Task<string> GetTelematicDataAsync(string accessToken, string vin, string containerId, CancellationToken cancellationToken)
    {
        var path = $"/customers/vehicles/{Uri.EscapeDataString(vin)}/telematicData?containerId={Uri.EscapeDataString(containerId)}";
        using var document = await SendAsync(HttpMethod.Get, path, accessToken, null, cancellationToken);
        var root = document.RootElement;
        var data = root.TryGetProperty("telematicData", out var telematic) ? telematic
            : root.TryGetProperty("data", out var fallback) ? fallback : default;
        if (data.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("BMW liefert keine Fahrzeugwerte (Feld 'telematicData' fehlt).");
        return JsonSerializer.Serialize(new { vin, data });
    }

    /// <summary>
    /// One page of the car's charging sessions (GET chargingHistory, from and to as ISO 8601). Field names follow the
    /// BMW customer API specification; times may come as epoch seconds, epoch milliseconds or ISO text.
    /// </summary>
    public async Task<(IReadOnlyList<VehicleChargingSession> Sessions, string? NextToken)> GetChargingHistoryAsync(string accessToken, string vin,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, string? nextToken, CancellationToken cancellationToken)
    {
        var path = $"/customers/vehicles/{Uri.EscapeDataString(vin)}/chargingHistory?from={Uri.EscapeDataString(fromUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture))}" +
            $"&to={Uri.EscapeDataString(toUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture))}" +
            (nextToken is null ? string.Empty : $"&nextToken={Uri.EscapeDataString(nextToken)}");
        using var document = await SendAsync(HttpMethod.Get, path, accessToken, null, cancellationToken);
        return ParseChargingHistory(document.RootElement);
    }

    public static (IReadOnlyList<VehicleChargingSession> Sessions, string? NextToken) ParseChargingHistory(JsonElement root)
    {
        var sessions = new List<VehicleChargingSession>();
        foreach (var item in Items(root, "data"))
        {
            if (Time(item, "startTime") is not { } start || Number(item, "energyConsumedFromPowerGridKwh") is not { } energy) continue;
            var end = Time(item, "endTime") ?? start.AddSeconds(Number(item, "totalChargingDurationSec") ?? 0);
            var location = item.TryGetProperty("chargingLocation", out var place) && place.ValueKind == JsonValueKind.Object ? place : default;
            var isPublic = item.TryGetProperty("publicChargingPoint", out var point) && point.ValueKind == JsonValueKind.Object
                && point.TryGetProperty("potentialChargingPointMatches", out var matches) && matches.ValueKind == JsonValueKind.Array
                && matches.GetArrayLength() > 0;
            var blocks = item.TryGetProperty("chargingBlocks", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray()
                    .Where(block => block.ValueKind == JsonValueKind.Object)
                    .Select(block => (Start: Time(block, "startTime"), End: Time(block, "endTime"), Power: Number(block, "averagePowerGridKw")))
                    .Where(block => block.Start is not null && block.End is not null && block.Power is not null)
                    .Select(block => new VehicleChargingBlock(block.Start!.Value, block.End!.Value, block.Power!.Value))
                    .ToArray()
                : [];
            sessions.Add(new VehicleChargingSession(start, end, energy, Number(location, "mapMatchedLatitude"), Number(location, "mapMatchedLongitude"),
                Text(location, "formattedAddress"), isPublic, blocks));
        }

        var next = Text(root, "next_token") ?? Text(root, "nextToken");
        return (sessions, string.IsNullOrWhiteSpace(next) ? null : next);
    }

    private static double? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble() : null;

    private static DateTimeOffset? Time(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var epoch))
            // Seconds and milliseconds are both seen in BMW payloads; values beyond the year 2286 in seconds are milliseconds.
            return epoch > 10_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(epoch) : DateTimeOffset.FromUnixTimeSeconds(epoch);
        return value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed.ToUniversalTime() : null;
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, string accessToken, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("x-version", "v1");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new CarDataQuotaExceededException("BMW meldet: Tageskontingent für Abfragen aufgebraucht (HTTP 429).");
        if (!response.IsSuccessStatusCode)
        {
            var reason = BmwReason(await response.Content.ReadAsStringAsync(cancellationToken));
            throw new InvalidOperationException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? $"BMW verweigert die Abfrage (HTTP {(int)response.StatusCode}{reason}). Ist der Client für die CarData API abonniert und das Auto als Hauptnutzer zugeordnet?"
                : $"BMW-Abfrage fehlgeschlagen (HTTP {(int)response.StatusCode}{reason}).");
        }
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    /// <summary>
    /// BMW's own error code and text (e.g. "CU-100 …"), so a rejection can be told apart; empty when the body has none.
    /// The body never contains tokens; it is shortened anyway.
    /// </summary>
    public static string BmwReason(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var parts = new[] { "exveErrorId", "exveErrorMsg", "error", "message", "errorDescription", "error_description" }
                .Select(name => Text(root, name)).Where(text => !string.IsNullOrWhiteSpace(text)).Distinct().ToArray();
            var text = string.Join(" ", parts);
            return text.Length == 0 ? string.Empty : $": {(text.Length > 200 ? text[..200] : text)}";
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    // Lists arrive either bare or wrapped in an object.
    private static JsonElement[] Items(JsonElement root, string key) => root.ValueKind switch
    {
        JsonValueKind.Array => root.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToArray(),
        JsonValueKind.Object when root.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array =>
            list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToArray(),
        _ => []
    };

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
