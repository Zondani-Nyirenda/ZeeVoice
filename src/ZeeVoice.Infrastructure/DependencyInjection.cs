using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Infrastructure.AI;
using ZeeVoice.Infrastructure.Identity;
using ZeeVoice.Infrastructure.MobileMoney;
using ZeeVoice.Infrastructure.Persistence;
using ZeeVoice.Infrastructure.Security;

namespace ZeeVoice.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        var provider = config["Database:Provider"] ?? "SqlServer";
        services.AddDbContext<AppDbContext>(o =>
        {
            if (provider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
                o.UseInMemoryDatabase("zeevoice");
            else
                o.UseSqlServer(config.GetConnectionString("Default"), sql => sql.EnableRetryOnFailure(3));
        });
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.Password.RequiredLength = 10;
                o.Password.RequireNonAlphanumeric = false;
                o.User.RequireUniqueEmail = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.Configure<OpenAiOptions>(config.GetSection(OpenAiOptions.Section));
        services.Configure<WebhookOptions>(config.GetSection(WebhookOptions.Section));

        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddSingleton<IWebhookVerifier, HmacWebhookVerifier>();

        services.AddHttpClient<IChatModel, OpenAiChatModel>((sp, http) =>
        {
            var opt = config.GetSection(OpenAiOptions.Section).Get<OpenAiOptions>() ?? new OpenAiOptions();
            http.BaseAddress = new Uri(opt.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(opt.TimeoutSeconds);
        });

        // Payment providers. Add MtnMomoProvider / AirtelMoneyProvider here once API access is granted.
        if (env.IsDevelopment() || config.GetValue<bool>("Payments:EnableSandbox"))
            services.AddSingleton<IPaymentProvider, SandboxPaymentProvider>();

        services.AddHostedService<ReconciliationWorker>();
        return services;
    }
}

/// <summary>Periodically resolves transactions whose outcome is unknown (SRS: reconciliation before new payments).</summary>
public sealed class ReconciliationWorker(IServiceScopeFactory scopes, ILogger<ReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<ITransactionService>();
                var n = await svc.ReconcileOutstandingAsync(TimeSpan.FromSeconds(20), stoppingToken);
                if (n > 0) logger.LogInformation("Reconciled {Count} outstanding transaction(s)", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Reconciliation sweep failed");
            }
        }
    }
}
