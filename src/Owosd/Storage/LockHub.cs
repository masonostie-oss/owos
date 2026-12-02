using System.Threading.Channels;
using Owos.Api.V1;

namespace Owosd.Storage;

/// <summary>
/// Owns the device lock: whether the device is locked, who is told when that changes,
/// and the wrong-passphrase throttle.
/// The lock is kept in memory only. owosd starts locked every time it starts, so the
/// lock screen is the first thing the shell shows after a boot.
/// This class only keeps the state. Checking a passphrase (PAM) is the Users service's job:
/// it calls TryBeginUnlockAttempt first, then UnlockDevice if the passphrase was right.
/// One per owosd (registered as a singleton).
/// </summary>
public sealed class LockHub
{
    /// <summary>How many tries in a row may be wrong before owosd blocks further tries.</summary>
    public const int MaxTriesInARow = 5;

    /// <summary>How long further tries are refused once the limit is reached.</summary>
    public static readonly TimeSpan BlockDuration = TimeSpan.FromSeconds(30);

    private readonly ILogger<LockHub> _logger;

    // Every lock change, every try and every new Watch takes this lock, so a Watch never
    // misses a change that lands between "read the state" and "start listening".
    private readonly Lock _gate = new();
    private readonly List<Watcher> _watchers = [];

    private bool _locked = true; // owosd always starts locked

    // The throttle. A try is counted the moment it starts (not when it fails), so several
    // tries sent at once cannot get past the limit. A right passphrase clears the count.
    private int _triesInARow;

    // Environment.TickCount64 value (milliseconds) until which tries are refused.
    // This clock only counts forward, so changing the date and time does not skip the block.
    private long _blockedUntil;

    public LockHub(IHostApplicationLifetime lifetime, ILogger<LockHub> logger)
    {
        _logger = logger;

        // When owosd stops, end every Watch cleanly so shutdown doesn't hang on open streams.
        lifetime.ApplicationStopping.Register(CloseAllWatches);
    }

    /// <summary>True while the device is locked.</summary>
    public bool IsLocked
    {
        get
        {
            lock (_gate)
            {
                return _locked;
            }
        }
    }

    /// <summary>The current lock state.</summary>
    public LockState Get()
    {
        lock (_gate)
        {
            return new LockState { Locked = _locked };
        }
    }

    /// <summary>
    /// Locks the device and tells every Watch. Locking when already locked does nothing.
    /// Returns true if the state changed.
    /// </summary>
    public bool LockDevice()
    {
        lock (_gate)
        {
            return SetLocked(true);
        }
    }

    /// <summary>
    /// Unlocks the device and tells every Watch. Call this only after the passphrase was
    /// checked and was right. It also clears the wrong-try count and any block.
    /// Returns true if the state changed.
    /// </summary>
    public bool UnlockDevice()
    {
        lock (_gate)
        {
            _triesInARow = 0;
            _blockedUntil = 0;
            return SetLocked(false);
        }
    }

    /// <summary>
    /// Call this before checking a passphrase. Returns false if tries are blocked right now,
    /// with how long until they are allowed again (the Users service answers
    /// RESOURCE_EXHAUSTED). Returns true if the try may go ahead.
    /// The try is counted as wrong straight away; UnlockDevice clears it if it was right.
    /// The 5th wrong try in a row starts a 30 second block, and the count starts again
    /// after the block. If the check itself fails with an error, the try stays counted.
    /// </summary>
    public bool TryBeginUnlockAttempt(out TimeSpan retryAfter)
    {
        lock (_gate)
        {
            var now = Environment.TickCount64;

            if (now < _blockedUntil)
            {
                retryAfter = TimeSpan.FromMilliseconds(_blockedUntil - now);
                return false;
            }

            _triesInARow++;

            if (_triesInARow >= MaxTriesInARow)
            {
                _blockedUntil = now + (long)BlockDuration.TotalMilliseconds;
                _triesInARow = 0;
                _logger.LogWarning(
                    "{Count} unlock tries in a row. Refusing further tries for {Seconds} seconds.",
                    MaxTriesInARow, BlockDuration.TotalSeconds);
            }

            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>
    /// Starts watching the lock. The first item in Changes is the current state, then each
    /// change. Lock state is a state, not a log: a slow watcher is given the latest state,
    /// never cut off. Dispose the result to stop.
    /// </summary>
    public LockWatch Watch()
    {
        var queue = Channel.CreateBounded<LockState>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest, // a slow watcher gets the latest
        });
        var watcher = new Watcher(queue);

        // Current state first, and registered in the same step, so no change is missed.
        lock (_gate)
        {
            queue.Writer.TryWrite(new LockState { Locked = _locked });
            _watchers.Add(watcher);
        }

        return new LockWatch(queue.Reader, () => StopWatch(watcher));
    }

    // Called with _gate held. Returns true if the state changed.
    private bool SetLocked(bool locked)
    {
        if (_locked == locked)
        {
            return false;
        }

        _locked = locked;

        foreach (var watcher in _watchers)
        {
            // The queue holds one item and drops the oldest, so this never fails.
            watcher.Queue.Writer.TryWrite(new LockState { Locked = locked });
        }

        _logger.LogInformation("Device {State}.", locked ? "locked" : "unlocked");
        return true;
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

    private sealed record Watcher(Channel<LockState> Queue);
}

/// <summary>
/// One open Watch: the stream of lock states, current one first.
/// </summary>
public sealed class LockWatch : IDisposable
{
    private readonly Action _stop;

    internal LockWatch(ChannelReader<LockState> changes, Action stop)
    {
        Changes = changes;
        _stop = stop;
    }

    /// <summary>The current lock state, then every change.</summary>
    public ChannelReader<LockState> Changes { get; }

    public void Dispose() => _stop();
}
