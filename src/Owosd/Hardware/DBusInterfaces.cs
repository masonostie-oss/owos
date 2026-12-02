using Tmds.DBus;

namespace Owosd.Hardware;

// Only the D-Bus calls the status source needs. Tmds.DBus builds a proxy from each interface.
// GetAsync<T> reads one property of the interface named in [DBusInterface].
// WatchPropertiesAsync calls the handler whenever a property of that interface changes.

/// <summary>UPower's combined battery ("DisplayDevice"). Percentage, State, IsPresent.</summary>
[DBusInterface("org.freedesktop.UPower.Device")]
public interface IUPowerDevice : IDBusObject
{
    Task<T> GetAsync<T>(string prop);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

/// <summary>NetworkManager itself. Used once, to find the Wi-Fi device.</summary>
[DBusInterface("org.freedesktop.NetworkManager")]
public interface INetworkManager : IDBusObject
{
    Task<ObjectPath[]> GetDevicesAsync();
}

/// <summary>Any network device. DeviceType and State.</summary>
[DBusInterface("org.freedesktop.NetworkManager.Device")]
public interface INmDevice : IDBusObject
{
    Task<T> GetAsync<T>(string prop);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

/// <summary>A Wi-Fi device. ActiveAccessPoint.</summary>
[DBusInterface("org.freedesktop.NetworkManager.Device.Wireless")]
public interface INmWireless : IDBusObject
{
    Task<T> GetAsync<T>(string prop);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

/// <summary>The Wi-Fi network the device is connected to. Strength.</summary>
[DBusInterface("org.freedesktop.NetworkManager.AccessPoint")]
public interface INmAccessPoint : IDBusObject
{
    Task<T> GetAsync<T>(string prop);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}