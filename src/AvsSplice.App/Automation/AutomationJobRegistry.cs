// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Text.Json;
using AvsSplice.Automation.Contracts;

namespace AvsSplice.App.Automation;

/// <summary>
/// In-memory registry for asynchronous automation jobs (media import/refresh/relink and export).
/// All state changes and snapshots are thread-safe; UI work is still marshalled by the callers.
/// </summary>
internal sealed class AutomationJobRegistry
{
    private const int MaxRetainedJobs = 100;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private long _sequence;

    private sealed class Entry
    {
        public string Id = "";
        public string Kind = "";
        public string State = "queued";
        public double? Progress;
        public string? Step;
        public List<string>? Warnings;
        public JsonElement? Result;
        public AutomationError? Error;
        public CancellationTokenSource? Cts;
        public Action? CancelAction;
        public long Version;
        public TaskCompletionSource<bool> Changed = NewSignal();
        public TaskCompletionSource<bool> Terminal = NewSignal();

        public bool IsTerminal => State is "completed" or "failed" or "cancelled";
    }

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Create(string kind)
    {
        lock (_lock)
        {
            string id = "j" + (++_sequence).ToString(CultureInfo.InvariantCulture);
            var entry = new Entry { Id = id, Kind = kind };
            _entries[id] = entry;
            _order.Add(id);
            TrimLocked();
            return id;
        }
    }

    public void SetCancellation(string jobId, CancellationTokenSource cts)
    {
        lock (_lock)
            if (_entries.TryGetValue(jobId, out var entry)) entry.Cts = cts;
    }

    public void SetCancelAction(string jobId, Action action)
    {
        lock (_lock)
            if (_entries.TryGetValue(jobId, out var entry) && !entry.IsTerminal) entry.CancelAction = action;
    }

    public void MarkRunning(string jobId, string? step = null)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry) || entry.IsTerminal) return;
            entry.State = "running";
            entry.Progress ??= 0;
            if (step != null) entry.Step = step;
            NotifyLocked(entry);
        }
    }

    public void Progress(string jobId, double progress, string? step)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry) || entry.IsTerminal) return;
            double clamped = Math.Clamp(progress, 0, 1);
            bool changed = entry.State != "running" || entry.Progress != clamped ||
                           (step != null && entry.Step != step);
            if (!changed) return;
            entry.State = "running";
            entry.Progress = clamped;
            if (step != null) entry.Step = step;
            NotifyLocked(entry);
        }
    }

    public void SetWarnings(string jobId, IEnumerable<string> warnings)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry)) return;
            entry.Warnings = warnings.ToList();
            NotifyLocked(entry);
        }
    }

    public void Complete(string jobId, object? result = null, IEnumerable<string>? warnings = null)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry) || entry.IsTerminal) return;
            entry.State = "completed";
            entry.Progress = 1;
            entry.Step = "Done";
            if (warnings != null) entry.Warnings = warnings.ToList();
            entry.Result = result == null ? null : JsonSerializer.SerializeToElement(result, AutomationProtocol.Json);
            entry.Error = null;
            FinishLocked(entry);
        }
    }

    public void Fail(string jobId, string code, string message, object? details = null, IEnumerable<string>? warnings = null)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry) || entry.IsTerminal) return;
            entry.State = "failed";
            entry.Progress = 1;
            entry.Step = "Failed";
            if (warnings != null) entry.Warnings = warnings.ToList();
            entry.Error = new AutomationError
            {
                Code = code,
                Message = message,
                Details = details == null ? null : JsonSerializer.SerializeToElement(details, AutomationProtocol.Json),
            };
            entry.Result = null;
            FinishLocked(entry);
        }
    }

    public void Cancel(string jobId, object? result = null, IEnumerable<string>? warnings = null)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry) || entry.IsTerminal) return;
            entry.State = "cancelled";
            entry.Progress = 1;
            entry.Step = "Cancelled";
            if (warnings != null) entry.Warnings = warnings.ToList();
            entry.Result = result == null ? null : JsonSerializer.SerializeToElement(result, AutomationProtocol.Json);
            entry.Error = null;
            FinishLocked(entry);
        }
    }

    private static void NotifyLocked(Entry entry)
    {
        entry.Version++;
        var old = entry.Changed;
        entry.Changed = NewSignal();
        old.TrySetResult(true);
    }

    private void FinishLocked(Entry entry)
    {
        entry.CancelAction = null;
        entry.Cts?.Dispose();
        entry.Cts = null;
        NotifyLocked(entry);
        entry.Terminal.TrySetResult(true);
    }

    private void TrimLocked()
    {
        if (_order.Count <= MaxRetainedJobs) return;
        int remove = _order.Count - MaxRetainedJobs;
        for (int i = 0; i < _order.Count && remove > 0;)
        {
            string id = _order[i];
            if (_entries.TryGetValue(id, out var entry) && entry.IsTerminal)
            {
                _entries.Remove(id);
                _order.RemoveAt(i);
                remove--;
            }
            else i++;
        }
    }

    public JobState? Get(string jobId)
    {
        lock (_lock)
            return _entries.TryGetValue(jobId, out var entry) ? Snapshot(entry) : null;
    }

    public List<JobState> ActiveJobs()
    {
        lock (_lock)
            return _order.Select(id => _entries[id]).Where(e => !e.IsTerminal).Select(Snapshot).ToList();
    }

    public JobState? RequestCancel(string jobId)
    {
        Action? action;
        CancellationTokenSource? cts;
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry)) return null;
            if (entry.IsTerminal) return Snapshot(entry);
            action = entry.CancelAction;
            cts = entry.Cts;
        }
        try { cts?.Cancel(); } catch { /* already disposed/cancelled */ }
        try { action?.Invoke(); }
        catch (Exception ex) { App.Log($"Automation job cancel {jobId}: {ex}"); }
        return Get(jobId);
    }

    public void CancelAll()
    {
        List<(CancellationTokenSource? Cts, Action? Action)> pending;
        lock (_lock)
        {
            pending = _entries.Values
                .Where(e => !e.IsTerminal)
                .Select(e => (e.Cts, e.CancelAction))
                .ToList();
        }
        foreach (var (cts, action) in pending)
        {
            try { cts?.Cancel(); } catch { /* ignore */ }
            try { action?.Invoke(); }
            catch (Exception ex) { App.Log($"Automation job shutdown cancel: {ex}"); }
        }
    }

    public async Task<JobState?> WaitForTerminalAsync(string jobId, TimeSpan wait, CancellationToken ct)
    {
        Task<bool>? signal = null;
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry)) return null;
            if (entry.IsTerminal) return Snapshot(entry);
            if (wait <= TimeSpan.Zero) return Snapshot(entry);
            signal = entry.Terminal.Task;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(wait);
        try { await signal.WaitAsync(timeout.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* timed out */ }
        return Get(jobId);
    }

    public async Task<JobState?> WaitForChangeAsync(string jobId, TimeSpan wait, CancellationToken ct)
    {
        Task<bool>? signal = null;
        lock (_lock)
        {
            if (!_entries.TryGetValue(jobId, out var entry)) return null;
            if (entry.IsTerminal || wait <= TimeSpan.Zero) return Snapshot(entry);
            signal = entry.Changed.Task;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(wait);
        try { await signal.WaitAsync(timeout.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* timed out */ }
        return Get(jobId);
    }

    private static JobState Snapshot(Entry entry) => new()
    {
        JobId = entry.Id,
        Kind = entry.Kind,
        State = entry.State,
        Progress = entry.Progress,
        Step = entry.Step,
        Warnings = entry.Warnings?.ToList(),
        Result = entry.Result?.Clone(),
        Error = entry.Error == null ? null : new AutomationError
        {
            Code = entry.Error.Code,
            Message = entry.Error.Message,
            Details = entry.Error.Details?.Clone(),
        },
    };
}
