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
}
