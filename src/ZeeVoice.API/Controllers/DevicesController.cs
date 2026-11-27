using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ZeeVoice.API.Infrastructure;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Domain.Entities;

namespace ZeeVoice.API.Controllers;

[ApiController]
[Authorize]
[Route("api/devices")]
public sealed class DevicesController(IAppDbContext db) : ControllerBase
{
    public sealed record PermissionState(string Permission, bool Granted);
    public sealed record DeviceStatusRequest(bool IsDefaultAssistant, IReadOnlyList<PermissionState> Permissions);

    /// <summary>The app reports its Android permission state and default-assistant role on start-up and after changes.</summary>
    [HttpPut("current/status")]
    public async Task<IActionResult> ReportStatus(DeviceStatusRequest req, CancellationToken ct)
    {
        var deviceId = User.DeviceId();
        if (deviceId is null) return BadRequest(new { code = "no_device", detail = "Sign in with device information first." });
        var userId = User.UserId();
        var device = await db.UserDevices.Include(d => d.Permissions).FirstOrDefaultAsync(d => d.Id == deviceId && d.UserId == userId, ct);
        if (device is null) return NotFound();

        device.IsDefaultAssistant = req.IsDefaultAssistant;
        device.LastSeenAt = DateTimeOffset.UtcNow;
        foreach (var p in req.Permissions.Take(50))
        {
            var existing = device.Permissions.FirstOrDefault(x => x.Permission == p.Permission);
            if (existing is null) device.Permissions.Add(new DevicePermission { UserDeviceId = device.Id, Permission = p.Permission, Granted = p.Granted });
            else existing.Granted = p.Granted;
        }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var userId = User.UserId();
        return Ok(await db.UserDevices.AsNoTracking().Where(d => d.UserId == userId)
            .Select(d => new { d.Id, d.Model, d.OsVersion, d.IsDefaultAssistant, d.LastSeenAt }).ToListAsync(ct));
    }

    [HttpGet("/api/notifications")]
    public async Task<IActionResult> Notifications(CancellationToken ct)
    {
        var userId = User.UserId();
        return Ok(await db.NotificationRecords.AsNoTracking().Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt).Take(50)
            .Select(n => new { n.Id, Type = n.Type.ToString(), n.Title, n.Body, n.RelatedEntityId, n.CreatedAt, n.ReadAt }).ToListAsync(ct));
    }
}
