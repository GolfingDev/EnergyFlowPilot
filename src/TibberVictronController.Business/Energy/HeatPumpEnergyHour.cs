namespace TibberVictronController.Business.Energy;

/// <summary>
/// Electrical consumption of the whole heat pump in one UTC hour, from the difference of its internal counters (whole
/// kWh, not a calibrated meter). Only measured hours are stored; a missing hour means not measured, never zero.
/// </summary>
public sealed record HeatPumpEnergyHour(DateTimeOffset HourStartUtc, double ElectricalKwh, DateTimeOffset ComputedAtUtc);
