using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.Common;
using ZeeVoice.Application.Notifications;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Common;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Application.MobileMoney;

public interface ITransactionService
{
    Task<TransactionDto> PreviewAsync(Guid userId, PreviewTransactionCommand cmd, CancellationToken ct = default);
    Task<TransactionDto> ConfirmAsync(Guid userId, ConfirmTransactionCommand cmd, CancellationToken ct = default);
    Task<TransactionDto> CancelAsync(Guid userId, Guid transactionId, CancellationToken ct = default);
    Task<TransactionDto> GetAsync(Guid userId, Guid transactionId, CancellationToken ct = default);
    Task<IReadOnlyList<TransactionDto>> ListAsync(Guid userId, int skip, int take, CancellationToken ct = default);
    Task<TransactionDto?> GetLatestAsync(Guid userId, CancellationToken ct = default);
    Task ApplyProviderCallbackAsync(string providerCode, Guid externalId, ProviderOutcome outcome, string? providerReference, string? message, CancellationToken ct = default);
    Task<TransactionDto> ReconcileAsync(Guid transactionId, CancellationToken ct = default);
    Task<int> ReconcileOutstandingAsync(TimeSpan olderThan, CancellationToken ct = default);
}

public sealed class TransactionService(
    IAppDbContext db,
    IPaymentProviderResolver providers,
    IAuditService audit,
    INotificationService notifications,
    IUserDirectory users,
    IPayeeService payees,
    IRealtimeNotifier realtime,
    TimeProvider clock,
    ILogger<TransactionService> logger) : ITransactionService
{
    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task<TransactionDto> PreviewAsync(Guid userId, PreviewTransactionCommand cmd, CancellationToken ct = default)
    {
        await EnsureNoOutstandingAsync(userId, excludeId: null, ct);

        if (cmd.Amount <= 0) throw new AppValidationException("The amount must be greater than zero.");
        if (decimal.Round(cmd.Amount, 2) != cmd.Amount) throw new AppValidationException("The amount can have at most two decimal places.");

        var settings = await db.AssistantSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId, ct);
        var limit = settings?.TransactionLimit ?? 5000m;
        if (cmd.Amount > limit)
            throw new BusinessRuleException($"K{cmd.Amount:0.00} is above your transaction limit of K{limit:0.00}. You can change it in Security settings.", "limit_exceeded");

        var providerCode = cmd.ProviderCode ?? settings?.DefaultPaymentProvider
            ?? throw new AppValidationException("Which mobile money provider should I use?");
        var providerRow = await db.PaymentProviders.AsNoTracking().FirstOrDefaultAsync(p => p.Code == providerCode && p.Enabled, ct)
            ?? throw new BusinessRuleException($"Payment provider '{providerCode}' is not available.", "provider_unavailable");
        if (cmd.Amount < providerRow.MinAmount || cmd.Amount > providerRow.MaxAmount)
            throw new BusinessRuleException($"{providerRow.DisplayName} accepts amounts between K{providerRow.MinAmount:0.00} and K{providerRow.MaxAmount:0.00}.", "provider_limit");

        var provider = providers.Get(providerCode);

        string recipient;
        string? recipientName = cmd.RecipientName;
        if (cmd.Type is TransactionType.Transfer or TransactionType.Airtime)
        {
            if (!Msisdn.TryNormalize(cmd.Recipient, out var e164))
                throw new AppValidationException($"'{cmd.Recipient}' is not a valid Zambian mobile number.");
            recipient = e164;
            var lookup = await provider.LookupRecipientAsync(recipient, ct);
            if (cmd.Type == TransactionType.Transfer && !lookup.Found)
                throw new BusinessRuleException($"{recipient} is not registered for {providerRow.DisplayName}.", "recipient_not_found");
            recipientName = lookup.AccountName ?? recipientName; // provider-registered name wins: user can spot a wrong number
        }
        else
        {
            if (string.IsNullOrWhiteSpace(cmd.Recipient)) throw new AppValidationException("An account or merchant number is required.");
            recipient = cmd.Recipient.Trim();
        }

        var tx = new TransactionRequest
        {
            UserId = userId,
            ConversationId = cmd.ConversationId,
            Type = cmd.Type,
            ProviderCode = provider.Code,
            Amount = cmd.Amount,
            Fee = provider.CalculateFee(cmd.Type, cmd.Amount),
            RecipientAccount = recipient,
            RecipientName = recipientName,
            Reference = cmd.Reference,
            PreviewExpiresAt = Now + TransactionRequest.PreviewLifetime
        };
        db.TransactionRequests.Add(tx);
        audit.Record(userId, "transaction.previewed", nameof(TransactionRequest), tx.Id.ToString(),
            new { tx.Type, tx.Amount, tx.Fee, tx.ProviderCode, tx.RecipientAccount });
        await db.SaveChangesAsync(ct);
        return TransactionDto.From(tx);
    }

    public async Task<TransactionDto> ConfirmAsync(Guid userId, ConfirmTransactionCommand cmd, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cmd.IdempotencyKey) || cmd.IdempotencyKey.Length > 100)
            throw new AppValidationException("A valid Idempotency-Key is required.");

        // Idempotent replay: the same key always returns the same transaction and never pays twice.
        var replay = await db.TransactionRequests.FirstOrDefaultAsync(t => t.UserId == userId && t.IdempotencyKey == cmd.IdempotencyKey, ct);
        if (replay is not null)
        {
            if (replay.Id != cmd.TransactionId)
                throw new BusinessRuleException("This Idempotency-Key was already used for a different transaction.", "idempotency_conflict");
            return TransactionDto.From(replay);
        }

        var tx = await LoadOwnedAsync(userId, cmd.TransactionId, ct);
        await EnsureNoOutstandingAsync(userId, excludeId: tx.Id, ct);

        try
        {
            tx.Confirm(cmd.IdempotencyKey, cmd.ApprovalMethod, cmd.DeviceId, Now);
        }
        catch (DomainException ex)
        {
            await db.SaveChangesAsync(ct); // persist Expired state if that is what happened
            throw new BusinessRuleException(ex.Message, "invalid_state");
        }

        audit.Record(userId, "transaction.confirmed", nameof(TransactionRequest), tx.Id.ToString(), new { cmd.ApprovalMethod, cmd.DeviceId });
        // Persist the Confirmed state BEFORE calling the provider so a crash mid-call leaves a reconcilable record.
        // The unique (UserId, IdempotencyKey) index rejects a concurrent double-confirm here.
        await db.SaveChangesAsync(ct);

        var provider = providers.Get(tx.ProviderCode);
        var payer = await users.GetPhoneNumberAsync(userId, ct)
            ?? throw new BusinessRuleException("Add your mobile money number to your profile first.", "payer_missing");

        try
        {
            var result = await provider.SubmitAsync(
                new ProviderPaymentRequest(tx.Id, tx.Type, tx.Amount, tx.Currency, payer, tx.RecipientAccount, tx.Reference), ct);
            await ApplyOutcomeAsync(tx, result.Outcome, result.ProviderReference, result.Message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Timeout / network loss: we do NOT know whether money moved. Mark uncertain; reconciliation decides.
            logger.LogWarning(ex, "Provider submit for transaction {TransactionId} had an unknown outcome", tx.Id);
            tx.MarkUncertain("The provider did not respond in time.", Now);
            audit.Record(userId, "transaction.uncertain", nameof(TransactionRequest), tx.Id.ToString(), new { error = ex.GetType().Name });
            await db.SaveChangesAsync(CancellationToken.None);
        }

        return TransactionDto.From(tx);
    }

    public async Task<TransactionDto> CancelAsync(Guid userId, Guid transactionId, CancellationToken ct = default)
    {
        var tx = await LoadOwnedAsync(userId, transactionId, ct);
        try { tx.Cancel(Now); }
        catch (DomainException ex) { throw new BusinessRuleException(ex.Message, "invalid_state"); }
        audit.Record(userId, "transaction.cancelled", nameof(TransactionRequest), tx.Id.ToString());
        await db.SaveChangesAsync(ct);
        return TransactionDto.From(tx);
    }

    public async Task<TransactionDto> GetAsync(Guid userId, Guid transactionId, CancellationToken ct = default)
    {
        var tx = await LoadOwnedAsync(userId, transactionId, ct);
        return TransactionDto.From(tx);
    }

    public async Task<IReadOnlyList<TransactionDto>> ListAsync(Guid userId, int skip, int take, CancellationToken ct = default)
    {
        var rows = await db.TransactionRequests.AsNoTracking()
            .Where(t => t.UserId == userId && t.Status != TransactionStatus.Previewed && t.Status != TransactionStatus.Expired)
            .OrderByDescending(t => t.CreatedAt).Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 100))
            .ToListAsync(ct);
        return rows.Select(TransactionDto.From).ToList();
    }

    public async Task<TransactionDto?> GetLatestAsync(Guid userId, CancellationToken ct = default)
    {
        var tx = await db.TransactionRequests.AsNoTracking()
            .Where(t => t.UserId == userId && t.Status != TransactionStatus.Previewed && t.Status != TransactionStatus.Expired)
            .OrderByDescending(t => t.CreatedAt).FirstOrDefaultAsync(ct);
        return tx is null ? null : TransactionDto.From(tx);
    }

    public async Task ApplyProviderCallbackAsync(string providerCode, Guid externalId, ProviderOutcome outcome, string? providerReference, string? message, CancellationToken ct = default)
    {
        var tx = await db.TransactionRequests.FirstOrDefaultAsync(t => t.Id == externalId && t.ProviderCode == providerCode, ct)
            ?? throw new NotFoundException("Transaction");
        audit.Record(tx.UserId, "transaction.callback", nameof(TransactionRequest), tx.Id.ToString(), new { outcome, providerReference });
        await ApplyOutcomeAsync(tx, outcome, providerReference, message, ct);
    }

    public async Task<TransactionDto> ReconcileAsync(Guid transactionId, CancellationToken ct = default)
    {
        var tx = await db.TransactionRequests.FirstOrDefaultAsync(t => t.Id == transactionId, ct) ?? throw new NotFoundException("Transaction");
        if (!tx.IsOutcomeUnknown) return TransactionDto.From(tx);

        tx.ReconciliationAttempts++;
        try
        {
            var status = await providers.Get(tx.ProviderCode).GetStatusAsync(tx.Id, ct);
            audit.Record(tx.UserId, "transaction.reconciled", nameof(TransactionRequest), tx.Id.ToString(), new { status.Outcome, tx.ReconciliationAttempts });
            await ApplyOutcomeAsync(tx, status.Outcome, status.ProviderReference, status.Message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Reconciliation attempt {Attempt} failed for {TransactionId}", tx.ReconciliationAttempts, tx.Id);
            await db.SaveChangesAsync(ct);
        }
        return TransactionDto.From(tx);
    }

    public async Task<int> ReconcileOutstandingAsync(TimeSpan olderThan, CancellationToken ct = default)
    {
        var cutoff = Now - olderThan;
        var ids = await db.TransactionRequests.AsNoTracking()
            .Where(t => (t.Status == TransactionStatus.Confirmed || t.Status == TransactionStatus.Submitted || t.Status == TransactionStatus.Uncertain)
                        && (t.UpdatedAt ?? t.CreatedAt) < cutoff)
            .OrderBy(t => t.CreatedAt).Select(t => t.Id).Take(50).ToListAsync(ct);
        foreach (var id in ids) await ReconcileAsync(id, ct);
        return ids.Count;
    }

    private async Task ApplyOutcomeAsync(TransactionRequest tx, ProviderOutcome outcome, string? providerReference, string? message, CancellationToken ct)
    {
        var wasUnknown = tx.IsOutcomeUnknown;
        var before = tx.Status;
        switch (outcome)
        {
            case ProviderOutcome.Pending:
                if (tx.Status == TransactionStatus.Confirmed) tx.MarkSubmitted(providerReference ?? tx.Id.ToString(), Now);
                break;
            case ProviderOutcome.Succeeded:
                tx.MarkSucceeded(providerReference, Now);
                break;
            case ProviderOutcome.Failed:
                tx.MarkFailed(message ?? "The provider declined the transaction.", Now);
                break;
            case ProviderOutcome.Unknown:
                if (tx.IsOutcomeUnknown) tx.MarkUncertain(message ?? "Status unknown.", Now);
                break;
        }
        if (before != TransactionStatus.Succeeded && tx.Status == TransactionStatus.Succeeded)
            await payees.RecordSuccessfulTransferAsync(tx, ct);
        await db.SaveChangesAsync(ct);

        if (before != tx.Status)
        {
            // Lets the app update the confirm card live instead of polling. Best effort: the app still polls slowly as a fallback.
            try { await realtime.SendToUserAsync(tx.UserId, "transaction", TransactionDto.From(tx), ct); }
            catch (Exception ex) { logger.LogWarning(ex, "Real-time transaction update failed for {TransactionId}", tx.Id); }
        }

        if (wasUnknown && tx.IsTerminal)
        {
            var dto = TransactionDto.From(tx);
            var type = tx.Status == TransactionStatus.Succeeded ? NotificationType.TransactionSucceeded : NotificationType.TransactionFailed;
            await notifications.NotifyAsync(tx.UserId, type,
                tx.Status == TransactionStatus.Succeeded ? "Payment successful" : "Payment failed",
                dto.SpokenSummary, tx.Id.ToString(), ct);
        }
    }

    /// <summary>SRS §9: an uncertain transaction must be reconciled before another payment is submitted.</summary>
    private async Task EnsureNoOutstandingAsync(Guid userId, Guid? excludeId, CancellationToken ct)
    {
        var outstanding = await db.TransactionRequests.AsNoTracking()
            .Where(t => t.UserId == userId && t.Id != excludeId &&
                        (t.Status == TransactionStatus.Confirmed || t.Status == TransactionStatus.Submitted || t.Status == TransactionStatus.Uncertain))
            .OrderByDescending(t => t.CreatedAt).FirstOrDefaultAsync(ct);
        if (outstanding is not null)
            throw new BusinessRuleException(
                $"Your earlier payment of K{outstanding.Amount:0.00} to {outstanding.RecipientName ?? outstanding.RecipientAccount} is still being confirmed. " +
                "I can't start a new payment until it completes.", "transaction_outstanding");
    }

    private async Task<TransactionRequest> LoadOwnedAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var tx = await db.TransactionRequests.Include(t => t.Approvals).FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId, ct)
                 ?? throw new NotFoundException("Transaction");
        tx.ExpireIfStale(Now);
        return tx;
    }
}

/// <summary>Read access to user-profile data owned by Identity (Infrastructure).</summary>
public interface IUserDirectory
{
    Task<string?> GetPhoneNumberAsync(Guid userId, CancellationToken ct);
}
