using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TibberVictronController.Business.Energy;
using TibberVictronController.Business.Models;
using TibberVictronController.Dal.Persistence;
using TibberVictronController.Dal.Repositories;

namespace TibberVictronController.Dal.Tests;

/// <summary>Queries the cost split adds: charging sessions overlapping a period and the permanent heat pump hours.</summary>
public sealed class CostSplitPersistenceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 11, 10, 0, 0, 0, TimeSpan.Zero);
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private ControllerDbContext db = null!;

    public async Task InitializeAsync()
    {
        connection.Open();
        db = new ControllerDbContext(new DbContextOptionsBuilder<ControllerDbContext>().UseSqlite(connection).Options);
        await new ControllerDbInitializer(db).InitializeAsync(Start);
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        connection.Dispose();
    }

    [Fact]
    public async Task OverlappingSessionsIncludeRunningOnesAndExcludeThoseOutsideThePeriod()
    {
        var repository = new EfEvChargingSessionRepository(db);
        var before = await repository.StartAsync(new EvChargingSessionStart("halo", 1, "A", Start.AddHours(-5), 0));
        await repository.StopAsync(before.TransactionId, 1000, Start.AddHours(-4), null);
        var across = await repository.StartAsync(new EvChargingSessionStart("halo", 1, "B", Start.AddHours(-1), 1000));
        await repository.StopAsync(across.TransactionId, 2000, Start.AddHours(1), null);
        await repository.StartAsync(new EvChargingSessionStart("halo", 1, "C", Start.AddHours(2), 2000));

        var sessions = await repository.GetOverlappingAsync(Start, Start.AddHours(3));

        Assert.Equal(["B", "C"], sessions.Select(session => session.IdTag));
    }

    [Fact]
    public async Task HeatPumpHoursAreReplacedByHourAndReadInOrder()
    {
        var repository = new EfHeatPumpEnergyHourRepository(db);
        await repository.SaveAsync([new HeatPumpEnergyHour(Start.AddHours(1), 2, Start), new HeatPumpEnergyHour(Start, 1, Start)]);
        await repository.SaveAsync([new HeatPumpEnergyHour(Start, 3, Start.AddHours(2))]);

        var hours = await repository.GetAsync(Start, Start.AddHours(2));

        Assert.Equal([3.0, 2.0], hours.Select(hour => hour.ElectricalKwh));
        Assert.Equal(Start.AddHours(1), await repository.GetLatestHourAsync());
    }
}
