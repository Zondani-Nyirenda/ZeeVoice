using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ZeeVoice.Application.Agent;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Application.Security;
using ZeeVoice.Infrastructure.Security;

namespace ZeeVoice.UnitTests;

public class RedactorTests
{
    private readonly SensitiveDataRedactor _r = new();

    [Theory]
    [InlineData("send 200 to john my pin is 1234", "1234")]
    [InlineData("PIN: 5 6 7 8", "5 6 7 8")]
    [InlineData("the otp is 482913", "482913")]
    [InlineData("my password is hunter22", "hunter22")]
    [InlineData("card 4111 1111 1111 1111 please", "4111 1111 1111 1111")]
    public void Removes_secrets(string input, string secret)
    {
        var result = _r.Redact(input);
        Assert.True(result.WasRedacted);
        Assert.DoesNotContain(secret, result.Text);
        Assert.Contains(SensitiveDataRedactor.Mask, result.Text);
    }

    [Theory]
    [InlineData("send K200 to 0977123456")]
    [InlineData("set an alarm for 6:30")]
    public void Leaves_normal_commands_alone(string input)
    {
        var result = _r.Redact(input);
        Assert.False(result.WasRedacted);
        Assert.Equal(input, result.Text);
    }
}

public class MsisdnTests
{
    [Theory]
    [InlineData("0977123456", "+260977123456")]
    [InlineData("977123456", "+260977123456")]
    [InlineData("+260 97 712 3456", "+260977123456")]
    [InlineData("260761234567", "+260761234567")]
    public void Normalises_zambian_numbers(string input, string expected)
    {
        Assert.True(Msisdn.TryNormalize(input, out var e164));
        Assert.Equal(expected, e164);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("0211234567")] // landline
    [InlineData("+27821234567")] // South Africa
    public void Rejects_non_zambian_mobiles(string input) => Assert.False(Msisdn.TryNormalize(input, out _));
}

public class LocalIntentParserTests
{
    [Theory]
    [InlineData("call mum", "MakeCall", "mum")]
    [InlineData("Call John Banda please", "MakeCall", "John Banda")]
    [InlineData("set an alarm for 6:30 am", "SetAlarm", "06:30")]
    [InlineData("set alarm for 7 pm", "SetAlarm", "19:00")]
    [InlineData("open WhatsApp", "OpenApplication", "WhatsApp")]
    [InlineData("open the camera", "OpenCamera", null)]
    [InlineData("what's my battery level?", "CheckBattery", null)]
    public void Recognises_simple_commands(string text, string tool, string? expectedArg)
    {
        var intent = LocalIntentParser.TryParse(text);
        Assert.NotNull(intent);
        Assert.Equal(tool, intent.ToolName);
        if (expectedArg is not null) Assert.Contains(expectedArg, intent.ArgumentsJson);
    }

    [Theory]
    [InlineData("send K200 to John")]          // money always goes to the model + preview flow
    [InlineData("call me a taxi")]
    [InlineData("set an alarm for 25:00")]
    [InlineData("what is the weather in Lusaka")]
    public void Leaves_everything_else_to_the_model(string text) => Assert.Null(LocalIntentParser.TryParse(text));
}

public class WebhookVerifierTests
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    private HmacWebhookVerifier Verifier => new(Options.Create(new WebhookOptions { Secrets = new() { ["SANDBOX"] = "s3cret" } }), _clock);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"externalId\":\"x\"}");

    [Fact]
    public void Accepts_valid_signature()
    {
        var ts = "1800000000";
        Assert.True(Verifier.Verify("SANDBOX", ts, HmacWebhookVerifier.Sign("s3cret", ts, Body), Body));
    }

    [Fact]
    public void Rejects_tampered_body_wrong_secret_and_replay()
    {
        var ts = "1800000000";
        var sig = HmacWebhookVerifier.Sign("s3cret", ts, Body);
        Assert.False(Verifier.Verify("SANDBOX", ts, sig, Encoding.UTF8.GetBytes("{\"externalId\":\"y\"}")));
        Assert.False(Verifier.Verify("SANDBOX", ts, HmacWebhookVerifier.Sign("wrong", ts, Body), Body));
        Assert.False(Verifier.Verify("UNKNOWN", ts, sig, Body));

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(Verifier.Verify("SANDBOX", ts, sig, Body)); // replayed after tolerance window
    }
}
