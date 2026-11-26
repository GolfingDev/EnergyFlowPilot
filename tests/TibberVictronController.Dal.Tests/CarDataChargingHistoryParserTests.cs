using System.Text.Json;
using TibberVictronController.Dal.BmwCarData;

namespace TibberVictronController.Dal.Tests;

public sealed class CarDataChargingHistoryParserTests
{
    [Fact]
    public void SessionsAreReadWithGridEnergyPlaceBlocksAndPaging()
    {
        // Field names as in the BMW customer API specification (ChargingHistoryResponseDto / ChargingSessionDto).
        const string json = """
        {
          "data": [
            {
              "startTime": 1780300800, "endTime": 1780308000, "totalChargingDurationSec": 7200,
              "displayedStartSoc": 20, "displayedSoc": 60, "energyConsumedFromPowerGridKwh": 34.5,
              "chargingLocation": { "municipality": "X", "formattedAddress": "Teststraße 1, X", "streetAddress": "Teststraße 1",
                                    "mapMatchedLatitude": 50.0, "mapMatchedLongitude": 8.0 },
              "chargingBlocks": [ { "startTime": 1780300800000, "endTime": 1780304400000, "averagePowerGridKw": 11.0 } ]
            },
            {
              "startTime": "2026-06-02T08:00:00Z", "endTime": "2026-06-02T08:30:00Z", "energyConsumedFromPowerGridKwh": 20,
              "publicChargingPoint": { "potentialChargingPointMatches": [ { "providerName": "Ionity" } ] }
            },
            { "startTime": 1780300800 }
          ],
          "next_token": "abc"
        }
        """;
        using var document = JsonDocument.Parse(json);

        var (sessions, next) = CarDataApiClient.ParseChargingHistory(document.RootElement);

        Assert.Equal("abc", next);
        Assert.Equal(2, sessions.Count);
        var home = sessions[0];
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1780300800), home.StartUtc);
        Assert.Equal(34.5, home.GridEnergyKwh);
        Assert.Equal((50.0, 8.0), (home.Latitude, home.Longitude));
        // Block times in milliseconds are recognised as such.
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1780300800), Assert.Single(home.Blocks).StartUtc);
        Assert.True(sessions[1].AtPublicChargingPoint);
        Assert.Null(sessions[1].Latitude);
        Assert.Equal(new DateTimeOffset(2026, 6, 2, 8, 0, 0, TimeSpan.Zero), sessions[1].StartUtc);
    }

    [Fact]
    public void RejectionsCarryBmwsOwnErrorCode()
    {
        Assert.Equal(": CU-100 Invalid request parameter", CarDataApiClient.BmwReason("""{"exveErrorId":"CU-100","exveErrorMsg":"Invalid request parameter"}"""));
        Assert.Equal(string.Empty, CarDataApiClient.BmwReason("<html>Bad Request</html>"));
        Assert.Equal(string.Empty, CarDataApiClient.BmwReason(null));
    }
}
