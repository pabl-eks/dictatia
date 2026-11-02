using Dictatia.Api.AIProcessing.Application;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.AIProcessing.Infrastructure;

public sealed class AiJobBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<AiJobWorkerOptions> options,
    ILogger<AiJobBackgroundService> logger) : BackgroundService
{
    private readonly Guid workerId = Guid.NewGuid();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workerOptions = options.Value;
        if (!workerOptions.Enabled) return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
                var claimed = await processor.ProcessNextAsync(workerId, stoppingToken);
                if (claimed) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // Exception messages may contain provider or database details; log only the type.
                logger.LogError("AI job worker iteration failed. FailureType={FailureType}", exception.GetType().Name);
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(workerOptions.PollIntervalMilliseconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
