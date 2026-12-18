using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DocsRagMcp.Storage;

/// <summary>
/// Reads the vectors into memory when the server starts, so the first search doesn't wait for it:
/// on 100,000 chunks, reading them takes about as long as a search without the cache. If the index
/// changes afterwards, for example when a watched folder catches up, the next search reads them again.
/// </summary>
public sealed class VectorCacheWarmUp(ChunkStore store, ILogger<VectorCacheWarmUp> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Must not hold up the start of the MCP server.
        await Task.Yield();

        try
        {
            await store.WarmUpAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Can't read the vectors into memory ahead of the first search; the first search will");
        }
    }
}
