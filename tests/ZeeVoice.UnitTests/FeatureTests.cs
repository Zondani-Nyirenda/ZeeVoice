using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.Agent.Tools;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;
using ZeeVoice.Infrastructure.MobileMoney;
using ZeeVoice.Infrastructure.Persistence;

namespace ZeeVoice.UnitTests;

public class PayeeTests
{
    private static async Task PaySuccessfullyAsync(TestHarness h, decimal amount, string to)
    {
        var tx = await h.PreviewAsync(amount, to);
        await h.ConfirmAsync(tx.Id, "k-" + Guid.NewGuid());
        await h.Transactions.ReconcileAsync(tx.Id);
    }

    [Fact]
    public async Task Successful_transfer_saves_the_recipient_and_a_name_then_resolves_to_the_number()
    {
        using var h = new TestHarness();
        await PaySuccessfullyAsync(h, 20m, "0977123456");

        var payee = Assert.Single(await new PayeeService(h.Db).ListAsync(h.UserId, default));
        Assert.Equal("+260977123456", payee.RecipientAccount);

        // "Sandbox Customer 3456" is the provider-registered name; one word of it is enough.
        var match = await new PayeeService(h.Db).FindAsync(h.UserId, "customer", default);
        Assert.Equal("+260977123456", match.Single?.RecipientAccount);
    }

    [Fact]
    public async Task Failed_or_previewed_transfers_save_nothing()
    {
        using var h = new TestHarness();
        await h.PreviewAsync(20m);
        var declined = await h.PreviewAsync(20.66m, "0977999999");
        await h.ConfirmAsync(declined.Id, "k-declined");
        Assert.Empty(await h.Db.Payees.ToListAsync());
    }

    [Fact]
    public async Task PreviewTransfer_by_name_uses_saved_number_or_asks_for_it()
    {
        using var h = new TestHarness();
        var tool = new PreviewTransferTool(h.Transactions, new PayeeService(h.Db));
        var ctx = new ToolContext(h.UserId, null, null, new HashSet<string>(), default);
        using var unknown = System.Text.Json.JsonDocument.Parse("""{"amount":10,"recipientName":"Mary"}""");

        var miss = await tool.ExecuteAsync(ctx, unknown.RootElement);
        Assert.False(miss.Success);
        Assert.Contains("mobile number", miss.Message);
        Assert.Equal(0, await h.Db.TransactionRequests.CountAsync());

        h.Db.Payees.Add(new Payee { UserId = h.UserId, Name = "Mary Banda", NormalizedName = "mary banda", RecipientAccount = "+260977555123" });
        await h.Db.SaveChangesAsync();
        var hit = await tool.ExecuteAsync(ctx, unknown.RootElement);
        Assert.True(hit.Success);
        Assert.Equal("+260977555123", hit.Transaction!.RecipientAccount);
        Assert.Equal("Previewed", hit.Transaction.Status);
    }

    [Fact]
    public async Task Ambiguous_name_asks_which_one_and_previews_nothing()
    {
        using var h = new TestHarness();
        h.Db.Payees.AddRange(
            new Payee { UserId = h.UserId, Name = "John Phiri", NormalizedName = "john phiri", RecipientAccount = "+260977000111" },
            new Payee { UserId = h.UserId, Name = "John Mwale", NormalizedName = "john mwale", RecipientAccount = "+260966000222" });
        await h.Db.SaveChangesAsync();
        var tool = new PreviewTransferTool(h.Transactions, new PayeeService(h.Db));
        using var args = System.Text.Json.JsonDocument.Parse("""{"amount":10,"recipientName":"john"}""");

        var res = await tool.ExecuteAsync(new ToolContext(h.UserId, null, null, new HashSet<string>(), default), args.RootElement);

        Assert.False(res.Success);
        Assert.Contains("Several", res.Message);
        Assert.Equal(0, await h.Db.TransactionRequests.CountAsync());
    }

    [Fact]
    public async Task Payees_are_private_to_each_user()
    {
        using var h = new TestHarness();
        h.Db.Payees.Add(new Payee { UserId = Guid.NewGuid(), Name = "Mary", NormalizedName = "mary", RecipientAccount = "+260977555123" });
        await h.Db.SaveChangesAsync();
        Assert.Null((await new PayeeService(h.Db).FindAsync(h.UserId, "mary", default)).Single);
    }
}

public class LanguageTests
{
    [Theory]
    [InlineData("bem-ZM", "Bemba")]
    [InlineData("ny-ZM", "Nyanja")]
    [InlineData("en-ZM", "English")]
    [InlineData(null, "English")]
    public void Reply_language_follows_the_setting(string? tag, string expected) =>
        Assert.Contains(expected, AgentPrompts.LanguageInstruction(tag));

    [Theory]
    [InlineData("tsegula WhatsApp", "OpenApplication")]
    [InlineData("fungula Facebook", "OpenApplication")]
    [InlineData("imbila Mary", "MakeCall")]
    public void Local_verbs_are_understood_offline(string text, string tool) =>
        Assert.Equal(tool, LocalIntentParser.TryParse(text)?.ToolName);

    [Fact]
    public async Task Agent_tells_the_model_to_reply_in_the_users_language()
    {
        using var h = new TestHarness();
        (await h.Db.AssistantSettings.FirstAsync(s => s.UserId == h.UserId)).Language = "ny-ZM";
        await h.Db.SaveChangesAsync();
        var model = new FakeChatModel(new ModelResponse("Muli bwanji", []));
        var registry = new ToolRegistry(DeviceTools.All(), h.Db, h.Audit, h.Redactor, NullLogger<ToolRegistry>.Instance);
        var agent = new AgentOrchestrator(h.Db, registry, model, h.Redactor, h.Audit, NullLogger<AgentOrchestrator>.Instance);

        await agent.HandleAsync(h.UserId, new AssistantRequest("how are you today", null, null, null), default);

        Assert.Contains("Nyanja", model.Calls[0][0].Content);
    }
}

/// <summary>Scripted legs to test the collect-then-payout logic shared by the MTN and Airtel adapters.</summary>
public sealed class FakeTwoLegProvider(IServiceScopeFactory scopes) : TwoLegProvider(scopes, NullLogger.Instance)
{
    public LegStatus Collection = LegStatus.Pending;
    public LegStatus Payout = LegStatus.NotFound;
    public int PayoutRequests;
    public decimal? CollectedAmount, PaidAmount;

    public override string Code => "FAKE";
    protected override string Currency => "ZMW";
    public override decimal CalculateFee(TransactionType type, decimal amount) => 1m;
    public override Task<RecipientLookupResult> LookupRecipientAsync(string account, CancellationToken ct) => Task.FromResult(new RecipientLookupResult(true, "X"));

    protected override Task<LegResult> RequestCollectionAsync(Guid id, decimal amount, string payer, string note, CancellationToken ct)
    { CollectedAmount = amount; return Task.FromResult(new LegResult(LegStatus.Pending, "C1", null)); }
    protected override Task<LegResult> GetCollectionAsync(Guid id, CancellationToken ct) => Task.FromResult(new LegResult(Collection, "C1", null));
    protected override Task<LegResult> RequestDisbursementAsync(Guid id, decimal amount, string payee, string note, CancellationToken ct)
    {
        PayoutRequests++; PaidAmount = amount;
        if (Payout == LegStatus.NotFound) Payout = LegStatus.Pending;
        return Task.FromResult(new LegResult(LegStatus.Pending, "D1", null));
    }
    protected override Task<LegResult> GetDisbursementAsync(Guid id, CancellationToken ct) => Task.FromResult(new LegResult(Payout, "D1", null));
}

public class TwoLegProviderTests
{
    private static (FakeTwoLegProvider Provider, Guid TxId) Build()
    {
        var root = new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot();
        var name = Guid.NewGuid().ToString();
        var sp = new ServiceCollection().AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name, root)).BuildServiceProvider();
        var tx = new TransactionRequest { UserId = Guid.NewGuid(), ProviderCode = "FAKE", Amount = 100m, Fee = 1m, RecipientAccount = "+260977123456" };
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.TransactionRequests.Add(tx);
            db.SaveChanges();
        }
        return (new FakeTwoLegProvider(sp.GetRequiredService<IServiceScopeFactory>()), tx.Id);
    }

    [Fact]
    public async Task Collects_amount_plus_fee_and_pays_out_only_the_amount_once()
    {
        var (p, id) = Build();
        var submit = await p.SubmitAsync(new ProviderPaymentRequest(id, TransactionType.Transfer, 100m, "ZMW", "+260971111111", "+260977123456", null), default);
        Assert.Equal(ProviderOutcome.Pending, submit.Outcome);
        Assert.Equal(101m, p.CollectedAmount);

        Assert.Equal(ProviderOutcome.Pending, (await p.GetStatusAsync(id, default)).Outcome); // customer hasn't approved
        Assert.Equal(0, p.PayoutRequests);

        p.Collection = LegStatus.Succeeded;
        Assert.Equal(ProviderOutcome.Pending, (await p.GetStatusAsync(id, default)).Outcome); // payout started
        Assert.Equal(ProviderOutcome.Pending, (await p.GetStatusAsync(id, default)).Outcome); // polled again: not re-sent
        Assert.Equal(1, p.PayoutRequests);
        Assert.Equal(100m, p.PaidAmount);

        p.Payout = LegStatus.Succeeded;
        Assert.Equal(ProviderOutcome.Succeeded, (await p.GetStatusAsync(id, default)).Outcome);
    }

    [Fact]
    public async Task Declined_collection_is_a_clean_failure_with_no_payout()
    {
        var (p, id) = Build();
        p.Collection = LegStatus.Failed;
        Assert.Equal(ProviderOutcome.Failed, (await p.GetStatusAsync(id, default)).Outcome);
        Assert.Equal(0, p.PayoutRequests);
    }

    [Fact]
    public async Task Failed_payout_after_a_debit_stays_unknown_so_it_is_never_shown_as_a_clean_failure()
    {
        var (p, id) = Build();
        p.Collection = LegStatus.Succeeded;
        p.Payout = LegStatus.Failed;
        Assert.Equal(ProviderOutcome.Unknown, (await p.GetStatusAsync(id, default)).Outcome);
    }

    [Fact]
    public async Task Non_transfers_are_refused_before_anything_is_collected()
    {
        var (p, id) = Build();
        var r = await p.SubmitAsync(new ProviderPaymentRequest(id, TransactionType.Airtime, 10m, "ZMW", "+260971111111", "+260971111111", null), default);
        Assert.Equal(ProviderOutcome.Failed, r.Outcome);
        Assert.Null(p.CollectedAmount);
    }
}
