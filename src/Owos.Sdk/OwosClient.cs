using System.Net.Sockets;
using System.Runtime.CompilerServices;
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
    private readonly Settings.SettingsClient _settings;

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
        _settings = new Settings.SettingsClient(CallInvoker);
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

    // ----- Apps -----

    /// <summary>Which OS and API level this device runs.</summary>
    public async Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        return await _apps.GetSystemInfoAsync(
            new GetSystemInfoRequest(), cancellationToken: cancellationToken);
    }

    // ----- Settings -----
    // Keys starting with "owos." are system settings and need settings.read / settings.write.
    // Any other key is this app's own setting and needs no permission.

    /// <summary>Reads one setting. Returns null if it has no value.</summary>
    public async Task<SettingValue?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        var reply = await _settings.GetAsync(
            new GetSettingRequest { Key = key }, cancellationToken: cancellationToken);
        return reply.Value;
    }

    /// <summary>Writes a bool setting.</summary>
    public Task SetSettingAsync(string key, bool value, CancellationToken cancellationToken = default) =>
        SetAsync(key, new SettingValue { BoolValue = value }, cancellationToken);

    /// <summary>Writes a whole-number setting.</summary>
    public Task SetSettingAsync(string key, long value, CancellationToken cancellationToken = default) =>
        SetAsync(key, new SettingValue { IntValue = value }, cancellationToken);

    /// <summary>Writes a decimal-number setting.</summary>
    public Task SetSettingAsync(string key, double value, CancellationToken cancellationToken = default) =>
        SetAsync(key, new SettingValue { DoubleValue = value }, cancellationToken);

    /// <summary>Writes a text setting.</summary>
    public Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default) =>
        SetAsync(key, new SettingValue { StringValue = value }, cancellationToken);

    /// <summary>Clears a setting, so it has no value. A cleared key can take a new type.</summary>
    public Task ClearSettingAsync(string key, CancellationToken cancellationToken = default) =>
        SetAsync(key, null, cancellationToken);

    /// <summary>
    /// Every change to settings under a prefix, as it happens. Runs until cancelled.
    /// prefix "" = this app's own keys, "owos." = all system keys, "owos.display." = part of them.
    /// includeCurrent = first get the current value of every matching key.
    /// A change whose Value is null means the key was cleared.
    /// </summary>
    public async IAsyncEnumerable<Setting> WatchSettingsAsync(
        string prefix = "",
        bool includeCurrent = false,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var call = _settings.Watch(
            new WatchSettingsRequest { Prefix = prefix, IncludeCurrent = includeCurrent },
            cancellationToken: cancellationToken);

        await foreach (var setting in call.ResponseStream.ReadAllAsync(cancellationToken))
        {
            yield return setting;
        }
    }

    private async Task SetAsync(string key, SettingValue? value, CancellationToken cancellationToken)
    {
        await _settings.SetAsync(
            new SetSettingRequest { Key = key, Value = value }, cancellationToken: cancellationToken);
    }

    public void Dispose() => _channel.Dispose();
}