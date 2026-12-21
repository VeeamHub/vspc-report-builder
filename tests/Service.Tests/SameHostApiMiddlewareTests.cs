using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ReportBuilder.Service;
using ReportBuilder.Service.Api;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class SameHostApiMiddlewareTests
{
    [Theory]
    [InlineData("/api/v1/reports", "127.0.0.1", 200)]
    [InlineData("/api/v1/localdata", "::1", 200)]
    [InlineData("/api/v1/localdata", "::ffff:127.0.0.1", 200)]
    [InlineData("/api/v1/localdata", "203.0.113.5", 403)]
    [InlineData("/api/v1/reports", "203.0.113.5", 403)]
    [InlineData("/api/v1/reports", "198.51.100.7", 200)] // listed in AllowedRemoteAddresses
    [InlineData("/index.html", "203.0.113.5", 200)]      // static UI stays public
    [InlineData("/plugins/x/", "203.0.113.5", 200)]
    public async Task FiltersApiRequestsByRemoteAddress(string path, string remoteAddress, int expectedStatus)
    {
        var options = Options.Create(new ReportBuilderOptions { AllowedRemoteAddresses = new[] { "198.51.100.7", "not-an-ip" } });
        var middleware = new SameHostApiMiddleware(_ => Task.CompletedTask, options, NullLogger<SameHostApiMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);

        await middleware.InvokeAsync(context);

        Assert.Equal(expectedStatus, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/localdata", null, 200)]                 // VSPC calling directly
    [InlineData("/api/v1/logs", null, 200)]
    [InlineData("/api/v1/localdata", "X-User-Uid", 403)]         // came through the UI proxy
    [InlineData("/api/v1/LocalData", "X-User-Uid", 403)]
    [InlineData("/api/v1/logs", "X-Forwarded-For", 403)]
    [InlineData("/api/v1/reports", "X-User-Uid", 200)]           // normal UI API call
    [InlineData("/api/v1/healthcheck", "X-Forwarded-For", 200)]
    public async Task RejectsProxiedCallsToVspcOnlyEndpoints(string path, string? proxyHeader, int expectedStatus)
    {
        var middleware = new SameHostApiMiddleware(_ => Task.CompletedTask, Options.Create(new ReportBuilderOptions()), NullLogger<SameHostApiMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        if (proxyHeader != null)
        {
            context.Request.Headers[proxyHeader] = "11111111-1111-1111-1111-111111111111";
        }

        await middleware.InvokeAsync(context);

        Assert.Equal(expectedStatus, context.Response.StatusCode);
    }
}
