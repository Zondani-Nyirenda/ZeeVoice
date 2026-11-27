using Microsoft.EntityFrameworkCore;
using ZeeVoice.Application.Common;
using ZeeVoice.Domain;

namespace ZeeVoice.UnitTests;

public class TransactionServiceTests
{
    [Fact]
    public async Task Preview_normalises_number_uses_provider_name_and_sends_nothing()
    {
        using var h = new TestHarness();
        var tx = await h.PreviewAsync(200m, "0977 123 456");

        Assert.Equal("Previewed", tx.Status);
        Assert.Equal("+260977123456", tx.RecipientAccount);
        Assert.Equal("Sandbox Customer 3456", tx.RecipientName);
        Assert.Equal(2.00m, tx.Fee);
        Assert.Contains("Please confirm", tx.SpokenSummary);
        Assert.Equal(0, h.Provider.Submits);
    }

    [Theory]
    [InlineData(6000, "limit_exceeded")]
    [InlineData(10.555, "validation")]
    [InlineData(0, "validation")]
    public async Task Preview_rejects_invalid_amounts(decimal amount, string code)
    {
        using var h = new TestHarness();
        var ex = await Assert.ThrowsAnyAsync<AppException>(() => h.PreviewAsync(amount));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public async Task Preview_rejects_invalid_or_unregistered_recipient()
    {
        using var h = new TestHarness();
        await Assert.ThrowsAsync<AppValidationException>(() => h.PreviewAsync(10, "12345"));
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.PreviewAsync(10, "0970000000"));
        Assert.Equal("recipient_not_found", ex.Code);
    }

    [Fact]
    public async Task Confirm_submits_once_and_reconciliation_reports_real_result()
    {
        using var h = new TestHarness();
        var preview = await h.PreviewAsync(200m);

        var submitted = await h.ConfirmAsync(preview.Id);
        Assert.Equal("Submitted", submitted.Status); // pending customer approval, NOT success
        Assert.Equal(1, h.Provider.Submits);

        var final = await h.Transactions.ReconcileAsync(preview.Id);
        Assert.Equal("Succeeded", final.Status);
        Assert.Contains(h.Db.NotificationRecords, n => n.Type == NotificationType.TransactionSucceeded);
        Assert.Contains(h.Db.AuditLogs, a => a.Action == "transaction.confirmed");
    }

    [Fact]
    public async Task Confirm_with_same_idempotency_key_never_pays_twice()
    {
        using var h = new TestHarness();
        var preview = await h.PreviewAsync(50m);

        var first = await h.ConfirmAsync(preview.Id, "tap-123");
        var retry = await h.ConfirmAsync(preview.Id, "tap-123");

        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(1, h.Provider.Submits);
    }

    [Fact]
    public async Task Reusing_key_for_another_transaction_is_rejected()
    {
        using var h = new TestHarness();
        var a = await h.PreviewAsync(50m);
        await h.ConfirmAsync(a.Id, "tap-1");
        await h.Transactions.ReconcileAsync(a.Id);
        var b = await h.PreviewAsync(60m);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.ConfirmAsync(b.Id, "tap-1"));
        Assert.Equal("idempotency_conflict", ex.Code);
    }

    [Fact]
    public async Task Timeout_marks_uncertain_and_blocks_new_payments_until_reconciled()
    {
        using var h = new TestHarness();
        var preview = await h.PreviewAsync(100.13m); // sandbox: simulated timeout

        var result = await h.ConfirmAsync(preview.Id);
        Assert.Equal("Uncertain", result.Status);
        Assert.Contains("don't retry", result.SpokenSummary);

        var blocked = await Assert.ThrowsAsync<BusinessRuleException>(() => h.PreviewAsync(10m));
        Assert.Equal("transaction_outstanding", blocked.Code);

        var reconciled = await h.Transactions.ReconcileAsync(preview.Id);
        Assert.Equal("Succeeded", reconciled.Status);
        await h.PreviewAsync(10m); // unblocked
    }

    [Fact]
    public async Task Declined_payment_is_reported_as_failed()
    {
        using var h = new TestHarness();
        var preview = await h.PreviewAsync(20.66m);
        var result = await h.ConfirmAsync(preview.Id);
        Assert.Equal("Failed", result.Status);
        Assert.Contains("Insufficient funds", result.FailureReason);
        Assert.Contains(h.Db.NotificationRecords, n => n.Type == NotificationType.TransactionFailed);
    }

    [Fact]
    public async Task Expired_preview_cannot_be_confirmed()
    {
        using var h = new TestHarness();
        var preview = await h.PreviewAsync(20m);
        h.Clock.Advance(TimeSpan.FromMinutes(6));

        await Assert.ThrowsAsync<BusinessRuleException>(() => h.ConfirmAsync(preview.Id));
        Assert.Equal(0, h.Provider.Submits);
        Assert.Equal(TransactionStatus.Expired, (await h.Db.TransactionRequests.SingleAsync()).Status);
    }

    [Fact]
    public async Task Another_users_transaction_is_not_visible()
    {
        using var h = new TestHarness();
        var preview = await h.PreviewAsync(20m);
        await Assert.ThrowsAsync<NotFoundException>(() => h.Transactions.GetAsync(Guid.NewGuid(), preview.Id));
    }

    [Fact]
    public async Task Duplicate_success_webhook_is_idempotent()
    {
        using var h = new TestHarness();
        var preview = await h.PreviewAsync(30m);
        await h.ConfirmAsync(preview.Id);

        await h.Transactions.ApplyProviderCallbackAsync("SANDBOX", preview.Id, Application.MobileMoney.ProviderOutcome.Succeeded, "R1", null);
        await h.Transactions.ApplyProviderCallbackAsync("SANDBOX", preview.Id, Application.MobileMoney.ProviderOutcome.Succeeded, "R1", null);

        Assert.Single(h.Db.NotificationRecords, n => n.Type == NotificationType.TransactionSucceeded);
    }
}
