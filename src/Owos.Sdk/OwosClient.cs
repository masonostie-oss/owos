using System.Net.Sockets;
using Grpc.Net.Client;
using Owos.Api;
using Owos.Api.V1;

namespace Owos.Sdk;

/// <summary>
/// An app's connection to owosd. Apps use this, never the socket directly.
/// </summary>
public sealed class OwosClient : IDisposable
{
    private readonly GrpcChannel _channel;
    private readonly Apps.AppsClient _apps;

    private OwosClient(GrpcChannel channel)
    {
        _channel = channel;
        _apps = new Apps.AppsClient(channel);
    }

    /// <summary>The socket this client is connected to.</summary>
    public string SocketPath { get; private init; } = "";

    /// <summary>
    /// Connects to owosd. Apps launched by owosd find the socket through OWOS_SOCKET;
    /// tools run by hand fall back to the default location.
    /// </summary>
    public static OwosClient Connect(string? socketPath = null)
    {
        socketPath ??= OwosApi.ResolveSocketPath();

        if (!File.Exists(socketPath))
        {
            throw new InvalidOperationException(
                $"owosd is not running (no socket at {socketPath}).");
        }

        var endPoint = new UnixDomainSocketEndPoint(socketPath);

        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(endPoint, cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };

        // The address is a placeholder; every connection goes through the socket above.
        var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
        });

        return new OwosClient(channel) { SocketPath = socketPath };
    }

    /// <summary>Which OS and API level this device runs.</summary>
    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        return await _apps.GetSystemInfoAsync(
            new GetSystemInfoRequest(), cancellationToken: cancellationToken);
    }

    public void Dispose() => _channel.Dispose();
}