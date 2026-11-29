using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Application.Notifications;
using ZeeVoice.Application.Security;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;
using ZeeVoice.Infrastructure.Identity;
using ZeeVoice.Infrastructure.MobileMoney;
using ZeeVoice.Infrastructure.Persistence;

namespace ZeeVoice.UnitTests;

public sealed class NullNotifier : IRealtimeNotifier
{
    public List<(Guid, string)> Sent { get; } = [];
    public Task SendToUserAsync(Guid userId, string eventName, object payload, CancellationToken ct = default)
    {
        Sent.Add((userId, eventName));
        return Task.CompletedTask;
    }
}

/// <summary>Wraps the sandbox and counts submits, to prove idempotency.</summary>
public sealed class CountingProvider(IPaymentProvider inner) : IPaymentProvider
{
    public int Submits;
    public string Code => inner.Code;
    public Task<RecipientLookupResult> LookupRecipientAsync(string a, CancellationToken ct) => inner.LookupRecipientAsync(a, ct);
    public Task<ProviderSubmitResult> SubmitAsync(ProviderPaymentRequest r, CancellationToken ct) { Interlocked.Increment(ref Submits); return inner.SubmitAsync(r, ct); }
    public Task<ProviderStatusResult> GetStatusAsync(Guid id, CancellationToken ct) => inner.GetStatusAsync(id, ct);
    public Task<BalanceResult> GetBalanceAsync(string m, CancellationToken ct) => inner.GetBalanceAsync(m, ct);
    public decimal CalculateFee(TransactionType t, decimal a) => inner.CalculateFee(t, a);
}

public sealed class TestHarness : IDisposable
{
    public AppDbContext Db { get; }
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero));
    public CountingProvider Provider { get; } = new(new SandboxPaymentProvider());
    public NullNotifier Notifier { get; } = new();
    public SensitiveDataRedactor Redactor { get; } = new();
    public AuditService Audit { get; }
    public TransactionService Transactions { get; }
    public Guid UserId { get; } = Guid.NewGuid();

    public TestHarness(decimal limit = 5000m)
    {
        Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Db.Users.Add(new ApplicationUser { Id = UserId, FullName = "Test User", UserName = "t@example.com", Email = "t@example.com", PhoneNumber = "+260971111111" });
        Db.AssistantSettings.Add(new AssistantSettings { UserId = UserId, DefaultPaymentProvider = "SANDBOX", TransactionLimit = limit });
        Db.PaymentProviders.Add(new PaymentProvider { Code = "SANDBOX", DisplayName = "Sandbox", Enabled = true, MinAmount = 1, MaxAmount = 10000 });
        Db.SaveChanges();

        Audit = new AuditService(Db, Redactor);
        Transactions = new TransactionService(Db, new PaymentProviderResolver([Provider]), Audit,
            new NotificationService(Db, Notifier, NullLogger<NotificationService>.Instance),
            new UserDirectory(Db), new PayeeService(Db), Notifier, Clock, NullLogger<TransactionService>.Instance);
    }

    public Task<TransactionDto> PreviewAsync(decimal amount, string to = "0977123456") =>
        Transactions.PreviewAsync(UserId, new PreviewTransactionCommand(TransactionType.Transfer, amount, to, "John"));

    public Task<TransactionDto> ConfirmAsync(Guid id, string key = "key-1") =>
        Transactions.ConfirmAsync(UserId, new ConfirmTransactionCommand(id, key, "biometric", null));

    public void Dispose() => Db.Dispose();
}
