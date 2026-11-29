using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZeeVoice.Infrastructure.Persistence;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;

namespace ZeeVoice.Infrastructure.MobileMoney;

/// <summary>Status of one provider leg (a collection or a disbursement).</summary>
public enum LegStatus { Pending, Succeeded, Failed, NotFound }

public sealed record LegResult(LegStatus Status, string? ProviderReference, string? Message);

/// <summary>
/// Common flow for provider open APIs where ZeeVoice acts as the merchant:
///   1. Collection: "request to pay" from the customer's wallet. The PROVIDER prompts the customer for their PIN on
///      their own phone (USSD push). The PIN never touches ZeeVoice.
///   2. Disbursement: once the collection succeeds, pay the recipient from the merchant wallet.
/// Each leg is keyed by an id derived from our transaction id, so the provider rejects or dedupes a repeated call
/// instead of paying twice, and status can always be queried even if a response was lost.
/// The status check drives the second leg, so reconciliation polling (or a callback) moves the payment forward.
/// </summary>
public abstract class TwoLegProvider(IServiceScopeFactory scopes, ILogger logger) : IPaymentProvider
{
    public abstract string Code { get; }
    protected abstract string Currency { get; }

    protected abstract Task<LegResult> RequestCollectionAsync(Guid collectionId, decimal amount, string payerMsisdn, string note, CancellationToken ct);
    protected abstract Task<LegResult> GetCollectionAsync(Guid collectionId, CancellationToken ct);
    protected abstract Task<LegResult> RequestDisbursementAsync(Guid disbursementId, decimal amount, string payeeMsisdn, string note, CancellationToken ct);
    protected abstract Task<LegResult> GetDisbursementAsync(Guid disbursementId, CancellationToken ct);

    public abstract Task<RecipientLookupResult> LookupRecipientAsync(string account, CancellationToken ct);
    public abstract decimal CalculateFee(TransactionType type, decimal amount);

    /// <summary>The open APIs report the merchant's balance, not the customer's, so customer balance is not available.</summary>
    public virtual Task<BalanceResult> GetBalanceAsync(string payerMsisdn, CancellationToken ct) =>
        Task.FromResult(new BalanceResult(false, null, Currency,
            "Your provider doesn't share your balance with apps. Dial your provider's menu to check it."));

    public async Task<ProviderSubmitResult> SubmitAsync(ProviderPaymentRequest r, CancellationToken ct)
    {
        if (r.Type != TransactionType.Transfer)
            return new ProviderSubmitResult(ProviderOutcome.Failed, null,
                $"{Code} supports transfers only through this app for now. Use your provider's menu for {r.Type}.");

        var total = r.Amount + CalculateFee(r.Type, r.Amount);
        var leg = await RequestCollectionAsync(CollectionId(r.ExternalId), total, r.PayerMsisdn, Note(r), ct);
        return leg.Status switch
        {
            LegStatus.Failed => new ProviderSubmitResult(ProviderOutcome.Failed, leg.ProviderReference, leg.Message),
            _ => new ProviderSubmitResult(ProviderOutcome.Pending, leg.ProviderReference, "Awaiting customer approval on the provider prompt.")
        };
    }

    public async Task<ProviderStatusResult> GetStatusAsync(Guid externalId, CancellationToken ct)
    {
        var collection = await GetCollectionAsync(CollectionId(externalId), ct);
        switch (collection.Status)
        {
            case LegStatus.Pending: return new(ProviderOutcome.Pending, collection.ProviderReference, null);
            case LegStatus.Failed: return new(ProviderOutcome.Failed, collection.ProviderReference, collection.Message ?? "The payment was not approved.");
            case LegStatus.NotFound: return new(ProviderOutcome.Failed, null, "The provider has no record of this payment, so nothing was taken.");
        }

        // Customer approved and was debited: make sure the recipient gets paid.
        var payoutId = DisbursementId(externalId);
        var payout = await GetDisbursementAsync(payoutId, ct);
        if (payout.Status == LegStatus.NotFound)
        {
            var r = await LoadRequestAsync(externalId, ct);
            if (r is null)
            {
                // Can't rebuild the payout safely. Stay Unknown so the transaction stays Uncertain, blocks new
                // payments, and shows up for operations to settle by hand.
                logger.LogCritical("{Provider}: collection {Id} succeeded but the transaction record was not found. Settle manually.", Code, externalId);
                return new(ProviderOutcome.Unknown, collection.ProviderReference, "Payment received; payout is being checked.");
            }
            payout = await RequestDisbursementAsync(payoutId, r.Amount, r.RecipientAccount, Note(r), ct);
            if (payout.Status == LegStatus.NotFound) payout = payout with { Status = LegStatus.Pending };
        }

        switch (payout.Status)
        {
            case LegStatus.Succeeded:
                return new(ProviderOutcome.Succeeded, payout.ProviderReference ?? collection.ProviderReference, null);
            case LegStatus.Failed:
                // The customer was debited but the recipient was not paid. Never report this as a clean failure:
                // keep it Unknown so it is reconciled and refunded by operations, and alert loudly.
                logger.LogCritical("{Provider}: collection {Id} succeeded but the payout failed ({Message}). Refund or retry required.",
                    Code, externalId, payout.Message);
                return new(ProviderOutcome.Unknown, collection.ProviderReference,
                    "Your provider took the payment but the transfer to the recipient failed. Our team will refund or complete it.");
            default:
                return new(ProviderOutcome.Pending, collection.ProviderReference, null);
        }
    }

    /// <summary>Amount and recipient come from our own stored transaction, never from the provider's response.</summary>
    private async Task<ProviderPaymentRequest?> LoadRequestAsync(Guid externalId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tx = await db.TransactionRequests.AsNoTracking().FirstOrDefaultAsync(t => t.Id == externalId && t.ProviderCode == Code, ct);
        if (tx is null) return null;
        var payer = await db.Users.Where(u => u.Id == tx.UserId).Select(u => u.PhoneNumber).FirstOrDefaultAsync(ct);
        return new ProviderPaymentRequest(tx.Id, tx.Type, tx.Amount, tx.Currency, payer ?? "", tx.RecipientAccount, tx.Reference);
    }

    private static string Note(ProviderPaymentRequest r) => string.IsNullOrWhiteSpace(r.Reference) ? "ZeeVoice transfer" : r.Reference!;

    /// <summary>The collection uses our transaction id; the payout uses a stable id derived from it.</summary>
    protected static Guid CollectionId(Guid externalId) => externalId;

    protected static Guid DisbursementId(Guid externalId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("zeevoice-payout:" + externalId.ToString("N")));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50); // version 5-style
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>"+260971234567" -> "260971234567".</summary>
    protected static string InternationalDigits(string e164) => e164.TrimStart('+');

    /// <summary>"+260971234567" -> "971234567" (Airtel wants the number without the country code).</summary>
    protected static string NationalDigits(string e164) => e164.StartsWith("+260") ? e164[4..] : e164.TrimStart('+');
}
