using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Audit;
using ZeeVoice.Application.Common;
using ZeeVoice.Application.MobileMoney;
using ZeeVoice.Application.Validation;
using ZeeVoice.Domain;
using ZeeVoice.Domain.Entities;
using ZeeVoice.Infrastructure.Persistence;

namespace ZeeVoice.Infrastructure.Identity;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "zeevoice";
    public string Audience { get; set; } = "zeevoice-mobile";
    /// <summary>At least 32 bytes. Supply via secrets store; never commit a production key.</summary>
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
}

public interface ITokenService
{
    Task<AuthResponse> IssueAsync(ApplicationUser user, Guid? deviceId, CancellationToken ct);
    Task<AuthResponse> RefreshAsync(string refreshToken, string? ip, CancellationToken ct);
    Task RevokeAsync(Guid userId, string refreshToken, CancellationToken ct);
}

public sealed class TokenService(AppDbContext db, IOptions<JwtOptions> options, IAuditService audit, TimeProvider clock) : ITokenService
{
    private readonly JwtOptions _opt = options.Value;

    public async Task<AuthResponse> IssueAsync(ApplicationUser user, Guid? deviceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (refresh, session) = NewSession(user.Id, deviceId, now);
        db.UserSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return Build(user, deviceId, refresh, now);
    }

    /// <summary>Rotating refresh tokens. Re-use of a rotated token revokes every session for the user (token theft signal).</summary>
    public async Task<AuthResponse> RefreshAsync(string refreshToken, string? ip, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = Hash(refreshToken);
        var session = await db.UserSessions.FirstOrDefaultAsync(s => s.RefreshTokenHash == hash, ct)
                      ?? throw new UnauthorizedAccessException("Invalid refresh token.");

        if (session.RevokedAt is not null)
        {
            var all = await db.UserSessions.Where(s => s.UserId == session.UserId && s.RevokedAt == null).ToListAsync(ct);
            foreach (var s in all) s.RevokedAt = now;
            audit.Security(session.UserId, SecurityEventType.TokenReuseDetected, "Revoked refresh token was reused; all sessions revoked.", ip);
            await db.SaveChangesAsync(ct);
            throw new UnauthorizedAccessException("Session revoked. Please sign in again.");
        }
        if (!session.IsActive(now)) throw new UnauthorizedAccessException("Session expired. Please sign in again.");

        var user = await db.Users.FirstAsync(u => u.Id == session.UserId, ct);
        var (newRefresh, newSession) = NewSession(user.Id, session.UserDeviceId, now);
        session.RevokedAt = now;
        session.ReplacedBySessionId = newSession.Id;
        db.UserSessions.Add(newSession);
        audit.Security(user.Id, SecurityEventType.TokenRefreshed, null, ip);
        await db.SaveChangesAsync(ct);
        return Build(user, session.UserDeviceId, newRefresh, now);
    }

    public async Task RevokeAsync(Guid userId, string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var session = await db.UserSessions.FirstOrDefaultAsync(s => s.RefreshTokenHash == hash && s.UserId == userId, ct);
        if (session is { RevokedAt: null })
        {
            session.RevokedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
    }

    private (string Token, UserSession Session) NewSession(Guid userId, Guid? deviceId, DateTimeOffset now)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        return (token, new UserSession
        {
            UserId = userId,
            UserDeviceId = deviceId,
            RefreshTokenHash = Hash(token),
            ExpiresAt = now.AddDays(_opt.RefreshTokenDays)
        });
    }

    private AuthResponse Build(ApplicationUser user, Guid? deviceId, string refresh, DateTimeOffset now)
    {
        var expires = now.AddMinutes(_opt.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Name, user.FullName),
        };
        if (deviceId is not null) claims.Add(new Claim("device_id", deviceId.Value.ToString()));

        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_opt.SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(_opt.Issuer, _opt.Audience, claims, now.UtcDateTime, expires.UtcDateTime, creds);
        return new AuthResponse(new JwtSecurityTokenHandler().WriteToken(jwt), expires, refresh, user.Id, user.FullName, deviceId);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public sealed class UserDirectory(AppDbContext db) : IUserDirectory
{
    public async Task<string?> GetPhoneNumberAsync(Guid userId, CancellationToken ct) =>
        await db.Users.Where(u => u.Id == userId).Select(u => u.PhoneNumber).FirstOrDefaultAsync(ct) is { } p
        && Msisdn.TryNormalize(p, out var e164) ? e164 : null;
}
