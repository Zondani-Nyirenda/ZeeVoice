using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ZeeVoice.API.Infrastructure;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.Agent.Tools;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.API.Controllers;

[ApiController]
[Authorize]
[Route("api/assistant")]
public sealed class AssistantController(IAgentOrchestrator agent, IToolRegistry tools, IValidator<AssistantRequest> validator) : ControllerBase
{
    public sealed record RealtimeToolCall(string Name, string ArgumentsJson, Guid? ConversationId, IReadOnlyList<string>? GrantedPermissions);
    public sealed record RealtimeToolResult(bool Success, string Output, DeviceAction? DeviceAction, Application.MobileMoney.TransactionDto? PendingTransaction);

    /// <summary>
    /// Starts a speech-to-speech session: returns a 10-minute key the phone uses to stream audio to the model.
    /// The model's instructions and tools are fixed here, server-side; the phone cannot change them.
    /// </summary>
    [HttpPost("realtime/session")]
    [EnableRateLimiting("assistant")]
    public async Task<ActionResult<RealtimeSession>> CreateRealtimeSession([FromServices] IRealtimeSessionFactory sessions,
        [FromServices] IAppDbContext db, CancellationToken ct)
    {
        if (!sessions.IsConfigured)
            return Problem(statusCode: 503, title: "realtime_unavailable", detail: "Realtime voice needs an OpenAI API key on the server.");
        var userId = User.UserId();
        var language = await db.AssistantSettings.Where(s => s.UserId == userId).Select(s => s.Language).FirstOrDefaultAsync(ct);
        var instructions = AgentPrompts.System + "\n" + AgentPrompts.RealtimeVoice + "\n" + AgentPrompts.LanguageInstruction(language);
        return Ok(await sessions.CreateAsync(instructions, await tools.GetEnabledDefinitionsAsync(ct), ct));
    }

    /// <summary>
    /// Runs one tool call the Realtime model made. Same registry, validation, permissions, audit and preview-only money
    /// rules as text messages. Send Output back to the model as the function result.
    /// </summary>
    [HttpPost("realtime/tools")]
    [EnableRateLimiting("assistant")]
    public async Task<ActionResult<RealtimeToolResult>> RunRealtimeTool(RealtimeToolCall call, CancellationToken ct)
    {
        var ctx = new ToolContext(User.UserId(), call.ConversationId, User.DeviceId(),
            new HashSet<string>(call.GrantedPermissions ?? [], StringComparer.Ordinal), ct);
        var result = await tools.ExecuteAsync(call.Name, call.ArgumentsJson, ctx);
        var output = System.Text.Json.JsonSerializer.Serialize(new { success = result.Success, message = result.Message });
        return Ok(new RealtimeToolResult(result.Success, output, result.DeviceAction, result.Transaction));
    }

    /// <summary>Send one transcribed utterance. Returns the spoken reply, device actions to run, and any transaction awaiting confirmation.</summary>
    [HttpPost("messages")]
    [EnableRateLimiting("assistant")]
    public async Task<ActionResult<AssistantResponse>> Send(AssistantRequest req, CancellationToken ct)
    {
        await validator.ValidateAndThrowAsync(req, ct);
        return Ok(await agent.HandleAsync(User.UserId(), req with { DeviceId = req.DeviceId ?? User.DeviceId() }, ct));
    }

    [HttpGet("tools")]
    public async Task<IActionResult> Tools(CancellationToken ct) =>
        Ok((await tools.GetEnabledDefinitionsAsync(ct)).Select(t => new
        {
            t.Name, t.Description, Category = t.Category.ToString(), Risk = t.Risk.ToString(), Target = t.Target.ToString(),
            t.RequiresConfirmation, t.RequiredDevicePermissions, Parameters = t.Parameters
        }));
}

[ApiController]
[Authorize]
[Route("api/settings")]
public sealed class SettingsController(IAppDbContext db) : ControllerBase
{
    public sealed record SettingsDto(bool AssistantEnabled, bool WakeWordEnabled, string WakePhrase, double WakeWordSensitivity,
        string Language, string Voice, double SpeechRate, int ConversationRetentionDays, bool SaveConversationHistory,
        string? DefaultPaymentProvider, decimal TransactionLimit, bool RealtimeVoice = false);

    [HttpGet]
    public async Task<ActionResult<SettingsDto>> Get(CancellationToken ct) => Ok(ToDto(await LoadAsync(ct)));

    [HttpPut]
    public async Task<ActionResult<SettingsDto>> Put(SettingsDto dto, CancellationToken ct)
    {
        var s = await LoadAsync(ct);
        s.AssistantEnabled = dto.AssistantEnabled;
        s.WakeWordEnabled = dto.WakeWordEnabled;
        s.WakeWordSensitivity = Math.Clamp(dto.WakeWordSensitivity, 0, 1);
        s.Language = dto.Language;
        s.Voice = dto.Voice;
        s.SpeechRate = Math.Clamp(dto.SpeechRate, 0.5, 2);
        s.ConversationRetentionDays = Math.Clamp(dto.ConversationRetentionDays, 0, 365);
        s.SaveConversationHistory = dto.SaveConversationHistory;
        s.RealtimeVoice = dto.RealtimeVoice;
        s.TransactionLimit = Math.Clamp(dto.TransactionLimit, 0, 50000);
        if (dto.DefaultPaymentProvider is { } code && await db.PaymentProviders.AnyAsync(p => p.Code == code && p.Enabled, ct))
            s.DefaultPaymentProvider = code;
        // WakePhrase is fixed per release: changing it needs a newly trained on-device wake-word model.
        await db.SaveChangesAsync(ct);
        return Ok(ToDto(s));
    }

    [HttpGet("providers")]
    public async Task<IActionResult> Providers(CancellationToken ct) =>
        Ok(await db.PaymentProviders.AsNoTracking().Select(p => new { p.Code, p.DisplayName, p.Enabled, p.MinAmount, p.MaxAmount }).ToListAsync(ct));

    private async Task<AssistantSettings> LoadAsync(CancellationToken ct)
    {
        var userId = User.UserId();
        var s = await db.AssistantSettings.FirstOrDefaultAsync(x => x.UserId == userId, ct);
        if (s is null)
        {
            s = new AssistantSettings { UserId = userId };
            db.AssistantSettings.Add(s);
            await db.SaveChangesAsync(ct);
        }
        return s;
    }

    private static SettingsDto ToDto(AssistantSettings s) => new(s.AssistantEnabled, s.WakeWordEnabled, s.WakePhrase, s.WakeWordSensitivity,
        s.Language, s.Voice, s.SpeechRate, s.ConversationRetentionDays, s.SaveConversationHistory, s.DefaultPaymentProvider, s.TransactionLimit, s.RealtimeVoice);
}

[ApiController]
[Authorize]
[Route("api/conversations")]
public sealed class ConversationsController(IAppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int skip = 0, [FromQuery] int take = 20, CancellationToken ct = default)
    {
        var userId = User.UserId();
        return Ok(await db.Conversations.AsNoTracking().Where(c => c.UserId == userId)
            .OrderByDescending(c => c.LastActivityAt).Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 100))
            .Select(c => new { c.Id, c.Title, c.LastActivityAt }).ToListAsync(ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var userId = User.UserId();
        if (!await db.Conversations.AnyAsync(c => c.Id == id && c.UserId == userId, ct)) return NotFound();
        return Ok(await db.ConversationMessages.AsNoTracking()
            .Where(m => m.ConversationId == id && (m.Role == Domain.MessageRole.User || m.Role == Domain.MessageRole.Assistant) && m.ToolCallsJson == null)
            .OrderBy(m => m.CreatedAt).Select(m => new { m.Id, Role = m.Role.ToString(), m.Content, m.CreatedAt }).ToListAsync(ct));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var userId = User.UserId();
        var c = await db.Conversations.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (c is null) return NotFound();
        db.Conversations.Remove(c);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Delete all conversation history (FR-10). Transaction and audit records are kept for compliance.</summary>
    [HttpDelete]
    public async Task<IActionResult> DeleteAll(CancellationToken ct)
    {
        var userId = User.UserId();
        db.Conversations.RemoveRange(await db.Conversations.Where(c => c.UserId == userId).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
