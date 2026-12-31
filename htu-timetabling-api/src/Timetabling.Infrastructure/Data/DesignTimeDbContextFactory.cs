using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Timetabling.Infrastructure.Data;

/// <summary>Used only by `dotnet ef`. Reads the connection string from HTU_DB (never hard-coded).</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<TimetablingDbContext>
{
    public TimetablingDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("HTU_DB")
                 ?? throw new InvalidOperationException("Set HTU_DB to the PostgreSQL connection string.");
        var options = new DbContextOptionsBuilder<TimetablingDbContext>()
            .UseNpgsql(cs)
            .UseSnakeCaseNamingConvention()
            .Options;
        return new TimetablingDbContext(options);
    }
}
