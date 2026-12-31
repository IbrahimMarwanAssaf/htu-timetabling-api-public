using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Timetabling.Api.Runs;

/// <summary>
/// The run queue (FR-060, aspnet-core-api skill): run IDs on an unbounded channel with a single reader, so runs
/// execute one at a time in the order they were started. Also holds the cancellation source of the active run.
/// </summary>
public sealed class RunQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _active = new();

    public ChannelReader<Guid> Reader => _channel.Reader;

    public void Enqueue(Guid runId)
    {
        if (!_channel.Writer.TryWrite(runId)) throw new InvalidOperationException("The run queue is closed.");
    }

    /// <summary>Registers the cancellation source of the run the worker is starting.</summary>
    public void SetActive(Guid runId, CancellationTokenSource cts) => _active[runId] = cts;

    public void ClearActive(Guid runId) => _active.TryRemove(runId, out _);

    /// <summary>Signals the run if it is active. CP-SAT stops through StopSearch, the GA at the next generation.</summary>
    public bool TryCancelActive(Guid runId)
    {
        if (!_active.TryGetValue(runId, out var cts)) return false;
        try { cts.Cancel(); } catch (ObjectDisposedException) { return false; }
        return true;
    }
}
