using System.Text.Json;
using System.Text.Json.Serialization;

namespace TibberVictronController.Business.Energy;

/// <summary>A household that pays a share of the shared electricity (heat pump, household rest, base fee).</summary>
public sealed record CostSplitParty(string Name, decimal SharePercent);

/// <summary>A car, recognised by the RFID card (OCPP id tag) it starts charging with, and the party that pays for it.</summary>
public sealed record CostSplitVehicle(string IdTag, string Name, string Party);

/// <summary>
/// Settings of the cost split, edited on the page "Stromkosten": the price for grid power without a dynamic price,
/// the storage capacity of both home batteries (caps the battery ledger, see <see cref="EnergyCostSplitCalculator"/>),
/// the parties with their shares and the cars assigned to a party.
/// </summary>
public sealed record CostSplitConfig(
    decimal FallbackPricePerKwh,
    double StorageCapacityKwh,
    IReadOnlyList<CostSplitParty> Parties,
    IReadOnlyList<CostSplitVehicle> Vehicles)
{
    /// <summary>
    /// Party that pays car charging without a known RFID card (e.g. imported from the car's own history, which has no
    /// card); null: split by the key like the household rest.
    /// </summary>
    public string? ChargingWithoutCardParty { get; init; }

    /// <summary>
    /// Card (id tag) of the car that charging without a card belongs to (operator 2026-11-28: "Ein Auto sollte immer nur
    /// einmal auftauchen"); takes precedence over <see cref="ChargingWithoutCardParty"/>.
    /// </summary>
    public string? ChargingWithoutCardVehicle { get; init; }

    /// <summary>The configured car a charging card (empty: charging without a card) belongs to; null when none.</summary>
    public CostSplitVehicle? VehicleFor(string idTag) =>
        Vehicles.FirstOrDefault(vehicle => string.Equals(vehicle.IdTag, idTag.Length == 0 ? ChargingWithoutCardVehicle : idTag, StringComparison.Ordinal));

    /// <summary>Operator decision 2026-11-26: 29 ct/kWh where no dynamic price is known.</summary>
    public const decimal DefaultFallbackPricePerKwh = 0.29m;

    /// <summary>Victron (about 10 kWh) plus the usable E3/DC energy (about 14 kWh, see e3dc-rscp.md).</summary>
    public const double DefaultStorageCapacityKwh = 24;

    public static CostSplitConfig Default { get; } = new(DefaultFallbackPricePerKwh, DefaultStorageCapacityKwh, [], []);
}

public static class CostSplitConfigs
{
    private const int MaximumParties = 10;
    private const int MaximumVehicles = 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    /// <summary>The stored settings; an unreadable value counts as the default (the page then shows it) instead of failing.</summary>
    public static CostSplitConfig Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return CostSplitConfig.Default;
        try
        {
            var stored = JsonSerializer.Deserialize<StoredConfig>(json, Json);
            return stored is null ? CostSplitConfig.Default : new CostSplitConfig(
                stored.FallbackPricePerKwh ?? CostSplitConfig.DefaultFallbackPricePerKwh,
                stored.StorageCapacityKwh ?? CostSplitConfig.DefaultStorageCapacityKwh,
                stored.Parties ?? [], stored.Vehicles ?? [])
            {
                ChargingWithoutCardParty = stored.ChargingWithoutCardParty,
                // Stored before 2026-11-28 with only a party: the only car of that party is the one.
                ChargingWithoutCardVehicle = stored.ChargingWithoutCardVehicle ?? ((stored.Vehicles ?? [])
                    .Where(vehicle => stored.ChargingWithoutCardParty is not null && string.Equals(vehicle.Party, stored.ChargingWithoutCardParty, StringComparison.OrdinalIgnoreCase))
                    .ToArray() is [var only] ? only.IdTag : null)
            };
        }
        catch (JsonException)
        {
            return CostSplitConfig.Default;
        }
    }

    public static string Serialize(CostSplitConfig config) => JsonSerializer.Serialize(new StoredConfig(config.FallbackPricePerKwh,
        config.StorageCapacityKwh, config.Parties.ToArray(), config.Vehicles.ToArray(), config.ChargingWithoutCardParty, config.ChargingWithoutCardVehicle), Json);

    public static CostSplitConfig Validate(CostSplitConfig config)
    {
        if (config.FallbackPricePerKwh is < 0 or > 2) throw new ArgumentException("Der Ersatzpreis muss zwischen 0 und 2 EUR/kWh liegen.");
        if (double.IsNaN(config.StorageCapacityKwh) || config.StorageCapacityKwh is < 1 or > 500)
            throw new ArgumentException("Die Speicherkapazität muss zwischen 1 und 500 kWh liegen.");
        var parties = (config.Parties ?? []).Select(party => party with { Name = party.Name?.Trim() ?? string.Empty }).ToArray();
        if (parties.Length > MaximumParties) throw new ArgumentException($"Höchstens {MaximumParties} Partien sind möglich.");
        foreach (var party in parties)
        {
            if (party.Name.Length is 0 or > 60) throw new ArgumentException("Jede Partie braucht einen Namen (höchstens 60 Zeichen).");
            if (party.SharePercent is < 0 or > 100) throw new ArgumentException("Der Anteil einer Partie muss zwischen 0 und 100 % liegen.");
        }

        if (parties.Select(party => party.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != parties.Length)
            throw new ArgumentException("Zwei Partien haben denselben Namen.");
        // Shares must add up, otherwise part of the cost would be billed to nobody (or twice).
        if (parties.Length > 0 && Math.Abs(parties.Sum(party => party.SharePercent) - 100) > 0.01m)
            throw new ArgumentException("Die Anteile der Partien müssen zusammen 100 % ergeben.");

        var vehicles = (config.Vehicles ?? []).Select(vehicle => vehicle with
        {
            IdTag = vehicle.IdTag?.Trim() ?? string.Empty, Name = vehicle.Name?.Trim() ?? string.Empty, Party = vehicle.Party?.Trim() ?? string.Empty
        }).ToArray();
        if (vehicles.Length > MaximumVehicles) throw new ArgumentException($"Höchstens {MaximumVehicles} Autos sind möglich.");
        foreach (var vehicle in vehicles)
        {
            if (vehicle.IdTag.Length is 0 or > 64) throw new ArgumentException("Jedes Auto braucht die Kennung seiner Ladekarte (höchstens 64 Zeichen).");
            if (vehicle.Name.Length > 60) throw new ArgumentException("Der Name eines Autos darf höchstens 60 Zeichen lang sein.");
            if (!parties.Any(party => string.Equals(party.Name, vehicle.Party, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Das Auto mit der Karte {vehicle.IdTag} ist keiner vorhandenen Partie zugeordnet.");
        }

        if (vehicles.Select(vehicle => vehicle.IdTag).Distinct(StringComparer.Ordinal).Count() != vehicles.Length)
            throw new ArgumentException("Eine Ladekarte ist mehreren Autos zugeordnet.");
        // Store the party name exactly as the party spells it, so the lookup stays a plain comparison.
        vehicles = vehicles.Select(vehicle => vehicle with
        {
            Party = parties.First(party => string.Equals(party.Name, vehicle.Party, StringComparison.OrdinalIgnoreCase)).Name
        }).ToArray();
        string? withoutCard = null;
        if (!string.IsNullOrWhiteSpace(config.ChargingWithoutCardParty))
            withoutCard = parties.FirstOrDefault(party => string.Equals(party.Name, config.ChargingWithoutCardParty.Trim(), StringComparison.OrdinalIgnoreCase))?.Name
                ?? throw new ArgumentException("Die Partie für Ladungen ohne Ladekarte gibt es nicht.");
        string? withoutCardVehicle = null;
        if (!string.IsNullOrWhiteSpace(config.ChargingWithoutCardVehicle))
        {
            var vehicle = vehicles.FirstOrDefault(candidate => candidate.IdTag == config.ChargingWithoutCardVehicle.Trim())
                ?? throw new ArgumentException("Das Auto für Ladungen ohne Ladekarte gibt es nicht.");
            // The car decides who pays; a party chosen as well would contradict it.
            (withoutCardVehicle, withoutCard) = (vehicle.IdTag, null);
        }

        return new CostSplitConfig(config.FallbackPricePerKwh, config.StorageCapacityKwh, parties, vehicles)
        {
            ChargingWithoutCardParty = withoutCard, ChargingWithoutCardVehicle = withoutCardVehicle
        };
    }

    private sealed record StoredConfig(decimal? FallbackPricePerKwh, double? StorageCapacityKwh, CostSplitParty[]? Parties, CostSplitVehicle[]? Vehicles,
        string? ChargingWithoutCardParty, string? ChargingWithoutCardVehicle = null);
}
