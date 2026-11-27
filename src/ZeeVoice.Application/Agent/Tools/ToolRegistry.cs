using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.Common;
using ZeeVoice.Application.Security;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Application.Agent.Tools;

public interface IToolRegistry
{
    Task<IReadOnlyList<ToolDefinition>> GetEnabledDefinitionsAsync(CancellationToken ct);
    Task<ToolResult> ExecuteAsync(string toolName, string argumentsJson, ToolContext context);
}

/// <summary>
/// The only path from the AI model to an effect. Rejects unknown or disabled tools, validates arguments against the
/// declared schema, checks device permissions, and records every call in ToolExecutions (plus AuditLogs for risky tools).
/// </summary>
public sealed class ToolRegistry(
    IEnumerable<ITool> tools,
    IAppDbContext db,
    IAuditService audit,
    ISensitiveDataRedactor redactor,
    ILogger<ToolRegistry> logger) : IToolRegistry
{
    private readonly Dictionary<string, ITool> _tools = tools.ToDictionary(t => t.Definition.Name, StringComparer.Ordinal);

    public async Task<IReadOnlyList<ToolDefinition>> GetEnabledDefinitionsAsync(CancellationToken ct)
    {
        var disabled = await db.AgentTools.AsNoTracking().Where(t => !t.Enabled).Select(t => t.Name).ToListAsync(ct);
        return _tools.Values.Select(t => t.Definition).Where(d => !disabled.Contains(d.Name)).ToList();
    }

    public async Task<ToolResult> ExecuteAsync(string toolName, string argumentsJson, ToolContext context)
    {
        var sw = Stopwatch.StartNew();
        var redactedArgs = redactor.Redact(argumentsJson).Text;
        var execution = new ToolExecution
        {
            UserId = context.UserId,
            ConversationId = context.ConversationId,
            ToolName = toolName,
            ArgumentsJson = redactedArgs
        };

        ToolResult result;
        try
        {
            result = await ExecuteCoreAsync(toolName, argumentsJson, context, execution);
        }
        catch (AppException ex)
        {
            // Business errors are expected (limit exceeded, unknown number...) and are explained to the user.
            execution.Status = ToolExecutionStatus.Failed;
            execution.Error = ex.Code;
            result = ToolResult.Fail(ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Tool {Tool} threw", toolName);
            execution.Status = ToolExecutionStatus.Failed;
            execution.Error = ex.GetType().Name;
            result = ToolResult.Fail("That action failed because of an internal error. Nothing was completed.");
        }

        execution.DurationMs = sw.ElapsedMilliseconds;
        execution.ResultSummary = Truncate(redactor.Redact(result.Message).Text, 1000);
        db.ToolExecutions.Add(execution);
        if (execution.Risk >= RiskLevel.High || (_tools.TryGetValue(toolName, out var t) && t.Definition.AuditRequired))
            audit.Record(context.UserId, $"tool.{toolName}", nameof(ToolExecution), execution.Id.ToString(), new { execution.Status, execution.Error });
        await db.SaveChangesAsync(context.CancellationToken);
        return result;
    }

    private async Task<ToolResult> ExecuteCoreAsync(string toolName, string argumentsJson, ToolContext context, ToolExecution execution)
    {
        if (!_tools.TryGetValue(toolName, out var tool) ||
            await db.AgentTools.AnyAsync(t => t.Name == toolName && !t.Enabled, context.CancellationToken))
        {
            execution.Status = ToolExecutionStatus.Rejected;
            execution.Error = "unknown_or_disabled_tool";
            return ToolResult.Fail($"The tool '{toolName}' is not available.");
        }

        var def = tool.Definition;
        execution.Risk = def.Risk;

        JsonElement args;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            args = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            execution.Status = ToolExecutionStatus.Rejected;
            execution.Error = "invalid_json";
            return ToolResult.Fail("The tool arguments were not valid JSON.");
        }

        var validationError = Validate(def, args);
        if (validationError is not null)
        {
            execution.Status = ToolExecutionStatus.Rejected;
            execution.Error = "invalid_arguments";
            return ToolResult.Fail(validationError);
        }

        var missing = def.RequiredDevicePermissions.Where(p => !context.GrantedPermissions.Contains(p)).ToList();
        if (missing.Count > 0)
        {
            execution.Status = ToolExecutionStatus.Rejected;
            execution.Error = "missing_permission";
            return ToolResult.Fail($"I need permission first: {string.Join(", ", missing.Select(m => m.Split('.').Last()))}. You can grant it in Permission settings.");
        }

        var result = await tool.ExecuteAsync(context, args);
        execution.Status = !result.Success ? ToolExecutionStatus.Failed
            : result.Transaction is not null ? ToolExecutionStatus.AwaitingConfirmation
            : result.DeviceAction is not null ? ToolExecutionStatus.DispatchedToDevice
            : ToolExecutionStatus.Succeeded;
        return result;
    }

    internal static string? Validate(ToolDefinition def, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object) return "Tool arguments must be a JSON object.";
        foreach (var p in def.Parameters)
        {
            if (!args.TryGetProperty(p.Name, out var v) || v.ValueKind == JsonValueKind.Null ||
                (v.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetString())))
            {
                if (p.Required) return $"Missing required information: {p.Name} ({p.Description}). Ask the user for it.";
                continue;
            }
            var ok = p.Type switch
            {
                "string" => v.ValueKind == JsonValueKind.String,
                "number" => v.ValueKind == JsonValueKind.Number,
                "integer" => v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out _),
                "boolean" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
                _ => true
            };
            if (!ok) return $"Parameter '{p.Name}' must be of type {p.Type}.";
            if (p.Enum is { Length: > 0 } && !p.Enum.Contains(v.GetString())) return $"Parameter '{p.Name}' must be one of: {string.Join(", ", p.Enum)}.";
        }
        foreach (var prop in args.EnumerateObject())
            if (def.Parameters.All(p => p.Name != prop.Name)) return $"Unknown parameter '{prop.Name}'.";
        return null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
