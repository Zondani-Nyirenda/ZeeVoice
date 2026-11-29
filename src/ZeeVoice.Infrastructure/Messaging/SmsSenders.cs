using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZeeVoice.Application.Messaging;

namespace ZeeVoice.Infrastructure.Messaging;

public sealed class AfricasTalkingOptions
{
    public const string Section = "AfricasTalking";
    /// <summary>"sandbox" for the test environment, or your live app username.</summary>
    public string? Username { get; set; }
    /// <summary>Secret. Set via user-secrets / Key Vault / env var AfricasTalking__ApiKey.</summary>
    public string? ApiKey { get; set; }
    /// <summary>Registered alphanumeric sender id or short code. Optional.</summary>
    public string? SenderId { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(ApiKey);
    public bool IsSandbox => string.Equals(Username, "sandbox", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Africa's Talking bulk SMS API (covers MTN, Airtel and Zamtel in Zambia).</summary>
public sealed class AfricasTalkingSmsSender(HttpClient http, IOptions<AfricasTalkingOptions> options, ILogger<AfricasTalkingSmsSender> logger) : ISmsSender
{
    private readonly AfricasTalkingOptions _opt = options.Value;

    public async Task SendAsync(string msisdn, string message, CancellationToken ct)
    {
        var url = _opt.IsSandbox
            ? "https://api.sandbox.africastalking.com/version1/messaging"
            : "https://api.africastalking.com/version1/messaging";
        var form = new Dictionary<string, string> { ["username"] = _opt.Username!, ["to"] = msisdn, ["message"] = message };
        if (!string.IsNullOrWhiteSpace(_opt.SenderId)) form["from"] = _opt.SenderId;

        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        req.Headers.Add("apiKey", _opt.ApiKey);
        req.Headers.Add("Accept", "application/json");
        using var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogWarning("Africa's Talking SMS failed with {Status}", (int)res.StatusCode);
            res.EnsureSuccessStatusCode();
        }
        // The API returns 201 even when a recipient is rejected; the per-recipient status says what happened.
        using var doc = JsonDocument.Parse(body);
        var status = doc.RootElement.GetProperty("SMSMessageData").GetProperty("Recipients")
            .EnumerateArray().Select(r => r.GetProperty("status").GetString()).FirstOrDefault();
        if (status is not "Success") logger.LogWarning("Africa's Talking did not accept the SMS: {Status}", status);
    }
}

/// <summary>Development stand-in: writes the message to the server log instead of sending it.</summary>
public sealed class LoggingSmsSender(ILogger<LoggingSmsSender> logger) : ISmsSender
{
    public Task SendAsync(string msisdn, string message, CancellationToken ct)
    {
        logger.LogWarning("DEV SMS (not sent) to {Number}: {Message}", msisdn, message);
        return Task.CompletedTask;
    }
}

/// <summary>Production without an SMS provider: refuses to send, and never logs the message (it may hold a code).</summary>
public sealed class DisabledSmsSender(ILogger<DisabledSmsSender> logger) : ISmsSender
{
    public Task SendAsync(string msisdn, string message, CancellationToken ct)
    {
        logger.LogError("SMS not sent: no SMS provider is configured (set AfricasTalking:Username and AfricasTalking:ApiKey).");
        return Task.CompletedTask;
    }
}
