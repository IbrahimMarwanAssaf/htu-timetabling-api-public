using Microsoft.EntityFrameworkCore;
using Npgsql;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Tests;

/// <summary>
/// A test that needs PostgreSQL. Skipped unless HTU_TEST_DB holds a connection string to a test database
/// (e.g. htu_timetabling_test on port 5435). Never point it at the real database: it is dropped and recreated.
/// </summary>
public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) Skip = "Set HTU_TEST_DB to run database tests.";
    }
}

/// <summary>A theory that needs PostgreSQL; skipped like <see cref="DbFactAttribute"/>.</summary>
public sealed class DbTheoryAttribute : TheoryAttribute
{
    public DbTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) Skip = "Set HTU_TEST_DB to run database tests.";
    }
}

/// <summary>Recreates the test database once per test run and applies all migrations.</summary>
public sealed class TestDatabase : IAsyncLifetime
{
    public static string? ConnectionString => Environment.GetEnvironmentVariable("HTU_TEST_DB");

    public TimetablingDbContext CreateContext() => new(new DbContextOptionsBuilder<TimetablingDbContext>()
        .UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention().Options);

    public Task InitializeAsync() => ResetAsync();

    /// <summary>
    /// Drops and recreates the test database. Tests that need an empty database call it first, because the tests of
    /// the collection share one database and their order is not fixed.
    /// </summary>
    public async Task ResetAsync()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString)) return;
        var name = new NpgsqlConnectionStringBuilder(ConnectionString).Database
            ?? throw new InvalidOperationException("HTU_TEST_DB needs a Database.");
        if (!name.EndsWith("_test", StringComparison.Ordinal))
            throw new InvalidOperationException($"Refusing to recreate '{name}': the test database name must end in _test.");

        await using var db = CreateContext();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<TestDatabase>
{
    public const string Name = "database";
}
