using System.Threading.Channels;
using Owos.Api.V1;

namespace Owosd.Storage;

/// <summary>
/// Holds the latest battery and Wi-Fi status and sends every change to the Watch streams.
/// Status is a state, not a log: a slow watcher is given the latest status, never cut off.
/// One per owosd (registered as a singleton).
/// </summary>
public sealed class StatusHub
{
    // How long a call waits for the source's first report before owosd gives up and
    // answers with "unknown" (no battery, no Wi-Fi).
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(3);

    private readonly ILogger<StatusHub> _logger;
    private readonly Lock _gate = new();
    private readonly List<Watcher> _watchers = [];
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private SystemStatus _current = Unknown();
    private bool _hasStatus;

    public StatusHub(IHostApplicationLifetime lifetime, ILogger<StatusHub> logger)
    {
        _logger = logger;

        // When owosd stops, end every Watch cleanly so shutdown doesn't hang on open streams.
        lifetime.ApplicationStopping.Register(CloseAllWatches);
    }

    /// <summary>
    /// Called by the status worker with the source's full status. Does nothing if it is
    /// the same as the last one; otherwise stores it and tells every Watch.
    /// </summary>
    public void Update(SystemStatus status)
    {
        lock (_gate)
        {
            if (_hasStatus && status.Equals(_current))
            {
                return;
            }

            _current = status.Clone();
            _hasStatus = true;

            foreach (var watcher in _watchers)
            {
                // The queue holds one item and drops the oldest, so this never fails.
                watcher.Queue.Writer.TryWrite(_current.Clone());
            }
        }

        _ready.TrySetResult();
    }

    /// <summary>
    /// Waits until the source has reported once, for at most a few seconds. If it never does,
    /// the status stays "unknown" and a warning is logged. Real reports still arrive later.
    /// </summary>
    public async Task WhenReadyAsync(CancellationToken cancellationToken)
    {
        if (_ready.Task.IsCompleted)
        {
            return;
        }

        var finished = await Task.WhenAny(_ready.Task, Task.Delay(ReadyTimeout, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();

        if (finished == _ready.Task)
        {
            return;
        }

        lock (_gate)
        {
            if (!_hasStatus)
            {
                _hasStatus = true;
                _logger.LogWarning(
                    "The status source did not report within {Seconds} seconds. Answering with no battery and no Wi-Fi until it does.",
                    ReadyTimeout.TotalSeconds);
            }
        }

        _ready.TrySetResult();
    }

    /// <summary>The latest status.</summary>
    public SystemStatus Get()
    {
        lock (_gate)
        {
            return _current.Clone();
        }
    }

    /// <summary>
    /// Starts watching. The first item in Changes is the current status, then each new one.
    /// Dispose the result to stop.
    /// </summary>
    public StatusWatch Watch()
    {
        var queue = Channel.CreateBounded<SystemStatus>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest, // a slow watcher gets the latest
        });
        var watcher = new Watcher(queue);

        // Current status first, and registered in the same step, so no change is missed.
        lock (_gate)
        {
            queue.Writer.TryWrite(_current.Clone());
            _watchers.Add(watcher);
        }

        return new StatusWatch(queue.Reader, () => StopWatch(watcher));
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

    // What is reported until a source has said anything real.
    private static SystemStatus Unknown() => new()
    {
        Network = new Network { WifiConnected = false, WifiSignal = 0 },
    };

    private sealed record Watcher(Channel<SystemStatus> Queue);
}

/// <summary>
/// One open Watch: the stream of statuses, current one first.
/// </summary>
public sealed class StatusWatch : IDisposable
{
    private readonly Action _stop;

    internal StatusWatch(ChannelReader<SystemStatus> changes, Action stop)
    {
        Changes = changes;
        _stop = stop;
    }

    /// <summary>The current status, then every new one.</summary>
    public ChannelReader<SystemStatus> Changes { get; }

    public void Dispose() => _stop();
}