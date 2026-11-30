using Grpc.Core;
using Owos.Api;
using Owos.Api.V1;
using Owosd.Security;

namespace Owosd.Services;

/// <summary>
/// The Apps service. So far it only answers GetSystemInfo; List, Launch, Stop
/// and WatchLifecycle arrive in M5.
/// </summary>
public sealed class AppsService : Apps.AppsBase
{
    private const string DaemonVersion = "1.0.0-alpha.2";

    [AnyApp]
    public override Task<SystemInfo> GetSystemInfo(GetSystemInfoRequest request, ServerCallContext context)
    {
        var info = new SystemInfo
        {
            ApiLevel = OwosApi.Level,
            OsName = "OWOS",
            OsVersion = "1",
            DaemonVersion = DaemonVersion,
        };

        return Task.FromResult(info);
    }
}