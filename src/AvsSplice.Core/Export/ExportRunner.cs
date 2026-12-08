// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;

namespace AvsSplice.Core.Export;

public sealed class ExportFailedException(string message, string log) : Exception(message)
{
    public string Log { get; } = log;
}

/// <summary>Runs an export plan, reporting overall progress (0–1) and log lines.</summary>
public sealed class ExportRunner
{
    public event Action<double, string>? Progress;   // fraction, current step description
    public event Action<string>? LogLine;

    private readonly List<string> _tail = [];

    /// <param name="durationSeconds">Length of the script, for progress.</param>
    public async Task RunAsync(IReadOnlyList<ExportStep> steps, double durationSeconds, CancellationToken ct)
    {
        // Relative weights: video encoding dominates.
        double[] weights = steps.Select((s, i) => s.Description.StartsWith("Analysing video") ? 0.20
            : i == steps.Count - 1 ? 0.85 : s.ReportsProgress ? 0.10 : 0.05).ToArray();
        double total = weights.Sum(), done = 0;

        for (int i = 0; i < steps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var step = steps[i];
            double w = weights[i] / total, start = done;
            Progress?.Invoke(start, step.Description);
            Log("> " + ExportPlan.ToCommandLine(step));
            await RunStepAsync(step, durationSeconds, f => Progress?.Invoke(start + w * Math.Clamp(f, 0, 1), step.Description), ct);
            done += w;
        }
        Progress?.Invoke(1, "Done");
    }

    private async Task RunStepAsync(ExportStep step, double duration, Action<double> report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(step.Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
        };
        foreach (var a in step.Args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (step.ReportsProgress && ExportPlan.ParseProgressSeconds(e.Data) is double sec && duration > 0)
                report(sec / duration);
            else if (!step.ReportsProgress) Log(e.Data);
        };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) Log(e.Data); };

        try
        {
            if (!p.Start()) throw new ExportFailedException($"Could not start {Path.GetFileName(step.Exe)}.", Tail());
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new ExportFailedException($"Could not start {step.Exe}: {ex.Message}", Tail());
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(entireProcessTree: true);
                // Wait for file handles to close before the dialog cleans up output/pass logs.
                using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await p.WaitForExitAsync(exitTimeout.Token);
            }
            catch { /* already gone, or unable to stop: preserve the original cancellation */ }
            throw;
        }
        p.WaitForExit(); // flush async output
        if (p.ExitCode != 0)
            throw new ExportFailedException($"{step.Description} failed ({Path.GetFileName(step.Exe)} exit code {p.ExitCode}).", Tail());
        report(1);
    }

    private void Log(string line)
    {
        lock (_tail)
        {
            _tail.Add(line);
            if (_tail.Count > 60) _tail.RemoveAt(0);
        }
        LogLine?.Invoke(line);
    }

    private string Tail()
    {
        lock (_tail) return string.Join(Environment.NewLine, _tail);
    }
}
