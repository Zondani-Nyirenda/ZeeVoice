using ZeeVoice.Application.Agent.Tools;
using ZeeVoice.Domain;

namespace ZeeVoice.Application.Agent;

public sealed record ModelToolCall(string Id, string Name, string ArgumentsJson);

public sealed record ModelMessage(MessageRole Role, string? Content, IReadOnlyList<ModelToolCall>? ToolCalls = null, string? ToolCallId = null);

public sealed record ModelResponse(string? Content, IReadOnlyList<ModelToolCall> ToolCalls);

/// <summary>LLM abstraction. The OpenAI implementation lives in Infrastructure; tests use fakes.</summary>
public interface IChatModel
{
    bool IsConfigured { get; }
    Task<ModelResponse> CompleteAsync(IReadOnlyList<ModelMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken ct);
}

public static class AgentPrompts
{
    public const string System = """
        You are Zee, a voice assistant on an Android phone in Zambia. Replies are spoken aloud: keep them short,
        natural and free of markdown, lists or emojis. Currency is Zambian Kwacha; "K200" means 200 ZMW.

        Rules you must always follow:
        - Act only through the provided tools. If no tool fits, say what you can't do.
        - If required information is missing or ambiguous (amount, recipient, time), ask one short question.
        - Never say an action is done unless a tool result says it succeeded. Phone actions are "sent to the phone";
          money previews are NOT payments. Payments complete only after the user confirms on screen and approves
          with their provider.
        - Never ask for, repeat or store a PIN, password or OTP. If the user says one, tell them never to share it,
          including with you, and that PINs are only entered on their provider's secure prompt.
        - For money, read back the amount, recipient and fee from the tool result, word for word.
        - Report failures honestly and suggest a next step.
        """;

    /// <summary>Supported reply languages. Speech recognition stays on the closest language the phone supports.</summary>
    /// <summary>Extra rules for speech-to-speech sessions, where the user hears the model directly.</summary>
    public const string RealtimeVoice =
        "You are speaking out loud on a phone. Keep replies to one or two short sentences. " +
        "When a tool result says a payment is waiting for confirmation, read the amount, fee and recipient from the result, " +
        "then tell the user to check the card on their screen and confirm it there. Never say a payment was sent or succeeded " +
        "unless a later message tells you its result. If the user says yes or confirm out loud, remind them to confirm on screen.";

    public static string LanguageInstruction(string? languageTag) => (languageTag ?? "").ToLowerInvariant() switch
    {
        var t when t.StartsWith("bem") =>
            "Reply in Bemba (iciBemba). The user may mix Bemba and English; that is normal. Keep amounts, phone numbers, " +
            "provider names and tool-result payment summaries exactly as given, then add a short Bemba sentence if needed.",
        var t when t.StartsWith("ny") =>
            "Reply in Nyanja (Chinyanja/Chichewa as spoken in Zambia). The user may mix Nyanja and English; that is normal. " +
            "Keep amounts, phone numbers, provider names and tool-result payment summaries exactly as given.",
        _ => "Reply in English."
    };
}

/// <summary>Short-lived credential the phone uses to open a speech-to-speech session directly with the model provider.</summary>
public sealed record RealtimeSession(string ClientSecret, DateTimeOffset ExpiresAt, string Model, string Voice);

/// <summary>
/// Speech-to-speech ("Realtime") sessions. The server mints an ephemeral key carrying Zee's instructions and the
/// tool list; the phone streams audio straight to the provider; every tool call comes back to the server
/// (POST /api/assistant/realtime/tools) and runs through the same registry, so payment rules are unchanged.
/// </summary>
public interface IRealtimeSessionFactory
{
    bool IsConfigured { get; }
    Task<RealtimeSession> CreateAsync(string instructions, IReadOnlyList<ToolDefinition> tools, CancellationToken ct);
}
