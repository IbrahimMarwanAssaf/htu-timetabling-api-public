using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Timetabling.Api.Runs;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Tests.Rights;

/// <summary>
/// Every endpoint gives each role exactly the rights of <see cref="RightsTable"/> (FR-001…FR-003, NFR-008). The endpoints
/// come from the running application, so none can be forgotten. The database tests sign in through the real login, cookie
/// and antiforgery flow, on sample data; each starts from an empty database and the class empties it again at the end.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class EndpointRightsTests(TestDatabase database) : IAsyncLifetime
{
    private const string NotSignedIn = "not signed in";
    private const string SecondAdmin = "second-admin";
    private const string Comment = "{\"comment\":\"Sample comment\"}";
    private static readonly string[] Roles = [AppRoles.Student, AppRoles.Instructor, AppRoles.Dean, AppRoles.Admin];
    private static readonly string TestPassword = $"Aa1!{Guid.NewGuid():N}";   // made up for each run

    private readonly Dictionary<VersionStatus, Guid> versions = [];
    private Dictionary<string, string> sampleIds = [];
    private WebApplicationFactory<Program>? factory;
    private Guid importedId;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    // ---------- 1. The table and the application agree ----------

    [Fact]
    public void Every_endpoint_of_the_application_has_one_row_in_the_rights_table()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString ?? "Host=localhost;Database=unused_test");
        using var f = new WebApplicationFactory<Program>();
        // An endpoint without a method answers every method; it is listed as ANY, so it needs a row too.
        var found = f.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                .Select(m => $"{m} {(e as RouteEndpoint)?.RoutePattern.RawText?.TrimStart('/') ?? e.DisplayName}"))
            .Distinct().Order(StringComparer.Ordinal).ToList();
        var listed = RightsTable.All.Select(r => r.ToString()).ToList();

        Assert.True(found.Count > 60, $"Only {found.Count} endpoints found.");
        Assert.Empty(listed.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.True(!found.Except(listed).Any(), "Add these endpoints to RightsTable, with the spec ID that gives the right: " + string.Join(", ", found.Except(listed)));
        Assert.True(!listed.Except(found).Any(), "These rows have no endpoint any more: " + string.Join(", ", listed.Except(found)));
        Assert.All(RightsTable.All.Where(r => r.Open is not null), r => Assert.True(RightsTable.Questions.ContainsKey(r.Open!), r.ToString()));
    }

    // ---------- 2. Each role, on every endpoint ----------

    /// <summary>Not signed in = 401, wrong role = 403. An allowed call passes the gate; with unknown IDs and an empty body it changes nothing.</summary>
    [DbFact]
    public async Task Each_role_reaches_exactly_the_endpoints_of_the_table()
    {
        await StartAsync();
        var wrong = new List<string>();
        foreach (var role in Roles.Prepend(NotSignedIn))
        {
            var client = role == NotSignedIn ? factory!.CreateClient() : await SignInAsync(role);
            foreach (var right in RightsTable.All.OrderBy(r => r.Route == "api/auth/logout"))   // last: it ends the session
            {
                using var response = await SendAsync(client, right, UnknownIds);
                var refused = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
                var ok = Allows(right, role)
                    ? !refused && (int)response.StatusCode < 500
                    : response.StatusCode == (role == NotSignedIn ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden);
                if (!ok) wrong.Add($"{role}: {right} gave {(int)response.StatusCode}; the table says {right.Who} ({right.Spec})");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    /// <summary>FR-001, NFR-008: a signed-in user's change without the token, with a made-up one or with another user's is refused.</summary>
    [DbFact]
    public async Task Every_changing_request_needs_the_users_own_antiforgery_token()
    {
        await StartAsync();
        var clients = new Dictionary<string, HttpClient>();
        foreach (var role in Roles) clients[role] = await SignInAsync(role);
        var tokens = clients.ToDictionary(c => c.Key, c => c.Value.DefaultRequestHeaders.GetValues("X-XSRF-TOKEN").Single());

        var changing = RightsTable.All.Where(r => r.Method != "GET" && r.Route != "api/auth/login").ToList();   // login: there is no session yet
        Assert.True(changing.Count > 30);
        foreach (var right in changing)
        foreach (var role in Roles.Where(role => Allows(right, role)))
        foreach (var token in new[] { null, "made-up", tokens[role == AppRoles.Admin ? AppRoles.Dean : AppRoles.Admin] })
        {
            clients[role].DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
            if (token is not null) clients[role].DefaultRequestHeaders.Add("X-XSRF-TOKEN", token);
            using var response = await SendAsync(clients[role], right, UnknownIds);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest && text.Contains("Antiforgery token missing or invalid."), $"{role} {right}: {response.StatusCode} {text}");
        }
        foreach (var role in Roles)   // still signed in: the logout was refused too
            Assert.Equal(HttpStatusCode.OK, (await clients[role].GetAsync("/api/auth/me")).StatusCode);
    }

    /// <summary>FR-001: deactivating an account ends its open session on every endpoint and stops a new login.</summary>
    [DbFact]
    public async Task A_deactivated_account_loses_access_everywhere()
    {
        await StartAsync();
        var boss = await SignInAsync(SecondAdmin);
        var accounts = await boss.GetFromJsonAsync<JsonElement>("/api/accounts");
        foreach (var role in Roles)
        {
            var client = await SignInAsync(role);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
            var id = accounts.EnumerateArray().Single(a => a.GetProperty("userName").GetString() == role).GetProperty("id").GetString();
            Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsync($"/api/accounts/{id}/deactivate", null)).StatusCode);

            foreach (var right in RightsTable.All.Where(r => r.Who != Who.Anyone))
            {
                using var response = await SendAsync(client, right, SampleIds);
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{role} {right}: {response.StatusCode}");
            }
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory!.CreateClient(), role)).StatusCode);

            // Activating it again allows a new login.
            Assert.Equal(HttpStatusCode.NoContent, (await boss.PostAsync($"/api/accounts/{id}/activate", null)).StatusCode);
            await SignInAsync(role);
        }
    }

    // ---------- 3. Hidden versions ----------

    /// <summary>
    /// D-51, D-57, D-60: on every route with a version ID, a version the role may not see answers exactly like one that
    /// does not exist, so guessing IDs tells nothing, and nothing changes.
    /// </summary>
    [DbFact]
    public async Task A_hidden_version_answers_like_one_that_does_not_exist_on_every_route()
    {
        await StartAsync();
        var routes = RightsTable.All.Where(r => IsVersionRoute(r)).ToList();
        Assert.True(routes.Count >= 15);
        foreach (var role in new[] { AppRoles.Dean, AppRoles.Instructor, AppRoles.Student })
        {
            var client = await SignInAsync(role);
            foreach (var right in routes)
            foreach (var id in versions.Where(v => !VisibleTo(role).Contains(v.Key)).Select(v => v.Value).Append(importedId))
            {
                using var hidden = await SendAsync(client, right, p => p is "id" or "versionId" ? id.ToString() : SampleIds(p), Comment);
                using var unknown = await SendAsync(client, right, p => p is "id" or "versionId" ? Guid.NewGuid().ToString() : SampleIds(p), Comment);
                Assert.True(hidden.StatusCode == (Allows(right, role) ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden), $"{role} {right}: {hidden.StatusCode}");
                Assert.Equal(unknown.StatusCode, hidden.StatusCode);
                Assert.Equal(await BodyWithoutTraceAsync(unknown), await BodyWithoutTraceAsync(hidden));
            }
        }
        await using var db = database.CreateContext();
        foreach (var (status, id) in versions) Assert.Equal(status, (await db.TimetableVersions.SingleAsync(v => v.Id == id)).Status);
    }

    /// <summary>
    /// D-51, D-60: no answer the Dean, an instructor or a student can read names a version hidden from them, even where
    /// another version points to it (copied from, re-optimised from). The Excel and PDF files are searched too.
    /// </summary>
    [DbFact]
    public async Task No_answer_names_a_hidden_version()
    {
        await StartAsync();
        foreach (var role in new[] { AppRoles.Dean, AppRoles.Instructor, AppRoles.Student })
        {
            var client = await SignInAsync(role);
            var hiddenNames = versions.Keys.Except(VisibleTo(role)).Select(VersionName).Append(ImportedName).ToList();
            foreach (var right in RightsTable.All.Where(r => r.Method == "GET" && Allows(r, role)))
            foreach (var status in IsVersionRoute(right) ? VisibleTo(role) : [VersionStatus.Published])
            {
                using var response = await SendAsync(client, right, p => p == "id" ? versions[status].ToString() : SampleIds(p));
                // Only the Published sample version comes from a re-optimisation.
                var expected = right.Route.EndsWith("/changes", StringComparison.Ordinal) && status != VersionStatus.Published ? HttpStatusCode.NotFound : HttpStatusCode.OK;
                Assert.True(response.StatusCode == expected, $"{role} {right}: {response.StatusCode}");
                var text = await SearchableTextAsync(response);
                foreach (var name in hiddenNames) Assert.False(text.Contains(name, StringComparison.Ordinal), $"{role} {right} names '{name}'.");
            }
        }
    }

    // ---------- 4. What the answers contain ----------

    /// <summary>Every field an instructor or student may receive. A new field in one of their answers needs an entry here first (D-57, FR-049).</summary>
    private static readonly HashSet<string> FieldsForViewers =
    [
        .. "id name kind academicYearStart".Split(' '),                                                                     // terms, instructor names
        .. "slots index start end isOverflow dayPatterns code days forFallSpring forSummer sessionDay".Split(' '),          // time grid
        .. "capacity hasComputers equipment isActive aliases building".Split(' '),                                          // halls (building: D-83)
        .. "label title pearson sectionLimit needsComputers isOnline meetingSlots isTimetabled codes fixedHalls isPlaceholder isBootcamp".Split(' '),
        .. "termId status origin createdAt assignments runId runSeconds firstFeasibleSeconds copiedFromVersionId".Split(' '),  // version; run figures are null (A6, RPT-009, D-57)
        .. "sectionId courseGroupId sectionNumber dayPatternId startSlot length hallId instructorId lockTime lockHall lockInstructor sessionSlot".Split(' '),
        .. "program yearLevel plan courses".Split(' '),                                                                     // published groups (D-62)
        .. "userName role headerName token".Split(' '),                                                                     // their own account
    ];

    /// <summary>Fields an instructor receives on top, only in the form endpoints: their own answers and the deadline (FR-048, D-83).</summary>
    private static readonly HashSet<string> FieldsOfOwnForm =
        [.. "termId termName deadline isOpen submittedAt carriedFromTerm courses courseGroupId label title ticked removedByAdmin preferredSlots okWithSaturday priority unavailableTimes day slot status".Split(' ')];

    private static bool IsFormRoute(Right right) => right.Route.StartsWith("api/my/", StringComparison.Ordinal) || right.Route.EndsWith("/preference-form", StringComparison.Ordinal);

    /// <summary>D-57, FR-049, NFR-015: no scores, run times, loads, ranks, preferences or other people's accounts.</summary>
    [DbFact]
    public async Task Instructors_and_students_receive_only_the_listed_fields()
    {
        await StartAsync();
        foreach (var role in new[] { AppRoles.Instructor, AppRoles.Student })
        {
            var client = await SignInAsync(role);
            foreach (var right in RightsTable.All.Where(r => r.Method == "GET" && r.Route.StartsWith("api/", StringComparison.Ordinal)))
            {
                using var response = await SendAsync(client, right, SampleIds);
                Assert.Equal(Allows(right, role) ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
                if (response.IsSuccessStatusCode && right.Route.Contains("/export.", StringComparison.Ordinal))
                {
                    // The reduced download (D-57, D-77, D-83): a file, so its words are checked instead of field names.
                    var bytes = await response.Content.ReadAsByteArrayAsync();
                    var file = right.Route.EndsWith(".pdf", StringComparison.Ordinal) ? Export.PdfText.Read(bytes) : Export.WorkbookText.Read(bytes);
                    Assert.Contains("Sample instructor", file);
                    foreach (var word in new[] { VersionName(VersionStatus.Published), "Assistant", "Rank", "Lock", "Penalty", "Origin", "Evaluation" })
                        Assert.False(file.Contains(word, StringComparison.OrdinalIgnoreCase), $"{role} {right} shows '{word}'.");
                    continue;
                }
                var fields = Fields(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement).ToList();
                Assert.NotEmpty(fields);   // the sample data fills every list, so every field is checked
                var extra = fields.Select(p => p.Name).Except(Allows(right, role) ? IsFormRoute(right) ? FieldsOfOwnForm : FieldsForViewers : ["type", "title", "status", "traceId"]).ToList();
                Assert.True(extra.Count == 0, $"{role} {right}: {string.Join(", ", extra)}");
                Assert.All(fields.Where(p => p.Name is "runSeconds" or "firstFeasibleSeconds"), p => Assert.Equal(JsonValueKind.Null, p.Value.ValueKind));
                Assert.All(fields.Where(p => p.Name == "userName"), p => Assert.Equal(role, p.Value.GetString()));
            }
        }
        // The administrator and the Dean keep the run time, A6 (D-57, D-60).
        foreach (var role in new[] { AppRoles.Admin, AppRoles.Dean })
        {
            var version = await (await SignInAsync(role)).GetFromJsonAsync<JsonElement>($"/api/versions/{versions[VersionStatus.Published]}");
            Assert.Equal(123.5, version.GetProperty("runSeconds").GetDouble());
            Assert.Equal(45.25, version.GetProperty("firstFeasibleSeconds").GetDouble());   // RPT-009
        }
    }

    /// <summary>NFR-011, NFR-016: when the database fails, and when a request is unreadable, the answer says nothing about the inside of the server.</summary>
    [DbTheory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Error_answers_show_no_stack_trace_SQL_or_connection_string(string environment)
    {
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        await using var signedIn = new TestApiFactory();   // signs in without the database, which is broken below
        factory = signedIn.WithWebHostBuilder(b => b.UseEnvironment(environment));
        var endpoints = RightsTable.All.Where(r => environment == "Development" || !r.Route.StartsWith("openapi", StringComparison.Ordinal)).ToList();
        var admin = factory.CreateClient();
        var dean = factory.CreateClient();
        dean.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, AppRoles.Dean);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/terms")).StatusCode);

        foreach (var right in endpoints.Where(r => r.Method != "GET"))
        {
            using var response = await SendAsync(right.Who == Who.Dean ? dean : admin, right, UnknownIds, "{ \"rank\": ");
            await AssertNothingInternalAsync(right, response);
        }

        await using (var db = database.CreateContext()) await db.Database.ExecuteSqlRawAsync("DROP SCHEMA public CASCADE");
        var failed = 0;
        foreach (var right in endpoints)
        {
            var body = right.Route == "api/auth/login" ? "{\"userName\":\"x\",\"password\":\"x\"}" : Comment;
            using var response = await SendAsync(right.Who == Who.Dean ? dean : admin, right, UnknownIds, body);
            await AssertNothingInternalAsync(right, response);
            if (response.StatusCode == HttpStatusCode.InternalServerError) failed++;
        }
        Assert.True(failed > 40, $"Only {failed} endpoints met the broken database.");
    }

    private static async Task AssertNothingInternalAsync(Right right, HttpResponseMessage response)
    {
        if ((int)response.StatusCode < 400) return;
        var text = await response.Content.ReadAsStringAsync();
        foreach (var word in new[] { "   at ", ".cs:line", "Exception", "Npgsql", "Microsoft.", "System.", "Timetabling.", "42P01", "relation ", "SELECT ", "INSERT ", "Host=", "Username=", "Password=" })
            Assert.False(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"{right}: {response.StatusCode} shows '{word}': {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>NFR-011, NFR-016: a run's error text is stored and shown on the screen, so a database error must not be copied into it.</summary>
    [Fact]
    public void A_failed_run_shows_no_database_error()
    {
        var database = new Npgsql.NpgsqlException("Failed to connect to db.example:5432");
        foreach (var e in new Exception[] { database, new InvalidOperationException("Transient failure", database), new DbUpdateException("Saving failed", database) })
            Assert.Equal("The database refused or lost the connection during the run. The server log has the details.", RunWorker.PublicMessage(e));
        Assert.Equal("The starting version was deleted.", RunWorker.PublicMessage(new InvalidOperationException("The starting version was deleted.")));
    }

    // ---------- Requests ----------

    private static bool Allows(Right right, string role) =>
        right.Who == Who.Anyone || (role != NotSignedIn && right.Who.HasFlag(Enum.Parse<Who>(role)));

    /// <summary>D-51: the Dean sees everything but Drafts; instructors and students only the Published version.</summary>
    private static VersionStatus[] VisibleTo(string role) => role == AppRoles.Dean
        ? [VersionStatus.UnderReview, VersionStatus.Approved, VersionStatus.Published, VersionStatus.Superseded]
        : [VersionStatus.Published];

    private static bool IsVersionRoute(Right right) => right.Route.StartsWith("api/versions/{", StringComparison.Ordinal);

    /// <summary>
    /// Calls the endpoint with <paramref name="value"/> for each route parameter. A parameter called "id" is asked for as
    /// "id" in version routes and as e.g. "halls id" elsewhere.
    /// </summary>
    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Right right, Func<string, string> value, string body = "{}")
    {
        var resource = right.Route.Split('/')[1];
        var url = "/" + Regex.Replace(right.Route, @"\{(\w+)(:\w+)?\}", m =>
            Uri.EscapeDataString(value(m.Groups[1].Value == "id" && resource != "versions" ? $"{resource} id" : m.Groups[1].Value)));
        if (right.Method == "GET" && resource == "instructors") url += $"?termId={value("termId")}";   // some of these require it
        var request = new HttpRequestMessage(new HttpMethod(right.Method), url);
        if (right.Method is not ("GET" or "DELETE")) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        // The upload takes a form; JSON would be refused by its type (415), before the rights and the token are looked at.
        if (right.Route == "api/imports/preview") request.Content = new MultipartFormDataContent { { new StringContent("Timetable"), "kind" } };
        return client.SendAsync(request);
    }

    private static string UnknownIds(string parameter) => parameter switch
    {
        "id" or "versionId" or "runs id" or "previewId" => Guid.NewGuid().ToString(),
        "accounts id" or "alias" => "unknown",
        "documentName" => "v1",
        _ => "999999",
    };

    private string SampleIds(string parameter) => sampleIds.GetValueOrDefault(parameter) ?? UnknownIds(parameter);

    private static async Task<string> BodyWithoutTraceAsync(HttpResponseMessage response) =>
        Regex.Replace(await response.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\"", "");

    private static IEnumerable<JsonProperty> Fields(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Fields(p.Value).Prepend(p)),
        JsonValueKind.Array => e.EnumerateArray().SelectMany(Fields),
        _ => [],
    };

    /// <summary>The body as text; an Excel file is unpacked and a PDF is read first.</summary>
    private static async Task<string> SearchableTextAsync(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync();
        if (bytes is [(byte)'%', (byte)'P', (byte)'D', (byte)'F', ..]) return Export.PdfText.Read(bytes);
        if (bytes is not [(byte)'P', (byte)'K', ..]) return Encoding.UTF8.GetString(bytes);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var text = new StringBuilder();
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(await reader.ReadToEndAsync());
        }
        return text.ToString();
    }

    // ---------- Accounts and sample data ----------

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName) =>
        client.PostAsJsonAsync("/api/auth/login", new { userName, password = TestPassword });

    /// <summary>A client with its own cookies, signed in as the account named after the role; it sends its antiforgery token.</summary>
    private async Task<HttpClient> SignInAsync(string userName)
    {
        var client = factory!.CreateClient();
        using var login = await LoginAsync(client, userName);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("token").GetString());
        return client;
    }

    private const string ImportedName = "Sample imported draft";
    private static string VersionName(VersionStatus status) => $"Sample version {status}";

    /// <summary>
    /// One account per role and a second administrator; a term with one course, and one version per status. The Draft is
    /// the source of the other versions and the base of the run that made the Published one, so hidden data is always near.
    /// </summary>
    private async Task StartAsync()
    {
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new WebApplicationFactory<Program>();

        await using var db = database.CreateContext();
        var term = new Term { Name = "Sample term", Kind = TermKind.Fall, AcademicYearStart = 2026, PreferenceDeadline = DateTimeOffset.UtcNow.AddDays(7) };
        var course = new CourseGroup { Label = "Sample", Title = "Sample course", SectionLimit = 24 };
        var instructor = new Instructor { Name = "Sample instructor", Rank = Rank.AssistantProfessor };
        db.AddRange(term, course, instructor,
            new ClashGroup { Name = "2026-CS-Y1", Program = StudyProgram.CS, Plan = PlanVersion.Plan2026, YearLevel = 1, Courses = [course] });
        await db.SaveChangesAsync();
        db.Add(new Eligibility { InstructorId = instructor.Id, CourseGroupId = course.Id, Source = EligibilitySource.Ticked, TermId = term.Id });
        db.Add(new InstructorPreference { InstructorId = instructor.Id, TermId = term.Id, PreferredSlots = [1, 2] });
        var section = new Section { Number = 1 };
        db.Add(new Offering { TermId = term.Id, CourseGroupId = course.Id, Sections = [section] });
        await db.SaveChangesAsync();
        var hallId = await db.Halls.Where(h => !h.HasComputers && h.Capacity >= 24).OrderBy(h => h.Id).Select(h => h.Id).FirstAsync();
        var templateId = await db.ConstraintTemplates.OrderBy(t => t.Id).Select(t => t.Id).FirstAsync();

        TimetableVersion Version(string name, VersionStatus status, VersionOrigin origin, Guid? source) => new()
        {
            Id = Guid.NewGuid(), TermId = term.Id, Name = name, Status = status, Origin = origin, CreatedAt = DateTimeOffset.UtcNow, CopiedFromVersionId = source,
            Assignments = [new() { SectionId = section.Id, DayPatternId = 1, StartSlot = 1, HallId = hallId, InstructorId = instructor.Id }],
        };
        var imported = Version(ImportedName, VersionStatus.Draft, VersionOrigin.Import, null);
        var draft = Version(VersionName(VersionStatus.Draft), VersionStatus.Draft, VersionOrigin.Manual, imported.Id);
        db.AddRange(imported, draft);
        await db.SaveChangesAsync();
        (importedId, versions[VersionStatus.Draft]) = (imported.Id, draft.Id);
        var run = new Run
        {
            Id = Guid.NewGuid(), TermId = term.Id, Engine = RunEngine.CpSat, BaseVersionId = draft.Id, ChangeWeight = 500, TimeLimitSeconds = 600, Workers = 1, Seed = 1,
            Status = RunStatus.Completed, CreatedAt = DateTimeOffset.UtcNow, WallSeconds = 123.5, FirstFeasibleSeconds = 45.25,
        };
        foreach (var status in VisibleTo(AppRoles.Dean))
        {
            var v = Version(VersionName(status), status, VersionOrigin.Manual, draft.Id);
            if (status == VersionStatus.Published) v.Run = run;
            versions[status] = v.Id;
            db.Add(v);
            await db.SaveChangesAsync();
            db.Add(new VersionStatusChange { VersionId = v.Id, From = VersionStatus.Draft, To = VersionStatus.UnderReview, ChangedBy = AppRoles.Admin, ChangedAt = DateTimeOffset.UtcNow });
        }
        await db.SaveChangesAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var student = "";
        foreach (var name in Roles.Append(SecondAdmin))
        {
            var user = new AppUser { UserName = name, CreatedAt = DateTimeOffset.UtcNow, InstructorId = name == AppRoles.Instructor ? instructor.Id : null };
            Assert.True((await users.CreateAsync(user, TestPassword)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, name == SecondAdmin ? AppRoles.Admin : name)).Succeeded);
            if (name == AppRoles.Student) student = user.Id;
        }

        var published = versions[VersionStatus.Published].ToString();
        sampleIds = new()
        {
            ["id"] = published, ["versionId"] = published, ["runs id"] = run.Id.ToString(), ["accounts id"] = student,
            ["sectionId"] = $"{section.Id}", ["sections id"] = $"{section.Id}", ["termId"] = $"{term.Id}", ["terms id"] = $"{term.Id}",
            ["courseGroupId"] = $"{course.Id}", ["course-groups id"] = $"{course.Id}", ["instructors id"] = $"{instructor.Id}",
            ["halls id"] = $"{hallId}", ["templates id"] = $"{templateId}",
        };
    }
}
