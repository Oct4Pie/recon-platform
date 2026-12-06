using Microsoft.EntityFrameworkCore;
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

    public ReconDb Open() => new(new DbContextOptionsBuilder<ReconDb>().UseSqlServer(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        await _sql.StartAsync();
        await using var db = Open();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _sql.DisposeAsync().AsTask();
}
