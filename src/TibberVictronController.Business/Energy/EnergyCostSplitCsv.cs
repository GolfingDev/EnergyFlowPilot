using System.Globalization;
using System.Text;

namespace TibberVictronController.Business.Energy;

/// <summary>
/// CSV of the cost split for spreadsheets (same format as <see cref="EnergyCostCsv"/>): one row per table row plus a sum
/// row, consumers and parties as columns.
/// </summary>
public static class EnergyCostSplitCsv
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static string Write(CostSplitReport report, IReadOnlyList<CostSplitParty> parties, TimeZoneInfo zone)
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(';', new[]
        {
            "Zeitraum von", "Zeitraum bis", "Wärmepumpe (kWh)", "Wärmepumpe (EUR)", "Autos (kWh)", "Autos (EUR)", "Haushaltsstrom (kWh)",
            "Haushaltsstrom (EUR)", "Energiekosten (EUR)", "Grundgebühr (EUR)", "Gesamt (EUR)"
        }.Concat(parties.Select(party => $"{party.Name} ({party.SharePercent.ToString("0.##", German)} %, EUR)")).Append("Abdeckung Hausverbrauch (%)")));
        foreach (var bucket in report.Buckets) AppendRow(builder, bucket.StartUtc, bucket.EndUtc, bucket.Totals, parties, zone);
        AppendRow(builder, report.FromUtc, report.UntilUtc, report.Totals, parties, zone, "Summe ");
        return builder.ToString();
    }

    private static void AppendRow(StringBuilder builder, DateTimeOffset fromUtc, DateTimeOffset toUtc, CostSplitTotals totals,
        IReadOnlyList<CostSplitParty> parties, TimeZoneInfo zone, string prefix = "")
    {
        string Time(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, zone).ToString("dd.MM.yyyy HH:mm", German);
        static string Energy(double value) => value.ToString("0.000", German);
        static string Money(decimal? value) => value is { } v ? v.ToString("0.00", German) : string.Empty;
        builder.AppendLine(string.Join(';', new[]
        {
            prefix + Time(fromUtc), Time(toUtc), Energy(totals.HeatPumpKwh), Money(totals.HeatPumpCost), Energy(totals.Vehicles.Sum(vehicle => vehicle.Kwh)),
            Money(totals.Vehicles.Sum(vehicle => vehicle.Cost)), Energy(totals.RestKwh), Money(totals.RestCost), Money(totals.EnergyCost),
            Money(totals.BaseFee), Money(totals.Total)
        }.Concat(parties.Select(party => Money(totals.Parties.FirstOrDefault(share => share.Name == party.Name)?.Total)))
            .Append((totals.BalanceCoverage * 100).ToString("0.0", German))));
    }
}
