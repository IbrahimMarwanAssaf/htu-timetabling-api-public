using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Auth;

/// <summary>
/// Authorisation policies (FR-001). Controllers name them in <c>[Authorize(Policy = …)]</c>.
/// Instructor and Student reach only the endpoints marked <see cref="AllRoles"/>: what a published timetable needs
/// (D-51, FR-002, FR-003, FR-049); an Instructor also reaches their own preference form (FR-048). Which versions a role sees is decided by <see cref="VersionVisibility"/>.
/// </summary>
public static class Policies
{
    /// <summary>Scheduling Administrator only: management writes, runs, moves, locks, copies, accounts.</summary>
    public const string Admin = "Admin";

    /// <summary>Administrator and Dean: read endpoints, evaluation, acceptance, export (the Dean approves, D-30).</summary>
    public const string AdminOrDean = "AdminOrDean";

    /// <summary>Dean only: return and approve a version (D-30, D-51).</summary>
    public const string Dean = "Dean";

    /// <summary>
    /// Any of the four roles. Only for endpoints that show a published timetable; the answer must hold no internal
    /// instructor data (rank, preferences, limits, eligibility).
    /// </summary>
    public const string AllRoles = "AllRoles";

    /// <summary>Instructor only: their own preference form (FR-048, D-83).</summary>
    public const string Instructor = "Instructor";

    /// <summary>Everyone but students: the deadline of the preference form (FR-048, D-83).</summary>
    public const string AdminDeanOrInstructor = "AdminDeanOrInstructor";
}

/// <summary>Local login with cookies and antiforgery (FR-001, NFR-018, D-32; aspnet-core-api skill, Authentication).</summary>
public static class AuthSetup
{
    /// <summary>Header the SPA sends with every POST/PUT/DELETE; its value is the XSRF-TOKEN cookie.</summary>
    public const string AntiforgeryHeader = "X-XSRF-TOKEN";

    /// <summary>JavaScript-readable cookie holding the antiforgery request token.</summary>
    public const string AntiforgeryTokenCookie = "XSRF-TOKEN";

    public static IServiceCollection AddLocalAccounts(this IServiceCollection services)
    {
        // Identity on EF Core: accounts live in the same PostgreSQL database (tables users, roles, user_roles…).
        // Passwords go only through Identity's hasher (PBKDF2 with a random salt per password, NFR-018).
        // Password rules are Identity's defaults; the spec sets none.
        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = false;
                // D-82: 5 wrong passwords in a row lock the account for 15 minutes; a correct sign-in resets the count.
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<TimetablingDbContext>()
            .AddSignInManager();

        // One cookie scheme for the same-site SPA. No external providers (D-32).
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = "htu.auth";
            o.Cookie.HttpOnly = true;                              // scripts can't read the session cookie
            o.Cookie.SameSite = SameSiteMode.Strict;               // the browser never sends it from another site
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // https in production, http on the dev machine
            // An API answers 401/403 instead of redirecting to a login page.
            o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
        });
        // Check the account's security stamp on every request, so a deactivation or password reset ends the
        // account's open sessions at once (one small query per request; the number of users is small).
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Admin, p => p.RequireRole(AppRoles.Admin))
            .AddPolicy(Policies.AdminOrDean, p => p.RequireRole(AppRoles.Admin, AppRoles.Dean))
            .AddPolicy(Policies.Dean, p => p.RequireRole(AppRoles.Dean))
            .AddPolicy(Policies.AllRoles, p => p.RequireRole(AppRoles.Admin, AppRoles.Dean, AppRoles.Instructor, AppRoles.Student))
            .AddPolicy(Policies.Instructor, p => p.RequireRole(AppRoles.Instructor))
            .AddPolicy(Policies.AdminDeanOrInstructor, p => p.RequireRole(AppRoles.Admin, AppRoles.Dean, AppRoles.Instructor))
            // An endpoint that names no policy is Admin-only, so a forgotten attribute never opens data.
            .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireRole(AppRoles.Admin).Build());

        // Antiforgery for state-changing requests: the SPA copies the XSRF-TOKEN cookie into the X-XSRF-TOKEN header.
        services.AddAntiforgery(o =>
        {
            o.HeaderName = AntiforgeryHeader;
            o.Cookie.Name = "htu.af";
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
        // Every POST/PUT/DELETE on a controller needs a valid token (GET/HEAD/OPTIONS/TRACE are exempt).
        services.Configure<MvcOptions>(o => o.Filters.Add<AntiforgeryFilter>());
        return services;
    }

    /// <summary>
    /// Issues a fresh antiforgery token for the current user: sets the readable XSRF-TOKEN cookie and returns the
    /// token. A token belongs to one user, so login and logout issue a new one.
    /// </summary>
    public static string IssueAntiforgeryToken(IAntiforgery antiforgery, HttpContext http)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        http.Response.Cookies.Append(AntiforgeryTokenCookie, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false,                 // the SPA must read it
            SameSite = SameSiteMode.Strict,
            // Always Secure outside Development: the Azure copy is HTTPS only (D-77).
            Secure = http.Request.IsHttps || !http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment(),
            Path = "/",
        });
        return tokens.RequestToken!;
    }
}
