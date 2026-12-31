namespace Timetabling.Api.Assistant;

/// <summary>Where the answers of the assistant come from (D-70: the service is a setting).</summary>
public enum AssistantProviderKind
{
    /// <summary>The assistant is switched off. The default.</summary>
    Off,
    /// <summary>A fixed, labelled answer made from the facts on this server. Nothing is sent anywhere.</summary>
    Test,
    /// <summary>An outside service with the OpenAI chat format, such as Groq.</summary>
    OpenAiCompatible,
}

/// <summary>
/// Settings of the AI assistant, configuration section <c>Assistant</c> (FR-045, D-70). <see cref="ApiKey"/> is a secret:
/// it comes from <c>dotnet user-secrets</c> or the environment variable <c>Assistant__ApiKey</c>, never from a file of
/// the repository, and is never logged or returned.
/// </summary>
public sealed class AssistantOptions
{
    public const string Section = "Assistant";

    /// <summary>One of <see cref="AssistantProviderKind"/>. Text, so that a typing mistake means 'Off' and never 'send'.</summary>
    public string Provider { get; set; } = nameof(AssistantProviderKind.Off);
    /// <summary>For example <c>https://api.groq.com/openai/v1</c>; <c>/chat/completions</c> is added to it.</summary>
    public string BaseAddress { get; set; } = "";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
    public int MaxAnswerTokens { get; set; } = 1500;
    /// <summary>Upper limit for the facts of one question; the free plan of the demo service counts tokens per minute.</summary>
    public int MaxFactsCharacters { get; set; } = 9000;

    /// <summary>Upper limit for all earlier questions and answers together (D-72); 0 = earlier messages are not used.</summary>
    public int MaxHistoryCharacters { get; set; } = 3000;

    public AssistantProviderKind Kind =>
        Enum.GetValues<AssistantProviderKind>().FirstOrDefault(k => string.Equals(k.ToString(), Provider?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The address of the service, or null when it isn't usable. Only https, except on this computer.</summary>
    public Uri? Endpoint =>
        Uri.TryCreate($"{BaseAddress?.Trim().TrimEnd('/')}/chat/completions", UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri is { Scheme: "http", IsLoopback: true }) ? uri : null;
}
