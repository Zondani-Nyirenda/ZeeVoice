namespace ZeeVoice.Application.Messaging;

/// <summary>Sends SMS for account recovery. Implementations: Africa's Talking (production) and a log writer (development).</summary>
public interface ISmsSender
{
    /// <param name="msisdn">E.164 number, e.g. +260971234567.</param>
    Task SendAsync(string msisdn, string message, CancellationToken ct);
}
