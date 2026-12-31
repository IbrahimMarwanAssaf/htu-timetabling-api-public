using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Timetabling.Api.Auth;
using Timetabling.Api.Controllers;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Identity;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Api.Assistant;

/// <summary>
/// Answers one question about one version (FR-045, NFR-009, D-70): facts from the shared evaluator → names out → last
/// check → provider → names back in. It only reads the database and keeps nothing: the earlier messages of a
/// conversation come with the question (D-72). Questions, facts and answers are never logged (NFR-015).
/// </summary>
public sealed class AssistantService(
    TimetablingDbContext db, IOptions<AssistantOptions> options, IServiceProvider services, ILogger<AssistantService> logger)
{
    public sealed record Answer(string Text, bool IsTestModel, IReadOnlyList<string> Facts);

    /// <summary>The provider of the settings; null when the assistant is off or its settings are incomplete.</summary>
    public IAssistantProvider? Provider() => options.Value switch
    {
        { Kind: AssistantProviderKind.Test } => services.GetRequiredService<TestAssistantProvider>(),
        { Kind: AssistantProviderKind.OpenAiCompatible, Endpoint: not null } o when !string.IsNullOrWhiteSpace(o.ApiKey) && !string.IsNullOrWhiteSpace(o.Model)
            => services.GetRequiredService<OpenAiCompatibleProvider>(),
        _ => null,
    };

    /// <summary>
    /// Names written in another alphabet can't be compared with the names in the database, so they could leave the
    /// server. A question with such letters is refused (NFR-015).
    /// </summary>
    public static bool HasOtherLetters(string question) =>
        InstructorNames.Clean(question).EnumerateRunes().Any(r => Rune.IsLetter(r) && !r.IsAscii);

    /// <returns>Null when the version doesn't exist or the role may not see it (D-51).</returns>
    /// <exception cref="AssistantException">No answer: switched off, limit reached, service failed or a name was found.</exception>
    public async Task<Answer?> AskAsync(Guid versionId, string question, IReadOnlyList<AssistantExchange> history, ClaimsPrincipal user, CancellationToken ct)
    {
        var version = await db.TimetableVersions.AsNoTracking().VisibleTo(user).Where(v => v.Id == versionId)
            .Join(db.Terms, v => v.TermId, t => t.Id, (v, t) => new { v.TermId, v.Status, v.Origin, t.Kind, t.AcademicYearStart, RunSeconds = v.Run == null ? null : v.Run.WallSeconds })
            .SingleOrDefaultAsync(ct);
        if (version is null) return null;
        var provider = Provider() ?? throw AssistantException.Unavailable("The assistant is switched off or not set up.");

        // What the timetable lines need besides the snapshot: clock times, and halls also when they are deactivated (D-73).
        var grid = new AssistantGrid(
            (await db.TimeSlots.AsNoTracking().OrderBy(s => s.Index).Select(s => new { s.Start, s.End }).ToListAsync(ct)).Select(s => (s.Start, s.End)).ToList(),
            (await db.Halls.AsNoTracking().Select(h => new { h.Id, h.Code, Aliases = h.Aliases.Select(a => a.Alias).ToList() }).ToListAsync(ct)).ToDictionary(h => h.Id, h => new HallNames(h.Code, h.Aliases)),
            (await db.CourseGroups.AsNoTracking().Select(c => new { c.Id, c.Label, c.Title }).ToListAsync(ct)).ToDictionary(c => c.Id, c => (c.Label, c.Title)))
        { OverflowSlot = await db.TimeSlots.Where(s => s.IsOverflow).Select(s => (int?)s.Index).SingleOrDefaultAsync(ct) };

        // The same evaluation as GET /api/versions/{id}/evaluation and /acceptance, with the default template (D-26).
        var builder = new ProblemInstanceBuilder(db);
        var instance = await builder.BuildForVersionAsync(version.TermId, null, versionId, ct);
        var timetable = await builder.LoadVersionAsync(versionId, ct);
        var result = Evaluator.Default().Evaluate(instance, timetable);
        var measured = new AssistantVersion(version.Kind, version.AcademicYearStart, version.Status, version.Origin, instance, new EvaluationContext(instance, timetable), result,
            VersionsController.ToAcceptanceDto(instance, AcceptanceMeasures.From(instance, timetable, result), version.RunSeconds), grid);

        var instructors = await db.Instructors.AsNoTracking().OrderBy(i => i.Id)
            .Select(i => new KnownInstructor(i.Id, i.Name, i.Aliases.Select(a => a.Alias).ToList())).ToListAsync(ct);
        // The role names are ordinary words; an account called "admin" tells nothing.
        var accounts = (await db.Users.AsNoTracking().Select(u => u.UserName!).ToListAsync(ct)).Except(AppRoles.All, StringComparer.OrdinalIgnoreCase);
        var names = new InstructorNames(instructors, accounts);

        var earlier = options.Value.MaxHistoryCharacters > 0 ? AssistantHistory.Usable(history) : [];
        var mentioned = names.Mentioned(question, AssistantPrompt.FixedWords);
        var facts = AssistantFacts.Build(measured, question, mentioned, earlier, AssistantHistory.Mentioned(earlier, names, mentioned),
            text => names.Mentioned(text, AssistantPrompt.FixedWords), id => instructors.Single(i => i.Id == id).Name, options.Value.MaxFactsCharacters);
        var coded = facts.Select(f => names.HideInFact(f, AssistantPrompt.FixedWords)).ToList();
        var ordinaryWords = InstructorNames.Words(string.Join(' ', coded)).Union(AssistantPrompt.FixedWords).ToHashSet();
        var prompt = new AssistantPrompt(coded,
            AssistantHistory.Shorten([.. earlier.Select(e => new AssistantExchange(names.HideInQuestion(e.Question, ordinaryWords), names.HideInQuestion(e.Answer, ordinaryWords)))],
                options.Value.MaxHistoryCharacters),
            names.HideInQuestion(question, ordinaryWords));

        // The last step before anything leaves the server, for every provider (NFR-015).
        if (names.FindsNameOrEmail(prompt.CompleteText, AssistantPrompt.FixedWords))
        {
            logger.LogError("The assistant stopped a question about version {VersionId}: a name or e-mail address was still in the text.", versionId);
            throw AssistantException.Unavailable("The question wasn't sent, because a name or e-mail address could not be removed. Please ask without names.");
        }
        var answer = await provider.AnswerAsync(prompt, ct);
        return new Answer(names.Restore(answer.Replace("**", "").Trim()), provider.IsTestModel, facts);
    }
}

public static class AssistantSetup
{
    /// <summary>Name of the HTTP client; the tests put a fake service behind it.</summary>
    public const string HttpClientName = "assistant";

    public static IServiceCollection AddAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AssistantOptions>(configuration.GetSection(AssistantOptions.Section));
        services.AddSingleton<TestAssistantProvider>();
        services.AddScoped<AssistantService>();
        services.AddHttpClient<OpenAiCompatibleProvider>(HttpClientName, http =>
            {
                http.Timeout = Timeout.InfiniteTimeSpan;   // the provider has its own limit
                http.MaxResponseContentBufferSize = 1_000_000;
            })
            // No redirects, so the key and the text reach only the address of the settings. No cookies or trace headers.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null })
            .RemoveAllLoggers();
        return services;
    }
}
