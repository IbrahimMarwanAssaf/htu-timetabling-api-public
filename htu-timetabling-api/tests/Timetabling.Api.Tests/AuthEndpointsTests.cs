using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace Timetabling.Api.Tests;

/// <summary>
/// Local login, roles and account management (FR-001, NFR-018, D-32) through the real cookie and antiforgery flow.
/// Each test starts from an empty database and the class empties it again at the end, so the accounts and the
/// sample instructor made here never reach the other test classes.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuthEndpointsTests(TestDatabase database) : IAsyncLifetime
{
    private const string AdminPassword = "Admin-Pass-1";   // test value only
    private readonly CapturingLoggerProvider logs = new();
    private WebApplicationFactory<Program>? factory;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (factory is not null) await factory.DisposeAsync();
        await database.ResetAsync();
    }

    /// <summary>Empty database, the real API (cookies + antiforgery) and one active administrator "admin".</summary>
    private async Task<WebApplicationFactory<Program>> StartAsync()
    {
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.ConfigureLogging(l =>
        {
            l.SetMinimumLevel(LogLevel.Trace);
            l.AddProvider(logs);
        }));
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var admin = new AppUser { UserName = "admin", CreatedAt = DateTimeOffset.UtcNow };
        Assert.True((await users.CreateAsync(admin, AdminPassword)).Succeeded);
        Assert.True((await users.AddToRoleAsync(admin, AppRoles.Admin)).Succeeded);
        return factory;
    }

    /// <summary>A client with its own cookie jar, signed in; it sends the antiforgery header on every request.</summary>
    private static async Task<HttpClient> SignInAsync(WebApplicationFactory<Program> f, string userName, string password)
    {
        var client = f.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { userName, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", XsrfCookie(login));
        return client;
    }

    /// <summary>The XSRF-TOKEN value from a response's Set-Cookie headers.</summary>
    private static string XsrfCookie(HttpResponseMessage response)
    {
        var header = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal));
        return Uri.UnescapeDataString(header["XSRF-TOKEN=".Length..].Split(';')[0]);
    }

    [DbFact]
    public async Task Login_sets_an_HttpOnly_session_cookie_and_me_returns_the_account()
    {
        var f = await StartAsync();
        var client = f.CreateClient();

        using var anonymous = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var anonymousRead = await client.GetAsync("/api/terms");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousRead.StatusCode);
        using var openApi = await client.GetAsync("/openapi/v1.json");   // the frontend's type generator needs no login
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);

        using var login = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = AdminPassword });
        Assert.True(login.StatusCode == HttpStatusCode.OK, await login.Content.ReadAsStringAsync() + string.Join("\n", logs.Messages.Where(m => m.Contains("Exception"))));
        var session = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("htu.auth=", StringComparison.Ordinal));
        Assert.Contains("httponly", session, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", session, StringComparison.OrdinalIgnoreCase);
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Admin", body.GetProperty("role").GetString());

        var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("admin", me.GetProperty("userName").GetString());
        Assert.Equal("Admin", me.GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, me.GetProperty("instructorId").ValueKind);
    }

    [DbFact]
    public async Task Login_fails_with_the_same_401_for_a_wrong_password_and_an_unknown_user()
    {
        var f = await StartAsync();
        var client = f.CreateClient();
        using var wrongPassword = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = "Wrong-Pass-1" });
        using var unknown = await client.PostAsJsonAsync("/api/auth/login", new { userName = "nobody", password = AdminPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal((await wrongPassword.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString(),
            (await unknown.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.False(wrongPassword.Headers.TryGetValues("Set-Cookie", out var cookies)
            && cookies.Any(c => c.StartsWith("htu.auth=", StringComparison.Ordinal)));
    }

    /// <summary>D-82: the fifth wrong password locks the account, also for the right password, until the time is over.</summary>
    [DbFact]
    public async Task Five_wrong_passwords_lock_the_account_for_fifteen_minutes()
    {
        var f = await StartAsync();
        var client = f.CreateClient();
        async Task<(HttpStatusCode Status, string? Detail)> TryAsync(string userName, string password)
        {
            using var r = await client.PostAsJsonAsync("/api/auth/login", new { userName, password });
            return (r.StatusCode, r.IsSuccessStatusCode ? null : (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        }

        // Four wrong ones don't lock, and a correct sign-in resets the count.
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync("admin", "Wrong-Pass-1")).Status);
            Assert.Equal(HttpStatusCode.OK, (await TryAsync("admin", AdminPassword)).Status);
        }

        var before = DateTimeOffset.UtcNow;
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync("admin", "Wrong-Pass-1")).Status);
        var locked = await TryAsync("admin", AdminPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.Status);
        Assert.Equal((await TryAsync("nobody", AdminPassword)).Detail, locked.Detail);   // doesn't reveal that it exists

        await using var scope = f.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var admin = (await users.FindByNameAsync("admin"))!;
        Assert.InRange(admin.LockoutEnd!.Value, before.AddMinutes(15).AddSeconds(-1), DateTimeOffset.UtcNow.AddMinutes(15));

        // Once the time is over, the right password works again.
        Assert.True((await users.SetLockoutEndDateAsync(admin, DateTimeOffset.UtcNow.AddSeconds(-1))).Succeeded);
        Assert.Equal(HttpStatusCode.OK, (await TryAsync("admin", AdminPassword)).Status);
    }

    /// <summary>D-82: a password reset by the administrator lifts the lock; other accounts are never affected by it.</summary>
    [DbFact]
    public async Task A_password_reset_by_the_administrator_lifts_the_lock()
    {
        var f = await StartAsync();
        var admin = await SignInAsync(f, "admin", AdminPassword);
        using var created = await admin.PostAsJsonAsync("/api/accounts", new { userName = "dean1", password = "Dean-Pass-1", role = AppRoles.Dean });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var visitor = f.CreateClient();
        for (var i = 0; i < 5; i++) (await visitor.PostAsJsonAsync("/api/auth/login", new { userName = "dean1", password = "Wrong-Pass-1" })).Dispose();
        using var locked = await visitor.PostAsJsonAsync("/api/auth/login", new { userName = "dean1", password = "Dean-Pass-1" });
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        await SignInAsync(f, "admin", AdminPassword);

        using var reset = await admin.PostAsJsonAsync($"/api/accounts/{id}/reset-password", new { newPassword = "Dean-Pass-2" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        await SignInAsync(f, "dean1", "Dean-Pass-2");
    }

    [DbFact]
    public async Task Writes_need_the_antiforgery_header_and_logout_ends_the_session()
    {
        var f = await StartAsync();
        var client = f.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { userName = "admin", password = AdminPassword });
        var token = XsrfCookie(login);
        var create = new { userName = "dean1", password = "Dean-Pass-1", role = "Dean" };

        using var withoutToken = await client.PostAsJsonAsync("/api/accounts", create);
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);

        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", token);
        using var withToken = await client.PostAsJsonAsync("/api/accounts", create);
        Assert.True(withToken.StatusCode == HttpStatusCode.Created, string.Join("\n", logs.Messages.Where(m => m.Contains("Exception"))));

        using var logout = await client.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var after = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        using var read = await client.GetAsync("/api/terms");
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
    }

    [DbFact]
    public async Task Dean_reads_but_gets_403_on_writes_and_accounts()
    {
        var f = await StartAsync();
        var admin = await SignInAsync(f, "admin", AdminPassword);
        using var created = await admin.PostAsJsonAsync("/api/accounts", new { userName = "dean1", password = "Dean-Pass-1", role = "Dean" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var dean = await SignInAsync(f, "dean1", "Dean-Pass-1");
        Assert.Equal("Dean", (await dean.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("role").GetString());
        using var terms = await dean.GetAsync("/api/terms");
        Assert.Equal(HttpStatusCode.OK, terms.StatusCode);
        using var templates = await dean.GetAsync("/api/templates");
        Assert.Equal(HttpStatusCode.OK, templates.StatusCode);

        using var write = await dean.PostAsJsonAsync("/api/instructors", new { name = "X", rank = "Lecturer", availableInSummer = true });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        using var runs = await dean.GetAsync("/api/runs");
        Assert.Equal(HttpStatusCode.Forbidden, runs.StatusCode);
        using var accounts = await dean.GetAsync("/api/accounts");
        Assert.Equal(HttpStatusCode.Forbidden, accounts.StatusCode);
    }

    [DbFact]
    public async Task Instructor_account_is_linked_and_reads_no_management_data()
    {
        var f = await StartAsync();
        int instructorId;
        await using (var db = database.CreateContext())
        {
            var instructor = new Instructor { Name = "Sample instructor", Rank = Rank.AssistantProfessor };   // Sample data
            db.Instructors.Add(instructor);
            await db.SaveChangesAsync();
            instructorId = instructor.Id;
        }
        var admin = await SignInAsync(f, "admin", AdminPassword);

        using var missingLink = await admin.PostAsJsonAsync("/api/accounts", new { userName = "inst1", password = "Inst-Pass-1", role = "Instructor" });
        Assert.Equal(HttpStatusCode.BadRequest, missingLink.StatusCode);
        using var created = await admin.PostAsJsonAsync("/api/accounts", new { userName = "inst1", password = "Inst-Pass-1", role = "Instructor", instructorId });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var secondLink = await admin.PostAsJsonAsync("/api/accounts", new { userName = "inst2", password = "Inst-Pass-1", role = "Instructor", instructorId });
        Assert.Equal(HttpStatusCode.Conflict, secondLink.StatusCode);

        var instructor1 = await SignInAsync(f, "inst1", "Inst-Pass-1");
        var me = await instructor1.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("Instructor", me.GetProperty("role").GetString());
        Assert.Equal(instructorId, me.GetProperty("instructorId").GetInt32());
        using var terms = await instructor1.GetAsync("/api/terms");
        Assert.Equal(HttpStatusCode.OK, terms.StatusCode);          // needed for the published timetable (D-51)
        using var instructors = await instructor1.GetAsync("/api/instructors");
        Assert.Equal(HttpStatusCode.Forbidden, instructors.StatusCode);
    }

    [DbFact]
    public async Task Admin_manages_accounts_and_passwords_are_never_returned_or_logged()
    {
        var f = await StartAsync();
        var admin = await SignInAsync(f, "admin", AdminPassword);
        const string password = "Student-Pass-1";
        const string newPassword = "Student-Pass-2";

        using var weak = await admin.PostAsJsonAsync("/api/accounts", new { userName = "s1", password = "short", role = "Student" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.True((await weak.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("Password", out _));
        using var badRole = await admin.PostAsJsonAsync("/api/accounts", new { userName = "s1", password, role = "Registrar" });
        Assert.Equal(HttpStatusCode.BadRequest, badRole.StatusCode);

        using var created = await admin.PostAsJsonAsync("/api/accounts", new { userName = "s1", password, role = "Student" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdText = await created.Content.ReadAsStringAsync();
        var id = JsonDocument.Parse(createdText).RootElement.GetProperty("id").GetString()!;
        using var duplicate = await admin.PostAsJsonAsync("/api/accounts", new { userName = "S1", password, role = "Student" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var listText = await admin.GetStringAsync("/api/accounts");
        var list = JsonDocument.Parse(listText).RootElement;
        Assert.Equal(new[] { "admin", "s1" }, list.EnumerateArray().Select(a => a.GetProperty("userName").GetString()!).ToArray());
        Assert.All(list.EnumerateArray(), a => Assert.True(a.GetProperty("isActive").GetBoolean()));

        // Reset: the old password stops working, the new one works, and an open session of the account ends.
        var student = await SignInAsync(f, "s1", password);
        using var reset = await admin.PostAsJsonAsync($"/api/accounts/{id}/reset-password", new { newPassword });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        using var oldSession = await student.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);
        using var oldLogin = await f.CreateClient().PostAsJsonAsync("/api/auth/login", new { userName = "s1", password });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
        var student2 = await SignInAsync(f, "s1", newPassword);

        // Deactivate: the session ends and sign-in fails; activate lets it sign in again.
        using var deactivate = await admin.PostAsync($"/api/accounts/{id}/deactivate", null);
        Assert.Equal(HttpStatusCode.NoContent, deactivate.StatusCode);
        using var deactivatedSession = await student2.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, deactivatedSession.StatusCode);
        using var deactivatedLogin = await f.CreateClient().PostAsJsonAsync("/api/auth/login", new { userName = "s1", password = newPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, deactivatedLogin.StatusCode);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>($"/api/accounts/{id}")).GetProperty("isActive").GetBoolean());
        using var activate = await admin.PostAsync($"/api/accounts/{id}/activate", null);
        Assert.Equal(HttpStatusCode.NoContent, activate.StatusCode);
        await SignInAsync(f, "s1", newPassword);

        // The system keeps one administrator: you can't deactivate yourself (the last admin).
        var adminId = list.EnumerateArray().Single(a => a.GetProperty("userName").GetString() == "admin").GetProperty("id").GetString();
        using var self = await admin.PostAsync($"/api/accounts/{adminId}/deactivate", null);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);

        // NFR-018: no response carries a password or its hash, the database holds only a salted hash, no log line has a password.
        foreach (var text in new[] { createdText, listText })
        {
            Assert.DoesNotContain(password, text, StringComparison.Ordinal);
            Assert.DoesNotContain("passwordHash", text, StringComparison.OrdinalIgnoreCase);
        }
        await using (var db = database.CreateContext())
        {
            var hash = db.Users.Single(u => u.UserName == "s1").PasswordHash!;
            Assert.DoesNotContain(newPassword, hash, StringComparison.Ordinal);
            Assert.StartsWith("AQAAAA", hash, StringComparison.Ordinal);   // Identity V3 format: PBKDF2 with a random salt
        }
        Assert.NotEmpty(logs.Messages);
        foreach (var secret in new[] { AdminPassword, password, newPassword, "Dean-Pass-1" })
            Assert.DoesNotContain(logs.Messages, m => m.Contains(secret, StringComparison.Ordinal));
    }

    /// <summary>
    /// D-74: every role changes its own password with the current one. This session goes on (also its antiforgery
    /// token), the other sessions end, the old password stops working and no log line holds a password.
    /// </summary>
    [DbFact]
    public async Task Users_change_their_own_password_and_only_their_other_sessions_end()
    {
        var f = await StartAsync();
        var admin = await SignInAsync(f, "admin", AdminPassword);
        int instructorId;
        await using (var db = database.CreateContext())
        {
            var instructor = new Instructor { Name = "Sample instructor", Rank = Rank.AssistantProfessor };   // Sample data
            db.Instructors.Add(instructor);
            await db.SaveChangesAsync();
            instructorId = instructor.Id;
        }
        const string newPassword = "Changed-Pass-2";   // test value only
        foreach (var role in new[] { "Admin", "Dean", "Instructor", "Student" })
        {
            var (userName, old) = ("own" + role, "Start-Pass-1");
            using var created = await admin.PostAsJsonAsync("/api/accounts", new { userName, password = old, role, instructorId = role == "Instructor" ? instructorId : (int?)null });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var here = await SignInAsync(f, userName, old);
            var elsewhere = await SignInAsync(f, userName, old);

            using var changed = await here.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = old, newPassword });
            Assert.True(changed.StatusCode == HttpStatusCode.NoContent, $"{role}: {await changed.Content.ReadAsStringAsync()}");

            Assert.Equal(userName, (await here.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("userName").GetString());
            using var other = await elsewhere.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
            using var oldLogin = await f.CreateClient().PostAsJsonAsync("/api/auth/login", new { userName, password = old });
            Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
            await SignInAsync(f, userName, newPassword);
            using var logout = await here.PostAsync("/api/auth/logout", null);   // a write: the token from sign-in still works
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }
        Assert.Equal("admin", (await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("userName").GetString());   // another account is untouched
        foreach (var secret in new[] { "Start-Pass-1", newPassword })
            Assert.DoesNotContain(logs.Messages, m => m.Contains(secret, StringComparison.Ordinal));
    }

    /// <summary>D-74, D-53: a wrong current password or a refused new one names its field and changes nothing.</summary>
    [DbFact]
    public async Task A_refused_password_change_names_the_field_and_keeps_the_old_password()
    {
        var f = await StartAsync();
        var admin = await SignInAsync(f, "admin", AdminPassword);
        var elsewhere = await SignInAsync(f, "admin", AdminPassword);

        foreach (var (current, next, field) in new[]
        {
            ("Wrong-Pass-1", "Changed-Pass-2", "CurrentPassword"),
            (AdminPassword, "short", "NewPassword"),
            (AdminPassword, "", "NewPassword"),
            ("", "Changed-Pass-2", "CurrentPassword"),
        })
        {
            using var refused = await admin.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = current, newPassword = next });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var errors = (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
            Assert.Equal(field, Assert.Single(errors.EnumerateObject()).Name);
        }

        using var session = await elsewhere.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);   // nothing changed, so no session ended
        await SignInAsync(f, "admin", AdminPassword);
    }

    /// <summary>
    /// Every endpoint names a policy (FR-001): each POST/PUT/DELETE is Admin-only, except login (anonymous), logout
    /// (any signed-in user), the Dean's return and approve (D-51), a question to the assistant (D-70) and the instructor's own form (FR-048).
    /// Guards against a new endpoint that forgets its attribute. Instructor and Student reach exactly the listed reads: what a published timetable needs (D-51).
    /// </summary>
    [Fact]
    public void Every_write_endpoint_is_admin_only_and_the_open_reads_are_a_fixed_list()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling",
            TestDatabase.ConnectionString ?? "Host=localhost;Database=unused_test");
        using var f = new WebApplicationFactory<Program>();
        var endpoints = f.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is not null).ToList();
        Assert.NotEmpty(endpoints);
        var open = new List<string>();

        foreach (var e in endpoints)
        {
            var action = e.Metadata.GetMetadata<ControllerActionDescriptor>()!;
            var name = $"{action.ControllerName}.{action.ActionName}";
            var methods = e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? [];
            var policies = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToList();
            if (action.ControllerName == "Auth")
            {
                Assert.True(e.Metadata.GetMetadata<IAllowAnonymous>() is not null || policies.Count > 0, name);
                continue;
            }
            Assert.True(policies.Count > 0, $"{name} names no policy.");
            if (policies.All(p => p == Auth.Policies.AllRoles)) open.Add(name);
            if (name is "VersionWorkflow.Return" or "VersionWorkflow.Approve")
                Assert.Contains(Auth.Policies.Dean, policies);
            else if (name == "Assistant.Ask")   // a question is a POST, but it changes nothing (FR-045, D-70)
                Assert.Equal([Auth.Policies.AdminOrDean], policies);
            else if (action.ControllerName == "MyPreferenceForms")   // the instructor's own form (FR-048, D-83)
                Assert.Equal([Auth.Policies.Instructor], policies);
            else if (methods.Any(m => m is "POST" or "PUT" or "DELETE" or "PATCH"))
                Assert.True(policies.Contains(Auth.Policies.Admin), $"{name} writes but is not Admin-only.");
        }
        Assert.Equal(
            ["CourseGroups.GetAll", "Halls.GetAll", "InstructorNames.GetAll", "TermViews.ExportPublishedExcel", "TermViews.ExportPublishedPdf", "TermViews.GetPublishedGroups", "Terms.GetAll", "TimeGrid.Get", "Versions.Get", "Versions.GetAll", "Versions.GetAssignments"],
            open.Order(StringComparer.Ordinal));
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(this);
        public void Dispose() { }

        private sealed class Logger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Messages.Enqueue(formatter(state, exception) + exception);
        }
    }
}
