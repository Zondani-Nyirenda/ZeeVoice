using ZeeVoice.Domain.Common;

namespace ZeeVoice.Domain.Entities;

/// <summary>Append-only record of security-relevant and financial actions.</summary>
public class AuditLog : Entity
{
    public Guid? UserId { get; set; }
    public required string Action { get; set; }         // e.g. "transaction.confirmed"
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? DetailsJson { get; set; }            // redacted
    public string? IpAddress { get; set; }
    public string? CorrelationId { get; set; }
}

public class SecurityEvent : Entity
{
    public Guid? UserId { get; set; }
    public SecurityEventType Type { get; set; }
    public string? Details { get; set; }
    public string? IpAddress { get; set; }
}

/// <summary>Outbound/inbound calls to third parties (OpenAI, mobile-money providers). Payloads are redacted.</summary>
public class IntegrationLog : Entity
{
    public required string Integration { get; set; }
    public required string Operation { get; set; }
    public bool Success { get; set; }
    public int? StatusCode { get; set; }
    public long DurationMs { get; set; }
    public string? Error { get; set; }
    public string? CorrelationId { get; set; }
}

public class NotificationRecord : Entity
{
    public Guid UserId { get; set; }
    public NotificationType Type { get; set; }
    public required string Title { get; set; }
    public required string Body { get; set; }
    public string? RelatedEntityId { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}
