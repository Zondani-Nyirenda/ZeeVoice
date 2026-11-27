using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ZeeVoice.API.Infrastructure;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.Common;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Application.Validation;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;
using ZeeVoice.Infrastructure.Identity;
using ZeeVoice.Infrastructure.Persistence;

namespace ZeeVoice.API.Controllers;

[ApiController]
[Route("api/auth")]
[EnableRateLimiting("auth")]
public sealed class AuthController(
    UserManager<ApplicationUser> users,
    AppDbContext db,
    ITokenService tokens,
    IAuditService audit,
    IValidator<RegisterRequest> registerValidator,
    IValidator<LoginRequest> loginValidator) : ControllerBase
{
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req, CancellationToken ct)
    {
        await registerValidator.ValidateAndThrowAsync(req, ct);
        Msisdn.TryNormalize(req.PhoneNumber, out var phone);

        var user = new ApplicationUser { UserName = req.Email, Email = req.Email, FullName = req.FullName, PhoneNumber = phone };
        var result = await users.CreateAsync(user, req.Password);
        if (!result.Succeeded)
            throw new AppValidationException(string.Join(" ", result.Errors.Select(e => e.Description)));

        db.AssistantSettings.Add(new AssistantSettings { UserId = user.Id, DefaultPaymentProvider = await DefaultProviderAsync(ct) });
        var deviceId = await UpsertDeviceAsync(user.Id, req.Device, ct);
        audit.Record(user.Id, "user.registered");
        await db.SaveChangesAsync(ct);
        return Ok(await tokens.IssueAsync(user, deviceId, ct));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req, CancellationToken ct)
    {
        await loginValidator.ValidateAndThrowAsync(req, ct);
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var user = await users.FindByEmailAsync(req.Email);

        if (user is null || await users.IsLockedOutAsync(user) || !await users.CheckPasswordAsync(user, req.Password))
        {
            if (user is not null) await users.AccessFailedAsync(user);
            audit.Security(user?.Id, SecurityEventType.LoginFailed, null, ip);
            await db.SaveChangesAsync(ct);
            throw new UnauthorizedAccessException("Incorrect email or password.");
        }

        await users.ResetAccessFailedCountAsync(user);
        var deviceId = await UpsertDeviceAsync(user.Id, req.Device, ct);
        audit.Security(user.Id, SecurityEventType.LoginSucceeded, null, ip);
        await db.SaveChangesAsync(ct);
        return Ok(await tokens.IssueAsync(user, deviceId, ct));
    }

    [HttpPost("refresh")]
    public async Task<ActionResult<AuthResponse>> Refresh(RefreshRequest req, CancellationToken ct) =>
        Ok(await tokens.RefreshAsync(req.RefreshToken, HttpContext.Connection.RemoteIpAddress?.ToString(), ct));

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(RefreshRequest req, CancellationToken ct)
    {
        await tokens.RevokeAsync(User.UserId(), req.RefreshToken, ct);
        return NoContent();
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = User.UserId();
        var u = await db.Users.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Id, x.FullName, x.Email, x.PhoneNumber, x.CreatedAt }).FirstOrDefaultAsync(ct);
        return u is null ? NotFound() : Ok(u);
    }

    private async Task<string?> DefaultProviderAsync(CancellationToken ct) =>
        await db.PaymentProviders.Where(p => p.Enabled).OrderBy(p => p.Code).Select(p => p.Code).FirstOrDefaultAsync(ct);

    private async Task<Guid?> UpsertDeviceAsync(Guid userId, DeviceInfo? info, CancellationToken ct)
    {
        if (info is null || string.IsNullOrWhiteSpace(info.DeviceIdentifier)) return null;
        var device = await db.UserDevices.FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceIdentifier == info.DeviceIdentifier, ct);
        if (device is null)
        {
            device = new UserDevice { UserId = userId, DeviceIdentifier = info.DeviceIdentifier, Model = info.Model, OsVersion = info.OsVersion };
            db.UserDevices.Add(device);
            audit.Security(userId, SecurityEventType.DeviceRegistered, $"{info.Model} / {info.OsVersion}");
        }
        device.PushToken = info.PushToken ?? device.PushToken;
        device.OsVersion = info.OsVersion;
        device.LastSeenAt = DateTimeOffset.UtcNow;
        return device.Id;
    }
}
