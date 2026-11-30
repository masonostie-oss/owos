namespace Owos.Api;

/// <summary>
/// Facts shared by owosd and Owos.Sdk.
/// </summary>
public static class OwosApi
{
    /// <summary>The API level this build implements. Gen 1 = level 1.</summary>
    public const int Level = 1;

    /// <summary>owosd puts the socket path in this variable when it launches an app.</summary>
    public const string SocketEnvVar = "OWOS_SOCKET";

    /// <summary>owosd puts the app's launch token in this variable when it launches an app.</summary>
    public const string TokenEnvVar = "OWOS_TOKEN";

    /// <summary>
    /// The gRPC header the SDK sends the launch token in, on every call.
    /// gRPC header names are always lowercase.
    /// </summary>
    public const string TokenHeader = "owos-token";

    /// <summary>
    /// The socket path: OWOS_SOCKET if set, otherwise the default location.
    /// </summary>
    public static string ResolveSocketPath() =>
        Environment.GetEnvironmentVariable(SocketEnvVar) is { Length: > 0 } fromEnv
            ? fromEnv
            : DefaultSocketPath();

    /// <summary>
    /// Linux: $XDG_RUNTIME_DIR/owos/owosd.sock (the real one).
    /// Windows: %LOCALAPPDATA%\owos\owosd.sock (development only).
    /// </summary>
    public static string DefaultSocketPath()
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "owos", "owosd.sock");
        }

        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(runtimeDir))
        {
            throw new InvalidOperationException(
                "XDG_RUNTIME_DIR is not set. owosd runs as a systemd user service, which sets it.");
        }

        return Path.Combine(runtimeDir, "owos", "owosd.sock");
    }
}