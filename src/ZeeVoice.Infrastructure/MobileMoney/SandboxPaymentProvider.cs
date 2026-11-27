using System.Collections.Concurrent;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;

namespace ZeeVoice.Infrastructure.MobileMoney;

/// <summary>
/// Deterministic fake provider for development and tests. Mirrors the async "request-to-pay" model used by
/// MTN MoMo / Airtel: submit returns Pending, the customer approves on their phone, the status later resolves.
/// Magic amounts let you exercise each path:
///   ends in .13 -> provider times out (outcome unknown, then succeeds on reconciliation)
///   ends in .66 -> declined
///   otherwise   -> pending, then succeeds on the next status check.
/// Recipient numbers ending in 0000 are "not registered".
/// </summary>
public sealed class SandboxPaymentProvider : IPaymentProvider
{
    private static readonly ConcurrentDictionary<Guid, (ProviderOutcome Outcome, string Ref)> State = new();

    public string Code => "SANDBOX";

    public Task<RecipientLookupResult> LookupRecipientAsync(string account, CancellationToken ct) =>
        Task.FromResult(account.EndsWith("0000") ? new RecipientLookupResult(false, null) : new RecipientLookupResult(true, "Sandbox Customer " + account[^4..]));

    public Task<ProviderSubmitResult> SubmitAsync(ProviderPaymentRequest r, CancellationToken ct)
    {
        var cents = (int)(r.Amount * 100 % 100);
        var reference = "SBX" + r.ExternalId.ToString("N")[..10].ToUpperInvariant();
        switch (cents)
        {
            case 13:
                State[r.ExternalId] = (ProviderOutcome.Succeeded, reference);
                throw new TimeoutException("Sandbox simulated timeout.");
            case 66:
                State[r.ExternalId] = (ProviderOutcome.Failed, reference);
                return Task.FromResult(new ProviderSubmitResult(ProviderOutcome.Failed, reference, "Insufficient funds (sandbox)."));
            default:
                State[r.ExternalId] = (ProviderOutcome.Succeeded, reference);
                return Task.FromResult(new ProviderSubmitResult(ProviderOutcome.Pending, reference, "Awaiting customer approval."));
        }
    }

    public Task<ProviderStatusResult> GetStatusAsync(Guid externalId, CancellationToken ct) =>
        Task.FromResult(State.TryGetValue(externalId, out var s)
            ? new ProviderStatusResult(s.Outcome, s.Ref, s.Outcome == ProviderOutcome.Failed ? "Insufficient funds (sandbox)." : null)
            : new ProviderStatusResult(ProviderOutcome.Failed, null, "Transaction not found at provider."));

    public Task<BalanceResult> GetBalanceAsync(string payerMsisdn, CancellationToken ct) =>
        Task.FromResult(new BalanceResult(true, 1234.50m, "ZMW", null));

    public decimal CalculateFee(TransactionType type, decimal amount) =>
        type == TransactionType.Transfer ? Math.Min(Math.Round(amount * 0.01m, 2), 25m) : 0m;
}
