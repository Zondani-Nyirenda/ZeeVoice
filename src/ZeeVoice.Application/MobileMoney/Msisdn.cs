using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace ZeeVoice.Application.MobileMoney;

/// <summary>Zambian mobile number normalisation to E.164 (+260XXXXXXXXX).</summary>
public static partial class Msisdn
{
    [GeneratedRegex(@"^(?:\+?260|0)?(?<n>[79]\d{8})$")]
    private static partial Regex ZambianMobile();

    public static bool TryNormalize(string? input, [NotNullWhen(true)] out string? e164)
    {
        e164 = null;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var digits = new string(input.Where(c => char.IsDigit(c) || c == '+').ToArray());
        var m = ZambianMobile().Match(digits);
        if (!m.Success) return false;
        e164 = "+260" + m.Groups["n"].Value;
        return true;
    }
}
