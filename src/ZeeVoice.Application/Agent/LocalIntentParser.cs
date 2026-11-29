using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZeeVoice.Application.Agent;

public sealed record LocalIntent(string ToolName, string ArgumentsJson);

/// <summary>
/// High-precision patterns for simple phone commands, so they work fast and without the cloud model (SRS §4 Performance).
/// Anything that doesn't match exactly goes to the model. Financial commands are never handled locally.
/// Also accepts a few Nyanja verbs (imbila/imbira = call, tsegula = open) and Bemba ones (fungula/isula = open).
/// These need review by native speakers before release; anything they miss still reaches the model.
/// </summary>
public static partial class LocalIntentParser
{
    [GeneratedRegex(@"^(?:please\s+)?(?:call|phone|ring|dial|imbila|imbira)\s+(?<who>[\p{L}\d\s\+\-']{2,40}?)(?:\s+(?:please|now))?[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Call();

    [GeneratedRegex(@"^(?:please\s+)?(?:set|create|make)\s+(?:an?\s+)?alarm\s+(?:for|at)\s+(?<h>\d{1,2})(?:[:.](?<m>\d{2}))?\s*(?<ampm>a\.?m\.?|p\.?m\.?)?[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Alarm();

    [GeneratedRegex(@"^(?:please\s+)?(?:open|launch|start|tsegula|segula|fungula|isula)\s+(?:the\s+)?(?<app>[\p{L}\d\s]{2,30}?)(?:\s+app)?[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex OpenApp();

    [GeneratedRegex(@"^(?:what(?:'s| is)\s+(?:my\s+)?battery(?:\s+level)?|how much battery(?: do i have(?: left)?)?|check (?:my\s+)?battery)\??$", RegexOptions.IgnoreCase)]
    private static partial Regex Battery();

    private static readonly HashSet<string> NotApps = ["the door", "it", "that", "this", "up"];

    public static LocalIntent? TryParse(string utterance)
    {
        var text = utterance.Trim();
        if (text.Length is 0 or > 80) return null;

        if (Battery().IsMatch(text)) return new("CheckBattery", "{}");

        var m = Alarm().Match(text);
        if (m.Success)
        {
            var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
            var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            var ampm = m.Groups["ampm"].Value.Replace(".", "").ToLowerInvariant();
            if (ampm == "pm" && hour < 12) hour += 12;
            if (ampm == "am" && hour == 12) hour = 0;
            if (hour > 23 || minute > 59 || (ampm.Length > 0 && int.Parse(m.Groups["h"].Value) is 0 or > 12)) return null;
            return new("SetAlarm", JsonSerializer.Serialize(new { time = $"{hour:00}:{minute:00}" }));
        }

        m = Call().Match(text);
        if (m.Success)
        {
            var who = m.Groups["who"].Value.Trim();
            // "call me a taxi", "call it off" etc. are not phone calls -> leave to the model.
            if (who.StartsWith("me ", StringComparison.OrdinalIgnoreCase) || who.Equals("me", StringComparison.OrdinalIgnoreCase) ||
                who.EndsWith(" off", StringComparison.OrdinalIgnoreCase) || who.Split(' ').Length > 4) return null;
            return new("MakeCall", JsonSerializer.Serialize(new { contact = who }));
        }

        m = OpenApp().Match(text);
        if (m.Success)
        {
            var app = m.Groups["app"].Value.Trim();
            if (NotApps.Contains(app.ToLowerInvariant())) return null;
            return app.Equals("camera", StringComparison.OrdinalIgnoreCase)
                ? new("OpenCamera", "{}")
                : new("OpenApplication", JsonSerializer.Serialize(new { appName = app }));
        }

        return null;
    }
}
