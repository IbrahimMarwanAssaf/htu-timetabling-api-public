using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Timetabling.Api.Assistant;

/// <summary>
/// One source of answers (D-70). It gets text only, already without names, and returns text: it has no access to the
/// database or to any function of the system (NFR-009).
/// </summary>
public interface IAssistantProvider
{
    bool IsTestModel { get; }
    /// <exception cref="AssistantException">No answer could be given.</exception>
    Task<string> AnswerAsync(AssistantPrompt prompt, CancellationToken ct);
}

/// <summary>Why there is no answer. The message is shown to the user, so it holds nothing from the service or the settings.</summary>
public sealed class AssistantException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    /// <summary>How long the service asks to wait (429).</summary>
    public TimeSpan? RetryAfter { get; init; }

    public static AssistantException Unavailable(string message) => new(StatusCodes.Status503ServiceUnavailable, message);
}

/// <summary>The first version's model: a fixed, labelled answer from the same facts an outside service would get. No network.</summary>
public sealed class TestAssistantProvider : IAssistantProvider
{
    public const string Label = "TEST ANSWER (no AI model was used).";
    private const int Lines = 8;

    public bool IsTestModel => true;

    public Task<string> AnswerAsync(AssistantPrompt prompt, CancellationToken ct) =>
        Task.FromResult($"{Label}{Earlier(prompt.History.Count)} These are the first {Math.Min(Lines, prompt.Facts.Count)} of {prompt.Facts.Count} facts about this version:\n"
            + string.Join("\n", prompt.Facts.Take(Lines)));

    /// <summary>Shows that the conversation arrived, so that the page can be tried (D-72).</summary>
    private static string Earlier(int exchanges) => exchanges switch
    {
        0 => "",
        1 => " 1 earlier question with its answer was received.",
        _ => $" {exchanges} earlier questions with their answers were received.",
    };
}

/// <summary>
/// An outside service with the OpenAI chat format. It sends exactly the prompt, the model's name and the length limit:
/// no user, no account, no tools. Nothing of the request or the answer is logged (NFR-015), only the status code.
/// </summary>
public sealed class OpenAiCompatibleProvider(HttpClient http, IOptions<AssistantOptions> options, ILogger<OpenAiCompatibleProvider> logger) : IAssistantProvider
{
    private const string Down = "The AI service can't be reached or didn't give a usable answer. Please try again later.";

    public bool IsTestModel => false;

    public async Task<string> AnswerAsync(AssistantPrompt prompt, CancellationToken ct)
    {
        var o = options.Value;
        if (o.Endpoint is not { } endpoint) throw AssistantException.Unavailable("The AI service isn't set up.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(o.TimeoutSeconds, 1, 300)));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(new
                {
                    model = o.Model.Trim(),
                    messages = new[] { new { role = "system", content = prompt.Instructions }, new { role = "user", content = prompt.User } },
                    max_completion_tokens = o.MaxAnswerTokens,
                    temperature = 0.2,
                    stream = false,
                }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.ApiKey.Trim());
            using var response = await http.SendAsync(request, limit.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new AssistantException(StatusCodes.Status429TooManyRequests, "The limit of the AI service is reached. Please wait a minute and try again.")
                { RetryAfter = response.Headers.RetryAfter?.Delta };
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("The assistant's service answered with status {StatusCode}.", (int)response.StatusCode);
                throw AssistantException.Unavailable(Down);
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            var choice = json.RootElement.GetProperty("choices")[0];
            var answer = choice.GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(answer)) throw AssistantException.Unavailable(Down);
            var cut = choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.ValueEquals("length");
            return cut ? $"{answer.Trim()} … (The answer was cut at the length limit.)" : answer;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("The assistant's service didn't answer in {Seconds} s.", o.TimeoutSeconds);
            throw AssistantException.Unavailable("The AI service took too long to answer. Please try again later.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException)
        {
            // Only the kind of error: its text could repeat a part of the answer or the key.
            logger.LogWarning("The assistant's service failed: {Error}.", e.GetType().Name);
            throw AssistantException.Unavailable(Down);
        }
    }
}
