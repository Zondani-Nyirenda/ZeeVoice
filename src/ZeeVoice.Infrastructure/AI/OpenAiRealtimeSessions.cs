using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.Agent.Tools;

namespace ZeeVoice.Infrastructure.AI;

/// <summary>Mints OpenAI Realtime ephemeral keys (POST /v1/realtime/client_secrets). The long-lived API key never leaves the server.</summary>
public sealed class OpenAiRealtimeSessions(HttpClient http, IOptions<OpenAiOptions> options, ILogger<OpenAiRealtimeSessions> logger) : IRealtimeSessionFactory
{
    private readonly OpenAiOptions _opt = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_opt.ApiKey);

    public async Task<RealtimeSession> CreateAsync(string instructions, IReadOnlyList<ToolDefinition> tools, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["expires_after"] = new JsonObject { ["anchor"] = "created_at", ["seconds"] = 600 },
            ["session"] = new JsonObject
            {
                ["type"] = "realtime",
                ["model"] = _opt.RealtimeModel,
                ["instructions"] = instructions,
                ["audio"] = new JsonObject
                {
                    ["input"] = new JsonObject
                    {
                        // The phone is usually held away from the face or on speaker.
                        ["noise_reduction"] = new JsonObject { ["type"] = "far_field" },
                        // Text of what the user said, so the app can show the conversation as it does for typed messages.
                        ["transcription"] = new JsonObject { ["model"] = _opt.RealtimeTranscriptionModel },
                        ["turn_detection"] = new JsonObject { ["type"] = "semantic_vad", ["eagerness"] = "auto" }
                    },
                    ["output"] = new JsonObject { ["voice"] = _opt.RealtimeVoice }
                },
                ["tools"] = new JsonArray(tools.Select(t => (JsonNode)new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.ToJsonSchema()
                }).ToArray<JsonNode?>())
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "realtime/client_secrets") { Content = JsonContent.Create(body) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            logger.LogWarning("OpenAI realtime session failed with {Status}: {Error}", (int)res.StatusCode, err.Length > 500 ? err[..500] : err);
            res.EnsureSuccessStatusCode();
        }
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var secret = root.GetProperty("value").GetString()!;
        var expires = root.TryGetProperty("expires_at", out var e) ? DateTimeOffset.FromUnixTimeSeconds(e.GetInt64()) : DateTimeOffset.UtcNow.AddMinutes(10);
        return new RealtimeSession(secret, expires, _opt.RealtimeModel, _opt.RealtimeVoice);
    }
}
