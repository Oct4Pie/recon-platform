using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Recon.Api;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class SchedulerTests(SqlFixture fixture)
{
    [Fact]
    public async Task TimerComparesPriorUtcDateAtConfiguredHour()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var clock = new FakeTimeProvider(new DateTimeOffset(2071, 1, 1, 5, 59, 0, TimeSpan.Zero));
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Schedule:UtcHour"] = "6";
        builder.Configuration["Schedule:Rules:Quantity"] = "0.5";
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddDbContext<ReconDb>(options => options.UseSqlServer(fixture.ConnectionString));
        builder.Services.AddScoped<Reconciliation>();
        builder.Services.AddHostedService<DailyWorker>();
        using var host = builder.Build();
        var slot = new DateOnly(2071, 1, 1);
        await host.StartAsync(ct);
        try
        {
            await using var db = fixture.Open();
            Assert.False(await db.Runs.AnyAsync(x => x.ScheduledSlot == slot, ct));

            clock.Advance(TimeSpan.FromMinutes(1));
            Run? run;
            while ((run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(x => x.ScheduledSlot == slot, ct)) is null)
                await Task.Delay(50, ct);
            Assert.Equal(new DateOnly(2070, 12, 31), run.BusinessDate);
            Assert.Equal(0.5m, System.Text.Json.JsonSerializer.Deserialize<MatchRules>(run.Rules)!.Quantity);
            Assert.Equal("scheduler", await db.Audit.Where(x => x.Entity == "run" && x.EntityId == run.Id)
                .Select(x => x.Actor).SingleAsync(ct));
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }
}
