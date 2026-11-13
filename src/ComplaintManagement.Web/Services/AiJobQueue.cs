using System.Threading.Channels;

namespace ComplaintManagement.Web.Services;

/// <summary>A unit of background AI work. DraftResponse=true generates reply + resolution path, otherwise analysis.</summary>
public sealed record AiJob(int ComplaintId, int? UserId, bool DraftResponse);

/// <summary>
/// In-process queue so the customer's submit request (and bulk "analyse selected") never waits on the LLM.
/// Jobs are lost on restart, which is acceptable: an operator can re-trigger analysis from the complaint page.
/// </summary>
public interface IAiJobQueue
{
    bool TryEnqueue(AiJob job);
    IAsyncEnumerable<AiJob> ReadAllAsync(CancellationToken ct);
}

public sealed class AiJobQueue : IAiJobQueue
{
    private readonly Channel<AiJob> _channel = Channel.CreateBounded<AiJob>(new BoundedChannelOptions(500)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true
    });

    public bool TryEnqueue(AiJob job) => _channel.Writer.TryWrite(job);
    public IAsyncEnumerable<AiJob> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>Drains the queue one job at a time (keeps Qwen request rate modest) using a fresh DI scope per job.</summary>
public sealed class AiJobWorker : BackgroundService
{
    private readonly IAiJobQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AiJobWorker> _logger;

    public AiJobWorker(IAiJobQueue queue, IServiceScopeFactory scopes, ILogger<AiJobWorker> logger)
    { _queue = queue; _scopes = scopes; _logger = logger; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var ai = scope.ServiceProvider.GetRequiredService<IAiService>();
                var result = job.DraftResponse
                    ? await ai.DraftResponseAsync(job.ComplaintId, job.UserId, stoppingToken)
                    : await ai.AnalyzeAsync(job.ComplaintId, job.UserId, stoppingToken);
                if (!result.Success)
                    _logger.LogWarning("AI job for complaint {ComplaintId} failed: {Error}", job.ComplaintId, result.Error);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // One bad job must never stop the worker.
                _logger.LogError(ex, "Unhandled error in AI job for complaint {ComplaintId}", job.ComplaintId);
            }
        }
    }
}
