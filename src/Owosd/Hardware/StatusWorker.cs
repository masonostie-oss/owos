using Owosd.Storage;

namespace Owosd.Hardware;

/// <summary>
/// Runs the status source for as long as owosd is up and passes what it reports to the hub.
/// </summary>
public sealed class StatusWorker(
    IStatusSource source,
    StatusHub hub,
    ILogger<StatusWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await source.RunAsync(hub.Update, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // owosd is stopping. A normal end.
        }
        catch (Exception ex)
        {
            // A broken source must not take owosd down. Status stays as last reported.
            logger.LogError(ex, "The status source stopped. Status stays as last reported.");
        }
    }
}