using Owos.Api.V1;

namespace Owosd.Hardware;

/// <summary>
/// Anything that knows the device's battery and Wi-Fi state. The real one for Linux
/// reads UPower and NetworkManager; the fake one is for Windows and for trying things out.
/// </summary>
public interface IStatusSource
{
    /// <summary>
    /// Runs until stopping is cancelled. Calls report with the full current status as soon
    /// as it is known, then again after every change. Repeats are fine: the hub drops them.
    /// </summary>
    Task RunAsync(Action<SystemStatus> report, CancellationToken stopping);
}

/// <summary>Rules every source shares, so "low" means the same thing everywhere.</summary>
public static class StatusRules
{
    /// <summary>At or under this percent, and not charging, the battery counts as low.</summary>
    public const int LowBatteryPercent = 20;

    public static bool IsLow(int percent, bool charging) =>
        !charging && percent <= LowBatteryPercent;
}