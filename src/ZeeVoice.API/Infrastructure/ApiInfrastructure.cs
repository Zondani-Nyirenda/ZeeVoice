using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using ZeeVoice.Application.Abstractions;
using ZeeVoice.Application.Common;

namespace ZeeVoice.API.Infrastructure;

public static class ClaimsExtensions
{
    public static Guid UserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub"), out var id) ? id : throw new UnauthorizedAccessException();

    public static Guid? DeviceId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("device_id"), out var id) ? id : null;
}

/// <summary>Maps exceptions to RFC 7807 problem details with a stable "code" the app can switch on.</summary>
public sealed class AppExceptionHandler(ILogger<AppExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception ex, CancellationToken ct)
    {
        var (status, code, detail) = ex switch
        {
            NotFoundException e => (404, e.Code, e.Message),
            AppValidationException e => (400, e.Code, e.Message),
            ValidationException e => (400, "validation", string.Join(" ", e.Errors.Select(x => x.ErrorMessage))),
            BusinessRuleException e => (409, e.Code, e.Message),
            UnauthorizedAccessException e => (401, "unauthorized", string.IsNullOrEmpty(e.Message) ? "Unauthorized." : e.Message),
            _ => (500, "internal_error", "Something went wrong. Nothing was completed.")
        };
        if (status == 500) logger.LogError(ex, "Unhandled exception");

        ctx.Response.StatusCode = status;
        var problem = new ProblemDetails { Status = status, Title = code, Detail = detail, Instance = ctx.Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = ctx.TraceIdentifier;
        await ctx.Response.WriteAsJsonAsync(problem, ct);
        return true;
    }
}

[Authorize]
public sealed class AssistantHub : Hub;

public sealed class SignalRNotifier(IHubContext<AssistantHub> hub) : IRealtimeNotifier
{
    // SignalR's default user id provider uses ClaimTypes.NameIdentifier; we map "sub" via a custom provider below.
    public Task SendToUserAsync(Guid userId, string eventName, object payload, CancellationToken ct = default) =>
        hub.Clients.User(userId.ToString()).SendAsync(eventName, payload, ct);
}

public sealed class SubUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User?.FindFirstValue("sub");
}
