using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;

namespace ZeeVoice.Infrastructure.MobileMoney;

public sealed class AirtelMoneyOptions
{
    public const string Section = "Payments:AirtelMoney";
    /// <summary>https://openapiuat.airtel.africa for testing; https://openapi.airtel.africa in production.</summary>
    public string BaseUrl { get; set; } = "https://openapiuat.airtel.africa";
    public string? ClientId { get; set; }
    /// <summary>Secret. Set via user-secrets / Key Vault / env var Payments__AirtelMoney__ClientSecret.</summary>
    public string? ClientSecret { get; set; }
    /// <summary>
    /// The MERCHANT disbursement PIN, RSA-encrypted with Airtel's public key, as Airtel's disbursement API requires.
    /// This is ZeeVoice's own business-wallet credential, never a customer's PIN. Keep it in the secrets store.
    /// </summary>
    public string? EncryptedDisbursementPin { get; set; }
    public string Country { get; set; } = "ZM";
    public string Currency { get; set; } = "ZMW";
    public decimal FeeRate { get; set; } = 0.01m;
    public decimal FeeCap { get; set; } = 25m;
    public int TimeoutSeconds { get; set; } = 25;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret)
                                && !string.IsNullOrWhiteSpace(EncryptedDisbursementPin);
}

/// <summary>
/// Airtel Money Open API (developers.airtel.africa): Collection (USSD push) + Disbursement.
/// Endpoints follow the published API. Check them against Airtel's current documentation when you receive
/// credentials, and run the UAT flow end to end before enabling the AIRTEL_ZM provider.
/// </summary>
public sealed class AirtelMoneyProvider(HttpClient http, IOptions<AirtelMoneyOptions> options, IServiceScopeFactory scopes, ILogger<AirtelMoneyProvider> logger)
    : TwoLegProvider(scopes, logger)
{
    private readonly AirtelMoneyOptions _opt = options.Value;
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static (string Token, DateTimeOffset Expires)? _token;

    public override string Code => "AIRTEL_ZM";
    protected override string Currency => _opt.Currency;

    public override decimal CalculateFee(TransactionType type, decimal amount) =>
        type == TransactionType.Transfer ? Math.Min(Math.Round(amount * _opt.FeeRate, 2), _opt.FeeCap) : 0m;

    public override async Task<RecipientLookupResult> LookupRecipientAsync(string account, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Get, $"standard/v1/users/{NationalDigits(account)}", null, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return new(false, null);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if (!Succeeded(doc.RootElement) || !doc.RootElement.TryGetProperty("data", out var data)) return new(false, null);
        var name = string.Join(' ', new[] { "first_name", "last_name" }
            .Select(p => data.TryGetProperty(p, out var v) ? v.GetString() : null).Where(s => !string.IsNullOrWhiteSpace(s)));
        return new(true, name.Length > 0 ? name : null);
    }

    protected override async Task<LegResult> RequestCollectionAsync(Guid id, decimal amount, string payer, string note, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Post, "merchant/v1/payments/", new
        {
            reference = Trim(note),
            subscriber = new { country = _opt.Country, currency = _opt.Currency, msisdn = NationalDigits(payer) },
            transaction = new { amount = Amount(amount), country = _opt.Country, currency = _opt.Currency, id = id.ToString("N") }
        }, ct);
        return await CreateResultAsync(res, id, "collection", ct);
    }

    protected override Task<LegResult> GetCollectionAsync(Guid id, CancellationToken ct) =>
        StatusAsync($"standard/v1/payments/{id:N}", ct);

    protected override async Task<LegResult> RequestDisbursementAsync(Guid id, decimal amount, string payee, string note, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Post, "standard/v1/disbursements/", new
        {
            payee = new { msisdn = NationalDigits(payee) },
            reference = Trim(note),
            pin = _opt.EncryptedDisbursementPin,
            transaction = new { amount = Amount(amount), id = id.ToString("N") }
        }, ct);
        return await CreateResultAsync(res, id, "disbursement", ct);
    }

    protected override Task<LegResult> GetDisbursementAsync(Guid id, CancellationToken ct) =>
        StatusAsync($"standard/v1/disbursements/{id:N}", ct);

    private async Task<LegResult> CreateResultAsync(HttpResponseMessage res, Guid id, string leg, CancellationToken ct)
    {
        var body = await res.Content.ReadAsStringAsync(ct);
        if (res.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(body);
            return Succeeded(doc.RootElement)
                ? new(LegStatus.Pending, id.ToString("N"), null)
                : new(LegStatus.Failed, id.ToString("N"), "Airtel declined the request.");
        }
        if ((int)res.StatusCode is >= 400 and < 500) return new(LegStatus.Failed, id.ToString("N"), "Airtel rejected the request.");
        logger.LogWarning("Airtel {Leg} create returned {Status}", leg, (int)res.StatusCode);
        throw new HttpRequestException($"Airtel {leg} returned {(int)res.StatusCode}."); // outcome unknown -> Uncertain
    }

    private async Task<LegResult> StatusAsync(string path, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Get, path, null, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return new(LegStatus.NotFound, null, null);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("transaction", out var tx))
            return new(LegStatus.NotFound, null, null);
        var status = tx.TryGetProperty("status", out var s) ? s.GetString() : null;
        var reference = tx.TryGetProperty("airtel_money_id", out var r) ? r.GetString() : null;
        // TS = success, TF = failed, TA = ambiguous, TIP = in progress, TE = expired.
        return status switch
        {
            "TS" => new(LegStatus.Succeeded, reference, null),
            "TF" => new(LegStatus.Failed, reference, "The payment was not approved."),
            "TE" => new(LegStatus.Failed, reference, "The approval prompt expired before it was approved."),
            _ => new(LegStatus.Pending, reference, null)
        };
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
        req.Headers.Add("X-Country", _opt.Country);
        req.Headers.Add("X-Currency", _opt.Currency);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null) req.Content = JsonContent.Create(body);
        return await http.SendAsync(req, ct);
    }

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        await TokenLock.WaitAsync(ct);
        try
        {
            if (_token is { } t && t.Expires > DateTimeOffset.UtcNow.AddMinutes(1)) return t.Token;
            using var res = await http.PostAsJsonAsync("auth/oauth2/token",
                new { client_id = _opt.ClientId, client_secret = _opt.ClientSecret, grant_type = "client_credentials" }, ct);
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var token = doc.RootElement.GetProperty("access_token").GetString()!;
            var seconds = doc.RootElement.TryGetProperty("expires_in", out var e)
                ? (e.ValueKind == JsonValueKind.String ? int.Parse(e.GetString()!, CultureInfo.InvariantCulture) : e.GetInt32())
                : 3600;
            _token = (token, DateTimeOffset.UtcNow.AddSeconds(seconds));
            return token;
        }
        finally { TokenLock.Release(); }
    }

    private static bool Succeeded(JsonElement root) =>
        root.TryGetProperty("status", out var s) && s.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True;

    private static decimal Amount(decimal a) => decimal.Round(a, 2);
    private static string Trim(string s) => s.Length > 64 ? s[..64] : s;
}
