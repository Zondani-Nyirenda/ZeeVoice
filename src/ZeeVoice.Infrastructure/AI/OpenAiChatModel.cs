using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.Agent.Tools;
using ZeeVoice.Domain;

namespace ZeeVoice.Infrastructure.AI;

public sealed class OpenAiOptions
{
    public const string Section = "OpenAI";
    /// <summary>Set via user-secrets / Key Vault / env var OpenAI__ApiKey. Never commit it.</summary>
    public string? ApiKey { get; set; }
    public string BaseUrl { get; set; } = "https://api.openai.com/v1/";
    public string Model { get; set; } = "gpt-4.1-mini";
    public int TimeoutSeconds { get; set; } = 20;
    /// <summary>Speech-to-speech model for Realtime sessions.</summary>
    public string RealtimeModel { get; set; } = "gpt-realtime";
    public string RealtimeVoice { get; set; } = "marin";
    public string RealtimeTranscriptionModel { get; set; } = "gpt-4o-mini-transcribe";
}

/// <summary>OpenAI Chat Completions with function calling. Text in, text/tool-calls out (STT/TTS happen on device or via Realtime later).</summary>
public sealed class OpenAiChatModel(HttpClient http, IOptions<OpenAiOptions> options, ILogger<OpenAiChatModel> logger) : IChatModel
{
    private readonly OpenAiOptions _opt = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_opt.ApiKey);

    public async Task<ModelResponse> CompleteAsync(IReadOnlyList<ModelMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = _opt.Model,
            ["temperature"] = 0.2,
            ["messages"] = new JsonArray(messages.Select(ToJson).ToArray<JsonNode?>()),
        };
        if (tools.Count > 0)
        {
            body["tools"] = new JsonArray(tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.ToJsonSchema()
                }
            }).ToArray<JsonNode?>());
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = JsonContent.Create(body) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);

        var sw = Stopwatch.StartNew();
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            logger.LogWarning("OpenAI returned {Status} after {Ms}ms: {Error}", (int)res.StatusCode, sw.ElapsedMilliseconds, err.Length > 500 ? err[..500] : err);
            res.EnsureSuccessStatusCode();
        }

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var msg = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
        var content = msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        var calls = new List<ModelToolCall>();
        if (msg.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in tc.EnumerateArray())
            {
                var fn = call.GetProperty("function");
                calls.Add(new ModelToolCall(call.GetProperty("id").GetString()!, fn.GetProperty("name").GetString()!,
                    fn.GetProperty("arguments").GetString() ?? "{}"));
            }
        }
        logger.LogInformation("OpenAI completion in {Ms}ms with {Calls} tool call(s)", sw.ElapsedMilliseconds, calls.Count);
        return new ModelResponse(content, calls);
    }

    private static JsonNode ToJson(ModelMessage m)
    {
        var o = new JsonObject
        {
            ["role"] = m.Role switch
            {
                MessageRole.System => "system",
                MessageRole.User => "user",
                MessageRole.Assistant => "assistant",
                MessageRole.Tool => "tool",
                _ => "user"
            },
            ["content"] = m.Content
        };
        if (m.ToolCallId is not null) o["tool_call_id"] = m.ToolCallId;
        if (m.ToolCalls is { Count: > 0 })
        {
            o["tool_calls"] = new JsonArray(m.ToolCalls.Select(tc => (JsonNode)new JsonObject
            {
                ["id"] = tc.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = tc.Name, ["arguments"] = tc.ArgumentsJson }
            }).ToArray<JsonNode?>());
        }
        return o;
    }
}
