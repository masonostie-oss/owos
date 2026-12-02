using Microsoft.AspNetCore.Server.Kestrel.Core;
using Owos.Api;
using Owosd.Hardware;   // NEW
using Owosd.Security;
using Owosd.Services;
using Owosd.Storage;

var socketPath = OwosApi.ResolveSocketPath();
PrepareSocket(socketPath);

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    // The only way in is this local socket. Nothing listens on the network.
    kestrel.ListenUnixSocket(socketPath, listen => listen.Protocols = HttpProtocols.Http2);
});

// One token registry for the whole daemon.
builder.Services.AddSingleton<TokenRegistry>();

// Settings: kept on disk in settings.db, and every change sent live to Watch streams.
builder.Services.AddSingleton(_ => new SettingsStore(Path.Combine(OwosdPaths.DataDir(), "settings.db")));
builder.Services.AddSingleton<SettingsHub>();

// Notifications: kept in memory only, and every post and dismissal sent live to Watch streams.
builder.Services.AddSingleton<NotificationHub>();

// Status: the hub keeps the latest battery and Wi-Fi state; the worker runs the source that reports it.
builder.Services.AddSingleton<StatusHub>();                            // NEW
builder.Services.AddSingleton<IStatusSource, FakeStatusSource>();      // NEW (4c-4 swaps in the Linux source)
builder.Services.AddHostedService<StatusWorker>();                     // NEW

// Every call goes through the permission check first.
builder.Services.AddGrpc(grpc => grpc.Interceptors.Add<PermissionInterceptor>());

var app = builder.Build();

// Open the settings database now, so a problem with it stops owosd at startup
// instead of on the first app's call.
var settingsStore = app.Services.GetRequiredService<SettingsStore>();
app.Logger.LogInformation("Settings stored in {DatabasePath}", settingsStore.DatabasePath);

app.MapGrpcService<AppsService>();
app.MapGrpcService<SettingsService>();
app.MapGrpcService<NotificationsService>();
app.MapGrpcService<StatusService>();                                   // NEW

if (app.Environment.IsDevelopment())
{
    // Test-only pieces. A normal (Production) owosd never has these.
    LoadDevGrants(app);
    app.MapGrpcService<DevCheckService>();
}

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

static void LoadDevGrants(WebApplication app)
{
    var grants = app.Configuration.GetSection("Owosd:DevGrants").Get<List<DevGrant>>() ?? [];
    var registry = app.Services.GetRequiredService<TokenRegistry>();

    foreach (var grant in grants)
    {
        registry.AddFixed(grant.Token, grant.AppId, grant.Permissions ?? []);
    }

    app.Logger.LogWarning(
        "Development mode: {Count} fixed test tokens loaded. Never run like this on a real device.",
        grants.Count);
}