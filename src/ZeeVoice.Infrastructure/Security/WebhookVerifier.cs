using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace ZeeVoice.Infrastructure.Security;

public sealed class WebhookOptions
{
    public const string Section = "Webhooks";
    /// <summary>Provider code -> shared HMAC secret. Supply from the secrets store.</summary>
    public Dictionary<string, string> Secrets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int ToleranceSeconds { get; set; } = 300;
}

public interface IWebhookVerifier
{
    bool Verify(string providerCode, string timestamp, string signatureHex, ReadOnlySpan<byte> body);
}

/// <summary>
/// Generic HMAC-SHA256 verification: signature = hex(HMAC(secret, "{timestamp}.{body}")).
/// The timestamp window blocks replay. Each real provider adapter may override this with its own scheme.
/// </summary>
public sealed class HmacWebhookVerifier(IOptions<WebhookOptions> options, TimeProvider clock) : IWebhookVerifier
{
    public bool Verify(string providerCode, string timestamp, string signatureHex, ReadOnlySpan<byte> body)
    {
        var opt = options.Value;
        if (!opt.Secrets.TryGetValue(providerCode, out var secret) || string.IsNullOrEmpty(secret)) return false;
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var unix)) return false;
        var age = clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(unix);
        if (age.Duration() > TimeSpan.FromSeconds(opt.ToleranceSeconds)) return false;

        byte[] provided;
        try { provided = Convert.FromHexString(signatureHex); } catch (FormatException) { return false; }

        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var payload = new byte[prefix.Length + body.Length];
        prefix.CopyTo(payload, 0);
        body.CopyTo(payload.AsSpan(prefix.Length));
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    public static string Sign(string secret, string timestamp, byte[] body)
    {
        var payload = Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray();
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload));
    }
}
