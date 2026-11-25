using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MachiningMonitor.RecordingManager;

/// <summary>Stores progress and the final result of one queued recording operation.</summary>
public sealed class ManagerJob(string kind)
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Kind { get; } = kind;
    public string State { get; set; } = "queued";
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public string? Message { get; set; }
    public int Progress { get; set; }
    public JsonNode? Result { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public CancellationTokenSource Cancellation { get; } = new();
}

/// <summary>Queues bounded recording work and exposes completion, failure, and cancellation state.</summary>
public sealed class Jobs(IHostApplicationLifetime lifetime)
{
    private readonly ConcurrentDictionary<string, ManagerJob> jobs = new();
    private readonly SemaphoreSlim slots = new(1);

    /// <summary>Builds a sorted catalog from accessible recording directories.</summary>
    public ManagerJob[] List() => jobs.Values.OrderByDescending(j => j.CreatedAt).ToArray();

    /// <summary>Validates and starts the requested operation while preserving its session or work identity.</summary>
    public ManagerJob Start(string kind, Func<CancellationToken, Task<JsonNode>> work)
    {
        // Retain bounded history; do not evict running work.
        foreach (var old in List().Skip(100).Where(j => j.State is "completed" or "failed" or "cancelled")) jobs.TryRemove(old.Id, out _);
        if (jobs.Values.Count(j => j.State is "queued" or "running") >= 10) throw new InvalidOperationException("Existem demasiados trabalhos em espera.");
        var job = new ManagerJob(kind); jobs[job.Id] = job;
        _ = Execute(job, work);
        return job;
    }

    /// <summary>Runs one queued operation and records its terminal state while releasing its execution slot.</summary>
    private async Task Execute(ManagerJob job, Func<CancellationToken, Task<JsonNode>> work)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, lifetime.ApplicationStopping);
        var acquired = false;
        try { await slots.WaitAsync(linked.Token); acquired = true; job.State = "running"; job.Result = await work(linked.Token); job.Progress = 100; job.State = "completed"; }
        catch (OperationCanceledException) { job.State = "cancelled"; job.Message = "Operação cancelada."; }
        catch (Exception e) { job.State = "failed"; job.Message = e.Message; }
        finally { if (acquired) slots.Release(); }
    }

    /// <summary>Requests cancellation of an identified recording operation.</summary>
    public void Cancel(string id) { if (!jobs.TryGetValue(id, out var job)) throw new FileNotFoundException(); job.Cancellation.Cancel(); }
}
