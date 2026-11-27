using ZeeVoice.Domain;

namespace ZeeVoice.Application.MobileMoney;

public enum ProviderOutcome { Pending, Succeeded, Failed, Unknown }

/// <param name="ExternalId">Our transaction id. Sent to the provider as its reference (e.g. MTN MoMo X-Reference-Id) so
/// status can always be queried even when the submit call's response was lost.</param>
public sealed record ProviderPaymentRequest(
    Guid ExternalId,
    TransactionType Type,
    decimal Amount,
    string Currency,
    string PayerMsisdn,
    string RecipientAccount,
    string? Reference);

public sealed record ProviderSubmitResult(ProviderOutcome Outcome, string? ProviderReference, string? Message);
public sealed record ProviderStatusResult(ProviderOutcome Outcome, string? ProviderReference, string? Message);
public sealed record RecipientLookupResult(bool Found, string? AccountName);
public sealed record BalanceResult(bool Supported, decimal? Available, string Currency, string? Message);

/// <summary>
/// One implementation per provider (MTN MoMo, Airtel Money, Sandbox, USSD bridge).
/// Implementations must NEVER accept or transmit a PIN: they trigger the provider's own approval prompt
/// (USSD push / provider app) where the customer enters the PIN directly with the provider.
/// </summary>
public interface IPaymentProvider
{
    string Code { get; }
    Task<RecipientLookupResult> LookupRecipientAsync(string account, CancellationToken ct);
    Task<ProviderSubmitResult> SubmitAsync(ProviderPaymentRequest request, CancellationToken ct);
    Task<ProviderStatusResult> GetStatusAsync(Guid externalId, CancellationToken ct);
    Task<BalanceResult> GetBalanceAsync(string payerMsisdn, CancellationToken ct);
    decimal CalculateFee(TransactionType type, decimal amount);
}

public interface IPaymentProviderResolver
{
    IPaymentProvider Get(string code);
    IReadOnlyCollection<string> AvailableCodes { get; }
}

public sealed class PaymentProviderResolver(IEnumerable<IPaymentProvider> providers) : IPaymentProviderResolver
{
    private readonly Dictionary<string, IPaymentProvider> _byCode =
        providers.ToDictionary(p => p.Code, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> AvailableCodes => _byCode.Keys;

    public IPaymentProvider Get(string code) =>
        _byCode.TryGetValue(code, out var p) ? p : throw new Common.BusinessRuleException($"Payment provider '{code}' is not available.", "provider_unavailable");
}
