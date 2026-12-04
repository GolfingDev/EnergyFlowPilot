using TibberVictronController.Business.Energy;

namespace TibberVictronController.Api.Partner;

// Contract of GET /internal/v1/cost-split for FinancePilot (2026-11-27): amounts in euro cents, energy in kWh.
// Changing a field breaks FinancePilot; add fields instead.

public sealed record PartnerConsumerDto(double Kwh, long CostCents);

/// <summary>Energy sold to the grid and its feed-in compensation (added 2026-12-04; FinancePilot splits it onto the PV owners).</summary>
public sealed record PartnerFeedInDto(double Kwh, long RevenueCents);

public sealed record PartnerVehicleDto(string Label, string? Party, double Kwh, long CostCents);

public sealed record PartnerPartyShareDto(string Name, decimal SharePercent, long VehicleCostCents, long SharedEnergyCostCents, long? BaseFeeCents,
    long TotalCents);

public record PartnerSplitDto(
    long EnergyCostCents,
    long? BaseFeeCents,
    bool BaseFeeComplete,
    long TotalCents,
    PartnerConsumerDto HeatPump,
    PartnerConsumerDto Household,
    IReadOnlyList<PartnerVehicleDto> Vehicles,
    long SharedEnergyCostCents,
    IReadOnlyList<PartnerPartyShareDto> Parties,
    double HouseCoveragePercent,
    double HeatPumpCoveragePercent,
    PartnerFeedInDto FeedIn);

public sealed record PartnerMonthDto(
    string Month,
    bool Complete,
    long EnergyCostCents,
    long? BaseFeeCents,
    bool BaseFeeComplete,
    long TotalCents,
    PartnerConsumerDto HeatPump,
    PartnerConsumerDto Household,
    IReadOnlyList<PartnerVehicleDto> Vehicles,
    long SharedEnergyCostCents,
    IReadOnlyList<PartnerPartyShareDto> Parties,
    double HouseCoveragePercent,
    double HeatPumpCoveragePercent,
    PartnerFeedInDto FeedIn);

public sealed record PartnerPartyDto(string Name, decimal SharePercent);

public sealed record PartnerCostSplitDto(
    int Year,
    DateTimeOffset GeneratedAtUtc,
    DateTimeOffset EvaluatedUntilUtc,
    bool YearComplete,
    string Currency,
    IReadOnlyList<PartnerPartyDto> Parties,
    IReadOnlyList<PartnerMonthDto> Months,
    PartnerSplitDto Total,
    IReadOnlyList<string> Notes);

/// <summary>Rounds the cost split of a year to cents for FinancePilot; no calculation happens here.</summary>
public static class CostSplitPartnerMapper
{
    public static PartnerCostSplitDto Map(int year, CostSplitReport report, CostSplitConfig config, TimeZoneInfo zone, DateTimeOffset nowUtc)
    {
        var yearEnd = EnergyPeriods.StartOfDayUtc(new DateOnly(year + 1, 1, 1), zone);
        var months = report.Buckets.Select(bucket =>
        {
            var split = Split(bucket.Totals);
            var local = TimeZoneInfo.ConvertTime(bucket.StartUtc, zone);
            return new PartnerMonthDto($"{local.Year:D4}-{local.Month:D2}", bucket.EndUtc <= nowUtc, split.EnergyCostCents, split.BaseFeeCents,
                split.BaseFeeComplete, split.TotalCents, split.HeatPump, split.Household, split.Vehicles, split.SharedEnergyCostCents, split.Parties,
                split.HouseCoveragePercent, split.HeatPumpCoveragePercent, split.FeedIn);
        }).ToArray();
        return new PartnerCostSplitDto(year, nowUtc, report.UntilUtc, yearEnd <= nowUtc, "EUR",
            config.Parties.Select(party => new PartnerPartyDto(party.Name, party.SharePercent)).ToArray(), months, Split(report.Totals), report.Notes);
    }

    private static PartnerSplitDto Split(CostSplitTotals totals) => new(
        Cents(totals.EnergyCost),
        totals.BaseFee is { } fee ? Cents(fee) : null,
        totals.BaseFeeComplete,
        Cents(totals.Total),
        new PartnerConsumerDto(Math.Round(totals.HeatPumpKwh, 3), Cents(totals.HeatPumpCost)),
        new PartnerConsumerDto(Math.Round(totals.RestKwh, 3), Cents(totals.RestCost)),
        totals.Vehicles.Select(vehicle => new PartnerVehicleDto(vehicle.Label, vehicle.Party, Math.Round(vehicle.Kwh, 3), Cents(vehicle.Cost))).ToArray(),
        Cents(totals.SharedEnergyCost),
        totals.Parties.Select(party => new PartnerPartyShareDto(party.Name, party.SharePercent, Cents(party.VehicleCost), Cents(party.SharedEnergyCost),
            party.BaseFee is { } share ? Cents(share) : null, Cents(party.Total))).ToArray(),
        Math.Round(totals.BalanceCoverage * 100, 1),
        Math.Round(totals.HeatPumpCoverage * 100, 1),
        new PartnerFeedInDto(Math.Round(totals.FeedInKwh, 3), Cents(totals.FeedInRevenue)));

    private static long Cents(decimal euros) => (long)Math.Round(euros * 100, MidpointRounding.AwayFromZero);
}
