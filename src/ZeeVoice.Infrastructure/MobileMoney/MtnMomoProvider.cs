using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;

namespace ZeeVoice.Infrastructure.MobileMoney;

public sealed class MomoProductCredentials
{
    /// <summary>Ocp-Apim-Subscription-Key for this product (Collection or Disbursement).</summary>
    public string? SubscriptionKey { get; set; }
    /// <summary>API user id (a UUID you create, or that MTN issues in production).</summary>
    public string? ApiUser { get; set; }
    public string? ApiKey { get; set; }
    public bool IsConfigured => !string.IsNullOrWhiteSpace(SubscriptionKey) && !string.IsNullOrWhiteSpace(ApiUser) && !string.IsNullOrWhiteSpace(ApiKey);
}

public sealed class MtnMomoOptions
{
    public const string Section = "Payments:MtnMomo";
    /// <summary>https://sandbox.momodeveloper.mtn.com for testing; MTN gives the production URL at go-live.</summary>
    public string BaseUrl { get; set; } = "https://sandbox.momodeveloper.mtn.com";
    /// <summary>"sandbox" for testing; "mtnzambia" in production (confirm with MTN).</summary>
    public string TargetEnvironment { get; set; } = "sandbox";
    /// <summary>The sandbox only accepts EUR. Production in Zambia is ZMW.</summary>
    public string Currency { get; set; } = "ZMW";
    public MomoProductCredentials Collection { get; set; } = new();
    public MomoProductCredentials Disbursement { get; set; } = new();
    /// <summary>ZeeVoice's service fee on transfers, as a fraction (0.01 = 1%), capped at <see cref="FeeCap"/>.</summary>
    public decimal FeeRate { get; set; } = 0.01m;
    public decimal FeeCap { get; set; } = 25m;
    public int TimeoutSeconds { get; set; } = 25;

    public bool IsConfigured => Collection.IsConfigured && Disbursement.IsConfigured;
}

/// <summary>
/// MTN Mobile Money Open API (momodeveloper.mtn.com): Collection "request to pay" + Disbursement "transfer".
/// Endpoints follow the published v1_0 API. Check them against MTN's current documentation when you receive
/// production credentials, and run the sandbox flow end to end before enabling the MTN_ZM provider.
/// </summary>
public sealed class MtnMomoProvider(HttpClient http, IOptions<MtnMomoOptions> options, IServiceScopeFactory scopes, ILogger<MtnMomoProvider> logger)
    : TwoLegProvider(scopes, logger)
{
    private readonly MtnMomoOptions _opt = options.Value;
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static readonly Dictionary<string, (string Token, DateTimeOffset Expires)> Tokens = new();

    public override string Code => "MTN_ZM";
    protected override string Currency => _opt.Currency;

    public override decimal CalculateFee(TransactionType type, decimal amount) =>
        type == TransactionType.Transfer ? Math.Min(Math.Round(amount * _opt.FeeRate, 2), _opt.FeeCap) : 0m;

    public override async Task<RecipientLookupResult> LookupRecipientAsync(string account, CancellationToken ct)
    {
        var msisdn = InternationalDigits(account);
        using var active = await SendAsync("disbursement", HttpMethod.Get, $"disbursement/v1_0/accountholder/msisdn/{msisdn}/active", null, null, ct);
        if (active.StatusCode == HttpStatusCode.NotFound) return new(false, null);
        active.EnsureSuccessStatusCode();
        using (var doc = JsonDocument.Parse(await active.Content.ReadAsStringAsync(ct)))
            if (!doc.RootElement.TryGetProperty("result", out var r) || !r.GetBoolean()) return new(false, null);

        // The registered name lets the user spot a wrong number before confirming. Not every account exposes it.
        using var info = await SendAsync("disbursement", HttpMethod.Get, $"disbursement/v1_0/accountholder/msisdn/{msisdn}/basicuserinfo", null, null, ct);
        if (!info.IsSuccessStatusCode) return new(true, null);
        using var infoDoc = JsonDocument.Parse(await info.Content.ReadAsStringAsync(ct));
        var root = infoDoc.RootElement;
        var name = string.Join(' ', new[] { "given_name", "family_name" }
            .Select(p => root.TryGetProperty(p, out var v) ? v.GetString() : null).Where(s => !string.IsNullOrWhiteSpace(s)));
        return new(true, name.Length > 0 ? name : null);
    }

    protected override Task<LegResult> RequestCollectionAsync(Guid id, decimal amount, string payer, string note, CancellationToken ct) =>
        CreateAsync("collection", "collection/v1_0/requesttopay", id, new
        {
            amount = amount.ToString("0.##", CultureInfo.InvariantCulture),
            currency = _opt.Currency,
            externalId = id.ToString(),
            payer = new { partyIdType = "MSISDN", partyId = InternationalDigits(payer) },
            payerMessage = Trim(note),
            payeeNote = Trim(note)
        }, ct);

    protected override Task<LegResult> GetCollectionAsync(Guid id, CancellationToken ct) =>
        StatusAsync("collection", $"collection/v1_0/requesttopay/{id}", ct);

    protected override Task<LegResult> RequestDisbursementAsync(Guid id, decimal amount, string payee, string note, CancellationToken ct) =>
        CreateAsync("disbursement", "disbursement/v1_0/transfer", id, new
        {
            amount = amount.ToString("0.##", CultureInfo.InvariantCulture),
            currency = _opt.Currency,
            externalId = id.ToString(),
            payee = new { partyIdType = "MSISDN", partyId = InternationalDigits(payee) },
            payerMessage = Trim(note),
            payeeNote = Trim(note)
        }, ct);

    protected override Task<LegResult> GetDisbursementAsync(Guid id, CancellationToken ct) =>
        StatusAsync("disbursement", $"disbursement/v1_0/transfer/{id}", ct);

    private async Task<LegResult> CreateAsync(string product, string path, Guid referenceId, object body, CancellationToken ct)
    {
        using var res = await SendAsync(product, HttpMethod.Post, path, body, referenceId, ct);
        // 202 = accepted. 409 = this X-Reference-Id was already used, i.e. our earlier call got through: query it.
        if (res.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict) return new(LegStatus.Pending, referenceId.ToString(), null);
        var err = await res.Content.ReadAsStringAsync(ct);
        if ((int)res.StatusCode is >= 400 and < 500)
            return new(LegStatus.Failed, referenceId.ToString(), MapReason(err) ?? "MTN rejected the request.");
        logger.LogWarning("MTN {Product} create returned {Status}", product, (int)res.StatusCode);
        throw new HttpRequestException($"MTN {product} returned {(int)res.StatusCode}."); // outcome unknown -> Uncertain
    }

    private async Task<LegResult> StatusAsync(string product, string path, CancellationToken ct)
    {
        using var res = await SendAsync(product, HttpMethod.Get, path, null, null, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return new(LegStatus.NotFound, null, null);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var status = root.TryGetProperty("status", out var s) ? s.GetString() : null;
        var reference = root.TryGetProperty("financialTransactionId", out var f) ? f.GetString() : null;
        return status switch
        {
            "SUCCESSFUL" => new(LegStatus.Succeeded, reference, null),
            "FAILED" or "REJECTED" or "TIMEOUT" => new(LegStatus.Failed, reference, MapReason(root.GetRawText()) ?? "The payment was not approved."),
            _ => new(LegStatus.Pending, reference, null) // PENDING, CREATED, ONGOING
        };
    }

    private async Task<HttpResponseMessage> SendAsync(string product, HttpMethod method, string path, object? body, Guid? referenceId, CancellationToken ct)
    {
        var creds = product == "collection" ? _opt.Collection : _opt.Disbursement;
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(product, creds, ct));
        req.Headers.Add("Ocp-Apim-Subscription-Key", creds.SubscriptionKey);
        req.Headers.Add("X-Target-Environment", _opt.TargetEnvironment);
        if (referenceId is { } id) req.Headers.Add("X-Reference-Id", id.ToString());
        if (body is not null) req.Content = JsonContent.Create(body);
        return await http.SendAsync(req, ct);
    }

    private async Task<string> TokenAsync(string product, MomoProductCredentials creds, CancellationToken ct)
    {
        await TokenLock.WaitAsync(ct);
        try
        {
            if (Tokens.TryGetValue(product, out var t) && t.Expires > DateTimeOffset.UtcNow.AddMinutes(1)) return t.Token;
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{product}/token/");
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{creds.ApiUser}:{creds.ApiKey}")));
            req.Headers.Add("Ocp-Apim-Subscription-Key", creds.SubscriptionKey);
            req.Content = new StringContent("");
            using var res = await http.SendAsync(req, ct);
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var token = doc.RootElement.GetProperty("access_token").GetString()!;
            var seconds = doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;
            Tokens[product] = (token, DateTimeOffset.UtcNow.AddSeconds(seconds));
            return token;
        }
        finally { TokenLock.Release(); }
    }

    /// <summary>Turns MTN reason codes into something the assistant can say. Raw provider text is never shown.</summary>
    private static string? MapReason(string json)
    {
        if (json.Contains("NOT_ENOUGH_FUNDS")) return "There isn't enough money in the MoMo wallet.";
        if (json.Contains("PAYER_NOT_FOUND") || json.Contains("PAYEE_NOT_FOUND")) return "That MoMo account was not found.";
        if (json.Contains("APPROVAL_REJECTED") || json.Contains("REJECTED")) return "The payment was declined on the phone.";
        if (json.Contains("EXPIRED") || json.Contains("TIMEOUT")) return "The approval prompt expired before it was approved.";
        if (json.Contains("PAYER_LIMIT_REACHED") || json.Contains("PAYEE_NOT_ALLOWED_TO_RECEIVE")) return "MTN's account limits blocked this payment.";
        return null;
    }

    private static string Trim(string s) => s.Length > 160 ? s[..160] : s;
}
