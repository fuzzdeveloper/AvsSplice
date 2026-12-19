// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using AvsSplice.App.Automation;
using AvsSplice.App.Dialogs;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core.Export;
using AvsSplice.Core.Generation;
using AvsSplice.FrameServer;

namespace AvsSplice.App;

public partial class MainWindow
{
    internal ExportOptionsResult AutomationExportOptions() => AutomationExport.BuildOptions(_settings);

    private string? ActiveExportJobId() =>
        _automationJobs.ActiveJobs().FirstOrDefault(j => j.Kind == "export")?.JobId;

    internal async Task<JobState> AutomationExportStartAsync(JsonElement? settingsPatch, string baseMode,
        string? outputPathOverride, JsonElement? rangeElement, bool snapshot, bool overwrite,
        double waitSeconds, CancellationToken ct)
    {
        EnsureAutomationNoDialog();
        if (!snapshot)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "snapshot: false is not supported; exports always use the open-time composition snapshot.");
        if (baseMode is not ("defaults" or "remembered"))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "base must be \"defaults\" or \"remembered\".");

        if (ActiveExportJobId() is { } activeJob)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "An export is already running in the Export window.", new { jobId = activeJob });
        if (_exportDialog is { } openDialog)
        {
            if (openDialog.IsRunning)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                    "An export is already running in the Export window.");
            if (!openDialog.IsTerminal)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                    "The Export window is already open; close it before starting an export.",
                    new { exportWindowOpen = true });
        }

        ExportSettings settings = baseMode == "remembered"
            ? _settings.Export?.Clone() ?? new ExportSettings()
            : new ExportSettings();
        (int Start, int End)? rangeSpec = null;
        try
        {
            if (settingsPatch is { } patch)
                settings = AutomationExport.ApplySettingsPatch(settings, patch);
            else
                AutomationExport.ValidateSettings(settings);
            if (outputPathOverride != null) settings.OutputPath = outputPathOverride;
            if (rangeElement is { } rangeEl)
            {
                var rangeObj = AutomationJson.RequireObject(rangeEl, "range");
                AutomationJson.RejectUnknown(rangeObj, "start", "end");
                rangeSpec = (AutomationJson.RequireInt(rangeObj, "start"),
                    AutomationJson.RequireInt(rangeObj, "end"));
            }
        }
        catch (OperationException ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, ex.Message);
        }

        if (string.IsNullOrWhiteSpace(settings.OutputPath))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "outputPath (or settings.outputPath) is required.");
        string fullOutput;
        try
        {
            fullOutput = Path.GetFullPath(Path.IsPathRooted(settings.OutputPath)
                ? settings.OutputPath
                : Path.Combine(ProjectWorkingDirectory, settings.OutputPath));
        }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"outputPath is not valid: {ex.Message}");
        }
        if (Directory.Exists(fullOutput))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "outputPath points to a directory; provide a file path.");
        try
        {
            settings.OutputPath = Path.ChangeExtension(fullOutput, ExportPlan.Extension(settings));
        }
        catch (InvalidOperationException ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, ex.Message);
        }

        string? ffmpeg = Tools.Ffmpeg;
        if (ffmpeg == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "ffmpeg.exe was not found. Set it in File → Options.");
        if (settings.Type != ExportType.AudioOnly)
        {
            string videoName = VideoEncoding.Name(settings.Video);
            if (!FfmpegEncoders.Supports(ffmpeg, videoName))
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                    $"This ffmpeg build does not include {videoName}.",
                    new { encoder = AutomationJson.EnumName(settings.Video), name = videoName });
        }
        if (settings.Type != ExportType.VideoOnly)
        {
            if (settings.Audio == AudioEncoder.Qaac)
            {
                if (Tools.Qaac == null)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                        "qaac was not found – choose another audio encoder or set its path in Options.");
            }
            else
            {
                string? audioName;
                try { audioName = AudioEncoding.Name(settings); }
                catch (InvalidOperationException ex)
                {
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, ex.Message);
                }
                if (audioName != null && !FfmpegEncoders.Supports(ffmpeg, audioName))
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                        $"This ffmpeg build does not include {audioName}.",
                        new { encoder = AutomationJson.EnumName(settings.Audio), name = audioName });
            }
        }
        try
        {
            _ = ExportPlan.Build(settings, Path.Combine(_tempDir, "export-preview.avs"), _tempDir, ffmpeg, Tools.Qaac);
        }
        catch (InvalidOperationException ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, ex.Message);
        }

        var g = ScriptGenerator.Generate(_project, GeneratorOptions());
        var problems = ToProblemsState(g);
        if (g.FrameCount == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.NoFrames,
                "The timeline is empty.", new { frameCount = 0, problems });
        if (g.Errors.Count > 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ScriptError,
                "The project has script errors; fix them before exporting.",
                new { errorCount = g.Errors.Count, problems });
        ExportRange? range = null;
        if (rangeSpec is { } spec)
        {
            try { range = ExportRange.FromInclusive(spec.Start, spec.End, g.FrameCount); }
            catch (InvalidOperationException ex)
            {
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    ex.Message, new { frameCount = g.FrameCount, range = new { start = spec.Start, end = spec.End } });
            }
        }
        if (File.Exists(settings.OutputPath) && !overwrite)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TargetExists,
                $"{Path.GetFileName(settings.OutputPath)} already exists; pass overwrite: true to replace it.",
                new { path = settings.OutputPath });

        string baseDir = _projectPath != null ? Path.GetDirectoryName(_projectPath)!
            : _project.Media.FirstOrDefault() is { } first && Path.GetDirectoryName(first.Path) is { Length: > 0 } dir ? dir
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        // Compile/load the snapshot script before touching any previous Export window or the
        // output directory so custom-code syntax/parse errors return scriptError up front instead
        // of being misattributed to the first ffmpeg step (usually audio extraction).
        string preflightPath = Path.Combine(baseDir, $".avssplice-export-{Environment.ProcessId}-{Guid.NewGuid():N}.avs");
        try
        {
            File.WriteAllText(preflightPath, g.Text);
            await _measurer.MeasureAsync(preflightPath, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { throw; }
        catch (ScriptErrorException ex)
        {
            string message = FirstLine(ex.Message);
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ScriptError,
                $"The export script has an AviSynth error: {message}", new { error = ex.Message });
        }
        catch (Exception ex)
        {
            App.Log($"Automation export preflight: {ex}");
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not validate the export script: {FirstLine(ex.Message)}", new { error = ex.Message });
        }
        finally { TryDeleteFile(preflightPath); }

        if (_exportDialog is { IsTerminal: true } previous)
        {
            try { previous.Close(); } catch { /* ignore */ }
            if (_exportDialog != null)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                    "The previous Export window could not be closed.");
        }

        Preview.Stop();
        var fps = _project.Settings.Fps;
        var timeline = new ExportSource(
            () =>
            {
                if (g.FrameCount == 0) return (null, "The timeline is empty.");
                if (g.Errors.Count > 0) return (null, "Fix these first:\n" + string.Join("\n", g.Errors.Select(e => e.Describe())));
                string path = Path.Combine(baseDir, $".avssplice-export-{Environment.ProcessId}-{Guid.NewGuid():N}.avs");
                File.WriteAllText(path, g.Text);
                return (path, null);
            },
            fps.SecondsFor(g.FrameCount), settings.OutputPath, g.FrameCount);

        var dlg = new ExportDialog(_settings, timeline, _tempDir);
        if (IsVisible) dlg.Owner = this;
        AutomationExportPreparation prep;
        try
        {
            dlg.ConfigureAutomationSettings(settings, range);
            prep = dlg.PrepareAutomationExport(settings, range);
        }
        catch (InvalidOperationException ex)
        {
            TryCloseDialog(dlg);
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryCloseDialog(dlg);
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not prepare the export: {ex.Message}");
        }
        catch (Exception ex)
        {
            TryCloseDialog(dlg);
            App.Log($"Automation export preparation: {ex}");
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not prepare the export: {ex.Message}");
        }

        string jobId = _automationJobs.Create("export");
        _exportDialog = dlg;
        dlg.Closed += (_, _) =>
        {
            if (ReferenceEquals(_exportDialog, dlg)) _exportDialog = null;
            CommandManager.InvalidateRequerySuggested();
        };
        CommandManager.InvalidateRequerySuggested();
        try
        {
            dlg.Show();
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_exportDialog, dlg)) _exportDialog = null;
            _automationJobs.Cancel(jobId);
            TryDeleteFile(prep.ScriptPath);
            if (prep.RangeScriptPath != null) TryDeleteFile(prep.RangeScriptPath);
            App.Log($"Automation export window: {ex}");
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not open the Export window: {ex.Message}");
        }

        _automationJobs.SetCancelAction(jobId, dlg.CancelAutomationExport);
        _automationJobs.MarkRunning(jobId, "Starting");
        try
        {
            dlg.StartPreparedAutomationExport(prep, new AutomationExportCallbacks
            {
                Progress = (fraction, step) => _automationJobs.Progress(jobId, fraction, step),
                Completed = completion => OnAutomationExportCompleted(jobId, completion, settings),
            });
        }
        catch (Exception ex)
        {
            _automationJobs.Fail(jobId, AutomationProtocol.ErrorCodes.OperationFailed, ex.Message);
            if (ReferenceEquals(_exportDialog, dlg)) _exportDialog = null;
            TryCloseDialog(dlg);
        }
        return await WaitForAutomationJobAsync(jobId, waitSeconds, ct).ConfigureAwait(true);
    }

    private void OnAutomationExportCompleted(string jobId, AutomationExportCompletion completion, ExportSettings settings)
    {
        switch (completion.Outcome)
        {
            case "completed":
                var result = new ExportJobResult
                {
                    OutputPath = completion.OutputPath,
                    FileName = Path.GetFileName(completion.OutputPath),
                    Bytes = completion.Bytes,
                    StartFrame = completion.StartFrame,
                    EndFrame = completion.EndFrame,
                    FrameCount = completion.FrameCount,
                    DurationSeconds = completion.DurationSeconds,
                    ElapsedSeconds = completion.ElapsedSeconds,
                    Settings = AutomationExport.ToDto(settings),
                };
                _automationJobs.Complete(jobId, result);
                break;
            case "cancelled":
                _automationJobs.Cancel(jobId);
                break;
            default:
                _automationJobs.Fail(jobId,
                    completion.ErrorCode ?? AutomationProtocol.ErrorCodes.OperationFailed,
                    completion.ErrorMessage ?? "Export failed.",
                    new { outputPath = completion.OutputPath, log = completion.Log });
                break;
        }
    }

    private static void TryCloseDialog(Window dialog)
    {
        try { dialog.Close(); } catch { /* not shown yet or already closed */ }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
