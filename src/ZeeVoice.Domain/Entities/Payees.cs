using ZeeVoice.Domain.Common;

namespace ZeeVoice.Domain.Entities;

/// <summary>
/// A recipient the user has paid successfully before. Lets "send K50 to Mary" resolve a name to a number on the
/// server without uploading the phone's contact list. Created only after a payment succeeds, so every saved number
/// is one the provider has accepted. The user can list and delete them.
/// </summary>
public class Payee : Entity
{
    public Guid UserId { get; set; }
    /// <summary>The name as the user said it (or the provider-registered name when the user gave none).</summary>
    public required string Name { get; set; }
    /// <summary>Lower-case, whitespace-collapsed copy of <see cref="Name"/> used for matching.</summary>
    public required string NormalizedName { get; set; }
    /// <summary>E.164 MSISDN.</summary>
    public required string RecipientAccount { get; set; }
    public string? ProviderCode { get; set; }
    public int TimesUsed { get; set; }
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;

    public static string Normalize(string name) =>
        string.Join(' ', name.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
