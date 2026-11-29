using Microsoft.Extensions.Logging.Abstractions;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.Agent.Tools;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.UnitTests;

/// <summary>Scripted model: returns queued responses and records what it was sent.</summary>
public sealed class FakeChatModel(params ModelResponse[] script) : IChatModel
{
    private readonly Queue<ModelResponse> _script = new(script);
    public List<IReadOnlyList<ModelMessage>> Calls { get; } = [];
    public bool IsConfigured { get; set; } = true;

    public Task<ModelResponse> CompleteAsync(IReadOnlyList<ModelMessage> messages, IReadOnlyList<ToolDefinition> tools, CancellationToken ct)
    {
        Calls.Add(messages.ToList());
        return Task.FromResult(_script.Count > 0 ? _script.Dequeue() : new ModelResponse("ok", []));
    }
}

public class AgentTests
{
    private static (AgentOrchestrator Agent, ToolRegistry Registry) Build(TestHarness h, IChatModel model)
    {
        var tools = DeviceTools.All().Concat<ITool>([new PreviewTransferTool(h.Transactions, new ZeeVoice.Application.MobileMoney.PayeeService(h.Db)), new CheckTransactionStatusTool(h.Transactions)]);
        var registry = new ToolRegistry(tools, h.Db, h.Audit, h.Redactor, NullLogger<ToolRegistry>.Instance);
        return (new AgentOrchestrator(h.Db, registry, model, h.Redactor, h.Audit, NullLogger<AgentOrchestrator>.Instance), registry);
    }

    private static ToolContext Ctx(TestHarness h, params string[] perms) => new(h.UserId, null, null, perms.ToHashSet(), default);

    [Fact]
    public async Task Money_request_produces_preview_awaiting_confirmation_not_a_payment()
    {
        using var h = new TestHarness();
        var model = new FakeChatModel(
            new ModelResponse(null, [new ModelToolCall("c1", "PreviewTransfer", """{"amount":200,"recipientPhone":"0977123456","recipientName":"John"}""")]),
            new ModelResponse("You are about to send K200 to John. Please confirm on screen.", []));
        var (agent, _) = Build(h, model);

        var res = await agent.HandleAsync(h.UserId, new AssistantRequest("send K200 to John on 0977123456", null, null, null), default);

        Assert.Equal("awaiting_confirmation", res.State);
        Assert.NotNull(res.PendingTransaction);
        Assert.Equal("Previewed", res.PendingTransaction.Status);
        Assert.Equal(0, h.Provider.Submits);
        // The tool output told the model explicitly that nothing was sent.
        Assert.Contains(model.Calls[1], m => m.Role == MessageRole.Tool && m.Content!.Contains("NOTHING HAS BEEN SENT"));
    }

    [Fact]
    public async Task Spoken_pin_is_redacted_and_never_reaches_the_model()
    {
        using var h = new TestHarness();
        var model = new FakeChatModel();
        var (agent, _) = Build(h, model);

        var res = await agent.HandleAsync(h.UserId, new AssistantRequest("send 50 to mum my pin is 4321", null, null, null), default);

        Assert.Empty(model.Calls);
        Assert.Contains("never share your PIN", res.Reply);
        Assert.DoesNotContain(h.Db.ConversationMessages, m => m.Content.Contains("4321"));
        Assert.Contains(h.Db.SecurityEvents, e => e.Type == SecurityEventType.SensitiveDataRedacted);
    }

    [Fact]
    public async Task Simple_command_runs_locally_without_the_model()
    {
        using var h = new TestHarness();
        var model = new FakeChatModel();
        var (agent, _) = Build(h, model);

        var res = await agent.HandleAsync(h.UserId, new AssistantRequest("set an alarm for 6:30", null, null, null), default);

        Assert.True(res.HandledLocally);
        Assert.Empty(model.Calls);
        var action = Assert.Single(res.DeviceActions);
        Assert.Equal("set_alarm", action.Type);
        Assert.Equal("06:30", action.Parameters["time"]);
    }

    [Fact]
    public async Task Model_failure_degrades_gracefully()
    {
        using var h = new TestHarness();
        var (agent, _) = Build(h, new ThrowingModel());
        var res = await agent.HandleAsync(h.UserId, new AssistantRequest("what's the capital of Zambia", null, null, null), default);
        Assert.Contains("trouble", res.Reply);
        Assert.Equal("idle", res.State);
    }

    [Fact]
    public async Task Registry_rejects_unknown_tool_bad_arguments_missing_permission_and_disabled_tools()
    {
        using var h = new TestHarness();
        var (_, registry) = Build(h, new FakeChatModel());

        Assert.False((await registry.ExecuteAsync("InitiateTransfer", "{}", Ctx(h))).Success); // no such tool exists, by design
        Assert.Contains("Missing required", (await registry.ExecuteAsync("MakeCall", "{}", Ctx(h))).Message);
        Assert.Contains("Unknown parameter", (await registry.ExecuteAsync("MakeCall", """{"contact":"mum","x":1}""", Ctx(h))).Message);
        Assert.Contains("permission", (await registry.ExecuteAsync("CreateReminder", """{"text":"pay rent","dateTime":"2026-12-01T09:00"}""", Ctx(h))).Message);
        Assert.True((await registry.ExecuteAsync("CreateReminder", """{"text":"pay rent","dateTime":"2026-12-01T09:00"}""",
            Ctx(h, "android.permission.POST_NOTIFICATIONS"))).Success);

        h.Db.AgentTools.Add(new AgentTool { Name = "MakeCall", Enabled = false });
        await h.Db.SaveChangesAsync();
        Assert.False((await registry.ExecuteAsync("MakeCall", """{"contact":"mum"}""", Ctx(h))).Success);

        Assert.Contains(h.Db.ToolExecutions, e => e.ToolName == "InitiateTransfer" && e.Status == ToolExecutionStatus.Rejected);
    }

    private sealed class ThrowingModel : IChatModel
    {
        public bool IsConfigured => true;
        public Task<ModelResponse> CompleteAsync(IReadOnlyList<ModelMessage> m, IReadOnlyList<ToolDefinition> t, CancellationToken ct) =>
            throw new HttpRequestException("boom");
    }
}
