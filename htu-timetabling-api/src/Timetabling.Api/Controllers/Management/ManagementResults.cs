using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Error results shared by the management write endpoints (FE-05…FE-08). All are ProblemDetails
/// (<c>application/problem+json</c>), as the aspnet-core-api skill asks:
/// <list type="bullet">
/// <item>400: malformed input (missing field, unknown id in the body), with <c>errors.&lt;Field&gt;</c>;</item>
/// <item>409: the change conflicts with stored data (duplicate name, section used by a version, the default template);</item>
/// <item>422: a spec rule forbids the change; <c>ruleId</c> names the rule (HC-nn, SC-nn) and <c>errors.&lt;Field&gt;</c> the field.</item>
/// </list>
/// </summary>
internal static class ManagementResults
{
    public const string ProblemJson = "application/problem+json";

    /// <summary>422 with the rule ID: a spec rule (or decision) forbids the requested value.</summary>
    public static ObjectResult RuleViolation(this ControllerBase c, string ruleId, string field, string message)
    {
        var state = new ModelStateDictionary();
        state.AddModelError(field, message);
        var problem = c.ProblemDetailsFactory.CreateValidationProblemDetails(
            c.HttpContext, state, StatusCodes.Status422UnprocessableEntity, title: $"Rule {ruleId} is not met.", detail: message);
        problem.Extensions["ruleId"] = ruleId;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status422UnprocessableEntity, ContentTypes = { ProblemJson } };
    }

    /// <summary>409: the change conflicts with stored data; <paramref name="message"/> explains what to do instead.</summary>
    public static ObjectResult ConflictProblem(this ControllerBase c, string message) =>
        c.Problem(statusCode: StatusCodes.Status409Conflict, title: "The change conflicts with stored data.", detail: message);

    /// <summary>A unique index was hit after the checks (two requests at once).</summary>
    public static bool IsUniqueViolation(this DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>
    /// The alias in <c>…/aliases/{alias}</c>. ASP.NET Core leaves <c>%2F</c> encoded in route values, so an alias with
    /// "/" would not be found, and decoding the route value again would break an alias that really contains "%2F".
    /// So the raw URL is decoded here, exactly once.
    /// </summary>
    public static string AliasFromUrl(this ControllerBase c, string routeValue)
    {
        const string marker = "/aliases/";
        var raw = c.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget.Split('?')[0] ?? "";
        var start = raw.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return start < 0 ? routeValue : Uri.UnescapeDataString(raw[(start + marker.Length)..].TrimEnd('/'));
    }

    /// <summary>Trimmed text, or null when empty.</summary>
    public static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
