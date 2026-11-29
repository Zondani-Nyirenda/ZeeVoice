using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.Common;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;
using ZeeVoice.Infrastructure.Persistence;

namespace ZeeVoice.API.Controllers;

public sealed class UssdOptions
{
    public const string Section = "Ussd";
    public bool Enabled { get; set; }
    /// <summary>Shared secret appended to the callback URL you register with the gateway (?key=...).</summary>
    public string? CallbackSecret { get; set; }
}

/// <summary>
/// USSD menu (SRS Phase 6) for feature phones and when data is off, in the Africa's Talking callback format:
/// form fields sessionId, serviceCode, phoneNumber, text ("1*0977123456*50"); reply "CON ..." to continue or "END ...".
///
/// Security: the mobile network vouches for phoneNumber (the SIM), so the session is tied to the account with that
/// number. That alone never moves money. Confirming only asks the provider to show its own PIN prompt on the same
/// phone, exactly like the app. Limits, the outstanding-payment block and idempotency all still apply.
/// Going live needs a USSD short code from the operators (through an aggregator such as Africa's Talking).
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/ussd")]
// No per-IP rate limit: every session arrives from the gateway's few IP addresses. The shared secret gates access.
public sealed class UssdController(
    AppDbContext db,
    ITransactionService transactions,
    IMemoryCache cache,
    IAuditService audit,
    Microsoft.Extensions.Options.IOptions<UssdOptions> options) : ControllerBase
{
    private const int MaxChars = 182; // typical USSD screen limit

    [HttpPost("africastalking")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> Callback([FromQuery] string? key, [FromForm] string sessionId, [FromForm] string phoneNumber,
        [FromForm] string? text, CancellationToken ct)
    {
        var opt = options.Value;
        if (!opt.Enabled || string.IsNullOrEmpty(opt.CallbackSecret)) return NotFound();
        if (key is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(opt.CallbackSecret)))
            return Unauthorized();

        if (!Msisdn.TryNormalize(phoneNumber, out var msisdn)) return End("ZeeVoice works with Zambian mobile numbers only.");
        var userId = await db.Users.Where(u => u.PhoneNumber == msisdn).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (userId is not { } uid) return End("This number isn't registered with ZeeVoice. Install the ZeeVoice app to sign up.");

        var steps = string.IsNullOrEmpty(text) ? [] : text.Split('*');
        try
        {
            return steps switch
            {
                [] => await StartAsync(uid, ct),
                ["1"] => Con("Enter the recipient's mobile number:"),
                ["1", var to] => Msisdn.TryNormalize(to, out _) ? Con("Enter the amount in Kwacha:") : End("That isn't a valid Zambian mobile number."),
                ["1", var to, var amt] => await PreviewAsync(uid, sessionId, to, amt, ct),
                ["1", _, _, "1"] => await ConfirmAsync(uid, sessionId, ct),
                ["1", _, _, _] => await CancelAsync(uid, sessionId, ct),
                ["2"] => await LastAsync(uid, ct),
                _ => End("Invalid choice. Please dial again.")
            };
        }
        catch (AppException ex)
        {
            return End(ex.Message);
        }
    }

    private async Task<IActionResult> StartAsync(Guid userId, CancellationToken ct)
    {
        audit.Security(userId, SecurityEventType.UssdSessionStarted);
        await db.SaveChangesAsync(ct);
        return Con("ZeeVoice\n1. Send money\n2. Last payment status");
    }

    private async Task<IActionResult> PreviewAsync(Guid userId, string sessionId, string to, string amountText, CancellationToken ct)
    {
        if (!decimal.TryParse(amountText, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount))
            return End("That isn't a valid amount.");
        var tx = await transactions.PreviewAsync(userId, new PreviewTransactionCommand(TransactionType.Transfer, amount, to), ct);
        cache.Set(CacheKey(sessionId), tx.Id, TransactionRequest_PreviewLifetime);
        var who = tx.RecipientName is { Length: > 0 } n ? $"{n} ({tx.RecipientAccount})" : tx.RecipientAccount;
        return Con($"Send K{tx.Amount:0.00} to {who}?\nFee K{tx.Fee:0.00}. Total K{tx.Total:0.00}\n1. Confirm\n2. Cancel");
    }

    private async Task<IActionResult> ConfirmAsync(Guid userId, string sessionId, CancellationToken ct)
    {
        if (!cache.TryGetValue(CacheKey(sessionId), out Guid txId)) return End("This session expired. Nothing was sent. Please dial again.");
        // One session can confirm one payment: the session id is the idempotency key.
        var tx = await transactions.ConfirmAsync(userId, new ConfirmTransactionCommand(txId, "ussd:" + sessionId, "ussd_session", null), ct);
        cache.Remove(CacheKey(sessionId));
        return tx.Status == "Failed"
            ? End($"Payment failed. {tx.FailureReason}")
            : End($"Approve the payment on the {tx.ProviderCode} prompt that will appear on this phone. You'll get an SMS from your provider when it completes.");
    }

    private async Task<IActionResult> CancelAsync(Guid userId, string sessionId, CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey(sessionId), out Guid txId))
        {
            await transactions.CancelAsync(userId, txId, ct);
            cache.Remove(CacheKey(sessionId));
        }
        return End("Cancelled. Nothing was sent.");
    }

    private async Task<IActionResult> LastAsync(Guid userId, CancellationToken ct)
    {
        var tx = await transactions.GetLatestAsync(userId, ct);
        return tx is null
            ? End("You have no payments yet.")
            : End($"{tx.Status}: K{tx.Amount:0.00} to {tx.RecipientName ?? tx.RecipientAccount} on {tx.CreatedAt:dd MMM HH:mm}.");
    }

    private static readonly TimeSpan TransactionRequest_PreviewLifetime = Domain.Entities.TransactionRequest.PreviewLifetime;
    private static string CacheKey(string sessionId) => "ussd:" + sessionId;
    private ContentResult Con(string s) => Content("CON " + Fit(s), "text/plain");
    private ContentResult End(string s) => Content("END " + Fit(s), "text/plain");
    private static string Fit(string s) => s.Length <= MaxChars - 4 ? s : s[..(MaxChars - 5)] + "…";
}
