using System;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Net.Client;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Veeam.AC.Service.PluginManager;
using Veeam.AC.Service.Users;
using ReportBuilder.Service.Manifest;

namespace ReportBuilder.Service.Vspc;

public sealed class VspcUsersAccess : IDisposable
{
    private static readonly TimeSpan RoleCacheDuration = TimeSpan.FromSeconds(60);

    private readonly PluginRegistry.PluginRegistryClient _registryClient;
    private readonly PluginManifestService _manifestService;
    private readonly IMemoryCache _cache;
    private readonly ILogger<VspcUsersAccess> _logger;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private GrpcChannel? _channel;
    private string? _channelEndpoint;

    public VspcUsersAccess(
        PluginRegistry.PluginRegistryClient registryClient,
        PluginManifestService manifestService,
        IMemoryCache cache,
        ILogger<VspcUsersAccess> logger)
    {
        _registryClient = registryClient;
        _manifestService = manifestService;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>Returns the VSPC user, or null if no user with this UID exists.</summary>
    public async Task<UserInfo?> GetUserAsync(Guid userUid, CancellationToken cancellationToken)
    {
        var cacheKey = $"vspc-user:{userUid:N}";
        if (_cache.TryGetValue(cacheKey, out UserInfo? cached))
        {
            return cached;
        }

        var client = await ConnectAsync(cancellationToken);
        UserInfo? user;
        try
        {
            var reply = await client.getUserAsync(
                new UserRequest { PluginId = _manifestService.PluginId.ToString(), InstanceUid = userUid.ToString() },
                cancellationToken: cancellationToken);
            user = reply.User;
        }
        catch (Grpc.Core.RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            user = null;
        }
        catch (Grpc.Core.RpcException)
        {
            ResetChannel();
            throw;
        }

        _cache.Set(cacheKey, user, RoleCacheDuration);
        return user;
    }

    private async Task<UserService.UserServiceClient> ConnectAsync(CancellationToken cancellationToken)
    {
        await _connectLock.WaitAsync(cancellationToken);
        try
        {
            if (_channel == null)
            {
                var reply = await _registryClient.discoverServiceAsync(
                    new PluginDiscoverServiceRequest { Service = VspcServiceName.Users, PluginId = _manifestService.PluginId.ToString() },
                    cancellationToken: cancellationToken);

                _logger.LogInformation("Connecting to VSPC Users service at '{Endpoint}'.", reply.ServiceEndpoint);
                _channel = GrpcChannel.ForAddress(reply.ServiceEndpoint, new GrpcChannelOptions
                {
                    HttpHandler = VspcHttpHandlerFactory.Create(reply.TrustedTlsCertificateHash, presentClientCertificate: true),
                    DisposeHttpClient = true,
                });
                _channelEndpoint = reply.ServiceEndpoint;
            }

            return new UserService.UserServiceClient(_channel);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private void ResetChannel()
    {
        var channel = Interlocked.Exchange(ref _channel, null);
        if (channel != null)
        {
            _logger.LogWarning("Resetting connection to VSPC Users service at '{Endpoint}'.", _channelEndpoint);
            channel.Dispose();
        }
    }

    public void Dispose()
    {
        _channel?.Dispose();
        _connectLock.Dispose();
    }
}
