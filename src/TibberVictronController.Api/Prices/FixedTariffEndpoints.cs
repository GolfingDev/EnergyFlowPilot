using TibberVictronController.Api.Authentication;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Prices;

namespace TibberVictronController.Api.Prices;

/// <summary>Fixed tariffs in the electricity price settings: HTTP mapping only, rules in <see cref="FixedTariffService"/>.</summary>
public static class FixedTariffEndpoints
{
    public static IEndpointRouteBuilder MapFixedTariffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Read for every signed-in user (dashboard and manual charge explain the lock); changes for admins only.
        endpoints.MapGet("/api/electricity-prices/fixed-tariffs", GetAsync).WithName("GetFixedTariffs").WithTags("Stromtarife");
        endpoints.MapPost("/api/electricity-prices/fixed-tariffs/preview", PreviewAsync).WithName("PreviewFixedTariffs").WithTags("Stromtarife").RequireAdmin();
        endpoints.MapPut("/api/electricity-prices/fixed-tariffs", SaveAsync).WithName("SaveFixedTariffs").WithTags("Stromtarife").RequireAdmin();
        return endpoints;
    }

    private static async Task<IResult> GetAsync(FixedTariffService service, FixedTariffRevaluationState revaluation, IUtcClock clock,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(FixedTariffDtoMapper.Map(await service.GetScheduleAsync(cancellationToken), clock.UtcNow, revaluation.Current));

    private static async Task<IResult> PreviewAsync(FixedTariffPeriodDto[]? request, FixedTariffService service, CancellationToken cancellationToken)
    {
        try
        {
            return TypedResults.Ok(FixedTariffDtoMapper.Map(await service.PreviewAsync(FixedTariffDtoMapper.Map(request), cancellationToken)));
        }
        catch (ArgumentException exception)
        {
            return TypedResults.BadRequest(new { message = exception.Message });
        }
    }

    private static async Task<IResult> SaveAsync(FixedTariffPeriodDto[]? request, FixedTariffService service, FixedTariffRevaluationTrigger trigger,
        CancellationToken cancellationToken)
    {
        try
        {
            var preview = await service.SaveAsync(FixedTariffDtoMapper.Map(request), cancellationToken);
            // The savings recalculation can take minutes on the Pi; it never runs inside this request.
            trigger.Signal();
            return TypedResults.Ok(FixedTariffDtoMapper.Map(preview));
        }
        catch (ArgumentException exception)
        {
            return TypedResults.BadRequest(new { message = exception.Message });
        }
    }
}

/// <param name="PricePerKwh">Gross work price in EUR/kWh (the page shows and accepts ct/kWh).</param>
public sealed record FixedTariffPeriodDto(string? Name, decimal PricePerKwh, DateOnly ValidFrom, DateOnly? ValidTo);

/// <param name="State">"active", "planned" or "ended" relative to today (Europe/Berlin).</param>
public sealed record FixedTariffPeriodViewDto(string Name, decimal PricePerKwh, DateOnly ValidFrom, DateOnly? ValidTo, string State,
    DateTimeOffset StartsAtUtc, DateTimeOffset? EndsAtUtc);

public sealed record FixedTariffChangeDto(DateOnly From, DateOnly? To, decimal? OldPricePerKwh, decimal? NewPricePerKwh);

public sealed record FixedTariffCostSideDto(decimal Cost, double PricedImportKwh, double UnpricedImportKwh);

public sealed record FixedTariffCostImpactDto(DateOnly From, DateOnly To, double MeasuredImportKwh, FixedTariffCostSideDto Before, FixedTariffCostSideDto After);

public sealed record FixedTariffPreviewDto(IReadOnlyList<FixedTariffPeriodDto> Periods, IReadOnlyList<FixedTariffChangeDto> Changes,
    IReadOnlyList<FixedTariffChangeDto> PastChanges, FixedTariffCostImpactDto? Cost, int SavingsDaysToRevalue, int SavingsDaysNeedingRawData);

public sealed record FixedTariffUnrecalculableDayDto(string BatteryId, DateOnly Day, decimal? StoredFixedPricePerKwh, string Reason);

public sealed record FixedTariffRevaluationDto(bool IsRunning, int? PendingDays, DateTimeOffset? LastRunAtUtc, int? RevaluedDays,
    int? RecalculatedDays, IReadOnlyList<FixedTariffUnrecalculableDayDto> NotRecalculable, string? LastError);

/// <param name="Active">The fixed tariff valid now; null while the dynamic supplier's prices apply.</param>
/// <param name="Next">The next fixed tariff that has not started yet.</param>
/// <param name="GridChargeLockReason">Why grid charging is forbidden right now; null outside a fixed tariff.</param>
public sealed record FixedTariffsDto(IReadOnlyList<FixedTariffPeriodViewDto> Periods, FixedTariffPeriodViewDto? Active, FixedTariffPeriodViewDto? Next,
    string? GridChargeLockReason, bool StoredValueUnreadable, FixedTariffRevaluationDto Revaluation);

public static class FixedTariffDtoMapper
{
    public static IReadOnlyList<FixedTariffPeriod> Map(FixedTariffPeriodDto[]? request) =>
        (request ?? []).Select(dto => new FixedTariffPeriod(dto.Name ?? string.Empty, dto.PricePerKwh, dto.ValidFrom, dto.ValidTo)).ToArray();

    public static FixedTariffsDto Map(FixedTariffSchedule schedule, DateTimeOffset nowUtc, FixedTariffRevaluationStatus revaluation)
    {
        var today = schedule.LocalDay(nowUtc);
        FixedTariffPeriodViewDto View(FixedTariffPeriod period) => new(period.Name, period.PricePerKwh, period.ValidFrom, period.ValidTo,
            period.ValidFrom > today ? "planned" : period.ValidTo is { } end && end < today ? "ended" : "active",
            schedule.StartUtc(period), schedule.EndUtc(period));
        var result = revaluation.LastResult;
        return new FixedTariffsDto(schedule.Periods.Select(View).ToArray(),
            schedule.PeriodAt(nowUtc) is { } active ? View(active) : null,
            schedule.NextAfter(nowUtc) is { } next ? View(next) : null,
            schedule.GridChargeLockReason(nowUtc), schedule.IsUnreadable,
            new FixedTariffRevaluationDto(revaluation.IsRunning, revaluation.PendingDays, revaluation.LastRunAtUtc, result?.RevaluedDays,
                result?.RecalculatedDays, (result?.NotRecalculable ?? []).Select(day =>
                    new FixedTariffUnrecalculableDayDto(day.BatteryId, day.Day, day.StoredFixedPricePerKwh, day.Reason)).ToArray(),
                revaluation.LastError));
    }

    public static FixedTariffPreviewDto Map(FixedTariffChangePreview preview)
    {
        static FixedTariffChangeDto Change(FixedTariffChange change) => new(change.From, change.To, change.OldPricePerKwh, change.NewPricePerKwh);
        static FixedTariffCostSideDto Side(FixedTariffCostSide side) => new(side.Cost, side.PricedImportKwh, side.UnpricedImportKwh);
        return new FixedTariffPreviewDto(
            preview.Periods.Select(period => new FixedTariffPeriodDto(period.Name, period.PricePerKwh, period.ValidFrom, period.ValidTo)).ToArray(),
            preview.Changes.Select(Change).ToArray(), preview.PastChanges.Select(Change).ToArray(),
            preview.Cost is { } cost ? new FixedTariffCostImpactDto(cost.From, cost.To, Math.Round(cost.MeasuredImportKwh, 3), Side(cost.Before), Side(cost.After)) : null,
            preview.SavingsDaysToRevalue, preview.SavingsDaysNeedingRawData);
    }
}
