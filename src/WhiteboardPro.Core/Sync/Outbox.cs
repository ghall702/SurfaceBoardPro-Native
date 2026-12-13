using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.IO;

namespace WhiteboardPro.Core.Sync;

/// <summary>One queued write, exactly as it will be sent.</summary>
public sealed class OutboxOp
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("method")] public string Method { get; set; } = "POST";
    [JsonPropertyName("path")] public string Path { get; set; } = "/";
    [JsonPropertyName("body")] public JsonNode? Body { get; set; }
    [JsonPropertyName("tries")] public int Tries { get; set; }

    public override string ToString() => $"{Method} {Path}";
}

/// <summary>
/// Durable, ordered write queue. Every write is saved to disk before it is sent, then sent one at a
/// time, in order, until <see cref="OutboxPolicy"/> says it is finished. Survives crashes and restarts:
/// whatever was still on disk is sent the next time the app starts. Thread-safe.
/// </summary>
public sealed class Outbox : IAsyncDisposable
{
    public delegate Task<ApiResult> Sender(OutboxOp op, CancellationToken ct);
    public delegate Task Delay(TimeSpan wait, CancellationToken ct);

    private static readonly JsonSerializerOptions FileJson = new(Json.Wire);

    private readonly string _path;
    private readonly Sender _send;
    private readonly Delay _delay;
    private readonly object _gate = new();
    private readonly LinkedList<OutboxOp> _ops = new();
    private readonly Dictionary<long, TaskCompletionSource<ApiResult>> _waiters = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _wake = NewWake();
    private long _nextId = 1;
    private bool _paused;
    private Task? _worker;

    /// <summary>Number of writes still waiting (including the one being sent).</summary>
    public event Action<int>? SizeChanged;
    /// <summary>A write failed for now and will be retried (tries so far, HTTP status or 0 when offline).</summary>
    public event Action<int, int>? Retrying;
    /// <summary>A write went through after one or more failures, so the connection is back.</summary>
    public event Action? Recovered;
    /// <summary>The website returned 401: the outbox has paused until <see cref="Resume"/> is called.</summary>
    public event Action? KeyRejected;
    /// <summary>The website returned 409: no board is open any more.</summary>
    public event Action? SessionGone;
    /// <summary>A write was dropped because the website will never accept it.</summary>
    public event Action<OutboxOp, ApiResult>? Dropped;

    public Outbox(string path, Sender send, Delay? delay = null)
    {
        _path = path;
        _send = send;
        _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));
        foreach (var op in LoadFile(path)) _ops.AddLast(op);
        if (_ops.Count > 0) _nextId = _ops.Max(o => o.Id) + 1;
    }

    public Outbox(string path, WhiteboardHttp http, Delay? delay = null)
        : this(path, (op, ct) => http.SendAsync(op.Method, op.Path, op.Body, ct: ct), delay) { }

    public int Count { get { lock (_gate) return _ops.Count; } }
    public bool Paused { get { lock (_gate) return _paused; } }

    /// <summary>Copies of the writes not yet accepted, oldest first (for merging into a resync).</summary>
    public IReadOnlyList<OutboxOp> Pending()
    {
        lock (_gate) return _ops.Select(o => new OutboxOp { Id = o.Id, Method = o.Method, Path = o.Path, Body = o.Body?.DeepClone(), Tries = o.Tries }).ToList();
    }

    public void Start()
    {
        lock (_gate) _worker ??= Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>
    /// Saves the write to disk and queues it. The returned task completes with the website's answer once
    /// the write is finished (accepted or dropped). Callers don't have to await it.
    /// </summary>
    public Task<ApiResult> Enqueue(string method, string path, JsonNode? body = null)
    {
        var tcs = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count;
        lock (_gate)
        {
            var op = new OutboxOp { Id = _nextId++, Method = method, Path = path, Body = body?.DeepClone() };
            _ops.AddLast(op);
            _waiters[op.Id] = tcs;
            Persist();
            count = _ops.Count;
        }
        SizeChanged?.Invoke(count);
        Kick();
        return tcs.Task;
    }

    /// <summary>Retry now instead of waiting out the backoff (network came back, app resumed).</summary>
    public void Kick()
    {
        TaskCompletionSource w;
        lock (_gate) { w = _wake; _wake = NewWake(); }
        w.TrySetResult();
    }

    /// <summary>Starts sending again after a 401 once a new key has been saved.</summary>
    public void Resume()
    {
        lock (_gate) _paused = false;
        Kick();
    }

    /// <summary>Throws away every queued write (only when a lesson has really ended).</summary>
    public int Clear()
    {
        List<TaskCompletionSource<ApiResult>> waiters;
        int n;
        lock (_gate)
        {
            n = _ops.Count;
            _ops.Clear();
            waiters = _waiters.Values.ToList();
            _waiters.Clear();
            Persist();
        }
        foreach (var w in waiters) w.TrySetResult(new ApiResult(410, new JsonObject { ["code"] = "discarded" }));
        SizeChanged?.Invoke(0);
        return n;
    }

    /// <summary>Waits until the queue is empty (tests and "Save as PDF and end").</summary>
    public async Task<bool> DrainAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (Count > 0)
        {
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(20).ConfigureAwait(false);
        }
        return true;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            OutboxOp? op;
            Task wake;
            lock (_gate)
            {
                wake = _wake.Task;
                op = _paused ? null : _ops.First?.Value;
            }
            if (op is null)
            {
                try { await wake.WaitAsync(ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }

            ApiResult r;
            try { r = await _send(op, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { r = ApiResult.FromOffline(e.Message); }

            switch (OutboxPolicy.Classify(r.Status))
            {
                case OutboxAction.Done:
                    Finish(op, r);
                    if (op.Tries > 0) Recovered?.Invoke();
                    break;
                case OutboxAction.PauseForKey:
                    lock (_gate) _paused = true;
                    Log.Warn($"Outbox paused: the website rejected the device key ({op})");
                    KeyRejected?.Invoke();
                    break;
                case OutboxAction.DropSessionGone:
                    Log.Warn($"Dropping write {op}: no board open (409)");
                    SessionGone?.Invoke();
                    Finish(op, r);
                    break;
                case OutboxAction.Drop:
                    Log.Warn($"Dropping write {op} -> {r.Status} {r.Code}: {r.Error}");
                    Dropped?.Invoke(op, r);
                    Finish(op, r);
                    break;
                default:
                    int tries;
                    lock (_gate)
                    {
                        tries = ++op.Tries;
                        Persist();
                    }
                    if (tries == 1 || tries % 10 == 0) Log.Info($"Write {op} failed ({r.Status} {r.Code}), retry {tries}");
                    Retrying?.Invoke(tries, r.Status);
                    try { await Task.WhenAny(_delay(OutboxPolicy.Backoff(tries), ct), wake).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    break;
            }
        }
    }

    private void Finish(OutboxOp op, ApiResult r)
    {
        TaskCompletionSource<ApiResult>? w;
        int count;
        lock (_gate)
        {
            if (_ops.First?.Value == op) _ops.RemoveFirst(); else _ops.Remove(op);
            _waiters.Remove(op.Id, out w);
            Persist();
            count = _ops.Count;
        }
        SizeChanged?.Invoke(count);
        w?.TrySetResult(r);
    }

    private void Persist()
    {
        try { AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_ops, FileJson)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Couldn't save the outbox", e); }
    }

    private static List<OutboxOp> LoadFile(string path)
    {
        var text = AtomicFile.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text)) return [];
        try { return JsonSerializer.Deserialize<List<OutboxOp>>(text, FileJson)?.Where(o => o is not null).ToList() ?? []; }
        catch (JsonException e)
        {
            // Keep the unreadable file for diagnosis rather than silently overwriting it.
            Log.Error("Outbox file unreadable; keeping a copy", e);
            try { File.Copy(path, path + ".bad", overwrite: true); } catch (IOException) { }
            return [];
        }
    }

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        Kick();
        if (_worker is not null) { try { await _worker.ConfigureAwait(false); } catch { } }
        _stop.Dispose();
    }
}
