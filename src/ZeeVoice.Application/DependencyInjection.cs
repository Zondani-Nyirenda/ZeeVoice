using Microsoft.Extensions.DependencyInjection;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.Agent.Tools;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Application.Notifications;
using ZeeVoice.Application.Security;

namespace ZeeVoice.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISensitiveDataRedactor, SensitiveDataRedactor>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IPaymentProviderResolver, PaymentProviderResolver>();
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<IPayeeService, PayeeService>();

        // Tool registry: every tool the AI can call must be registered here.
        foreach (var tool in DeviceTools.All()) services.AddSingleton(tool);
        services.AddScoped<ITool, PreviewTransferTool>();
        services.AddScoped<ITool, BuyAirtimeTool>();
        services.AddScoped<ITool, PayBillTool>();
        services.AddScoped<ITool, CheckBalanceTool>();
        services.AddScoped<ITool, CheckTransactionStatusTool>();
        services.AddScoped<IToolRegistry, ToolRegistry>();
        services.AddScoped<IAgentOrchestrator, AgentOrchestrator>();
        return services;
    }
}
