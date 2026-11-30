using Grpc.Core;
using Owos.Api.Dev;
using Owosd.Security;

namespace Owosd.Services;

/// <summary>
/// DEVELOPMENT ONLY. A dummy call for testing the permission check.
/// Program.cs maps this only in Development mode. Not part of API level 1.
/// </summary>
public sealed class DevCheckService : DevCheck.DevCheckBase
{
    /// <summary>A made-up permission that only exists for this test.</summary>
    public const string PingPermission = "dev.ping";

    [RequiresPermission(PingPermission)]
    public override Task<PingReply> Ping(PingRequest request, ServerCallContext context)
    {
        var caller = context.GetCaller();
        return Task.FromResult(new PingReply { Message = $"pong, {caller.AppId}" });
    }
}