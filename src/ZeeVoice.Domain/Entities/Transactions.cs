using ZeeVoice.Domain.Common;

namespace ZeeVoice.Domain.Entities;

/// <summary>
/// A financial request and its lifecycle. There is deliberately no PIN or credential field:
/// PIN entry happens on the provider's own secure interface (USSD push / provider app).
/// </summary>
public class TransactionRequest : Entity
{
    public static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(5);

    public Guid UserId { get; set; }
    public Guid? ConversationId { get; set; }
    public TransactionType Type { get; set; }
    public required string ProviderCode { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "ZMW";
    public decimal Fee { get; set; }
    /// <summary>Normalised MSISDN (+260...), account or bill reference.</summary>
    public required string RecipientAccount { get; set; }
    public string? RecipientName { get; set; }
    public string? Reference { get; set; }

    public TransactionStatus Status { get; private set; } = TransactionStatus.Previewed;
    public DateTimeOffset PreviewExpiresAt { get; set; }
    /// <summary>Client-supplied key on confirm, unique per user. Retries with the same key never pay twice.</summary>
    public string? IdempotencyKey { get; private set; }
    public string? ProviderReference { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public int ReconciliationAttempts { get; set; }

    public List<TransactionApproval> Approvals { get; set; } = [];

    public bool IsTerminal => Status is TransactionStatus.Succeeded or TransactionStatus.Failed
        or TransactionStatus.Cancelled or TransactionStatus.Expired;

    /// <summary>A transaction whose outcome we do not yet know. Blocks new payments until reconciled.</summary>
    public bool IsOutcomeUnknown => Status is TransactionStatus.Confirmed or TransactionStatus.Submitted
        or TransactionStatus.Uncertain;

    public void Confirm(string idempotencyKey, string approvalMethod, Guid? deviceId, DateTimeOffset now)
    {
        if (Status != TransactionStatus.Previewed)
            throw new DomainException($"Transaction cannot be confirmed from state {Status}.");
        if (now > PreviewExpiresAt)
        {
            Status = TransactionStatus.Expired;
            throw new DomainException("The transaction preview has expired. Please start again.");
        }
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new DomainException("An idempotency key is required.");

        IdempotencyKey = idempotencyKey;
        ConfirmedAt = now;
        Status = TransactionStatus.Confirmed;
        Approvals.Add(new TransactionApproval { TransactionRequestId = Id, Method = approvalMethod, UserDeviceId = deviceId, ApprovedAt = now });
        Touch(now);
    }

    public void MarkSubmitted(string providerReference, DateTimeOffset now)
    {
        if (Status != TransactionStatus.Confirmed)
            throw new DomainException($"Transaction cannot be submitted from state {Status}.");
        ProviderReference = providerReference;
        Status = TransactionStatus.Submitted;
        Touch(now);
    }

    /// <summary>Provider call outcome unknown (timeout, 5xx, network loss). Must be reconciled before any new payment.</summary>
    public void MarkUncertain(string reason, DateTimeOffset now)
    {
        if (Status is not (TransactionStatus.Confirmed or TransactionStatus.Submitted or TransactionStatus.Uncertain))
            throw new DomainException($"Transaction cannot become uncertain from state {Status}.");
        FailureReason = reason;
        Status = TransactionStatus.Uncertain;
        Touch(now);
    }

    public void MarkSucceeded(string? providerReference, DateTimeOffset now)
    {
        if (!IsOutcomeUnknown)
        {
            if (Status == TransactionStatus.Succeeded) return; // duplicate webhook: idempotent
            throw new DomainException($"Transaction cannot succeed from state {Status}.");
        }
        ProviderReference ??= providerReference;
        FailureReason = null;
        Status = TransactionStatus.Succeeded;
        CompletedAt = now;
        Touch(now);
    }

    public void MarkFailed(string reason, DateTimeOffset now)
    {
        if (!IsOutcomeUnknown)
        {
            if (Status == TransactionStatus.Failed) return;
            throw new DomainException($"Transaction cannot fail from state {Status}.");
        }
        FailureReason = reason;
        Status = TransactionStatus.Failed;
        CompletedAt = now;
        Touch(now);
    }

    public void Cancel(DateTimeOffset now)
    {
        if (Status != TransactionStatus.Previewed)
            throw new DomainException("Only a transaction that has not been confirmed can be cancelled.");
        Status = TransactionStatus.Cancelled;
        Touch(now);
    }

    public void ExpireIfStale(DateTimeOffset now)
    {
        if (Status == TransactionStatus.Previewed && now > PreviewExpiresAt)
        {
            Status = TransactionStatus.Expired;
            Touch(now);
        }
    }

    private void Touch(DateTimeOffset now) => UpdatedAt = now;
}

public class TransactionApproval : Entity
{
    public Guid TransactionRequestId { get; set; }
    /// <summary>How the user confirmed in-app, e.g. "biometric", "device_credential", "voice+tap".</summary>
    public required string Method { get; set; }
    public Guid? UserDeviceId { get; set; }
    public DateTimeOffset ApprovedAt { get; set; }
}

/// <summary>Non-secret provider metadata. API keys/secrets live in the secrets store (Key Vault / user-secrets).</summary>
public class PaymentProvider : Entity
{
    public required string Code { get; set; }          // e.g. "MTN_ZM", "AIRTEL_ZM", "SANDBOX"
    public required string DisplayName { get; set; }
    public bool Enabled { get; set; } = true;
    public bool SupportsApi { get; set; }
    public bool SupportsUssd { get; set; }
    public string? MsisdnPrefixes { get; set; }        // comma-separated, e.g. "+26096,+26076"
    public decimal MinAmount { get; set; } = 1m;
    public decimal MaxAmount { get; set; } = 10000m;
}
