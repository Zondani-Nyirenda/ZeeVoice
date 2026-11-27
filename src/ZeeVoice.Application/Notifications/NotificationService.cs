using Microsoft.Extensions.Logging;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Application.Notifications;

public interface INotificationService
{
    /// <summary>Stores the notification (saved with the caller's unit of work) and pushes it after save.</summary>
    Task NotifyAsync(Guid userId, NotificationType type, string title, string body, string? relatedEntityId = null, CancellationToken ct = default);
}

public sealed class NotificationService(IAppDbContext db, IRealtimeNotifier realtime, ILogger<NotificationService> logger) : INotificationService
{
    public async Task NotifyAsync(Guid userId, NotificationType type, string title, string body, string? relatedEntityId = null, CancellationToken ct = default)
    {
        var record = new NotificationRecord { UserId = userId, Type = type, Title = title, Body = body, RelatedEntityId = relatedEntityId };
        db.NotificationRecords.Add(record);
        await db.SaveChangesAsync(ct);
        try
        {
            await realtime.SendToUserAsync(userId, "notification", new { record.Id, type = type.ToString(), title, body, relatedEntityId }, ct);
        }
        catch (Exception ex)
        {
            // Real-time delivery is best effort; the record is the source of truth.
            logger.LogWarning(ex, "Real-time notification delivery failed for user {UserId}", userId);
        }
    }
}
