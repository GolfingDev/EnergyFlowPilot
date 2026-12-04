namespace TibberVictronController.Dal.Entities;

public sealed class BatterySavingsDailySummaryEntity
{
    public string BatteryId { get; set; } = "victron";

    public decimal MeasuredSeconds { get; set; }

    /// <summary>Contract price the day was valued with; null = dynamic supplier prices (all rows before 2026-12-04).</summary>
    public decimal? FixedPricePerKwh { get; set; }

    public DateOnly AccountingDate { get; set; }

    public string Currency { get; set; } = string.Empty;

    public decimal GridChargedEnergyKwh { get; set; }

    public decimal GridChargeCost { get; set; }

    public decimal PvChargedEnergyKwh { get; set; }

    public decimal PvOpportunityCost { get; set; }

    public decimal DischargedEnergyKwh { get; set; }

    public decimal DischargeAvoidedCost { get; set; }

    public decimal NetSavings { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
