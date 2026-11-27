using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ZeeVoice.API.Infrastructure;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;
using ZeeVoice.Infrastructure.Security;

namespace ZeeVoice.API.Controllers;

[ApiController]
[Authorize]
[Route("api/transactions")]
public sealed class TransactionsController(ITransactionService transactions) : ControllerBase
{
    public sealed record ConfirmRequest(string ApprovalMethod);

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TransactionDto>>> List([FromQuery] int skip = 0, [FromQuery] int take = 20, CancellationToken ct = default) =>
        Ok(await transactions.ListAsync(User.UserId(), skip, take, ct));

    /// <summary>Manual (non-voice) payment from the Payments screen. Creates a preview only; nothing is sent.</summary>
    [HttpPost("preview")]
    [EnableRateLimiting("payments")]
    public async Task<ActionResult<TransactionDto>> Preview(PreviewTransactionCommand cmd, CancellationToken ct) =>
        Ok(await transactions.PreviewAsync(User.UserId(), cmd with { ConversationId = null }, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<TransactionDto>> Get(Guid id, CancellationToken ct) =>
        Ok(await transactions.GetAsync(User.UserId(), id, ct));

    /// <summary>
    /// Called by the app ONLY after the user taps Confirm and passes a biometric / device-credential check.
    /// The AI agent has no tool that reaches this endpoint. Requires an Idempotency-Key header (a UUID per confirm tap).
    /// </summary>
    [HttpPost("{id:guid}/confirm")]
    [EnableRateLimiting("payments")]
    public async Task<ActionResult<TransactionDto>> Confirm(Guid id, [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        ConfirmRequest body, CancellationToken ct) =>
        Ok(await transactions.ConfirmAsync(User.UserId(),
            new ConfirmTransactionCommand(id, idempotencyKey, body.ApprovalMethod is { Length: > 0 and <= 40 } m ? m : "unspecified", User.DeviceId()), ct));

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<TransactionDto>> Cancel(Guid id, CancellationToken ct) =>
        Ok(await transactions.CancelAsync(User.UserId(), id, ct));

    /// <summary>Ask the provider for the latest status now (user pressed "check again").</summary>
    [HttpPost("{id:guid}/refresh-status")]
    [EnableRateLimiting("payments")]
    public async Task<ActionResult<TransactionDto>> RefreshStatus(Guid id, CancellationToken ct)
    {
        await transactions.GetAsync(User.UserId(), id, ct); // ownership check
        return Ok(await transactions.ReconcileAsync(id, ct));
    }
}

/// <summary>Provider callbacks. Authenticated by HMAC signature + timestamp, not by JWT.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/webhooks/payments")]
public sealed class PaymentWebhooksController(ITransactionService transactions, IWebhookVerifier verifier, IAuditService audit,
    Application.Abstractions.IAppDbContext db, ILogger<PaymentWebhooksController> logger) : ControllerBase
{
    public sealed record PaymentCallback(Guid ExternalId, string Status, string? ProviderReference, string? Message);

    [HttpPost("{providerCode}")]
    public async Task<IActionResult> Receive(string providerCode, [FromHeader(Name = "X-Timestamp")] string? timestamp,
        [FromHeader(Name = "X-Signature")] string? signature, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms, ct);
        var body = ms.ToArray();

        if (timestamp is null || signature is null || !verifier.Verify(providerCode, timestamp, signature, body))
        {
            audit.Security(null, SecurityEventType.WebhookSignatureInvalid, providerCode, HttpContext.Connection.RemoteIpAddress?.ToString());
            await db.SaveChangesAsync(ct);
            return Unauthorized();
        }

        var cb = JsonSerializer.Deserialize<PaymentCallback>(body, JsonSerializerOptions.Web);
        if (cb is null) return BadRequest();
        var outcome = cb.Status.ToUpperInvariant() switch
        {
            "SUCCESSFUL" or "SUCCEEDED" or "SUCCESS" => ProviderOutcome.Succeeded,
            "FAILED" or "REJECTED" or "DECLINED" or "EXPIRED" => ProviderOutcome.Failed,
            "PENDING" => ProviderOutcome.Pending,
            _ => ProviderOutcome.Unknown
        };
        logger.LogInformation("Webhook {Provider} {ExternalId} -> {Outcome}", providerCode, cb.ExternalId, outcome);
        await transactions.ApplyProviderCallbackAsync(providerCode, cb.ExternalId, outcome, cb.ProviderReference, cb.Message, ct);
        return Ok();
    }
}
