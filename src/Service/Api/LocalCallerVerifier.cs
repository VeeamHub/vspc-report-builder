using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReportBuilder.Service.Api;

/// <summary>The outcome of checking which local process sent a request.</summary>
public sealed record LocalCallerCheck(bool Allowed, string Caller);

/// <summary>
/// Decides whether a request may carry a trusted X-User-Uid header. VSPC doesn't sign that header, so any program on
/// the VSPC server could send it. This finds the process at the other end of the TCP connection and accepts it only if
/// it runs as SYSTEM, a built-in service account, the plugin's own account or a local administrator, as VSPC's services
/// do. A program started by an ordinary user (PowerShell, curl, a browser) is refused.
/// Connections from other hosts (allowed through ReportBuilder:AllowedRemoteAddresses) can't be checked and are accepted.
/// </summary>
public sealed class LocalCallerVerifier
{
    private const string ConnectionItemKey = "ReportBuilder.LocalCallerCheck";

    private readonly ReportBuilderOptions _options;
    private readonly ILogger<LocalCallerVerifier> _logger;

    public LocalCallerVerifier(IOptions<ReportBuilderOptions> options, ILogger<LocalCallerVerifier> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public LocalCallerCheck Check(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        // A null address means an in-process test server; outside Windows the plugin only runs for development.
        if (!_options.RequirePrivilegedLocalCaller || remote == null || !OperatingSystem.IsWindows())
        {
            return new LocalCallerCheck(true, "not checked");
        }

        // Keep-alive connections carry many requests; the process at the other end can't change, so check it once.
        var items = context.Features.Get<IConnectionItemsFeature>()?.Items;
        if (items != null && items.TryGetValue(ConnectionItemKey, out var cached) && cached is LocalCallerCheck previous)
        {
            return previous;
        }

        LocalCallerCheck result;
        try
        {
            result = CheckWindows(remote, context.Connection.RemotePort, context.Connection.LocalPort);
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Unable to identify the local process that sent a request from {Address}:{Port}.", remote, context.Connection.RemotePort);
            result = new LocalCallerCheck(false, "unknown process");
        }

        if (items != null)
        {
            items[ConnectionItemKey] = result;
        }
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static LocalCallerCheck CheckWindows(IPAddress remote, int remotePort, int localPort)
    {
        var address = Normalize(remote);
        var pid = FindOwningProcess(address, remotePort, localPort);
        if (pid == null)
        {
            // Not in this machine's connection table, so the request came from another host.
            return IPAddress.IsLoopback(address)
                ? new LocalCallerCheck(false, "unknown process")
                : new LocalCallerCheck(true, $"remote host {address}");
        }

        var process = DescribeProcess(pid.Value, out var identity);
        using (identity)
        {
            if (identity == null)
            {
                return new LocalCallerCheck(false, process);
            }
            var caller = $"{process} as {AccountName(identity)}";
            return new LocalCallerCheck(IsPrivileged(identity), caller);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsPrivileged(WindowsIdentity identity)
    {
        if (identity.User is not { } sid)
        {
            return false;
        }
        if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || sid.IsWellKnown(WellKnownSidType.LocalServiceSid)
            || sid.IsWellKnown(WellKnownSidType.NetworkServiceSid))
        {
            return true;
        }
        using (var self = WindowsIdentity.GetCurrent())
        {
            if (self.User != null && sid.Equals(self.User))
            {
                return true;
            }
        }
        // IsInRole ignores deny-only groups, so an administrator's non-elevated programs don't count.
        return new WindowsPrincipal(identity).IsInRole(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
    }

    [SupportedOSPlatform("windows")]
    private static string AccountName(WindowsIdentity identity)
    {
        try
        {
            return identity.Name;
        }
        catch (SystemException)
        {
            return identity.User?.Value ?? "unknown account";
        }
    }

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    // ---- Connection table: find the process whose socket is the client end of this connection. ----

    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidConnections = 4;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int addressFamily, int tableClass, int reserved);

    [SupportedOSPlatform("windows")]
    private static int? FindOwningProcess(IPAddress clientAddress, int clientPort, int serverPort)
    {
        // The client may be an IPv4 or IPv6 socket whichever way the server sees it, so look in both tables.
        return FindIn(AfInet, clientAddress, clientPort, serverPort) ?? FindIn(AfInet6, clientAddress, clientPort, serverPort);
    }

    private static int? FindIn(int family, IPAddress clientAddress, int clientPort, int serverPort)
    {
        var size = 0;
        var buffer = IntPtr.Zero;
        try
        {
            int status;
            // The table can grow between the size query and the read; retry a few times.
            for (var attempt = 0; ; attempt++)
            {
                status = GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidConnections, 0);
                if (status != ErrorInsufficientBuffer || attempt >= 4)
                {
                    break;
                }
                if (buffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(buffer);
                }
                buffer = Marshal.AllocHGlobal(size);
            }
            if (status != 0)
            {
                throw new Win32Exception(status);
            }

            var count = Marshal.ReadInt32(buffer);
            // MIB_TCPROW_OWNER_PID: state, local addr, local port, remote addr, remote port, pid (6 DWORDs).
            // MIB_TCP6ROW_OWNER_PID: local addr[16], local scope, local port, remote addr[16], remote scope, remote port, state, pid.
            var rowSize = family == AfInet ? 24 : 56;
            for (var i = 0; i < count; i++)
            {
                var row = buffer + 4 + (i * rowSize);
                IPAddress localAddress;
                int localPort, remotePort, pid;
                if (family == AfInet)
                {
                    localAddress = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row, 4)));
                    localPort = Port(Marshal.ReadInt32(row, 8));
                    remotePort = Port(Marshal.ReadInt32(row, 16));
                    pid = Marshal.ReadInt32(row, 20);
                }
                else
                {
                    var bytes = new byte[16];
                    Marshal.Copy(row, bytes, 0, 16);
                    localAddress = new IPAddress(bytes);
                    localPort = Port(Marshal.ReadInt32(row, 20));
                    remotePort = Port(Marshal.ReadInt32(row, 44));
                    pid = Marshal.ReadInt32(row, 52);
                }

                if (localPort == clientPort && remotePort == serverPort && Normalize(localAddress).Equals(clientAddress))
                {
                    return pid;
                }
            }
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    // Ports are stored in network byte order in the low 16 bits.
    private static int Port(int value) => BinaryPrimitives.ReverseEndianness((ushort)(value & 0xFFFF));

    // ---- Process identity ----

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const uint TokenDuplicate = 0x0002;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Describes the process (its path and id) and returns its identity, or null if it can't be read.</summary>
    [SupportedOSPlatform("windows")]
    private static string DescribeProcess(int pid, out WindowsIdentity? identity)
    {
        identity = null;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero)
        {
            return $"process {pid} (cannot be opened: error {Marshal.GetLastWin32Error()})";
        }
        try
        {
            var name = new StringBuilder(1024);
            var length = name.Capacity;
            var description = QueryFullProcessImageName(process, 0, name, ref length)
                ? $"{name.ToString(0, length)} (process {pid})"
                : $"process {pid}";

            if (!OpenProcessToken(process, TokenQuery | TokenDuplicate, out var token))
            {
                return $"{description} (account cannot be read: error {Marshal.GetLastWin32Error()})";
            }
            try
            {
                // WindowsIdentity duplicates the token, so ours can be closed straight away.
                identity = new WindowsIdentity(token);
            }
            finally
            {
                CloseHandle(token);
            }
            return description;
        }
        finally
        {
            CloseHandle(process);
        }
    }
}
