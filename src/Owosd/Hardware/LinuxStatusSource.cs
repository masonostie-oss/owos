using System.Threading.Channels;
using Owos.Api.V1;
using Tmds.DBus;

namespace Owosd.Hardware;

/// <summary>
/// The real status source for Linux: battery from UPower, Wi-Fi from NetworkManager,
/// both over the system D-Bus. Listens for their change signals instead of polling.
/// Anything that is missing or fails is left out of the status; it never stops owosd.
/// </summary>
public sealed class LinuxStatusSource(ILogger<LinuxStatusSource> logger) : IStatusSource
{
    private const string UPowerService = "org.freedesktop.UPower";
    private const string DisplayDevicePath = "/org/freedesktop/UPower/devices/DisplayDevice";
    private const string NetworkManagerService = "org.freedesktop.NetworkManager";
    private const string NetworkManagerPath = "/org/freedesktop/NetworkManager";

    private const uint WifiDeviceType = 2;          // NM_DEVICE_TYPE_WIFI
    private const uint DeviceStateActivated = 100;  // NM_DEVICE_STATE_ACTIVATED

    // UPower battery states that mean "on external power":
    // 1 charging, 4 fully charged (still plugged in), 5 pending charge.
    private static bool IsOnPower(uint state) => state is 1 or 4 or 5;

    // Wi-Fi strength wobbles by a few points all the time. Rounding to the nearest 10
    // keeps those wobbles from becoming events.
    private const int SignalStep = 10;

    public async Task RunAsync(Action<SystemStatus> report, CancellationToken stopping)
    {
        // "Something changed" signals. One slot: a burst of signals becomes one refresh.
        var changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite,
        });

        void MarkChanged(PropertyChanges _) => changed.Writer.TryWrite(true);

        using var connection = new Connection(Address.System!);

        try
        {
            await connection.ConnectAsync();
        }
        catch (Exception ex) when (!stopping.IsCancellationRequested)
        {
            logger.LogError(ex,
                "Could not connect to the system D-Bus. Status will show no battery and no Wi-Fi.");
            report(new SystemStatus { Network = new Network() });
            await Task.Delay(Timeout.Infinite, stopping);
            return;
        }

        var watches = new List<IDisposable>();

        // ----- Battery: watch the combined battery device -----

        var battery = connection.CreateProxy<IUPowerDevice>(UPowerService, DisplayDevicePath);

        try
        {
            watches.Add(await battery.WatchPropertiesAsync(MarkChanged));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Not watching the battery (is UPower running?).");
        }

        // ----- Wi-Fi: find the Wi-Fi device, then watch it -----

        INmDevice? wifiDevice = null;
        INmWireless? wifiRadio = null;

        try
        {
            var manager = connection.CreateProxy<INetworkManager>(NetworkManagerService, NetworkManagerPath);

            foreach (var path in await manager.GetDevicesAsync())
            {
                var device = connection.CreateProxy<INmDevice>(NetworkManagerService, path);

                if (await device.GetAsync<uint>("DeviceType") == WifiDeviceType)
                {
                    wifiDevice = device;
                    wifiRadio = connection.CreateProxy<INmWireless>(NetworkManagerService, path);
                    break;
                }
            }

            if (wifiDevice is null || wifiRadio is null)
            {
                logger.LogInformation("No Wi-Fi device found. Wi-Fi will show as off.");
            }
            else
            {
                watches.Add(await wifiDevice.WatchPropertiesAsync(MarkChanged));   // connect / disconnect
                watches.Add(await wifiRadio.WatchPropertiesAsync(MarkChanged));    // which network
            }
        }
        catch (Exception ex)
        {
            wifiDevice = null;
            wifiRadio = null;
            logger.LogWarning(ex, "Not watching Wi-Fi (is NetworkManager running?).");
        }

        // The network the Wi-Fi device is connected to. When it changes we watch the new
        // one's signal strength instead.
        string? watchedAccessPoint = null;
        INmAccessPoint? accessPoint = null;
        IDisposable? accessPointWatch = null;

        async Task<SystemStatus> ReadAsync()
        {
            var status = new SystemStatus { Network = new Network() };

            try
            {
                if (await battery.GetAsync<bool>("IsPresent"))
                {
                    var percent = Math.Clamp((int)Math.Round(await battery.GetAsync<double>("Percentage")), 0, 100);
                    var onPower = IsOnPower(await battery.GetAsync<uint>("State"));

                    status.Battery = new Battery
                    {
                        Percent = percent,
                        Charging = onPower,
                        Low = StatusRules.IsLow(percent, onPower),
                    };
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not read the battery. Leaving it out.");
            }

            try
            {
                if (wifiDevice is not null && wifiRadio is not null
                    && await wifiDevice.GetAsync<uint>("State") == DeviceStateActivated)
                {
                    var accessPointPath = (await wifiRadio.GetAsync<ObjectPath>("ActiveAccessPoint")).ToString();

                    if (accessPointPath != "/") // "/" = not connected to any network
                    {
                        if (accessPointPath != watchedAccessPoint)
                        {
                            accessPointWatch?.Dispose();
                            accessPoint = connection.CreateProxy<INmAccessPoint>(NetworkManagerService, accessPointPath);
                            accessPointWatch = await accessPoint.WatchPropertiesAsync(MarkChanged);
                            watchedAccessPoint = accessPointPath;
                        }

                        var strength = await accessPoint!.GetAsync<byte>("Strength");
                        var signal = Math.Min(100, (int)Math.Round(strength / (double)SignalStep) * SignalStep);

                        status.Network = new Network { WifiConnected = true, WifiSignal = signal };
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not read Wi-Fi. Showing it as off.");
            }

            return status;
        }

        try
        {
            // Listening started above, so a signal that lands during this first read is not lost.
            report(await ReadAsync());

            await foreach (var _ in changed.Reader.ReadAllAsync(stopping))
            {
                report(await ReadAsync());
            }
        }
        finally
        {
            accessPointWatch?.Dispose();

            foreach (var watch in watches)
            {
                watch.Dispose();
            }
        }
    }
}