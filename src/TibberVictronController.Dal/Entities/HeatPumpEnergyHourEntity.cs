namespace TibberVictronController.Dal.Entities;

public sealed class HeatPumpEnergyHourEntity
{
    public DateTimeOffset HourStartUtc { get; set; }
    public double ElectricalKwh { get; set; }
    public DateTimeOffset ComputedAtUtc { get; set; }
}
