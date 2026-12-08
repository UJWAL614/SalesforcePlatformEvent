using System.Threading.Channels;
using CrmSync.Application.Abstractions;
using CrmSync.Application.Sync;

namespace CrmSync.Api.Infrastructure;

/// <summary>In-memory queue between POST /sync/push (which answers 202 at once) and the background worker.</summary>
public sealed class PushJobQueue : IPushJobQueue
{
    private readonly Channel<PushJob> _channel = Channel.CreateBounded<PushJob>(
        new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    public ChannelReader<PushJob> Reader => _channel.Reader;

    public ValueTask EnqueueAsync(PushJob job, CancellationToken ct = default) => _channel.Writer.WriteAsync(job, ct);
}

/// <summary>
/// Runs queued pushes one at a time. At startup it closes runs that a crash or restart left as Running,
/// so they do not block new runs of the same mapping.
/// </summary>
public sealed class PushJobWorker : BackgroundService
{
    private readonly PushJobQueue _queue;
    private readonly IPushRunService _runs;
    private readonly ISyncStore _sync;
    private readonly ILogger<PushJobWorker> _logger;

    public PushJobWorker(PushJobQueue queue, IPushRunService runs, ISyncStore sync, ILogger<PushJobWorker> logger)
    {
        _queue = queue;
        _runs = runs;
        _sync = sync;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var abandoned = await _sync.AbandonRunningRunsAsync(stoppingToken);
            if (abandoned > 0)
                _logger.LogWarning("Marked {Count} run(s) left Running by an earlier stop as Failed.", abandoned);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Could not clean up runs left Running at startup.");
        }

        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                using (_logger.BeginScope(new Dictionary<string, object>
                       { ["CorrelationId"] = job.Command.CorrelationId, ["RunId"] = job.RunId }))
                {
                    _logger.LogInformation("Starting {Mode} push of mapping {MappingId}.", job.Command.Mode, job.Command.MappingId);
                    try
                    {
                        await _runs.ExecuteAsync(job, stoppingToken);
                        _logger.LogInformation("Push run finished.");
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogError(ex, "Push run crashed outside its own error handling.");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the service is stopping
        }
    }
}
