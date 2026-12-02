using Owos.Api.V1;

namespace Owosd.Hardware;

/// <summary>
/// A pretend device for Windows and for trying out the status glyph: Wi-Fi at 70,
/// and a battery that drops 1% every 2 seconds, then jumps back to 100.
/// </summary>
public sealed class FakeStatusSource : IStatusSource
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(2);

    public async Task RunAsync(Action<SystemStatus> report, CancellationToken stopping)
    {
        var percent = 80;
        report(Make(percent));

        using var timer = new PeriodicTimer(Step);
        while (await timer.WaitForNextTickAsync(stopping))
        {
            percent = percent <= 1 ? 100 : percent - 1;
            report(Make(percent));
        }
    }

    private static SystemStatus Make(int percent) => new()
    {
        Battery = new Battery
        {
            Percent = percent,
            Charging = false,
            Low = StatusRules.IsLow(percent, charging: false),
        },
        Network = new Network { WifiConnected = true, WifiSignal = 70 },
    };
}