namespace TaskRite.Api.Infrastructure.Common.Workers;

/// <summary>In-memory observations of actual worker cycles. Reading status never runs work.</summary>
public sealed class WorkerReadinessRegistry(TimeProvider? clock = null)
{
    public TimeProvider Clock { get; } = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<string, Observation> _workers = new(StringComparer.Ordinal);
    private long _generation;

    public Cycle Start(string worker, TimeSpan maximumSilence)
    {
        if (maximumSilence <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumSilence));
        lock (_gate)
        {
            var generation = ++_generation;
            _workers[worker] = new(generation, "starting", null, maximumSilence, false);
            return new Cycle(this, worker, generation);
        }
    }

    public string Status(string worker)
    {
        lock (_gate)
        {
            if (!_workers.TryGetValue(worker, out var state))
                return "unobserved";
            if (state.Status != "succeeded")
                return state.Status;
            return state.LastSuccess is null || Clock.GetUtcNow() - state.LastSuccess > state.MaximumSilence ? "stale" : "succeeded";
        }
    }

    /// <summary>Changes the observation of a worker, unless a newer start of the same worker has replaced it.</summary>
    private void Update(string worker, long generation, Func<Observation, Observation> change)
    {
        lock (_gate)
        {
            if (_workers.TryGetValue(worker, out var state) && state.Generation == generation)
                _workers[worker] = change(state);
        }
    }

    private sealed record Observation(long Generation, string Status, DateTimeOffset? LastSuccess, TimeSpan MaximumSilence, bool CycleFailed);

    public sealed class Cycle(WorkerReadinessRegistry owner, string worker, long generation) : IDisposable
    {
        public void Begin() => owner.Update(worker, generation, state => state with
        {
            Status = state.Status is "starting" or "stopped" ? "running" : state.Status,
            CycleFailed = false
        });

        // A cycle that reported a failure on the way does not count as succeeded.
        public void Succeeded() => owner.Update(worker, generation, state => state.CycleFailed
            ? state
            : state with { Status = "succeeded", LastSuccess = owner.Clock.GetUtcNow() });

        public void Failed() => owner.Update(worker, generation, state => state with { Status = "failed", CycleFailed = true });

        public void Dispose() => owner.Update(worker, generation, state => state with { Status = "stopped" });
    }
}
