using Microsoft.EntityFrameworkCore;
using ZeeVoice.Domain.Entities;
using ZeeVoice.Infrastructure;

namespace ZeeVoice.Infrastructure.Persistence;

public static class DbSeeder
{
    public static async Task SeedAsync(AppDbContext db, bool includeSandbox, PaymentProviderStatus? live = null, CancellationToken ct = default)
    {
        var providers = new List<PaymentProvider>
        {
            // Created disabled; enabled below only when the adapter's credentials are configured (SRS FR-06).
            new() { Code = "MTN_ZM", DisplayName = "MTN MoMo", Enabled = false, SupportsApi = true, SupportsUssd = true, MsisdnPrefixes = "+26096,+26076", MinAmount = 1, MaxAmount = 10000 },
            new() { Code = "AIRTEL_ZM", DisplayName = "Airtel Money", Enabled = false, SupportsApi = true, SupportsUssd = true, MsisdnPrefixes = "+26097,+26077", MinAmount = 1, MaxAmount = 10000 },
        };
        if (includeSandbox)
            providers.Add(new() { Code = "SANDBOX", DisplayName = "Sandbox Money (test)", Enabled = true, SupportsApi = true, MinAmount = 1, MaxAmount = 10000 });

        foreach (var p in providers)
            if (!await db.PaymentProviders.AnyAsync(x => x.Code == p.Code, ct)) db.PaymentProviders.Add(p);
        await db.SaveChangesAsync(ct);

        // A provider row is usable only when its adapter is registered, otherwise previews would fail at confirm time.
        if (live is not null)
        {
            foreach (var (code, on) in new[] { ("MTN_ZM", live.MtnConfigured), ("AIRTEL_ZM", live.AirtelConfigured) })
                if (await db.PaymentProviders.FirstOrDefaultAsync(x => x.Code == code, ct) is { } row) row.Enabled = on;
        }

        await db.SaveChangesAsync(ct);
    }
}
