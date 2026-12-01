using System.Threading.Channels;
using Owos.Api.V1;

namespace Owosd.Storage;

/// <summary>
/// The one place settings are read and changed. Wraps the SQLite store and sends
/// every change to the Watch streams that cover it, in the order the changes happened.
/// One per owosd (registered as a singleton).
/// </summary>
public sealed class SettingsHub
{
    // How many changes one Watch may fall behind before owosd ends it.
    private const int WatchBuffer = 256;

    private readonly SettingsStore _store;
    private readonly ILogger<SettingsHub> _logger;

    // Every write and every new Watch takes this lock, so a Watch never misses
    // a change that lands between "read the current values" and "start listening".
    private readonly Lock _gate = new();
    private readonly List<Watcher> _watchers = [];

    public SettingsHub(SettingsStore store, IHostApplicationLifetime lifetime, ILogger<SettingsHub> logger)
    {
        _store = store;
        _logger = logger;

        // When owosd stops, end every Watch cleanly so shutdown doesn't hang on open streams.
        lifetime.ApplicationStopping.Register(CloseAllWatches);
    }

    /// <summary>The value of one setting, or null if it has none.</summary>
    public SettingValue? Get(SettingAddress address) => _store.Get(address);

    /// <summary>
    /// Writes one setting (value set) or clears it (value null), then tells every Watch
    /// that covers it. Returns the value now stored, or null if the key is now clear.
    /// Writing the same value again, or clearing a key that has no value, changes
    /// nothing and sends no event.
    /// </summary>
    /// <exception cref="SettingTypeMismatchException">The key already holds a different type.</exception>
    public SettingValue? Set(SettingAddress address, SettingValue? value)
    {
        lock (_gate)
        {
            var current = _store.Get(address);

            if (value is null)
            {
                if (current is null)
                {
                    return null;
                }

                _store.Delete(address);
            }
            else
            {
                if (current is not null && current.KindCase != value.KindCase)
                {
                    throw new SettingTypeMismatchException(address, current.KindCase, value.KindCase);
                }

                if (value.Equals(current))
                {
                    return current;
                }

                _store.Put(address, value);
            }

            Publish(address, value);
            return value;
        }
    }

    /// <summary>
    /// Starts watching one owner's keys whose names start with namePrefix.
    /// Dispose the result to stop.
    /// </summary>
    public SettingsWatch Watch(string owner, string namePrefix, bool includeCurrent)
    {
        var queue = Channel.CreateBounded<Setting>(new BoundedChannelOptions(WatchBuffer)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait, // full = TryWrite fails, so we notice
        });
        var watcher = new Watcher(owner, namePrefix, queue);

        lock (_gate)
        {
            var current = new List<Setting>();
            if (includeCurrent)
            {
                foreach (var (name, value) in _store.List(owner, namePrefix))
                {
                    current.Add(ToSetting(new SettingAddress(owner, name), value));
                }
            }

            _watchers.Add(watcher);
            return new SettingsWatch(current, queue.Reader, () => StopWatch(watcher));
        }
    }

    // Called with _gate held, so every Watch gets changes in the order they were stored.
    private void Publish(SettingAddress address, SettingValue? value)
    {
        // Backwards, so a Watch can be removed while looping.
        for (var i = _watchers.Count - 1; i >= 0; i--)
        {
            var watcher = _watchers[i];
            if (!watcher.Covers(address))
            {
                continue;
            }

            if (!watcher.Queue.Writer.TryWrite(ToSetting(address, value)))
            {
                // This Watch stopped reading. End it instead of silently dropping changes;
                // the app watches again with include_current and catches up.
                _watchers.RemoveAt(i);
                watcher.Queue.Writer.TryComplete(new SettingsWatchOverflowException());
                _logger.LogWarning(
                    "Ended a settings watch on {Owner}/{Prefix}: it fell {Count} changes behind.",
                    watcher.Owner, watcher.NamePrefix, WatchBuffer);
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

    private static Setting ToSetting(SettingAddress address, SettingValue? value) =>
        new() { Key = address.PublicKey, Value = value?.Clone() };

    private sealed record Watcher(string Owner, string NamePrefix, Channel<Setting> Queue)
    {
        public bool Covers(SettingAddress address) =>
            address.Owner == Owner && address.Name.StartsWith(NamePrefix, StringComparison.Ordinal);
    }
}

/// <summary>
/// One open Watch: the current values (if asked for) and the stream of changes after them.
/// </summary>
public sealed class SettingsWatch : IDisposable
{
    private readonly Action _stop;

    internal SettingsWatch(IReadOnlyList<Setting> current, ChannelReader<Setting> changes, Action stop)
    {
        Current = current;
        Changes = changes;
        _stop = stop;
    }

    /// <summary>The value of every matching key when the Watch started. Empty unless include_current.</summary>
    public IReadOnlyList<Setting> Current { get; }

    /// <summary>Every change after that, in order.</summary>
    public ChannelReader<Setting> Changes { get; }

    public void Dispose() => _stop();
}

/// <summary>A Set tried to give a key a different type than the one it holds.</summary>
public sealed class SettingTypeMismatchException(
    SettingAddress address,
    SettingValue.KindOneofCase holds,
    SettingValue.KindOneofCase tried)
    : Exception($"{address.PublicKey} holds a {Describe(holds)} value, so it can't be set to a {Describe(tried)}. Clear it first.")
{
    private static string Describe(SettingValue.KindOneofCase kind) => kind switch
    {
        SettingValue.KindOneofCase.BoolValue => "bool",
        SettingValue.KindOneofCase.IntValue => "int",
        SettingValue.KindOneofCase.DoubleValue => "double",
        SettingValue.KindOneofCase.StringValue => "string",
        _ => "untyped",
    };
}

/// <summary>A Watch fell too far behind and was ended.</summary>
public sealed class SettingsWatchOverflowException()
    : Exception("This watch fell too far behind and was ended.");