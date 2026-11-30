using Microsoft.AspNetCore.Server.Kestrel.Core;
using Owos.Api;
using Owosd.Services;

var socketPath = OwosApi.ResolveSocketPath();
PrepareSocket(socketPath);

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    // The only way in is this local socket. Nothing listens on the network.
    kestrel.ListenUnixSocket(socketPath, listen => listen.Protocols = HttpProtocols.Http2);
});

builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<AppsService>();

app.Logger.LogInformation(
    "owosd listening on {SocketPath} (API level {Level})", socketPath, OwosApi.Level);

app.Run();

static void PrepareSocket(string path)
{
    var dir = Path.GetDirectoryName(path)!;

    if (OperatingSystem.IsWindows())
    {
        Directory.CreateDirectory(dir);
    }
    else
    {
        // Only this user can open the socket folder.
        Directory.CreateDirectory(dir,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // A socket file left behind by a crash would block listening.
    if (File.Exists(path))
    {
        File.Delete(path);
    }
}