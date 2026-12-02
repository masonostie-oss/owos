using System.Threading.Channels;
using Google.Protobuf.WellKnownTypes;
using Owos.Api.V1;

namespace Owosd.Storage;

/// <summary>
/// The one place notifications are posted and dismissed. Keeps the active ones in
/// memory (they are gone after owosd restarts) and sends every post and dismissal
/// to the Watch streams, in the order they happened.
/// One per owosd (registered as a singleton).
/// </summary>
public sealed class NotificationHub
{
    /// <summary>Most active notifications one app can have. Posting more removes its oldest.</summary>
    public const int MaxPerApp = 50;

    public const int MaxTitleLength = 80;
    public const int MaxBodyLength = 400;

    // How many events one Watch may fall behind before owosd ends it.
    private const int WatchBuffer = 256;

    private readonly ILogger<NotificationHub> _logger;

    // Every post, dismissal and new Watch takes this lock, so a Watch never misses an
    // event that lands between "read the active list" and "start listening".
    private readonly Lock _gate = new();
    private readonly List<Notification> _active = []; // oldest first
    private readonly List<Watcher> _watchers = [];
    private long _lastId;

    public NotificationHub(IHostApplicationLifetime lifetime, ILogger<NotificationHub> logger)
    {
        _logger = logger;

        // When owosd stops, end every Watch cleanly so shutdown doesn't hang on open streams.
        lifetime.ApplicationStopping.Register(CloseAllWatches);
    }

    /// <summary>
    /// Adds a notification from an app and tells every Watch. If the app already has
    /// MaxPerApp active, its oldest is removed first (and Watch sees it dismissed).
    /// Returns the notification as stored, with its id and time.
    /// </summary>
    public Notification Post(string appId, string title, string body)
    {
        lock (_gate)
        {
            if (_active.Count(n => n.AppId == appId) >= MaxPerApp)
            {
                var oldestIndex = _active.FindIndex(n => n.AppId == appId);
                var oldest = _active[oldestIndex];
                _active.RemoveAt(oldestIndex);
                Publish(NotificationEvent.Types.Kind.Dismissed, oldest);
            }

            var notification = new Notification
            {
                Id = $"n{++_lastId}",
                AppId = appId,
                Title = title,
                Body = body,
                PostedAt = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow),
            };

            _active.Add(notification);
            Publish(NotificationEvent.Types.Kind.Posted, notification);
            return notification.Clone();
        }
    }

    /// <summary>
    /// Removes one notification and tells every Watch. Pass onlyForApp to limit it to
    /// that app's own notifications (an id that belongs to another app then counts as
    /// "no such notification"); pass null to dismiss any (the notifications.manage case).
    /// Returns false if nothing was removed.
    /// </summary>
    public bool Dismiss(string id, string? onlyForApp)
    {
        lock (_gate)
        {
            var index = _active.FindIndex(n =>
                n.Id == id && (onlyForApp is null || n.AppId == onlyForApp));

            if (index < 0)
            {
                return false;
            }

            var removed = _active[index];
            _active.RemoveAt(index);
            Publish(NotificationEvent.Types.Kind.Dismissed, removed);
            return true;
        }
    }

    /// <summary>
    /// Starts watching every app's notifications. includeCurrent = first get every
    /// active one as a Posted event. Dispose the result to stop.
    /// </summary>
    public NotificationsWatch Watch(bool includeCurrent)
    {
        var queue = Channel.CreateBounded<NotificationEvent>(new BoundedChannelOptions(WatchBuffer)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait, // full = TryWrite fails, so we notice
        });
        var watcher = new Watcher(queue);

        lock (_gate)
        {
            var current = new List<NotificationEvent>();
            if (includeCurrent)
            {
                foreach (var notification in _active)
                {
                    current.Add(ToEvent(NotificationEvent.Types.Kind.Posted, notification));
                }
            }

            _watchers.Add(watcher);
            return new NotificationsWatch(current, queue.Reader, () => StopWatch(watcher));
        }
    }

    // Called with _gate held, so every Watch gets events in the order they happened.
    private void Publish(NotificationEvent.Types.Kind kind, Notification notification)
    {
        // Backwards, so a Watch can be removed while looping.
        for (var i = _watchers.Count - 1; i >= 0; i--)
        {
            var watcher = _watchers[i];

            if (!watcher.Queue.Writer.TryWrite(ToEvent(kind, notification)))
            {
                // This Watch stopped reading. End it instead of silently dropping events;
                // the shell watches again with include_current and catches up.
                _watchers.RemoveAt(i);
                watcher.Queue.Writer.TryComplete(new NotificationsWatchOverflowException());
                _logger.LogWarning(
                    "Ended a notifications watch: it fell {Count} events behind.", WatchBuffer);
            }
        }
    }

    private void StopWatch(Watcher watcher)
    {
        lock (_gate)
        {
            _watchers.Remove(watcher);
        }

        watcher.Queue.Writer.TryComplete();
    }

    private void CloseAllWatches()
    {
        lock (_gate)
        {
            foreach (var watcher in _watchers)
            {
                watcher.Queue.Writer.TryComplete();
            }

            _watchers.Clear();
        }
    }

    private static NotificationEvent ToEvent(NotificationEvent.Types.Kind kind, Notification notification) =>
        new() { Kind = kind, Notification = notification.Clone() };

    private sealed record Watcher(Channel<NotificationEvent> Queue);
}

/// <summary>
/// One open Watch: the active notifications (if asked for) and the stream of events after them.
/// </summary>
public sealed class NotificationsWatch : IDisposable
{
    private readonly Action _stop;

    internal NotificationsWatch(
        IReadOnlyList<NotificationEvent> current,
        ChannelReader<NotificationEvent> changes,
        Action stop)
    {
        Current = current;
        Changes = changes;
        _stop = stop;
    }

    /// <summary>Every active notification when the Watch started, as Posted events. Empty unless include_current.</summary>
    public IReadOnlyList<NotificationEvent> Current { get; }

    /// <summary>Every post and dismissal after that, in order.</summary>
    public ChannelReader<NotificationEvent> Changes { get; }

    public void Dispose() => _stop();
}

/// <summary>A Watch fell too far behind and was ended.</summary>
public sealed class NotificationsWatchOverflowException()
    : Exception("This watch fell too far behind and was ended.");