using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Timetabling.Api.Assistant;
using Timetabling.Api.Auth;

namespace Timetabling.Api.Controllers;

/// <summary>
/// The AI assistant (FR-045, D-70): explains the shared evaluator's results of one version to the administrator and the
/// Dean, who are the only ones who may see these figures (D-57). It changes nothing and keeps nothing: a follow-up
/// question brings the earlier messages with it (D-72).
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/assistant")]
public class AssistantController(AssistantService assistant) : ControllerBase
{
    public const int MaxQuestionLength = 500;
    public const int MaxExchanges = 3;
    /// <summary>Far above any real answer; longer text is not an answer of this assistant.</summary>
    public const int MaxEarlierAnswerLength = 20_000;

    /// <summary><c>Enabled</c> is false when the assistant is switched off or its settings are incomplete.</summary>
    public sealed record AssistantStatusDto(bool Enabled, bool IsTestModel, string[] SuggestedQuestions);

    /// <summary>One earlier question and its answer, as the page showed them.</summary>
    public sealed record AssistantExchangeDto([Required] string Question, [Required] string Answer);

    /// <summary>
    /// <c>Question</c>: 1 to 500 characters after trimming, in Latin letters. <c>History</c>: the last exchanges about the
    /// same version, oldest first, at most 3; missing or empty for a first question (D-72).
    /// </summary>
    public sealed record AssistantQuestionRequest(Guid VersionId, [Required] string Question, IReadOnlyList<AssistantExchangeDto>? History = null) : IValidatableObject
    {
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (Question.Trim().Length > MaxQuestionLength)
                yield return new ValidationResult($"The question may have at most {MaxQuestionLength} characters.", [nameof(Question)]);
            else if (AssistantService.HasOtherLetters(Question))
                yield return new ValidationResult("Please write the question in English letters. Names in other letters can't be recognised and replaced by codes.", [nameof(Question)]);

            if (History is null) yield break;
            if (History.Count > MaxExchanges)
                yield return new ValidationResult($"At most {MaxExchanges} earlier questions can be sent.", [nameof(History)]);
            else if (History.Any(e => e is null))
                yield return new ValidationResult("An earlier question is empty.", [nameof(History)]);
            else if (History.Any(e => e.Question?.Trim().Length > MaxQuestionLength || e.Answer?.Length > MaxEarlierAnswerLength))
                yield return new ValidationResult($"An earlier question may have at most {MaxQuestionLength} characters and its answer {MaxEarlierAnswerLength}.", [nameof(History)]);
        }
    }

    /// <summary>
    /// <c>Answer</c> is plain text. <c>Facts</c> are the server's own figures it was based on, with real names, so the
    /// user can check the answer (NFR-009).
    /// </summary>
    public sealed record AssistantAnswerDto(string Answer, bool IsTestModel, string[] Facts);

    private static readonly string[] SuggestedQuestions =
    [
        "Does this version break any hard rules?",
        "Which acceptance targets are met and which are not?",
        "Which soft goals cost the most penalty?",
        "Which sections have no instructor?",
        "Which instructors have the highest and the lowest load?",
        "Who teaches on Saturday although they answered no?",
        "Which sections are on Saturday?",
        "Which sections are in the last time slot?",
    ];

    [HttpGet]
    public AssistantStatusDto GetStatus()
    {
        var provider = assistant.Provider();
        return new(provider is not null, provider is { IsTestModel: true }, SuggestedQuestions);
    }

    /// <summary>Asks one question about one version the role may see (D-51).</summary>
    [HttpPost("messages")]
    [ProducesResponseType<AssistantAnswerDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<ActionResult<AssistantAnswerDto>> Ask(AssistantQuestionRequest request, CancellationToken ct)
    {
        try
        {
            return await assistant.AskAsync(request.VersionId, request.Question.Trim(),
                [.. (request.History ?? []).Select(e => new AssistantExchange(e.Question.Trim(), e.Answer.Trim()))], User, ct) is { } a
                ? new AssistantAnswerDto(a.Text, a.IsTestModel, [.. a.Facts]) : NotFound();
        }
        catch (AssistantException e)
        {
            if (e.RetryAfter is { } wait) Response.Headers.RetryAfter = $"{Math.Ceiling(wait.TotalSeconds):0}";
            return Problem(e.Message, statusCode: e.StatusCode);
        }
    }
}
