using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;

namespace CloudflareST
{
/// <summary>
/// Direct, per-IP HTTP transport. The URL retains its original Host/SNI and normal
/// certificate validation; ConnectCallback returns raw TCP, leaving TLS to HttpClient.
/// </summary>
internal static class IpHttpClient
{
    internal static void EnsureSupported()
    {
#if UNITY_BUILD
        throw new PlatformNotSupportedException("当前 netstandard2.1/Unity 构建不支持绑定候选 IP 的 HTTP(S) 测试；请使用 .NET 8 CLI，或使用 -dd 仅进行 ICMP/TCPing。");
#endif
    }

    /// <summary>The caller must enforce an end-to-end deadline, including body reads.</summary>
    internal static HttpClient Create(IPAddress ip, Uri uri, int port, TimeSpan timeout)
    {
        EnsureSupported();
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("测速地址必须是绝对 HTTP 或 HTTPS URL。", nameof(uri));
#if UNITY_BUILD
        throw new PlatformNotSupportedException();
#else
        // Preserve the existing -tp override; a nonstandard URL port takes precedence.
        var targetPort = uri.Port != 80 && uri.Port != 443 ? uri.Port : port;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = timeout,
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(ip, targetPort), token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
#endif
    }
}
}
