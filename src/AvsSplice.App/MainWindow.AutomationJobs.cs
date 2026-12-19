// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App.Automation;
using AvsSplice.Automation.Contracts;

namespace AvsSplice.App;

public partial class MainWindow
{
    private readonly AutomationJobRegistry _automationJobs = new();

    internal List<JobState> ActiveAutomationJobs() => _automationJobs.ActiveJobs();

    private static TimeSpan WaitSpan(double waitSeconds) => TimeSpan.FromSeconds(waitSeconds);

    internal async Task<JobState> AutomationJobStatusAsync(string jobId, double waitSeconds, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(jobId))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "jobId is required and must not be empty.");
        var current = _automationJobs.Get(jobId);
        if (current == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                $"Job '{jobId}' was not found.", new { jobId });
        if (waitSeconds <= 0 || current.State is "completed" or "failed" or "cancelled")
            return current;
        return await _automationJobs.WaitForChangeAsync(jobId, WaitSpan(waitSeconds), ct).ConfigureAwait(true)
            ?? current;
    }

    internal async Task<JobState> AutomationJobCancelAsync(string jobId)
    {
        EnsureAutomationNoDialog();
        if (string.IsNullOrWhiteSpace(jobId))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "jobId is required and must not be empty.");
        var state = _automationJobs.RequestCancel(jobId);
        if (state == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                $"Job '{jobId}' was not found.", new { jobId });
        if (state.State is not ("completed" or "failed" or "cancelled"))
        {
            var terminal = await _automationJobs.WaitForTerminalAsync(jobId, TimeSpan.FromSeconds(5),
                CancellationToken.None).ConfigureAwait(true);
            if (terminal != null) state = terminal;
        }
        return state;
    }

    private async Task<JobState> WaitForAutomationJobAsync(string jobId, double waitSeconds, CancellationToken ct)
    {
        if (waitSeconds <= 0) return _automationJobs.Get(jobId)!;
        var state = await _automationJobs.WaitForTerminalAsync(jobId, WaitSpan(waitSeconds), ct).ConfigureAwait(true);
        return state ?? _automationJobs.Get(jobId)!;
    }

    private async Task<JobState> StartAutomationMediaJobAsync(string kind,
        Func<string, CancellationToken, Task<(object Result, List<string>? Warnings)>> work,
        double waitSeconds, CancellationToken ct)
    {
        var cts = new CancellationTokenSource();
        string jobId = _automationJobs.Create(kind);
        _automationJobs.SetCancellation(jobId, cts);
        _automationJobs.MarkRunning(jobId);
        _ = RunAutomationMediaJobAsync(jobId, cts, work);
        return await WaitForAutomationJobAsync(jobId, waitSeconds, ct).ConfigureAwait(true);
    }

    private async Task RunAutomationMediaJobAsync(string jobId, CancellationTokenSource cts,
        Func<string, CancellationToken, Task<(object Result, List<string>? Warnings)>> work)
    {
        try
        {
            var (result, warnings) = await work(jobId, cts.Token).ConfigureAwait(true);
            _automationJobs.Complete(jobId, result, warnings);
        }
        catch (OperationCanceledException)
        {
            _automationJobs.Cancel(jobId);
        }
        catch (AutomationCommandException ex)
        {
            _automationJobs.Fail(jobId, ex.Code, ex.Message, ex.Details);
        }
        catch (Exception ex)
        {
            App.Log($"Automation media job {jobId}: {ex}");
            _automationJobs.Fail(jobId, AutomationProtocol.ErrorCodes.InternalError, ex.Message);
        }
    }
}
