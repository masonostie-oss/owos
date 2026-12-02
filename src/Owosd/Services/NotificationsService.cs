using Grpc.Core;
using Owos.Api;
using Owos.Api.V1;
using Owosd.Security;
using Owosd.Storage;
using Status = Grpc.Core.Status;

namespace Owosd.Services;

/// <summary>
/// The Notifications service: Post, Dismiss and Watch.
/// Post needs notifications.post. Watch needs notifications.manage (the OWL shell).
/// Dismiss is open to any app for its own notifications; dismissing any app's
/// needs notifications.manage. A method attribute can't see which, so Dismiss
/// is [AnyApp] and the rule is applied here.
/// </summary>
public sealed class NotificationsService(NotificationHub hub, ILogger<NotificationsService> logger)
    : Notifications.NotificationsBase
{
    [RequiresPermission(OwosPermissions.NotificationsPost)]
    public override Task<Notification> Post(PostNotificationRequest request, ServerCallContext context)
    {
        var caller = context.GetCaller();

        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > NotificationHub.MaxTitleLength)
        {
            throw InvalidArgument(
                $"The title must have text and be at most {NotificationHub.MaxTitleLength} characters.");
        }

        if (request.Body.Length > NotificationHub.MaxBodyLength)
        {
            throw InvalidArgument(
                $"The body can be at most {NotificationHub.MaxBodyLength} characters.");
        }

        var notification = hub.Post(caller.AppId, request.Title, request.Body);

        // Ids only. Titles and bodies stay out of the log.
        logger.LogInformation("{AppId} posted {Id}", caller.AppId, notification.Id);
        return Task.FromResult(notification);
    }

    [AnyApp]
    public override Task<DismissNotificationReply> Dismiss(
        DismissNotificationRequest request, ServerCallContext context)
    {
        var caller = context.GetCaller();

        if (string.IsNullOrEmpty(request.Id))
        {
            throw InvalidArgument("An id is needed.");
        }

        // With notifications.manage: any app's notification. Without: only your own.
        var canManage = caller.Permissions.Contains(OwosPermissions.NotificationsManage);
        var dismissed = hub.Dismiss(request.Id, canManage ? null : caller.AppId);

        if (dismissed)
        {
            logger.LogInformation("{AppId} dismissed {Id}", caller.AppId, request.Id);
        }

        return Task.FromResult(new DismissNotificationReply { Dismissed = dismissed });
    }

    [RequiresPermission(OwosPermissions.NotificationsManage)]
    public override async Task Watch(
        WatchNotificationsRequest request,
        IServerStreamWriter<NotificationEvent> responseStream,
        ServerCallContext context)
    {
        var cancel = context.CancellationToken;
        using var watch = hub.Watch(request.IncludeCurrent);

        try
        {
            foreach (var current in watch.Current)
            {
                await responseStream.WriteAsync(current);
            }

            // Runs until the shell closes the stream or owosd stops.
            await foreach (var change in watch.Changes.ReadAllAsync(cancel))
            {
                await responseStream.WriteAsync(change);
            }
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // The shell went away. A normal end, nothing to report.
        }
        catch (Exception ex) when (ex is NotificationsWatchOverflowException
                                   || ex.InnerException is NotificationsWatchOverflowException)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted,
                "This watch fell too far behind and was ended. Watch again with include_current set to catch up."));
        }
    }

    private static RpcException InvalidArgument(string message) =>
        new(new Status(StatusCode.InvalidArgument, message));
}