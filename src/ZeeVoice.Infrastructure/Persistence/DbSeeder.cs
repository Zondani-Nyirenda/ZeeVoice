using Microsoft.EntityFrameworkCore;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.Infrastructure.Persistence;

public static class DbSeeder
{
    public static async Task SeedAsync(AppDbContext db, bool includeSandbox, CancellationToken ct = default)
    {
        var providers = new List<PaymentProvider>
        {
            // Disabled until MTN / Airtel grant API access and the real adapters are implemented (SRS FR-06).
            new() { Code = "MTN_ZM", DisplayName = "MTN MoMo", Enabled = false, SupportsApi = true, SupportsUssd = true, MsisdnPrefixes = "+26096,+26076", MinAmount = 1, MaxAmount = 10000 },
            new() { Code = "AIRTEL_ZM", DisplayName = "Airtel Money", Enabled = false, SupportsApi = true, SupportsUssd = true, MsisdnPrefixes = "+26097,+26077", MinAmount = 1, MaxAmount = 10000 },
        };
        if (includeSandbox)
            providers.Add(new() { Code = "SANDBOX", DisplayName = "Sandbox Money (test)", Enabled = true, SupportsApi = true, MinAmount = 1, MaxAmount = 10000 });

        foreach (var p in providers)
            if (!await db.PaymentProviders.AnyAsync(x => x.Code == p.Code, ct)) db.PaymentProviders.Add(p);

        await db.SaveChangesAsync(ct);
    }
}
