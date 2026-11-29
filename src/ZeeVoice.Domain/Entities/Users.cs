using ZeeVoice.Domain.Common;

namespace ZeeVoice.Domain.Entities;

// The user account itself lives in Infrastructure (ASP.NET Core Identity). Domain refers to users by Guid id.

public class UserDevice : Entity
{
    public Guid UserId { get; set; }
    public required string DeviceIdentifier { get; set; }   // app-generated install id, not IMEI
    public required string Model { get; set; }
    public required string OsVersion { get; set; }
    public string? PushToken { get; set; }
    public bool IsDefaultAssistant { get; set; }
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
    public List<DevicePermission> Permissions { get; set; } = [];
}

/// <summary>Android permission state as reported by the device (e.g. CALL_PHONE, RECORD_AUDIO).</summary>
public class DevicePermission : Entity
{
    public Guid UserDeviceId { get; set; }
    public required string Permission { get; set; }
    public bool Granted { get; set; }
}

/// <summary>Refresh-token session. Only a SHA-256 hash of the token is stored.</summary>
public class UserSession : Entity
{
    public Guid UserId { get; set; }
    public Guid? UserDeviceId { get; set; }
    public required string RefreshTokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedBySessionId { get; set; }
    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}

/// <summary>Combines the SRS's AssistantSettings, VoicePreferences and WakeWordConfigurations (one row per user).</summary>
public class AssistantSettings : Entity
{
    public Guid UserId { get; set; }
    public bool AssistantEnabled { get; set; } = true;
    public bool WakeWordEnabled { get; set; } = true;
    public string WakePhrase { get; set; } = "Hey Zee";
    public double WakeWordSensitivity { get; set; } = 0.5;
    public string Language { get; set; } = "en-ZM";
    public string Voice { get; set; } = "default";
    public double SpeechRate { get; set; } = 1.0;
    /// <summary>Speech-to-speech with the OpenAI Realtime model instead of on-device recognition + text replies.</summary>
    public bool RealtimeVoice { get; set; }
    public int ConversationRetentionDays { get; set; } = 30;
    public bool SaveConversationHistory { get; set; } = true;
    public string? DefaultPaymentProvider { get; set; }
    /// <summary>Per-transaction ceiling the user chose (in ZMW). The provider's own limits still apply.</summary>
    public decimal TransactionLimit { get; set; } = 5000m;
}
