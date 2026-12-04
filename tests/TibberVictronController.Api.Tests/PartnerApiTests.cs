using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TibberVictronController.Api.Partner;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Energy;

namespace TibberVictronController.Api.Tests;

public sealed class PartnerApiTests
{
    private const string Key = "0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, null, true, false)]
    [InlineData("http://172.31.249.1:5095", Key, false, true)]
    [InlineData("http://172.31.249.1:5095", "zu-kurz", false, false)]
    [InlineData("http://127.0.0.1:5095", Key, false, false)]
    [InlineData("http://0.0.0.0:5095", Key, false, false)]
    [InlineData("http://172.31.249.1", Key, false, false)]
    [InlineData("http://172.31.249.1:5094", Key, false, false)]
    [InlineData("https://172.31.249.1:5095", Key, false, false)]
    [InlineData("http://financepilot:5095", Key, false, false)]
    public void ListenAddressMustBeAFixedInternalAddressWithKey(string? url, string? key, bool silentlyOff, bool valid)
    {
        var (listen, problem) = new PartnerApiOptions(url, key).Validate();

        Assert.Equal(valid, listen is not null);
        Assert.Equal(valid || silentlyOff, problem is null);
    }

    [Fact]
    public async Task OnlyTheCostSplitPathWithTheRightKeyAndAValidYearIsServed()
    {
        var service = new PartnerApiHostedService(new PartnerApiOptions("http://172.31.249.1:5095", Key),
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), new FixedClock(Now),
            NullLogger<PartnerApiHostedService>.Instance);
        var hash = PartnerApiHostedService.KeyHash(Key);

        Assert.Equal(404, (await SendAsync(service, hash, "/health", Key)).Response.StatusCode);
        Assert.Equal(401, (await SendAsync(service, hash, PartnerApiHostedService.Path + "?year=2026", null)).Response.StatusCode);
        Assert.Equal(401, (await SendAsync(service, hash, PartnerApiHostedService.Path + "?year=2026", Key + "x")).Response.StatusCode);
        var future = await SendAsync(service, hash, PartnerApiHostedService.Path + "?year=2027", Key);
        Assert.Equal(400, future.Response.StatusCode);
        Assert.Contains("Ungültiges Jahr", await ReadBodyAsync(future));
    }

    [Fact]
    public void ContractRoundsToCentsAndNamesMonths()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var period = EnergyPeriods.Containing(EnergyPeriodKind.Year, new DateOnly(2026, 1, 1));
        var (from, _) = EnergyPeriods.ToUtc(period, berlin);
        var config = new CostSplitConfig(0.29m, 24, [new CostSplitParty("Oben", 60), new CostSplitParty("Unten", 40)], []);
        var slot = new EnergyQuarterHour(from)
        {
            GridCoveredSeconds = 900, GridImportKwh = 1, BalanceCoveredSeconds = 900, HouseConsumptionKwh = 1, PvProductionKwh = 0,
            PrimaryBatteryChargeKwh = 0, PrimaryBatteryDischargeKwh = 0, SupplementaryBatteryChargeKwh = 0, SupplementaryBatteryDischargeKwh = 0,
            PricePerKwh = 0.333m, PriceCoveredSeconds = 900, GridExportKwh = 2.5
        };
        var report = EnergyCostSplitCalculator.Calculate(new EnergyCostSplitInput([slot], [], [], config,
            [new TariffPeriod(new DateOnly(2026, 1, 1), "T", 31m, 0.09m)], 0.09m, berlin, from, from.AddDays(31),
            EnergyCostReportBuilder.BucketRanges(period, EnergyBucketSize.Month, berlin)));

        var dto = CostSplitPartnerMapper.Map(2026, report, config, berlin, Now);

        var january = Assert.Single(dto.Months);
        Assert.Equal(("2026-01", true), (january.Month, january.Complete));
        Assert.Equal(33, january.EnergyCostCents);
        Assert.Equal(3100, january.BaseFeeCents);
        Assert.Equal(2, january.Parties.Count);
        // 60 % of 31.00 EUR base fee plus 60 % of 0.333 EUR energy.
        Assert.Equal(1860 + 20, january.Parties.Single(party => party.Name == "Oben").TotalCents);
        // Sold energy at the feed-in compensation of the tariff period (9 ct): 2.5 kWh -> 22.5 ct, rounded away from zero.
        Assert.Equal((2.5, 23L), (january.FeedIn.Kwh, january.FeedIn.RevenueCents));
        Assert.Equal(23, dto.Total.FeedIn.RevenueCents);
        Assert.False(dto.YearComplete);
        Assert.Equal(["Oben", "Unten"], dto.Parties.Select(party => party.Name));
        // camelCase on the wire, as FinancePilot expects.
        Assert.Contains("\"energyCostCents\":33", JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static async Task<HttpContext> SendAsync(PartnerApiHostedService service, byte[] hash, string pathAndQuery, string? key)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        var parts = pathAndQuery.Split('?', 2);
        context.Request.Path = parts[0];
        if (parts.Length > 1) context.Request.QueryString = new QueryString("?" + parts[1]);
        if (key is not null) context.Request.Headers["X-Api-Key"] = key;
        context.Response.Body = new MemoryStream();
        await service.HandleAsync(context, hash);
        return context;
    }

    private static async Task<string> ReadBodyAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return await new StreamReader(context.Response.Body).ReadToEndAsync();
    }

    private sealed class FixedClock(DateTimeOffset now) : IUtcClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
