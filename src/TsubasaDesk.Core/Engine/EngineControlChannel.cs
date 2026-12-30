using System.Net.Sockets;

namespace TsubasaDesk.Core.Engine;

/// <summary>
/// Helpers for Yamabiko's local control plane. Since 313.33 the TCP control
/// address is read-only whenever the core created the companion Unix socket,
/// so commands such as /quit should try that socket before the TCP fallback.
/// </summary>
internal static class EngineControlChannel
{
    /// <summary>The .sock file Yamabiko places beside yamabiko.toml.</summary>
    public static string SocketPathForConfig(string configPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        return Path.ChangeExtension(configPath, ".sock");
    }

    /// <summary>
    /// Tries to stop a core over its optional Unix control socket. The socket
    /// is absent on older cores and when the core reports that it failed to
    /// create one; the caller then uses its existing TCP /quit path.
    /// </summary>
    public static Task<bool> TryQuitViaSocketAsync(string socketPath,
        Func<string, HttpMessageInvoker>? invokerFactory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        return TryQuitViaSocketCoreAsync(socketPath, invokerFactory ?? CreateUnixSocketInvoker);
    }

    private static async Task<bool> TryQuitViaSocketCoreAsync(string socketPath,
        Func<string, HttpMessageInvoker> invokerFactory)
    {
        try
        {
            using var invoker = invokerFactory(socketPath);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(900));
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/quit");
            using var response = await invoker.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception)
        {
            // Older cores and hosts where the core could not create the socket
            // still accept /quit at the TCP control address.
            return false;
        }
    }

    private static HttpMessageInvoker CreateUnixSocketInvoker(string socketPath)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(900),
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken)
                        .ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
        return new HttpMessageInvoker(handler);
    }
}
