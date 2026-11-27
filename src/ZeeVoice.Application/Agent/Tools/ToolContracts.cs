using System.Text.Json;
using System.Text.Json.Nodes;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;

namespace ZeeVoice.Application.Agent.Tools;

public sealed record ToolParameter(string Name, string Type, string Description, bool Required = true, string[]? Enum = null);

/// <summary>Everything SRS §8 requires a tool to declare.</summary>
public sealed record ToolDefinition(
    string Name,
    string Description,
    ToolCategory Category,
    RiskLevel Risk,
    ToolExecutionTarget Target,
    IReadOnlyList<ToolParameter> Parameters,
    /// <summary>Android permissions the device must have granted (e.g. "android.permission.CALL_PHONE").</summary>
    IReadOnlyList<string> RequiredDevicePermissions,
    /// <summary>True when the user must explicitly confirm before the effect happens.</summary>
    bool RequiresConfirmation,
    bool AuditRequired)
{
    /// <summary>JSON Schema for the model's function-calling interface.</summary>
    public JsonObject ToJsonSchema()
    {
        var props = new JsonObject();
        foreach (var p in Parameters)
        {
            var prop = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
            if (p.Enum is { Length: > 0 }) prop["enum"] = new JsonArray(p.Enum.Select(e => (JsonNode)e).ToArray());
            props[p.Name] = prop;
        }
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray(Parameters.Where(p => p.Required).Select(p => (JsonNode)p.Name).ToArray()),
            ["additionalProperties"] = false
        };
    }
}

public sealed record ToolContext(Guid UserId, Guid? ConversationId, Guid? DeviceId, IReadOnlySet<string> GrantedPermissions, CancellationToken CancellationToken);

/// <summary>An action the Android app performs natively (Intent / AlarmManager / Telecom...).</summary>
public sealed record DeviceAction(string Type, IReadOnlyDictionary<string, string> Parameters, bool RequiresUserConfirmation);

public sealed record ToolResult(
    bool Success,
    /// <summary>Fed back to the model as the tool output.</summary>
    string Message,
    DeviceAction? DeviceAction = null,
    TransactionDto? Transaction = null)
{
    public static ToolResult Fail(string message) => new(false, message);
}

public interface ITool
{
    ToolDefinition Definition { get; }
    Task<ToolResult> ExecuteAsync(ToolContext context, JsonElement arguments);
}

internal static class ArgumentExtensions
{
    public static string? GetString(this JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static decimal? GetDecimal(this JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString()?.TrimStart('K', 'k'), System.Globalization.CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }
}
