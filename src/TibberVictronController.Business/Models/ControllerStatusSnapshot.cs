namespace TibberVictronController.Business.Models;

/// <summary>
/// Summarizes the controller state that can be shown in the frontend without exposing secrets.
/// </summary>
public sealed record ControllerStatusSnapshot(
    string Status,
    int KnownSettingsCount,
    int PersistedSettingsCount,
    int ConfiguredSensitiveSettingsCount,
    DateTimeOffset GeneratedAtUtc)
{
    public string ElectricityPriceProvider { get; init; } = "tibber";

    /// <summary>Short German description of the fixed tariff valid now (name, price, validity); null outside one.</summary>
    public string? ActiveFixedTariff { get; init; }
}
