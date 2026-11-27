using System.Text.RegularExpressions;

namespace ZeeVoice.Application.Security;

public interface ISensitiveDataRedactor
{
    RedactionResult Redact(string? text);
}

public readonly record struct RedactionResult(string Text, bool WasRedacted);

/// <summary>
/// Strips PINs, passwords, OTPs and card numbers from free text before it is stored or sent to the AI model.
/// Defence in depth: the app never asks for a PIN, but users may still say one out loud.
/// </summary>
public sealed partial class SensitiveDataRedactor : ISensitiveDataRedactor
{
    public const string Mask = "[REDACTED]";

    // "my pin is 1234", "PIN: 12345", "pin number 1 2 3 4", "password is hunter2", "otp 123456", "code is 4821"
    [GeneratedRegex(@"\b(pin(\s*(number|code))?|password|passcode|otp|one[\s-]?time\s+(pin|password|code)|verification\s+code|security\s+code|cvv)\b(\s*(is|was|:|=|-))?\s*(?<secret>(\d[\s-]?){3,8}\d|\S{4,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialPhrase();

    // 13-19 digit card-like numbers (with optional spaces/dashes)
    [GeneratedRegex(@"\b(?:\d[ -]?){12,18}\d\b", RegexOptions.CultureInvariant)]
    private static partial Regex CardNumber();

    public RedactionResult Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new RedactionResult(text ?? string.Empty, false);

        var redacted = CredentialPhrase().Replace(text, m =>
        {
            var secret = m.Groups["secret"];
            return m.Value[..(secret.Index - m.Index)] + Mask;
        });
        redacted = CardNumber().Replace(redacted, Mask);

        return new RedactionResult(redacted, !ReferenceEquals(redacted, text) && redacted != text);
    }
}
