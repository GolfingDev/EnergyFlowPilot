namespace TibberVictronController.Business.Models;

/// <summary>
/// Represents a Tibber electricity price for a single forecast slot.
/// </summary>
public sealed record TibberPriceForecastSlot
{
    /// <summary>
    /// Guards the external price contract before the Decision Engine uses the value for decisions or forecasts.
    /// </summary>
    public TibberPriceForecastSlot(ForecastTimeSlot timeSlot, decimal totalPricePerKwh, string currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            throw new ArgumentException("Die Waehrung des Strompreises muss angegeben werden.", nameof(currency));
        }

        TimeSlot = timeSlot;
        TotalPricePerKwh = totalPricePerKwh;
        Currency = currency;
    }

    /// <summary>
    /// Gets the forecast slot this price belongs to.
    /// </summary>
    public ForecastTimeSlot TimeSlot { get; }

    /// <summary>
    /// Gets the total Tibber price per kWh for the slot.
    /// </summary>
    public decimal TotalPricePerKwh { get; }

    /// <summary>
    /// Gets the price currency.
    /// </summary>
    public string Currency { get; }

    /// <summary>
    /// Gets whether the price is estimated from a comparable day because Tibber has not published it yet.
    /// </summary>
    public bool IsEstimated { get; init; }

    /// <summary>
    /// Gets whether the price is the contractual work price of a fixed tariff (not a supplier publication). Such a
    /// quarter hour never allows grid charging of the batteries; see docs/20-domain/fixed-tariff.md.
    /// </summary>
    public bool IsFixedTariff { get; init; }
}
