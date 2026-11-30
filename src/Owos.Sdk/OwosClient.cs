using System.Net.Sockets;
using Grpc.Core;
using Grpc.Core.Interceptors;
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

    private OwosClient(GrpcChannel channel, string token)
    {
        _channel = channel;

        // Every call made through this invoker carries the launch token.
        CallInvoker = channel.Intercept(headers =>
        {
            headers.Add(OwosApi.TokenHeader, token);
            return headers;
        });

        _apps = new Apps.AppsClient(CallInvoker);
    }

    /// <summary>The socket this client is connected to.</summary>
    public string SocketPath { get; private init; } = "";

    /// <summary>
    /// For the test tools in this repo only (see InternalsVisibleTo in Owos.Sdk.csproj).
    /// Lets them call development-only services with the same token and socket.
    /// </summary>
    internal CallInvoker CallInvoker { get; }

    /// <summary>
    /// Connects to owosd. Apps launched by owosd find the socket in OWOS_SOCKET and
    /// their launch token in OWOS_TOKEN. Test tools can pass both by hand.
    /// </summary>
    public static OwosClient Connect(string? socketPath = null, string? token = null)
    {
        socketPath ??= OwosApi.ResolveSocketPath();
        token ??= Environment.GetEnvironmentVariable(OwosApi.TokenEnvVar);

        if (string.IsNullOrEmpty(token))
        {
            throw new InvalidOperationException(
                $"No launch token. owosd sets {OwosApi.TokenEnvVar} when it launches an app.");
        }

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

        return new OwosClient(channel, token) { SocketPath = socketPath };
    }

    /// <summary>Which OS and API level this device runs.</summary>
    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        return await _apps.GetSystemInfoAsync(
            new GetSystemInfoRequest(), cancellationToken: cancellationToken);
    }

    public void Dispose() => _channel.Dispose();
}