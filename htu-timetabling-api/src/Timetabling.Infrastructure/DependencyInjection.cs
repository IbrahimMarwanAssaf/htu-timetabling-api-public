using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the PostgreSQL DbContext (spec §17.7, D-36). The connection string comes from user-secrets
    /// in Development or an environment variable elsewhere, never from appsettings.json (Definition of done 5).
    /// </summary>
    public static IServiceCollection AddTimetablingDatabase(this IServiceCollection services, string connectionString)
    {
        void Configure(DbContextOptionsBuilder o) => o.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
        // Scoped context for controllers; factory for the importer and background jobs.
        services.AddDbContext<TimetablingDbContext>(Configure, optionsLifetime: ServiceLifetime.Singleton);
        services.AddDbContextFactory<TimetablingDbContext>(Configure);
        return services;
    }
}
