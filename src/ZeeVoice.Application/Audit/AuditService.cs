using System.Text.Json;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Security;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Application.Audit;

public interface IAuditService
{
    /// <summary>Adds an audit row to the current unit of work (persisted with the caller's SaveChanges).</summary>
    void Record(Guid? userId, string action, string? entityType = null, string? entityId = null, object? details = null);
    void Security(Guid? userId, SecurityEventType type, string? details = null, string? ip = null);
}

public sealed class AuditService(IAppDbContext db, ISensitiveDataRedactor redactor) : IAuditService
{
    public void Record(Guid? userId, string action, string? entityType = null, string? entityId = null, object? details = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            DetailsJson = details is null ? null : redactor.Redact(JsonSerializer.Serialize(details)).Text
        });
    }

    public void Security(Guid? userId, SecurityEventType type, string? details = null, string? ip = null)
    {
        db.SecurityEvents.Add(new SecurityEvent { UserId = userId, Type = type, Details = details, IpAddress = ip });
    }
}
