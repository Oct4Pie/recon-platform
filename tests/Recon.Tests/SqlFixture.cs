using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Recon.Core;
using DotNet.Testcontainers.Builders;
using Testcontainers.MsSql;
using Xunit;

namespace Recon.Tests;

[CollectionDefinition("SQL")]
public sealed class SqlCollection : ICollectionFixture<SqlFixture>;

public sealed class SqlFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _sql = new MsSqlBuilder()
        .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
        .WithWaitStrategy(Wait.ForUnixContainer()
            .UntilCommandIsCompleted("/opt/mssql-tools18/bin/sqlcmd", "-C", "-S", "localhost", "-U", "sa",
                "-P", "yourStrong(!)Password", "-Q", "SELECT 1"))
        .Build();

    public string ConnectionString => new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_sql.GetConnectionString())
    {
        InitialCatalog = "ReconTests"
    }.ConnectionString;

    public ReconDb Open(params IInterceptor[] interceptors) => new(new DbContextOptionsBuilder<ReconDb>()
        .UseSqlServer(ConnectionString).AddInterceptors(interceptors).Options);

    public async Task<Break> SeedBreakAsync()
    {
        await using var db = Open();
        var run = new Run { BusinessDate = new(2025, 9, 3), Rules = "{}", Breaks = 1 };
        db.Runs.Add(run);
        await db.SaveChangesAsync();
        var item = new Break
        {
            RunId = run.Id,
            Kind = RecordKind.Trade,
            ExternalId = "WORKFLOW",
            Account = "AC",
            Security = "SEC",
            Flags = Difference.MissingExternal,
            InternalCount = 1
        };
        db.Breaks.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    public WebApplicationFactory<Program> Api() => new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder => builder
            .UseEnvironment("Development")
            .UseSetting("Demo:Enabled", "true")
            .UseSetting("Demo:Initialize", "false")
            .UseSetting("Workers:DisableIngestion", "true")
            .UseSetting("Workers:DisableSchedule", "true")
            .UseSetting("ConnectionStrings:Recon", ConnectionString));

    public async Task InitializeAsync()
    {
        await _sql.StartAsync();
        await using var db = Open();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _sql.DisposeAsync().AsTask();
}
