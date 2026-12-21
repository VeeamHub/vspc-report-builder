using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReportBuilder.Service.Api;

/// <summary>
/// Rejects /api requests that don't come from this machine (or an address listed in
/// ReportBuilder:AllowedRemoteAddresses). VSPC calls the plugin service from the same host, so this stops anyone
/// on the network from forging X-User-Uid or calling the unauthenticated purge and log endpoints directly.
/// Static UI content stays reachable, as VSPC requires it to be public.
/// </summary>
public sealed class SameHostApiMiddleware
{
    private static readonly TimeSpan AddressCacheDuration = TimeSpan.FromMinutes(1);

    private readonly RequestDelegate _next;
    private readonly ILogger<SameHostApiMiddleware> _logger;
    private readonly HashSet<IPAddress> _configuredAddresses;
    private HashSet<IPAddress> _localAddresses = new();
    private DateTime _localAddressesExpireUtc = DateTime.MinValue;

    public SameHostApiMiddleware(RequestDelegate next, IOptions<ReportBuilderOptions> options, ILogger<SameHostApiMiddleware> logger)
    {
        _next = next;
        _logger = logger;
        _configuredAddresses = new HashSet<IPAddress>();
        foreach (var value in options.Value.AllowedRemoteAddresses)
        {
            if (IPAddress.TryParse(value, out var address))
            {
                _configuredAddresses.Add(Normalize(address));
            }
            else
            {
                logger.LogWarning("Ignoring invalid entry '{Address}' in ReportBuilder:AllowedRemoteAddresses.", value);
            }
        }
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            return _next(context);
        }

        // VSPC calls the log and purge endpoints directly. The UI proxy forwards every path under the declared "/" page
        // and adds X-User-Uid / X-Forwarded-For, so a request carrying those headers came from a portal user, not VSPC.
        if (IsVspcOnlyEndpoint(context.Request.Path)
            && (context.Request.Headers.ContainsKey(PortalAdministratorFilter.UserUidHeader) || context.Request.Headers.ContainsKey("X-Forwarded-For")))
        {
            _logger.LogWarning("Rejected proxied {Method} {Path}: this endpoint is only callable by VSPC directly.", context.Request.Method, context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        var remote = context.Connection.RemoteIpAddress;
        if (remote == null || IsAllowed(Normalize(remote)))
        {
            // A null address means an in-process test server, not a network client.
            return _next(context);
        }

        _logger.LogWarning(
            "Rejected {Method} {Path} from remote address {RemoteAddress}. Add it to ReportBuilder:AllowedRemoteAddresses if VSPC runs on another host.",
            context.Request.Method, context.Request.Path, remote);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private static bool IsVspcOnlyEndpoint(PathString path) =>
        path.StartsWithSegments("/api/v1/logs", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/api/v1/localdata", StringComparison.OrdinalIgnoreCase);

    private bool IsAllowed(IPAddress address) =>
        IPAddress.IsLoopback(address) || _configuredAddresses.Contains(address) || GetLocalAddresses().Contains(address);

    // Interface addresses can change (DHCP, adapters), so refresh them periodically.
    private HashSet<IPAddress> GetLocalAddresses()
    {
        if (DateTime.UtcNow < _localAddressesExpireUtc)
        {
            return _localAddresses;
        }

        HashSet<IPAddress> addresses;
        try
        {
            addresses = NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Select(a => Normalize(a.Address))
                .ToHashSet();
        }
        catch (NetworkInformationException ex)
        {
            _logger.LogWarning(ex, "Unable to read local network addresses; only loopback API requests are accepted.");
            addresses = new HashSet<IPAddress>();
        }

        _localAddresses = addresses;
        _localAddressesExpireUtc = DateTime.UtcNow + AddressCacheDuration;
        return addresses;
    }

    private static IPAddress Normalize(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }
        // ScopeId exists only on IPv6 addresses; reading it on IPv4 throws.
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            // Link-local addresses carry a scope (interface) ID that differs between the two ends; compare without it.
            return new IPAddress(address.GetAddressBytes());
        }
        return address;
    }
}
