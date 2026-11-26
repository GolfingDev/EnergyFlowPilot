using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Models;

namespace TibberVictronController.Business.Energy;

/// <summary>A part of a charging session with the average power drawn from the grid.</summary>
public sealed record VehicleChargingBlock(DateTimeOffset StartUtc, DateTimeOffset EndUtc, double AveragePowerKw);

/// <summary>
/// One charging session from the car's own history (BMW CarData): energy drawn from the grid (AC side), time, place.
/// Coordinates are null when the car did not report them.
/// </summary>
public sealed record VehicleChargingSession(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    double GridEnergyKwh,
    double? Latitude,
    double? Longitude,
    string? Address,
    bool AtPublicChargingPoint,
    IReadOnlyList<VehicleChargingBlock> Blocks);

/// <summary>Charging history of the car (BMW CarData). Every call counts against BMW's daily quota.</summary>
public interface IVehicleChargingHistorySource
{
    Task<IReadOnlyList<VehicleChargingSession>> GetSessionsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);
}

public sealed record EvChargingHistoryImportResult(
    bool Written,
    int Sessions,
    int HomeSessions,
    int OtherSessions,
    int SessionsWithoutPlace,
    double HomeKwh,
    double ImportedKwh,
    double SkippedMeasuredKwh,
    double SkippedWithoutHouseKwh,
    int QuarterHours,
    DateTimeOffset? FirstSessionUtc,
    DateTimeOffset? LastSessionUtc);

public sealed record EvChargingHistoryImportDependencies(IVehicleChargingHistorySource Source, IEnergyQuarterHourRepository QuarterHours,
    IControllerSettingStore Settings, IUtcClock Clock);

/// <summary>
/// One-time import of the car's home charging into the quarter hours before the wallbox was measured (operator request
/// 2026-11-26), so the cost split can charge the car instead of the household rest. Only quarter hours with a house
/// balance and without a wallbox measurement get energy; measured values are never replaced.
/// </summary>
public sealed class EvChargingHistoryImportService(EvChargingHistoryImportDependencies dependencies)
{
    /// <summary>A session counts as charged at home within this distance of the site.</summary>
    public const double HomeRadiusMeters = 300;

    public async Task<EvChargingHistoryImportResult> ImportAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, bool write,
        CancellationToken cancellationToken = default)
    {
        var (latitude, longitude) = await SiteAsync(cancellationToken);
        var sessions = await dependencies.Source.GetSessionsAsync(fromUtc, toUtc, cancellationToken);
        var home = sessions.Where(session => IsHome(session, latitude, longitude) == true).ToArray();
        var perSlot = Distribute(home);

        var quarters = perSlot.Count == 0 ? []
            : (await dependencies.QuarterHours.GetAsync(perSlot.Keys.Min(), perSlot.Keys.Max().AddMinutes(15), cancellationToken))
                .ToDictionary(slot => slot.SlotStartUtc);
        double imported = 0, measured = 0, withoutHouse = 0;
        var updates = new List<EnergyQuarterHour>();
        foreach (var (slotStart, kwh) in perSlot.OrderBy(pair => pair.Key))
        {
            if (!quarters.TryGetValue(slotStart, out var slot) || slot.BalanceCoveredSeconds <= 0) withoutHouse += kwh;
            else if (slot.EvCoveredSeconds > 0) measured += kwh;
            else
            {
                imported += kwh;
                updates.Add(slot with { EvCoveredSeconds = EnergyQuarterHour.SlotSeconds, EvChargingKwh = kwh });
            }
        }

        if (write && updates.Count > 0) await dependencies.QuarterHours.SaveAsync(updates, cancellationToken);
        return new EvChargingHistoryImportResult(write && updates.Count > 0, sessions.Count, home.Length,
            sessions.Count(session => IsHome(session, latitude, longitude) == false), sessions.Count(session => IsHome(session, latitude, longitude) is null),
            home.Sum(session => session.GridEnergyKwh), imported, measured, withoutHouse, updates.Count,
            sessions.Count == 0 ? null : sessions.Min(session => session.StartUtc), sessions.Count == 0 ? null : sessions.Max(session => session.EndUtc));
    }

    /// <summary>
    /// Energy per UTC quarter hour: along the charging blocks (average grid power), scaled to the session's grid energy;
    /// without blocks evenly between start and end.
    /// </summary>
    public static IReadOnlyDictionary<DateTimeOffset, double> Distribute(IEnumerable<VehicleChargingSession> sessions)
    {
        var result = new Dictionary<DateTimeOffset, double>();
        foreach (var session in sessions.Where(session => session.GridEnergyKwh > 0))
        {
            var parts = session.Blocks.Where(block => block.EndUtc > block.StartUtc && block.AveragePowerKw > 0)
                .Select(block => (block.StartUtc, block.EndUtc, Kwh: block.AveragePowerKw * (block.EndUtc - block.StartUtc).TotalHours))
                .ToList();
            if (parts.Count == 0)
                parts.Add((session.StartUtc, session.EndUtc > session.StartUtc ? session.EndUtc : session.StartUtc.AddMinutes(1), session.GridEnergyKwh));
            var scale = session.GridEnergyKwh / parts.Sum(part => part.Kwh);
            foreach (var (start, end, kwh) in parts)
            {
                var seconds = (end - start).TotalSeconds;
                for (var slot = SlotStart(start); slot < end; slot = slot.AddMinutes(15))
                {
                    var overlap = ((end < slot.AddMinutes(15) ? end : slot.AddMinutes(15)) - (start > slot ? start : slot)).TotalSeconds;
                    if (overlap <= 0) continue;
                    result[slot] = result.GetValueOrDefault(slot) + kwh * scale * overlap / seconds;
                }
            }
        }

        return result;
    }

    /// <summary>True at home, false elsewhere, null when the session has no place to judge by.</summary>
    public static bool? IsHome(VehicleChargingSession session, double siteLatitude, double siteLongitude)
    {
        if (session.Latitude is { } latitude && session.Longitude is { } longitude)
            return DistanceMeters(latitude, longitude, siteLatitude, siteLongitude) <= HomeRadiusMeters;
        return session.AtPublicChargingPoint ? false : null;
    }

    private async Task<(double Latitude, double Longitude)> SiteAsync(CancellationToken cancellationToken)
    {
        async Task<double?> Read(string key) => double.TryParse((await dependencies.Settings.GetSettingAsync(key, cancellationToken))?.Value,
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
        // The site card stores the address together with these coordinates.
        var address = (await dependencies.Settings.GetSettingAsync(ControllerSettingDefaults.SiteAddressKey, cancellationToken))?.Value;
        if (string.IsNullOrWhiteSpace(address) || address == ControllerSettingDefaults.SiteAddressNotConfigured
            || await Read(ControllerSettingDefaults.PvForecastLatitudeKey) is not { } latitude
            || await Read(ControllerSettingDefaults.PvForecastLongitudeKey) is not { } longitude)
            throw new InvalidOperationException("Der Standort der Anlage ist nicht hinterlegt; ohne ihn lassen sich Heimladungen nicht erkennen.");
        return (latitude, longitude);
    }

    private static double DistanceMeters(double latitude1, double longitude1, double latitude2, double longitude2)
    {
        const double EarthRadius = 6_371_000;
        static double Radians(double degrees) => degrees * Math.PI / 180;
        var dLat = Radians(latitude2 - latitude1);
        var dLon = Radians(longitude2 - longitude1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(Radians(latitude1)) * Math.Cos(Radians(latitude2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadius * Math.Asin(Math.Sqrt(a));
    }

    private static DateTimeOffset SlotStart(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute / 15 * 15, 0, TimeSpan.Zero);
    }
}
