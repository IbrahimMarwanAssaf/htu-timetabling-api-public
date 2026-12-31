using Microsoft.EntityFrameworkCore;
using Timetabling.Api;
using Timetabling.Api.Assistant;
using Timetabling.Api.Auth;
using Timetabling.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Connection string: `dotnet user-secrets set ConnectionStrings:Timetabling "..."` in Development,
// or the environment variable ConnectionStrings__Timetabling elsewhere. Never in appsettings.json.
var connectionString = builder.Configuration.GetConnectionString("Timetabling")
    ?? throw new InvalidOperationException(
        "Connection string 'Timetabling' is missing. Set it with dotnet user-secrets (see DEVELOPMENT_LOG.md).");
builder.Services.AddTimetablingDatabase(connectionString);

// Enums as names ("AssistantProfessor", "Fall"), easier for the frontend than numbers.
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
// The OpenAPI document reads these options, so the published schema shows the enum names too.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddProblemDetails();

// Local accounts, cookie login, role policies and antiforgery (FR-001, NFR-018, D-32).
builder.Services.AddLocalAccounts();
// Outside Development the site is HTTPS only (D-77), so the session and antiforgery cookies are always Secure,
// also when the request reached the API as plain HTTP from the reverse proxy.
if (!builder.Environment.IsDevelopment())
{
    builder.Services.ConfigureApplicationCookie(o => o.Cookie.SecurePolicy = Microsoft.AspNetCore.Http.CookieSecurePolicy.Always);
    builder.Services.Configure<Microsoft.AspNetCore.Antiforgery.AntiforgeryOptions>(o => o.Cookie.SecurePolicy = Microsoft.AspNetCore.Http.CookieSecurePolicy.Always);
}
// Behind the Caddy reverse proxy of the Azure copy (D-75): take the client's scheme and address from X-Forwarded-*.
// Off by default; deploy/docker-compose.yml switches it on. Every proxy is trusted, so only use it where the API
// port is reachable from the proxy alone (in the compose file it has no public port).
var behindProxy = builder.Configuration.GetValue<bool>("ReverseProxy:Enabled");
if (behindProxy)
{
    builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    });
}

// Optimisation runs (FR-060): one queue, one background worker, so runs execute one at a time.
builder.Services.Configure<Timetabling.Api.Runs.SolverDefaults>(builder.Configuration.GetSection(Timetabling.Api.Runs.SolverDefaults.Section));
builder.Services.AddSingleton<Timetabling.Api.Runs.RunQueue>();
builder.Services.AddSingleton<Timetabling.Api.Runs.ISchedulerFactory, Timetabling.Api.Runs.SchedulerFactory>();
builder.Services.AddHostedService<Timetabling.Api.Runs.RunWorker>();
// Excel upload (FR-061, D-83): previewed files in a private temporary folder, one import at a time.
builder.Services.AddSingleton(s => new Timetabling.Api.Imports.PreviewStore(s.GetService<TimeProvider>() ?? TimeProvider.System));
builder.Services.AddSingleton<Timetabling.Api.Imports.ImportGate>();
builder.Services.AddHostedService<Timetabling.Api.Imports.PreviewCleaner>();
// AI assistant (FR-045, D-70): off unless the settings choose a provider.
builder.Services.AddAssistant(builder.Configuration);
builder.Services.AddOpenApi();

// The Vite dev server of the frontend (react-frontend skill).
const string DevCors = "dev-frontend";
builder.Services.AddCors(o => o.AddPolicy(DevCors, p => p
    .WithOrigins("http://127.0.0.1:5173", "http://localhost:5173")
    .AllowAnyHeader().AllowAnyMethod().AllowCredentials()
    // The export download (FR-047) names its file in Content-Disposition; the browser may only read exposed headers.
    .WithExposedHeaders("Content-Disposition")));

var app = builder.Build();

// Run mode: `dotnet run --project src/Timetabling.Api -- migrate`: applies the EF Core migrations, used by the
// container of the Azure copy (D-75), where `dotnet ef` is not installed.
if (args is ["migrate", ..])
{
    await using var db = await app.Services.GetRequiredService<IDbContextFactory<Timetabling.Infrastructure.Data.TimetablingDbContext>>().CreateDbContextAsync();
    await db.Database.MigrateAsync();
    Console.WriteLine("Database is up to date.");
    return 0;
}
// Run mode: `dotnet run --project src/Timetabling.Api -- import <SourceData folder>` (FR-020).
if (args is ["import", var sourceData, ..])
{
    return await ImportCommand.RunAsync(app.Services, sourceData);
}
// Run mode: `dotnet run --project src/Timetabling.Api -- solve "Fall 2026/27" [seconds] [workers] [seed] [cpsat|ga|both] ["template name"]` (D-35, RPT-011).
if (args is ["solve", var termName, ..])
{
    int Arg(int i, int fallback) => args.Length > i && int.TryParse(args[i], out var v) ? v : fallback;
    return await SolveCommand.RunAsync(app.Services, termName, Arg(2, 600), Arg(3, 8), Arg(4, 1), args.Length > 5 ? args[5] : "cpsat", args.Length > 6 ? args[6] : null);
}
// Run mode: `dotnet run --project src/Timetabling.Api -- benchmark "Fall 2026/27" "<template>" <seconds> --cpsat-seeds 1,2 --ga-seeds 1,2,3
// [--workers N] [--out <folder>] [--generations N] [--save-versions]` (RPT-009, RPT-011, D-35, D-49, D-58).
if (args is ["benchmark", .. var benchmarkArgs])
{
    return await BenchmarkCommand.RunAsync(app.Services, benchmarkArgs);
}
// Run mode: `dotnet run --project src/Timetabling.Api -- create-admin <userName>` (FR-001, D-32). Password from
// HTU_ADMIN_PASSWORD or a hidden prompt.
if (args is ["create-admin", var adminName, ..])
{
    return await CreateAdminCommand.RunAsync(app.Services, adminName);
}
// Run mode: `dotnet run --project src/Timetabling.Api -- template "<name>" SC-002=200` (FR-054, D-26).
if (args is ["template", var templateName, .. var weights])
{
    return await TemplateCommand.RunAsync(app.Services, templateName, weights);
}
// Run mode: `dotnet run --project src/Timetabling.Api -- placeholders "Fall 2026/27" <file.json> [--replace] [--allow-sample]` (HC-029, FR-056, D-43).
if (args is ["placeholders", .. var placeholderArgs])
{
    return await PlaceholdersCommand.RunAsync(app.Services, placeholderArgs);
}
// Run mode: `dotnet run --project src/Timetabling.Api -- add-placeholder-estimate ["<source term>"] ["<new term>"] [--dry-run | --rebuild]`
// (D-79, HC-029, D-09): separate term copy with the study plans' other-school courses and estimated section counts.
if (args is ["add-placeholder-estimate", .. var estimateArgs])
{
    return await PlaceholderEstimateCommand.RunAsync(app.Services, estimateArgs);
}

if (behindProxy) app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    // /openapi/v1.json, used by the frontend's typed client. Open without login (Development only), as the fallback
    // policy would otherwise make it Admin-only.
    app.MapOpenApi().AllowAnonymous();
    app.UseCors(DevCors);
}
else
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

await app.RunAsync();
return 0;

/// <summary>Visible to WebApplicationFactory in the API tests.</summary>
public partial class Program;
