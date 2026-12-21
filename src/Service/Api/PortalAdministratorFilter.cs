using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Veeam.AC.Service.Users;
using ReportBuilder.Service.Vspc;

namespace ReportBuilder.Service.Api;

/// <summary>
/// Restricts plugin API access to enabled VSPC users with the Portal Administrator role.
/// The authenticated user is identified by the X-User-Uid header added by the VSPC UI proxy.
/// </summary>
public sealed class PortalAdministratorFilter : IEndpointFilter
{
    public const string UserUidHeader = "X-User-Uid";
    public const string UserUidItemKey = "VspcUserUid";
    public const string UserNameItemKey = "VspcUserName";

    private readonly VspcUsersAccess _users;
    private readonly LocalCallerVerifier _callers;
    private readonly IWebHostEnvironment _environment;
    private readonly ReportBuilderOptions _options;
    private readonly ILogger<PortalAdministratorFilter> _logger;

    public PortalAdministratorFilter(
        VspcUsersAccess users,
        LocalCallerVerifier callers,
        IWebHostEnvironment environment,
        IOptions<ReportBuilderOptions> options,
        ILogger<PortalAdministratorFilter> logger)
    {
        _users = users;
        _callers = callers;
        _environment = environment;
        _options = options.Value;
        _logger = logger;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;

        if (_environment.IsDevelopment() && _options.DisableAuthorizationInDevelopment)
        {
            httpContext.Items[UserUidItemKey] = "development";
            httpContext.Items[UserNameItemKey] = "Development user";
            return await next(context);
        }

        // VSPC doesn't sign X-User-Uid, so it is only believed from a process that could be VSPC.
        var caller = _callers.Check(httpContext);
        if (!caller.Allowed)
        {
            _logger.LogWarning(
                "Denied {Method} {Path}: the request came from {Caller}, which isn't running as SYSTEM, a service account or an administrator, so its user header isn't trusted.",
                httpContext.Request.Method, httpContext.Request.Path, caller.Caller);
            return ApiResults.Error(StatusCodes.Status403Forbidden, "Requests must come through the VSPC portal.");
        }

        // VSPC sets exactly one value. More than one means a browser-supplied header was passed along with VSPC's.
        var values = httpContext.Request.Headers[UserUidHeader];
        var header = values.ToString();
        if (values.Count != 1 || !Guid.TryParse(header, out var userUid))
        {
            LogDenied(httpContext, header, "missing or invalid user header");
            return ApiResults.Error(StatusCodes.Status401Unauthorized, "Authentication is required.");
        }

        UserInfo? user;
        try
        {
            user = await _users.GetUserAsync(userUid, httpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Unable to verify VSPC user {UserUid}.", userUid);
            return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, "Unable to verify user permissions. Try again later.");
        }

        if (user == null || user.Status == UserStatus.Disabled)
        {
            LogDenied(httpContext, header, "unknown or disabled user");
            return ApiResults.Error(StatusCodes.Status401Unauthorized, "Authentication is required.");
        }

        // VSPC "Portal Administrator" maps to the "administrator" role in the Users gRPC API.
        if (user.Role != UserRole.Administrator)
        {
            LogDenied(httpContext, header, $"role '{user.Role}' is not Portal Administrator");
            return ApiResults.Error(StatusCodes.Status403Forbidden, "Only Portal Administrators can use Report Builder.");
        }

        httpContext.Items[UserUidItemKey] = userUid.ToString();
        httpContext.Items[UserNameItemKey] = DisplayName(user);
        return await next(context);
    }

    /// <summary>The login VSPC shows in its header (for example SPC\Administrator), or the person's name if there is none.</summary>
    public static string? DisplayName(UserInfo user)
    {
        if (!string.IsNullOrWhiteSpace(user.Name))
        {
            return user.Name;
        }
        var fullName = $"{user.FirstName} {user.LastName}".Trim();
        return fullName.Length > 0 ? fullName : null;
    }

    private void LogDenied(HttpContext httpContext, string userUid, string reason) =>
        _logger.LogWarning(
            "Denied {Method} {Path} for user '{UserUid}' from {ForwardedFor}: {Reason}.",
            httpContext.Request.Method,
            httpContext.Request.Path,
            Sanitize(userUid),
            Sanitize(httpContext.Request.Headers["X-Forwarded-For"].ToString()),
            reason);

    // Header values are client-controlled; strip line breaks and cap length before logging.
    private static string Sanitize(string value)
    {
        var cleaned = value.Replace('\r', ' ').Replace('\n', ' ');
        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }
}
