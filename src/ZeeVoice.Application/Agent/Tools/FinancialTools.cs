using System.Text.Json;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;

namespace ZeeVoice.Application.Agent.Tools;

// Security model: the AI can only PREVIEW money movement. There is intentionally no tool that confirms or
// submits a payment. Confirmation happens through POST /api/transactions/{id}/confirm, called by the app after
// the user taps Confirm and passes biometric / device-credential checks. The PIN is then entered on the
// provider's own prompt and never reaches this backend or the model.

file static class Fin
{
    public static ToolDefinition Def(string name, string desc, RiskLevel risk, bool confirm, params ToolParameter[] ps) =>
        new(name, desc, ToolCategory.Financial, risk, ToolExecutionTarget.Server, ps, [], confirm, AuditRequired: true);

    public static readonly ToolParameter Provider = new("provider", "string",
        "Mobile money provider code, if the user named one (e.g. MTN_ZM, AIRTEL_ZM)", Required: false);

    public static ToolResult Preview(TransactionDto tx) => new(true,
        $"Preview created (id {tx.Id}). NOTHING HAS BEEN SENT. Read this to the user and ask them to confirm on screen: {tx.SpokenSummary}",
        Transaction: tx);
}

public sealed class PreviewTransferTool(ITransactionService transactions, IPayeeService payees) : ITool
{
    public ToolDefinition Definition { get; } = Fin.Def("PreviewTransfer",
        "Prepare a mobile money transfer for the user to confirm. Does not send money. Give recipientPhone if the user said a " +
        "number; otherwise give only recipientName and it is looked up among people the user has paid before.", RiskLevel.High, true,
        new ToolParameter("amount", "number", "Amount in Zambian Kwacha"),
        new ToolParameter("recipientPhone", "string", "Recipient's mobile number, if the user said one", Required: false),
        new ToolParameter("recipientName", "string", "Name the user used for the recipient", Required: false),
        Fin.Provider);

    public async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement a)
    {
        var phone = a.GetString("recipientPhone");
        var name = a.GetString("recipientName");
        if (string.IsNullOrWhiteSpace(phone))
        {
            if (string.IsNullOrWhiteSpace(name)) return ToolResult.Fail("Ask the user who to send the money to.");
            var match = await payees.FindAsync(ctx.UserId, name, ctx.CancellationToken);
            if (match.Single is { } p)
                phone = p.RecipientAccount;
            else if (match.Candidates.Count > 1)
                return ToolResult.Fail($"Several saved recipients match {name}: " +
                    string.Join("; ", match.Candidates.Take(3).Select(c => $"{c.Name} ending {c.RecipientAccount[^3..]}")) +
                    ". Ask the user which one they mean, or for the number.");
            else
                return ToolResult.Fail($"{name} is not among the people the user has paid before. Ask the user for {name}'s mobile number.");
        }

        var tx = await transactions.PreviewAsync(ctx.UserId, new PreviewTransactionCommand(
            TransactionType.Transfer, a.GetDecimal("amount") ?? 0, phone, name,
            a.GetString("provider"), null, ctx.ConversationId), ctx.CancellationToken);
        return Fin.Preview(tx);
    }
}

public sealed class BuyAirtimeTool(ITransactionService transactions, IUserDirectory users) : ITool
{
    public ToolDefinition Definition { get; } = Fin.Def("BuyAirtime",
        "Prepare an airtime purchase for the user to confirm.", RiskLevel.High, true,
        new ToolParameter("amount", "number", "Amount in Kwacha"),
        new ToolParameter("phoneNumber", "string", "Number to top up; omit for the user's own number", Required: false),
        Fin.Provider);

    public async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement a)
    {
        var phone = a.GetString("phoneNumber") ?? await users.GetPhoneNumberAsync(ctx.UserId, ctx.CancellationToken);
        if (phone is null) return ToolResult.Fail("I don't know which number to top up. Ask the user for it.");
        var tx = await transactions.PreviewAsync(ctx.UserId, new PreviewTransactionCommand(
            TransactionType.Airtime, a.GetDecimal("amount") ?? 0, phone, null, a.GetString("provider"), null, ctx.ConversationId), ctx.CancellationToken);
        return Fin.Preview(tx);
    }
}

public sealed class PayBillTool(ITransactionService transactions) : ITool
{
    public ToolDefinition Definition { get; } = Fin.Def("PayBill",
        "Prepare a bill payment (e.g. ZESCO prepaid, water, DSTV) for the user to confirm.", RiskLevel.High, true,
        new ToolParameter("biller", "string", "Biller name, e.g. ZESCO"),
        new ToolParameter("accountNumber", "string", "Meter or account number"),
        new ToolParameter("amount", "number", "Amount in Kwacha"),
        Fin.Provider);

    public async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement a)
    {
        var tx = await transactions.PreviewAsync(ctx.UserId, new PreviewTransactionCommand(
            TransactionType.BillPayment, a.GetDecimal("amount") ?? 0, a.GetString("accountNumber")!, a.GetString("biller"),
            a.GetString("provider"), a.GetString("biller"), ctx.ConversationId), ctx.CancellationToken);
        return Fin.Preview(tx);
    }
}

public sealed class CheckBalanceTool(IPaymentProviderResolver providers, IUserDirectory users, Abstractions.IAppDbContext db) : ITool
{
    public ToolDefinition Definition { get; } = Fin.Def("CheckBalance", "Check the user's mobile money balance.", RiskLevel.Medium, false, Fin.Provider);

    public async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement a)
    {
        var code = a.GetString("provider")
                   ?? db.AssistantSettings.Where(s => s.UserId == ctx.UserId).Select(s => s.DefaultPaymentProvider).FirstOrDefault();
        if (code is null) return ToolResult.Fail("Ask the user which mobile money provider to check.");
        var phone = await users.GetPhoneNumberAsync(ctx.UserId, ctx.CancellationToken);
        if (phone is null) return ToolResult.Fail("The user has no mobile money number on their profile.");
        var balance = await providers.Get(code).GetBalanceAsync(phone, ctx.CancellationToken);
        return balance.Supported && balance.Available is { } amt
            ? new ToolResult(true, $"{code} reports an available balance of K{amt:0.00}.")
            : ToolResult.Fail(balance.Message ?? $"{code} does not support balance checks through this app yet.");
    }
}

public sealed class CheckTransactionStatusTool(ITransactionService transactions) : ITool
{
    public ToolDefinition Definition { get; } = Fin.Def("CheckTransactionStatus",
        "Get the real status of a transaction (the latest one if no id is given).", RiskLevel.Low, false,
        new ToolParameter("transactionId", "string", "Transaction id, if known", Required: false));

    public async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement a)
    {
        TransactionDto? tx = Guid.TryParse(a.GetString("transactionId"), out var id)
            ? await transactions.GetAsync(ctx.UserId, id, ctx.CancellationToken)
            : await transactions.GetLatestAsync(ctx.UserId, ctx.CancellationToken);
        return tx is null ? ToolResult.Fail("The user has no transactions yet.") : new ToolResult(true, $"Status: {tx.Status}. {tx.SpokenSummary}");
    }
}
