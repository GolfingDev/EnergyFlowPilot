using System.Globalization;
using System.Text;
using TibberVictronController.Api.Authentication;
using TibberVictronController.Business.Energy;

namespace TibberVictronController.Api.Energy;

/// <summary>Page "Stromkosten &amp; Verbrauch": HTTP mapping only, the calculation lives in <see cref="EnergyCostReportService"/>.</summary>
public static class EnergyCostEndpoints
{
    public static IEndpointRouteBuilder MapEnergyCostEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/energy-costs/report", GetReportAsync).WithName("GetEnergyCostReport").WithTags("EnergyCosts");
        endpoints.MapGet("/api/energy-costs/report.csv", GetCsvAsync).WithName("GetEnergyCostReportCsv").WithTags("EnergyCosts");
        endpoints.MapGet("/api/energy-costs/day", GetDayAsync).WithName("GetEnergyCostDay").WithTags("EnergyCosts");
        endpoints.MapGet("/api/energy-costs/tariffs", GetTariffsAsync).WithName("GetEnergyTariffPeriods").WithTags("EnergyCosts");
        endpoints.MapPut("/api/energy-costs/tariffs", SaveTariffsAsync).WithName("SaveEnergyTariffPeriods").WithTags("EnergyCosts").RequireAdmin();
        endpoints.MapGet("/api/energy-costs/split", GetSplitAsync).WithName("GetEnergyCostSplit").WithTags("EnergyCosts");
        endpoints.MapGet("/api/energy-costs/split.csv", GetSplitCsvAsync).WithName("GetEnergyCostSplitCsv").WithTags("EnergyCosts");
        // Admins only: the configuration and the known cards contain the RFID card ids.
        endpoints.MapGet("/api/energy-costs/split-config", GetSplitConfigAsync).WithName("GetEnergyCostSplitConfig").WithTags("EnergyCosts").RequireAdmin();
        endpoints.MapPut("/api/energy-costs/split-config", SaveSplitConfigAsync).WithName("SaveEnergyCostSplitConfig").WithTags("EnergyCosts").RequireAdmin();
        // One-time import of the car's home charging from BMW CarData (admins; write=false only reports what it would do).
        endpoints.MapPost("/api/energy-costs/ev-history-import", ImportEvHistoryAsync).WithName("ImportEvChargingHistory").WithTags("EnergyCosts").RequireAdmin();
        return endpoints;
    }

    private static async Task<IResult> GetSplitAsync(string? kind, string? date, string? from, string? to, EnergyCostReportService reports,
        EnergyCostSplitService split, CancellationToken cancellationToken)
    {
        if (await PeriodAsync(kind, date, from, to, reports, cancellationToken) is not { } period)
            return TypedResults.BadRequest(new { message = "Ungültiger Zeitraum. Erwartet: kind=day|week|month|quarter|year mit date=JJJJ-MM-TT oder kind=custom mit from und to." });
        var report = await split.GetAsync(period, cancellationToken);
        return TypedResults.Ok(CostSplitDtoMapper.Map(report, period, await reports.ZoneAsync(cancellationToken)));
    }

    private static async Task<IResult> GetSplitCsvAsync(string? kind, string? date, string? from, string? to, EnergyCostReportService reports,
        EnergyCostSplitService split, CancellationToken cancellationToken)
    {
        if (await PeriodAsync(kind, date, from, to, reports, cancellationToken) is not { } period)
            return TypedResults.BadRequest(new { message = "Ungültiger Zeitraum." });
        var report = await split.GetAsync(period, cancellationToken);
        var csv = EnergyCostSplitCsv.Write(report, (await split.GetConfigAsync(cancellationToken)).Parties, await reports.ZoneAsync(cancellationToken));
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        return TypedResults.File(bytes, "text/csv; charset=utf-8",
            $"stromaufteilung-{period.Start:yyyy-MM-dd}-bis-{period.EndExclusive.AddDays(-1):yyyy-MM-dd}.csv");
    }

    private static async Task<IResult> GetSplitConfigAsync(EnergyCostSplitService split, CancellationToken cancellationToken) =>
        TypedResults.Ok(new CostSplitConfigResponseDto(CostSplitDtoMapper.Map(await split.GetConfigAsync(cancellationToken)),
            (await split.GetKnownCardsAsync(cancellationToken)).Select(card => new KnownChargingCardDto(card.IdTag, card.Sessions, card.LastStartedAtUtc))
                .ToArray()));

    private static async Task<IResult> SaveSplitConfigAsync(CostSplitConfigDto? request, EnergyCostSplitService split, CancellationToken cancellationToken)
    {
        if (request is null) return TypedResults.BadRequest(new { message = "Der Verteilschlüssel fehlt." });
        try
        {
            return TypedResults.Ok(CostSplitDtoMapper.Map(await split.SaveConfigAsync(CostSplitDtoMapper.Map(request), cancellationToken)));
        }
        catch (ArgumentException exception)
        {
            return TypedResults.BadRequest(new { message = exception.Message });
        }
    }

    private static async Task<IResult> GetReportAsync(string? kind, string? date, string? from, string? to, EnergyCostReportService service,
        CancellationToken cancellationToken)
    {
        if (await PeriodAsync(kind, date, from, to, service, cancellationToken) is not { } period)
            return TypedResults.BadRequest(new { message = "Ungültiger Zeitraum. Erwartet: kind=day|week|month|quarter|year mit date=JJJJ-MM-TT oder kind=custom mit from und to." });
        var report = await service.GetReportAsync(period, cancellationToken);
        var zone = await service.ZoneAsync(cancellationToken);
        return TypedResults.Ok(EnergyCostDtoMapper.Map(report, await service.GetTariffsAsync(cancellationToken), zone));
    }

    private static async Task<IResult> GetCsvAsync(string? kind, string? date, string? from, string? to, EnergyCostReportService service,
        CancellationToken cancellationToken)
    {
        if (await PeriodAsync(kind, date, from, to, service, cancellationToken) is not { } period)
            return TypedResults.BadRequest(new { message = "Ungültiger Zeitraum." });
        var report = await service.GetReportAsync(period, cancellationToken);
        var csv = EnergyCostCsv.Write(report, await service.ZoneAsync(cancellationToken));
        // The byte order mark lets spreadsheet programs read the umlauts correctly.
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        return TypedResults.File(bytes, "text/csv; charset=utf-8",
            $"stromkosten-{period.Start:yyyy-MM-dd}-bis-{period.EndExclusive.AddDays(-1):yyyy-MM-dd}.csv");
    }

    private static async Task<IResult> GetDayAsync(string? date, EnergyCostReportService service, CancellationToken cancellationToken)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return TypedResults.BadRequest(new { message = "Ungültiges Datum (JJJJ-MM-TT)." });
        var quarters = await service.GetDayAsync(day, cancellationToken);
        var zone = await service.ZoneAsync(cancellationToken);
        return TypedResults.Ok(new EnergyDayDto(day, quarters.Select(slot => new EnergyQuarterHourDto(
            slot.SlotStartUtc, TimeZoneInfo.ConvertTime(slot.SlotStartUtc, zone).ToString("HH:mm", CultureInfo.InvariantCulture),
            Round(slot.GridImportKwh, 4), Round(slot.GridExportKwh, 4), Round(slot.HouseConsumptionKwh, 4), slot.PricePerKwh,
            slot.ImportCost is { } cost ? Math.Round(cost, 4) : null, Math.Round(slot.GridCoveredSeconds / 9.0, 1),
            Math.Round(slot.BalanceCoveredSeconds / 9.0, 1))).ToArray()));
    }

    private static async Task<IResult> GetTariffsAsync(EnergyCostReportService service, CancellationToken cancellationToken) =>
        TypedResults.Ok((await service.GetTariffsAsync(cancellationToken)).Select(EnergyCostDtoMapper.Map).ToArray());

    private static async Task<IResult> SaveTariffsAsync(TariffPeriodDto[]? request, EnergyCostReportService service, CancellationToken cancellationToken)
    {
        try
        {
            var saved = await service.SaveTariffsAsync((request ?? []).Select(dto => new TariffPeriod(dto.ValidFrom, dto.Supplier ?? string.Empty,
                dto.MonthlyBaseFee, dto.FeedInPricePerKwh)), cancellationToken);
            return TypedResults.Ok(saved.Select(EnergyCostDtoMapper.Map).ToArray());
        }
        catch (ArgumentException exception)
        {
            return TypedResults.BadRequest(new { message = exception.Message });
        }
    }


    private static async Task<IResult> ImportEvHistoryAsync(bool? write, string? from, string? to, EnergyCostReportService reports,
        EvChargingHistoryImportService import, CancellationToken cancellationToken)
    {
        var zone = await reports.ZoneAsync(cancellationToken);
        static DateOnly? Parse(string? value) =>
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        // Default: the whole current year until today, which covers the time before the wallbox was measured.
        var today = await reports.TodayAsync(cancellationToken);
        var fromDay = Parse(from) ?? new DateOnly(today.Year, 1, 1);
        var toDay = Parse(to) ?? today.AddDays(1);
        if (toDay <= fromDay || toDay.DayNumber - fromDay.DayNumber > 400)
            return TypedResults.BadRequest(new { message = "Ungültiger Zeitraum (höchstens 400 Tage, JJJJ-MM-TT)." });
        try
        {
            var result = await import.ImportAsync(EnergyPeriods.StartOfDayUtc(fromDay, zone), EnergyPeriods.StartOfDayUtc(toDay, zone), write == true,
                cancellationToken);
            return TypedResults.Ok(new EvChargingHistoryImportDto(result.Written, result.Sessions, result.HomeSessions, result.OtherSessions,
                result.SessionsWithoutPlace, Math.Round(result.HomeKwh, 2), Math.Round(result.ImportedKwh, 2), Math.Round(result.SkippedMeasuredKwh, 2),
                Math.Round(result.SkippedWithoutHouseKwh, 2), result.QuarterHours, result.FirstSessionUtc, result.LastSessionUtc));
        }
        catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or System.Text.Json.JsonException)
        {
            return TypedResults.BadRequest(new { message = exception.Message });
        }
    }

    private static async Task<EnergyPeriod?> PeriodAsync(string? kind, string? date, string? from, string? to, EnergyCostReportService service,
        CancellationToken cancellationToken)
    {
        static DateOnly? Parse(string? value) =>
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        if (!Enum.TryParse<EnergyPeriodKind>(kind, true, out var periodKind)) return null;
        try
        {
            if (periodKind == EnergyPeriodKind.Custom)
                return Parse(from) is { } start && Parse(to) is { } end ? EnergyPeriods.Custom(start, end) : null;
            return EnergyPeriods.Containing(periodKind, Parse(date) ?? await service.TodayAsync(cancellationToken));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static double? Round(double? value, int digits) => value is { } v ? Math.Round(v, digits) : null;
    private static double Round(double value, int digits) => Math.Round(value, digits);
}
