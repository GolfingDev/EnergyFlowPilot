using TibberVictronController.Business.Energy;

namespace TibberVictronController.Api.Energy;

public sealed record CostSplitPartyDto(string? Name, decimal SharePercent);

public sealed record CostSplitVehicleDto(string? IdTag, string? Name, string? Party);

public sealed record CostSplitConfigDto(decimal FallbackPricePerKwh, double StorageCapacityKwh, IReadOnlyList<CostSplitPartyDto>? Parties,
    IReadOnlyList<CostSplitVehicleDto>? Vehicles, string? ChargingWithoutCardParty = null, string? ChargingWithoutCardVehicle = null);

public sealed record EvChargingHistoryImportDto(bool Written, int Sessions, int HomeSessions, int OtherSessions, int SessionsWithoutPlace,
    double HomeKwh, double ImportedKwh, double SkippedMeasuredKwh, double SkippedWithoutHouseKwh, int QuarterHours, DateTimeOffset? FirstSessionUtc,
    DateTimeOffset? LastSessionUtc);

public sealed record KnownChargingCardDto(string IdTag, int Sessions, DateTimeOffset LastStartedAtUtc);

public sealed record CostSplitConfigResponseDto(CostSplitConfigDto Config, IReadOnlyList<KnownChargingCardDto> KnownCards);

/// <summary>A consumer row; <see cref="PricePerKwh"/> is null without energy.</summary>
public sealed record CostSplitConsumerDto(string Key, string Label, string? Party, double Kwh, decimal Cost, decimal? PricePerKwh);

public sealed record CostSplitPartyShareDto(string Name, decimal SharePercent, double VehicleKwh, decimal VehicleCost, decimal SharedEnergyCost,
    decimal? BaseFee, decimal Total);

public sealed record CostSplitSourceDto(string Label, double Kwh, decimal Cost, decimal? PricePerKwh);

public sealed record CostSplitTotalsDto(
    double BalanceCoveragePercent,
    double HeatPumpCoveragePercent,
    double HouseKwh,
    decimal HouseCost,
    IReadOnlyList<CostSplitSourceDto> Sources,
    double FallbackPricedKwh,
    IReadOnlyList<CostSplitConsumerDto> Consumers,
    double UnbalancedKwh,
    decimal EnergyCost,
    decimal? BaseFee,
    bool BaseFeeComplete,
    decimal Total,
    decimal SharedEnergyCost,
    IReadOnlyList<CostSplitPartyShareDto> Parties);

public sealed record CostSplitBucketDto(DateTimeOffset StartUtc, DateTimeOffset EndUtc, string Label, CostSplitTotalsDto Totals);

public sealed record CostSplitReportDto(string Label, DateTimeOffset EvaluatedUntilUtc, string BucketSize, CostSplitTotalsDto Totals,
    IReadOnlyList<CostSplitBucketDto> Buckets, IReadOnlyList<string> Notes);

/// <summary>Rounds the cost split for display; no calculation happens here.</summary>
public static class CostSplitDtoMapper
{
    public static CostSplitConfigDto Map(CostSplitConfig config) => new(config.FallbackPricePerKwh, config.StorageCapacityKwh,
        config.Parties.Select(party => new CostSplitPartyDto(party.Name, party.SharePercent)).ToArray(),
        config.Vehicles.Select(vehicle => new CostSplitVehicleDto(vehicle.IdTag, vehicle.Name, vehicle.Party)).ToArray(), config.ChargingWithoutCardParty,
        config.ChargingWithoutCardVehicle);

    public static CostSplitConfig Map(CostSplitConfigDto dto) => new(dto.FallbackPricePerKwh, dto.StorageCapacityKwh,
        (dto.Parties ?? []).Select(party => new CostSplitParty(party.Name ?? string.Empty, party.SharePercent)).ToArray(),
        (dto.Vehicles ?? []).Select(vehicle => new CostSplitVehicle(vehicle.IdTag ?? string.Empty, vehicle.Name ?? string.Empty, vehicle.Party ?? string.Empty))
            .ToArray()) { ChargingWithoutCardParty = dto.ChargingWithoutCardParty, ChargingWithoutCardVehicle = dto.ChargingWithoutCardVehicle };

    public static CostSplitReportDto Map(CostSplitReport report, EnergyPeriod period, TimeZoneInfo zone)
    {
        var size = EnergyCostReportBuilder.CostBucketSize(period);
        return new CostSplitReportDto(EnergyCostDtoMapper.Label(period), report.UntilUtc, size.ToString(), Map(report.Totals),
            report.Buckets.Select(bucket => new CostSplitBucketDto(bucket.StartUtc, bucket.EndUtc,
                EnergyCostDtoMapper.BucketLabel(bucket.StartUtc, bucket.EndUtc, size, zone), Map(bucket.Totals))).ToArray(),
            report.Notes);
    }

    private static CostSplitTotalsDto Map(CostSplitTotals totals)
    {
        var consumers = new List<CostSplitConsumerDto> { Consumer("heatPump", "Wärmepumpe", null, totals.HeatPumpKwh, totals.HeatPumpCost) };
        // The key is the position, not the card id: non-admins see the split, but not the RFID ids.
        consumers.AddRange(totals.Vehicles.Select((vehicle, index) => Consumer($"car:{index}", vehicle.Label, vehicle.Party, vehicle.Kwh, vehicle.Cost)));
        consumers.Add(Consumer("rest", "Haushaltsstrom", null, totals.RestKwh, totals.RestCost));
        return new CostSplitTotalsDto(
            Math.Round(totals.BalanceCoverage * 100, 1),
            Math.Round(totals.HeatPumpCoverage * 100, 1),
            Math.Round(totals.HouseKwh, 3),
            Math.Round(totals.HouseCost, 2),
            [
                Source("Netz", totals.GridToHouseKwh, totals.GridToHouseCost),
                Source("PV direkt", totals.PvToHouseKwh, totals.PvToHouseCost),
                Source("Akkus", totals.BatteryToHouseKwh, totals.BatteryToHouseCost)
            ],
            Math.Round(totals.FallbackPricedKwh, 3),
            consumers,
            Math.Round(totals.UnbalancedKwh, 3),
            Math.Round(totals.EnergyCost, 2),
            totals.BaseFee is { } fee ? Math.Round(fee, 2) : null,
            totals.BaseFeeComplete,
            Math.Round(totals.Total, 2),
            Math.Round(totals.SharedEnergyCost, 2),
            totals.Parties.Select(party => new CostSplitPartyShareDto(party.Name, party.SharePercent, Math.Round(party.VehicleKwh, 3),
                Math.Round(party.VehicleCost, 2), Math.Round(party.SharedEnergyCost, 2), party.BaseFee is { } share ? Math.Round(share, 2) : null,
                Math.Round(party.Total, 2))).ToArray());
    }

    private static CostSplitConsumerDto Consumer(string key, string label, string? party, double kwh, decimal cost) =>
        new(key, label, party, Math.Round(kwh, 3), Math.Round(cost, 2), Math.Abs(kwh) > 0.001 ? Math.Round(cost / (decimal)kwh, 4) : null);

    private static CostSplitSourceDto Source(string label, double kwh, decimal cost) =>
        new(label, Math.Round(kwh, 3), Math.Round(cost, 2), kwh > 0.001 ? Math.Round(cost / (decimal)kwh, 4) : null);
}
