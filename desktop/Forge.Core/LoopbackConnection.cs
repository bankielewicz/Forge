using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Forge.Core;

// The one connection of a step, only to 127.0.0.1. When the server ends it, the step ends too: another program could
// answer a second connection. No proxy, no other address, no cookies, no user name and no key go with it.
internal static class LoopbackConnection {
    public static HttpMessageHandler Open(int port) => Open(port, DialAsync);

    internal static HttpMessageHandler Open(int port, Func<int, CancellationToken, ValueTask<Stream>> dial) {
        int dialed = 0;
        return new SocketsHttpHandler {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.None,
            ActivityHeadersPropagator = null,
            MaxConnectionsPerServer = 1,
            MaxResponseHeadersLength = 16,
            ConnectCallback = (_, cancel) => Interlocked.Exchange(ref dialed, 1) == 0 ? dial(port, cancel) : throw new IOException("A step has one connection only.")
        };
    }

    private static async ValueTask<Stream> DialAsync(int port, CancellationToken cancel) {
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try {
            await socket.ConnectAsync(IPAddress.Loopback, port, cancel);
            return new NetworkStream(socket, ownsSocket: true);
        } catch {
            socket.Dispose();
            throw;
        }
    }
}
