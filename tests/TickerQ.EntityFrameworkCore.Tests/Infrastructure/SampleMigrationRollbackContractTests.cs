using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TickerQ.EntityFrameworkCore.DbContextFactory;

namespace TickerQ.EntityFrameworkCore.Tests.Infrastructure;

public sealed class SampleMigrationRollbackContractTests
{
    [Fact]
    public async Task Sqlite_upgrade_preserves_legacy_cron_occurrences_and_time_chains()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TickerQDbContext>()
            .UseSqlite(connection, sqlite => sqlite.MigrationsAssembly(typeof(SampleMigrationRollbackContractTests).Assembly.GetName().Name))
            .Options;
        await using var db = new TickerQDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().First());
        var root = Guid.NewGuid();
        var child = Guid.NewGuid();
        var cron = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO CronTickers (Id, Retries, CreatedAt, UpdatedAt) VALUES ({cron}, 0, {now}, {now});
            INSERT INTO CronTickerOccurrences (Id, CronTickerId, Status, ExecutionTime, ElapsedTime, RetryCount, CreatedAt, UpdatedAt)
                VALUES ({occurrence}, {cron}, 0, {now}, 0, 0, {now}, {now});
            INSERT INTO TimeTickers (Id, ParentId, Status, ElapsedTime, Retries, RetryCount, CreatedAt, UpdatedAt)
                VALUES ({root}, NULL, 0, 0, 0, 0, {now}, {now}), ({child}, {root}, 0, 0, 0, 0, {now}, {now});
            """);

        await db.Database.MigrateAsync();

        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM CronTickerOccurrences WHERE Id = {occurrence} AND CronTickerId = {cron}
            """).SingleAsync());
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM TimeTickers WHERE ChainRootId = {root}
                AND ((Id = {child} AND ParentId = {root}) OR (Id = {root} AND ParentId IS NULL))
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT foreign_keys AS Value FROM pragma_foreign_keys").SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync());
    }

    [Fact]
    public void Sample_store_upgrade_migrations_reject_destructive_down()
    {
        var root = FindRepositoryRoot();
        var relativePaths = new[]
        {
            "samples/TickerQ.Sample.ApplicationDbContext/Migrations/20261024223434_UpgradeTickerQStore.cs",
            "samples/TickerQ.Sample.Console/Migrations/20261024223427_UpgradeTickerQStore.cs",
            "samples/TickerQ.Sample.WebApi/Migrations/20261024223431_UpgradeTickerQStore.cs"
        };

        foreach (var relativePath in relativePaths)
        {
            var source = File.ReadAllText(Path.Combine(root, relativePath));
            var down = source[source.IndexOf("protected override void Down", StringComparison.Ordinal)..];
            Assert.Contains("throw new NotSupportedException", down, StringComparison.Ordinal);
            Assert.True(down.IndexOf("throw new NotSupportedException", StringComparison.Ordinal) <
                        down.IndexOf("DropTable", StringComparison.Ordinal));
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "TickerQ.slnx")))
            directory = directory.Parent;
        return Assert.IsType<DirectoryInfo>(directory).FullName;
    }
}
