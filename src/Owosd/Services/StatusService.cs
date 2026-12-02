using Grpc.Core;
using Owos.Api;
using Owos.Api.V1;
using Owosd.Security;
using Owosd.Storage;
using StatusBase = Owos.Api.V1.Status.StatusBase;   // Status also exists in Grpc.Core

namespace Owosd.Services;

/// <summary>
/// The Status service: Get and Watch. Both need status.read.
/// Waits briefly for the status source's first report, so the first answer is never a blank.
/// </summary>
public sealed class StatusService(StatusHub hub) : StatusBase
{
    [RequiresPermission(OwosPermissions.StatusRead)]
    public override async Task<SystemStatus> Get(GetStatusRequest request, ServerCallContext context)
    {
        await hub.WhenReadyAsync(context.CancellationToken);
        return hub.Get();
    }

    [RequiresPermission(OwosPermissions.StatusRead)]
    public override async Task Watch(
        WatchStatusRequest request,
        IServerStreamWriter<SystemStatus> responseStream,
        ServerCallContext context)
    {
        var cancel = context.CancellationToken;
        await hub.WhenReadyAsync(cancel);

        using var watch = hub.Watch();

        try
        {
            // The current status comes first, then every change. Runs until the app
            // closes the stream or owosd stops.
            await foreach (var status in watch.Changes.ReadAllAsync(cancel))
            {
                await responseStream.WriteAsync(status);
            }
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // The app went away. A normal end, nothing to report.
        }
    }
}