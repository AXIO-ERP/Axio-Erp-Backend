using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexora.Application.Common.Messaging.Outbox;

namespace Nexora.Worker;

/// <summary>
/// The outbox dispatcher loop (design 15.4). It contains NO business logic: it only decides when to run one pass and how long to sleep.
/// The pass itself is <see cref="OutboxPump"/> (unit-tested in Application); the sleep rule is <see cref="OutboxDispatchPolicy"/> (pure).
/// A fresh DI scope per pass means a fresh DbContext per pass: no tracked entities pile up, and a broken connection heals itself.
/// </summary>
public sealed class OutboxDispatcherService(IServiceScopeFactory scopes, OutboxOptions options, TimeProvider clock, ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Outbox dispatcher started (batch {Batch}, poll {Poll} ms)", options.BatchSize, options.PollIntervalMilliseconds);
        var nextMaintenance = clock.GetUtcNow();

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(options.FailureDelaySeconds);

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<OutboxPump>().RunOnceAsync(stoppingToken);
                delay = OutboxDispatchPolicy.NextDelay(result, options);

                if (clock.GetUtcNow() >= nextMaintenance)
                {
                    await scope.ServiceProvider.GetRequiredService<OutboxMaintenance>().RunAsync(stoppingToken);
                    nextMaintenance = clock.GetUtcNow().AddMinutes(options.MaintenanceIntervalMinutes);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The database or the whole pass failed: log, wait, try again. The loop itself must never die.
                logger.LogError(ex, "Outbox dispatcher pass failed; retrying in {Delay} s", delay.TotalSeconds);
            }

            try { await Task.Delay(delay, clock, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }

        logger.LogInformation("Outbox dispatcher stopped");
    }
}
