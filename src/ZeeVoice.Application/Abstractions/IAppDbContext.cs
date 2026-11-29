using Microsoft.EntityFrameworkCore;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<UserDevice> UserDevices { get; }
    DbSet<DevicePermission> DevicePermissions { get; }
    DbSet<UserSession> UserSessions { get; }
    DbSet<AssistantSettings> AssistantSettings { get; }
    DbSet<Conversation> Conversations { get; }
    DbSet<ConversationMessage> ConversationMessages { get; }
    DbSet<AgentTool> AgentTools { get; }
    DbSet<ToolExecution> ToolExecutions { get; }
    DbSet<TransactionRequest> TransactionRequests { get; }
    DbSet<TransactionApproval> TransactionApprovals { get; }
    DbSet<PaymentProvider> PaymentProviders { get; }
    DbSet<NotificationRecord> NotificationRecords { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<SecurityEvent> SecurityEvents { get; }
    DbSet<IntegrationLog> IntegrationLogs { get; }
    DbSet<Payee> Payees { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Pushes real-time events to a user's connected devices (implemented with SignalR in the API).</summary>
public interface IRealtimeNotifier
{
    Task SendToUserAsync(Guid userId, string eventName, object payload, CancellationToken ct = default);
}
