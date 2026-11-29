using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Agent.Tools;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.Common;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Application.Security;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Application.Agent;

public sealed record AssistantRequest(string Text, Guid? ConversationId, Guid? DeviceId, IReadOnlyList<string>? GrantedPermissions);

public sealed record AssistantResponse(
    Guid ConversationId,
    string Reply,
    /// <summary>idle | awaiting_confirmation | executing — drives the mic animation state in the app.</summary>
    string State,
    IReadOnlyList<DeviceAction> DeviceActions,
    TransactionDto? PendingTransaction,
    bool HandledLocally);

public interface IAgentOrchestrator
{
    Task<AssistantResponse> HandleAsync(Guid userId, AssistantRequest request, CancellationToken ct);
}

public sealed class AgentOrchestrator(
    IAppDbContext db,
    IToolRegistry registry,
    IChatModel model,
    ISensitiveDataRedactor redactor,
    IAuditService audit,
    ILogger<AgentOrchestrator> logger) : IAgentOrchestrator
{
    private const int MaxToolRounds = 5;
    private const int HistoryMessages = 20;

    public async Task<AssistantResponse> HandleAsync(Guid userId, AssistantRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text)) throw new AppValidationException("I didn't catch that.");

        var (userText, redacted) = redactor.Redact(request.Text.Trim());
        if (redacted) audit.Security(userId, SecurityEventType.SensitiveDataRedacted, "Credential-like content removed from an assistant message.");

        var settings = await db.AssistantSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId, ct);
        var persist = settings?.SaveConversationHistory ?? true;

        var conversation = await LoadOrCreateConversationAsync(userId, request.ConversationId, userText, ct);
        var context = new ToolContext(userId, conversation.Id, request.DeviceId,
            new HashSet<string>(request.GrantedPermissions ?? [], StringComparer.Ordinal), ct);

        var newMessages = new List<ConversationMessage>
        {
            new() { ConversationId = conversation.Id, Role = MessageRole.User, Content = userText }
        };
        var actions = new List<DeviceAction>();
        TransactionDto? pending = null;
        string reply;
        var local = false;

        if (redacted)
        {
            reply = "Please never share your PIN or password, not even with me. I've removed it. You only ever enter your PIN on your provider's secure prompt.";
        }
        else if (LocalIntentParser.TryParse(userText) is { } intent)
        {
            local = true;
            var result = await registry.ExecuteAsync(intent.ToolName, intent.ArgumentsJson, context);
            if (result.DeviceAction is not null) actions.Add(result.DeviceAction);
            reply = result.Success ? LocalReply(intent) : result.Message;
        }
        else if (!model.IsConfigured)
        {
            reply = "I can only do simple phone commands right now, like calling someone or setting an alarm. My online assistant isn't available.";
        }
        else
        {
            (reply, pending) = await RunModelLoopAsync(conversation, userText, settings?.Language, context, actions, newMessages, ct);
        }

        newMessages.Add(new ConversationMessage { ConversationId = conversation.Id, Role = MessageRole.Assistant, Content = redactor.Redact(reply).Text });
        conversation.LastActivityAt = DateTimeOffset.UtcNow;
        if (persist) db.ConversationMessages.AddRange(newMessages);
        await db.SaveChangesAsync(ct);

        var state = pending is not null ? "awaiting_confirmation" : actions.Count > 0 ? "executing" : "idle";
        return new AssistantResponse(conversation.Id, reply, state, actions, pending, local);
    }

    private async Task<(string Reply, TransactionDto? Pending)> RunModelLoopAsync(
        Conversation conversation, string userText, string? language, ToolContext context, List<DeviceAction> actions,
        List<ConversationMessage> newMessages, CancellationToken ct)
    {
        var history = await db.ConversationMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id)
            .OrderByDescending(m => m.CreatedAt).Take(HistoryMessages).ToListAsync(ct);
        history.Reverse();

        var messages = new List<ModelMessage>
        {
            new(MessageRole.System, AgentPrompts.System + "\n" + AgentPrompts.LanguageInstruction(language))
        };
        // Only replay user/assistant text; dangling tool messages from a truncated window would be rejected by the API.
        messages.AddRange(history.Where(m => m.Role is MessageRole.User or MessageRole.Assistant && m.ToolCallsJson is null)
            .Select(m => new ModelMessage(m.Role, m.Content)));
        messages.Add(new ModelMessage(MessageRole.User, userText));

        var tools = await registry.GetEnabledDefinitionsAsync(ct);
        TransactionDto? pending = null;

        try
        {
            for (var round = 0; round < MaxToolRounds; round++)
            {
                var response = await model.CompleteAsync(messages, tools, ct);
                if (response.ToolCalls.Count == 0)
                    return (string.IsNullOrWhiteSpace(response.Content) ? "Sorry, I didn't get that. Could you say it again?" : response.Content.Trim(), pending);

                messages.Add(new ModelMessage(MessageRole.Assistant, response.Content, response.ToolCalls));
                newMessages.Add(new ConversationMessage
                {
                    ConversationId = conversation.Id, Role = MessageRole.Assistant, Content = response.Content ?? "",
                    ToolCallsJson = redactor.Redact(JsonSerializer.Serialize(response.ToolCalls)).Text
                });

                foreach (var call in response.ToolCalls)
                {
                    var result = await registry.ExecuteAsync(call.Name, call.ArgumentsJson, context);
                    if (result.DeviceAction is not null) actions.Add(result.DeviceAction);
                    if (result.Transaction is not null) pending = result.Transaction;

                    var output = JsonSerializer.Serialize(new { success = result.Success, message = result.Message });
                    messages.Add(new ModelMessage(MessageRole.Tool, output, ToolCallId: call.Id));
                    newMessages.Add(new ConversationMessage
                    {
                        ConversationId = conversation.Id, Role = MessageRole.Tool, Content = redactor.Redact(output).Text,
                        ToolName = call.Name, ToolCallId = call.Id
                    });
                }
            }
            return ("That took more steps than I expected, so I stopped. Could you try asking in a simpler way?", pending);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "AI model call failed for conversation {ConversationId}", conversation.Id);
            // Any preview already created is still valid and safe (nothing was paid), so keep it.
            return (pending is not null
                ? pending.SpokenSummary
                : "I'm having trouble reaching my online assistant. Simple phone commands still work. Please try again shortly.", pending);
        }
    }

    private async Task<Conversation> LoadOrCreateConversationAsync(Guid userId, Guid? id, string firstText, CancellationToken ct)
    {
        if (id is { } existingId)
        {
            var existing = await db.Conversations.FirstOrDefaultAsync(c => c.Id == existingId && c.UserId == userId, ct);
            if (existing is not null) return existing;
        }
        var conv = new Conversation { UserId = userId, Title = firstText.Length > 60 ? firstText[..60] : firstText };
        db.Conversations.Add(conv);
        return conv;
    }

    private static string LocalReply(LocalIntent intent)
    {
        using var doc = JsonDocument.Parse(intent.ArgumentsJson);
        var a = doc.RootElement;
        string Arg(string n) => a.TryGetProperty(n, out var v) ? v.GetString() ?? "" : "";
        return intent.ToolName switch
        {
            "MakeCall" => $"Calling {Arg("contact")}.",
            "SetAlarm" => $"Setting an alarm for {Arg("time")}.",
            "OpenApplication" => $"Opening {Arg("appName")}.",
            "OpenCamera" => "Opening the camera.",
            "CheckBattery" => "Checking your battery.",
            _ => "Okay."
        };
    }
}
