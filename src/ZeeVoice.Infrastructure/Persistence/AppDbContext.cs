using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Domain.Common;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Infrastructure.Persistence;

public class ApplicationUser : IdentityUser<Guid>
{
    public required string FullName { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options), IAppDbContext
{
    public DbSet<UserDevice> UserDevices => Set<UserDevice>();
    public DbSet<DevicePermission> DevicePermissions => Set<DevicePermission>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<AssistantSettings> AssistantSettings => Set<AssistantSettings>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();
    public DbSet<AgentTool> AgentTools => Set<AgentTool>();
    public DbSet<ToolExecution> ToolExecutions => Set<ToolExecution>();
    public DbSet<TransactionRequest> TransactionRequests => Set<TransactionRequest>();
    public DbSet<TransactionApproval> TransactionApprovals => Set<TransactionApproval>();
    public DbSet<PaymentProvider> PaymentProviders => Set<PaymentProvider>();
    public DbSet<NotificationRecord> NotificationRecords => Set<NotificationRecord>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();
    public DbSet<IntegrationLog> IntegrationLogs => Set<IntegrationLog>();
    public DbSet<Payee> Payees => Set<Payee>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        // Domain entities create their own Guid ids. Without this, EF treats a new child added to a tracked
        // collection (e.g. TransactionRequest.Approvals) as an existing row and issues an UPDATE.
        foreach (var et in b.Model.GetEntityTypes().Where(t => typeof(Entity).IsAssignableFrom(t.ClrType)))
            b.Entity(et.ClrType).Property(nameof(Entity.Id)).ValueGeneratedNever();

        b.Entity<ApplicationUser>(e => e.Property(u => u.FullName).HasMaxLength(100));

        b.Entity<UserDevice>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.DeviceIdentifier }).IsUnique();
            e.Property(x => x.DeviceIdentifier).HasMaxLength(100);
            e.Property(x => x.Model).HasMaxLength(100);
            e.Property(x => x.OsVersion).HasMaxLength(50);
            e.HasMany(x => x.Permissions).WithOne().HasForeignKey(p => p.UserDeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<DevicePermission>(e => e.Property(x => x.Permission).HasMaxLength(200));

        b.Entity<UserSession>(e =>
        {
            e.HasIndex(x => x.RefreshTokenHash).IsUnique();
            e.Property(x => x.RefreshTokenHash).HasMaxLength(64);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<AssistantSettings>(e =>
        {
            e.HasIndex(x => x.UserId).IsUnique();
            e.Property(x => x.TransactionLimit).HasPrecision(18, 2);
            e.Property(x => x.WakePhrase).HasMaxLength(50);
            e.Property(x => x.Language).HasMaxLength(20);
        });

        b.Entity<Conversation>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.LastActivityAt });
            e.HasMany(x => x.Messages).WithOne().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ConversationMessage>(e => e.HasIndex(x => new { x.ConversationId, x.CreatedAt }));

        b.Entity<AgentTool>(e => e.HasIndex(x => x.Name).IsUnique());
        b.Entity<ToolExecution>(e => e.HasIndex(x => new { x.UserId, x.CreatedAt }));

        b.Entity<TransactionRequest>(e =>
        {
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Fee).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.ProviderCode).HasMaxLength(30);
            e.Property(x => x.RecipientAccount).HasMaxLength(50);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            // Database-level guarantee: one key -> one transaction, so concurrent double-confirms cannot both pay.
            e.HasIndex(x => new { x.UserId, x.IdempotencyKey }).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
            e.HasIndex(x => new { x.UserId, x.Status });
            e.HasIndex(x => x.ProviderReference);
            e.HasMany(x => x.Approvals).WithOne().HasForeignKey(a => a.TransactionRequestId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PaymentProvider>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.MinAmount).HasPrecision(18, 2);
            e.Property(x => x.MaxAmount).HasPrecision(18, 2);
        });

        b.Entity<Payee>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.NormalizedName });
            e.HasIndex(x => new { x.UserId, x.RecipientAccount, x.NormalizedName }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.NormalizedName).HasMaxLength(100);
            e.Property(x => x.RecipientAccount).HasMaxLength(50);
            e.Property(x => x.ProviderCode).HasMaxLength(30);
        });

        b.Entity<NotificationRecord>(e => e.HasIndex(x => new { x.UserId, x.CreatedAt }));
        b.Entity<AuditLog>(e => { e.HasIndex(x => new { x.UserId, x.CreatedAt }); e.HasIndex(x => x.Action); });
        b.Entity<SecurityEvent>(e => e.HasIndex(x => new { x.UserId, x.CreatedAt }));
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<Entity>())
        {
            if (entry.State == EntityState.Modified && !entry.Property(nameof(Entity.UpdatedAt)).IsModified)
                entry.Entity.UpdatedAt = DateTimeOffset.UtcNow;
            // Audit and security records are append-only.
            if (entry.Entity is AuditLog or SecurityEvent && entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Audit records are append-only.");
        }
        return base.SaveChangesAsync(cancellationToken);
    }
}
