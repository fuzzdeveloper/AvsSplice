// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AvsSplice.App.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Import;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;
using AvsSplice.FrameServer;

namespace AvsSplice.App;

public partial class MainWindow
{
    private Project _project = new();
    private string? _projectPath;
    private bool _dirty;
    private bool _matchFirstClip;
    private readonly UndoHistory _history = new();
    /// <summary>Transient per-media status ("Indexing…", errors).</summary>
    private readonly Dictionary<string, (string Text, bool Error)> _mediaStatus = [];

    // Source viewer state.
    private MediaItem? _sourceMedia;
    private Segment? _sourceSegment;
    private int? _markIn, _markOut;

    // Media files are re-probed when their size/last-write time differs from the stored stamp.
    private bool _mediaFileCheckRunning;
    private DateTime _lastMediaFileCheckUtc = DateTime.MinValue;
    private readonly HashSet<string> _reloadingMedia = [];

    // ---- Project lifecycle -------------------------------------------------------------

    private void SetProject(Project project, string? path)
    {
        // The outgoing project's recovery copy describes a project that is being replaced: its
        // changes were just saved or deliberately dropped (recovery adopts the file again after).
        DiscardAutosave();
        _project = project;
        _projectPath = path;
        _projectCustomCodeSection = 0;
        _dirty = false;
        SetMatchFirstClip(false);
        _history.Clear();
        _mediaStatus.Clear();
        _sourceMedia = null;
        _sourceSegment = null;
        _markIn = _markOut = null;
        SetMode(PreviewMode.Timeline);
        MediaBin.ClearSelection();
        MediaBin.ClearFilter(); // a stale name filter would hide the new project's media
        Timeline.Project = project;
        Timeline.Selection = TimelineSel.None;
        Timeline.Playhead = 0;
        _modeFrames[PreviewMode.Timeline] = 0;
        _modeFrames[PreviewMode.Source] = 0;
        _levels.Clear();
        _savedViews.Clear();
        SetMultiSelect(false);
        RebuildBreadcrumb();
        _openTimelineScript = null;
        RefreshAll();
        Timeline.FitAll();
        ShowTimeline(0);
        MeasureUnmeasured(preserveRanges: true);
        _lastMediaFileCheckUtc = DateTime.MinValue;
        QueueMediaFileCheck();
        TouchProject();
    }

    private void RefreshAll()
    {
        UpdateTitle();
        UpdateFormatPendingUi();
        RefreshBin();
        _waveforms.SyncTimeline(_project, CurrentTimeline);
        Timeline.Refresh();
        RefreshInspector();
        UpdateGroupButtons();
        UpdateClipboardMenu();
    }

    /// <summary>Call before modifying the project (records an undo step).</summary>
    private void Checkpoint(string label, string? coalesceKey = null)
    {
        string context = CurrentGroupPath;
        // Don't merge rapid edits made in different timelines (e.g. same field index in two groups).
        if (coalesceKey != null) coalesceKey = context + "" + coalesceKey;
        _history.Checkpoint(_project, label, coalesceKey, context, Timeline.Playhead,
            Timeline.PixelsPerFrame, Timeline.ScrollFrames);
    }

    /// <summary>Call after modifying the project.</summary>
    private void ProjectChanged(bool regenerate = true)
    {
        _dirty = true;
        TouchProject();
        RefreshAll();
        if (regenerate) ScheduleRegenerate();
    }

    private void UpdateTitle()
    {
        UpdateAutomationDiscovery();
        string name = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : "Untitled";
        Title = $"{(_dirty ? "*" : "")}{name} – AvsSplice";
        UndoItem.Header = _history.UndoLabel is { } u ? $"_Undo {u}" : "_Undo";
        RedoItem.Header = _history.RedoLabel is { } r ? $"_Redo {r}" : "_Redo";
        var s = _project.Settings;
        StatusRight.Text = $"{s.Width}×{s.Height}  {Dialogs.ProjectSettingsDialog.FormatFps(s.Fps)} fps  {s.PixelType}  {s.AudioRate} Hz {(s.AudioChannels == 1 ? "mono" : s.AudioChannels == 2 ? "stereo" : s.AudioChannels + "ch")}";
    }

    /// <summary>
    /// Remembers whether the project format still follows the first video clip. Until it does,
    /// timeline edits are disabled: their positions and sizes would be guessed against a format
    /// that is about to change.
    /// </summary>
    private void SetMatchFirstClip(bool value)
    {
        _matchFirstClip = value;
        UpdateFormatPendingUi();
    }

    /// <summary>Refuses an edit until the first video clip has settled the project format.</summary>
    private bool EnsureFormatDecided(string action)
    {
        if (!_matchFirstClip) return true;
        SetStatus($"{action} is not available yet: the project format (size, frame rate, audio) will follow the first video clip you add. " +
                  "Import a video clip first, or set the format in Project → Settings.");
        return false;
    }

    /// <summary>Greys out the add commands while the project format is undecided.</summary>
    private void UpdateFormatPendingUi()
    {
        bool pending = _matchFirstClip;
        AddButton.IsEnabled = !pending;
        AddButton.ToolTip = pending
            ? "Import a video clip first: the project format (size, frame rate, audio) follows it"
            : SimpleMode ? "Add a blank clip, text, or the selected media as audio"
                : "Add a blank clip, text, a box, a blur box, or the selected media as an overlay or audio";
        EditAddBlankClip.IsEnabled = EditAddText.IsEnabled = !pending;
        EditAddOverlay.IsEnabled = EditAddBox.IsEnabled = EditAddBlur.IsEnabled = !pending;
        EditAddEmptyGroup.IsEnabled = AddMenuEmptyGroup.IsEnabled = !pending && !SimpleMode;
        AddMenuBlank.IsEnabled = AddMenuText.IsEnabled = !pending;
        AddMenuOverlay.IsEnabled = AddMenuBox.IsEnabled = AddMenuBlur.IsEnabled = !pending;
        MediaBin.ApplyPresentation();
        UpdateClipboardMenu();
        UpdateMarks();
    }

    private void Undo()
    {
        var step = _history.UndoWithContext(_project);
        if (step == null) { SetStatus("Nothing to undo."); return; }
        ReplaceProject(step);
        SetStatus($"Undo: {step.Label}.");
    }

    private void Redo()
    {
        var step = _history.RedoWithContext(_project);
        if (step == null) { SetStatus("Nothing to redo."); return; }
        ReplaceProject(step);
        SetStatus($"Redo: {step.Label}.");
    }

    /// <summary>
    /// Applies an undo/redo snapshot and switches to the timeline the edit was made in, at the
    /// playhead/zoom/scroll the user had at that moment (so undoing a parent edit inside a group
    /// does not leave the group's view rescaled to the parent's length).
    /// </summary>
    private void ReplaceProject(UndoStep step)
    {
        var p = step.Project;
        bool sameContext = CurrentGroupPath == step.Context;
        var sel = sameContext ? Timeline.Selection : TimelineSel.None;
        SaveCurrentView();

        _project = p;
        Timeline.Project = p;
        SetGroupPath(step.Context);
        Timeline.Context = CurrentTimeline;
        if (step.View.PixelsPerFrame > 0) Timeline.PixelsPerFrame = step.View.PixelsPerFrame;
        else Timeline.FitAll(raise: false);
        Timeline.ScrollFrames = step.View.Scroll;
        int frame = Math.Clamp(step.View.Playhead, 0, Math.Max(0, Timeline.Length - 1));
        Timeline.Playhead = frame;
        _modeFrames[PreviewMode.Timeline] = frame;

        if (CurrentGroupPath == step.Context) _savedViews[step.Context] = step.View;
        Timeline.Selection = CurrentGroupPath == step.Context ? sel : TimelineSel.None;
        if (_sourceMedia != null) _sourceMedia = p.FindMedia(_sourceMedia.Id);
        _sourceSegment = null;
        _mediaStatus.Clear();
        _openTimelineScript = null;
        RebuildBreadcrumb();
        ProjectChanged();
        if (_mode == PreviewMode.Source && _sourceMedia != null)
            ShowSource(_sourceMedia, _sourceSegment, keepFrame: Preview.CurrentFrame);
        else if (_mode == PreviewMode.Timeline)
            ShowTimeline(frame);
        MeasureUnmeasured(preserveRanges: true);
    }

    private void OnUndo(object sender, ExecutedRoutedEventArgs e) => Undo();
    private void OnRedo(object sender, ExecutedRoutedEventArgs e) => Redo();
    private void CanUndo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _history.CanUndo;
    private void CanRedo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _history.CanRedo;

    private bool ConfirmDiscard()
    {
        if (!_dirty) return true;
        var r = MessageBox.Show(this, "Save changes to the current project?", "AvsSplice",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return SaveProject(saveAs: false);
        return true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // The export window is only owned, not modal: close it first (it asks before cancelling a
        // running export) and keep the app open if the user decides to let the export finish.
        if (_exportDialog is { } export)
        {
            export.Close();
            if (_exportDialog != null)
            {
                e.Cancel = true;
                return;
            }
        }
        if (ConfirmDiscard())
        {
            DiscardAutosave();
            return;
        }
        // Staying open after Cancel: keep the recovery copy current in case of a crash.
        AutosaveNow();
        e.Cancel = true;
    }

    private void OnNew(object sender, ExecutedRoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dlg = new Dialogs.ProjectSettingsDialog(Tools.DefaultProjectSettings(), isNew: true, simpleMode: SimpleMode) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (!SimpleMode) RememberSourceLoader(dlg.Result.SourceLoader);
        SetProject(new Project { Settings = dlg.Result }, null);
        SetMatchFirstClip(dlg.MatchFirstClipChecked);
        SetStatus(_matchFirstClip ? "New project – its format will match the first video you add." : "New project.");
    }

    /// <summary>
    /// Where a file dialog starts when nothing more specific applies: the project folder, else the
    /// first media item's folder, else the user's Videos folder — the same fallback Export uses.
    /// Null when even Videos cannot be resolved, leaving it to the shell's own default.
    /// </summary>
    private string? DefaultBrowseFolder
    {
        get
        {
            string? dir = _projectPath != null ? Path.GetDirectoryName(_projectPath)
                : _project.Media.FirstOrDefault() is { } m ? FolderOf(m.Path) : null;
            if (!string.IsNullOrEmpty(dir)) return dir;
            return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) is { Length: > 0 } videos ? videos : null;
        }
    }

    private void OnOpen(object sender, ExecutedRoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "AvsSplice projects (*.avsproj)|*.avsproj",
            InitialDirectory = DefaultBrowseFolder,
        };
        if (dlg.ShowDialog(this) != true) return;
        if (IsProjectPath(dlg.FileName)) OpenProject(dlg.FileName);
        else SetStatus("Open expects an .avsproj file. Use File → Import media (Ctrl+I) for clips.");
    }

    private async void OnImportAvsProject(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import AviSynth script as project",
            Filter = "AviSynth scripts (*.avs)|*.avs|All files (*.*)|*.*",
            InitialDirectory = DefaultBrowseFolder,
        };
        if (dlg.ShowDialog(this) != true) return;
        await ImportAvsProjectAsync(dlg.FileName);
    }

    internal async Task ImportAvsProjectAsync(string path)
    {
        if (!ConfirmDiscard()) return;
        string name = Path.GetFileName(path);
        SetStatus($"Importing {name}…");
        try
        {
            var options = new AvsImportOptions
            {
                DefaultLoader = Tools.DefaultProjectSettings().SourceLoader,
                Ffms2Available = Tools.Ffms2 != null,
                LsmashAvailable = Tools.Lsmash != null,
                Prober = Tools.Ffprobe is { Length: > 0 } ffprobe ? new MediaProber(ffprobe) : null,
            };
            var result = await Task.Run(() => AvsImporter.ImportFile(path, options));

            SetProject(result.Project, null);
            _dirty = true;
            TouchProject();
            UpdateTitle();
            int missing = FlagMissingMedia();

            SetStatus(result.WarningCount > 0 || missing > 0
                ? $"Imported {name} ({result.Summary}) – {result.WarningCount} warning(s)" +
                  (missing > 0 ? $", {missing} missing media file(s)." : ".")
                : $"Imported {name} ({result.Summary}).");

            if (result.Diagnostics.Count > 0 || missing > 0)
            {
                var report = new Dialogs.AvsImportReportDialog(path, result, missing) { Owner = this };
                report.ShowDialog();
            }
        }
        catch (Exception ex)
        {
            App.Log($"Import AVS {path}: {ex}");
            SetStatus($"Could not import {name}.");
            MessageBox.Show(this, $"Could not import {name}:\n\n{ex.Message}", "Import AviSynth script",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static bool IsProjectPath(string path) =>
        Path.GetExtension(path).Equals(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private bool IsOwnGeneratedScript(string path) =>
        _projectPath != null && SamePath(path, Path.ChangeExtension(_projectPath, ".avs"));

    private bool CanWriteGeneratedScript(string path)
    {
        if (!_project.Media.Any(m => m.IsScript && SamePath(m.Path, path))) return true;
        MessageBox.Show(this, $"{Path.GetFileName(path)} is an imported source. Choose a different name to avoid overwriting it.",
            "Save", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>
    /// Marks bin rows whose files are not on disk (after opening or recovering a project).
    /// Returns how many there were.
    /// </summary>
    private int FlagMissingMedia()
    {
        var missing = _project.Media.Where(m => !File.Exists(m.Path)).ToList();
        foreach (var m in missing) _mediaStatus[m.Id] = ("File not found", true);
        if (missing.Count > 0) RefreshBin();
        return missing.Count;
    }

    private void OpenProject(string path)
    {
        if (!ConfirmDiscard()) return;
        try
        {
            var p = ProjectFile.Load(path);
            SetProject(p, Path.GetFullPath(path));
            _settings.AddRecent(_projectPath!);
            _settings.Save();
            RebuildRecentMenu();
            int missing = FlagMissingMedia();
            SetStatus(missing > 0
                ? $"Opened {Path.GetFileName(path)} – {missing} media file(s) missing (right-click a red bin row → Locate file…)."
                : $"Opened {Path.GetFileName(path)}.");
        }
        catch (Exception ex)
        {
            App.Log($"Open project {path}: {ex}");
            if (Timeline.Project == null) SetProject(new Project { Settings = Tools.DefaultProjectSettings() }, null);
            MessageBox.Show(this, $"Could not open the project:\n\n{ex.Message}", "AvsSplice", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnSave(object sender, ExecutedRoutedEventArgs e) => SaveProject(saveAs: false);
    private void OnSaveAs(object sender, ExecutedRoutedEventArgs e) => SaveProject(saveAs: true);

    /// <summary>Saves the .avsproj and writes the generated .avs next to it.</summary>
    private bool SaveProject(bool saveAs)
    {
        string? path = _projectPath;
        if (saveAs || path == null)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "AvsSplice project (*.avsproj)|*.avsproj",
                FileName = path != null ? Path.GetFileName(path) : "project.avsproj",
                InitialDirectory = path != null ? Path.GetDirectoryName(path) : DefaultBrowseFolder,
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            string avs = Path.ChangeExtension(Path.GetFullPath(path), ".avs");
            if (!CanWriteGeneratedScript(avs)) return false;
            ProjectFile.Save(_project, path);
            _projectPath = Path.GetFullPath(path);
            var g = ScriptGenerator.Generate(_project, GeneratorOptions());
            File.WriteAllText(avs, g.Text);
            _dirty = false;
            TouchProject();
            DiscardAutosave();
            _settings.AddRecent(_projectPath);
            _settings.Save();
            RebuildRecentMenu();
            UpdateTitle();
            // Inside a group the Script tab and the timeline length label describe the group, so
            // showing the whole-project script here would contradict the timeline on screen.
            if (CurrentGroup == null) ShowGeneratedScript(g);
            SetStatus($"Saved {Path.GetFileName(_projectPath)} and {Path.GetFileName(avs)}"
                      + (CurrentGroup == null ? "." : " (the .avs is the whole project; the Script tab keeps showing the open group)."));
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save:\n\n{ex.Message}", "AvsSplice", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void OnProjectSettings(object sender, RoutedEventArgs e)
    {
        // Move logical and keyboard focus to the timeline so inspector fields are free to
        // refresh after settings change. Pending field edits commit at the old project rate.
        FocusManager.SetFocusedElement(this, Timeline);
        Keyboard.Focus(Timeline);
        var dlg = new Dialogs.ProjectSettingsDialog(_project.Settings, isNew: false, simpleMode: SimpleMode) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        // Also establish the target after modal activation, before any frame values change.
        FocusManager.SetFocusedElement(this, Timeline);
        Keyboard.Focus(Timeline);
        if (!SimpleMode) RememberSourceLoader(dlg.Result.SourceLoader);
        bool fpsChanged = dlg.Result.Fps != _project.Settings.Fps;
        bool sizeChanged = dlg.Result.Width != _project.Settings.Width || dlg.Result.Height != _project.Settings.Height;
        bool loaderChanged = dlg.Result.SourceLoader != _project.Settings.SourceLoader;
        Checkpoint("Change project settings");
        Edits.ApplySettings(_project, dlg.Result);
        if (sizeChanged)
            SetStatus($"Project is now {_project.Settings.Width}×{_project.Settings.Height}: overlays and text were scaled with the frame (custom code is unchanged).");
        SetMatchFirstClip(false);
        ProjectChanged();
        if (_mode == PreviewMode.Source && _sourceMedia != null)
            ShowSource(_sourceMedia, _sourceSegment, keepFrame: Preview.CurrentFrame);
        if (fpsChanged || loaderChanged) MeasureUnmeasured(preserveRanges: loaderChanged);
    }

    /// <summary>
    /// Remember the loader shown/accepted in Advanced project settings as the default for new
    /// projects (Simple mode hides it and never overwrites the saved choice).
    /// </summary>
    private void RememberSourceLoader(SourceLoader loader)
    {
        if (_settings.SourceLoader == loader) return;
        _settings.SourceLoader = loader;
        _settings.Save();
    }

    // ---- Importing media ----------------------------------------------------------------------

    /// <summary>The file types Import media offers; the bin's Locate / Replace file dialog uses it too.</summary>
    internal const string MediaFileFilter =
        "Video, audio, images and AviSynth scripts|*.avs;*.mp4;*.mkv;*.avi;*.mov;*.webm;*.m4v;*.ts;*.mts;*.m2ts;*.wmv;*.flv;*.mpg;*.mpeg;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.wav;*.mp3;*.m4a;*.aac;*.flac;*.ogg;*.opus;*.wma;*.ac3|All files (*.*)|*.*";

    private void OnImport(object sender, ExecutedRoutedEventArgs e) => ChooseMediaToImport();

    private void ChooseMediaToImport()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = MediaFileFilter,
            InitialDirectory = DefaultBrowseFolder,
        };
        if (dlg.ShowDialog(this) == true) ImportMedia(dlg.FileNames);
    }

    private async void ImportMedia(IEnumerable<string> paths) => await ImportMediaCoreAsync(paths);

    /// <summary>
    /// Imports files into the bin and returns the media items (an item already in the project is
    /// returned too, so callers that place clips can reuse it).
    /// </summary>
    private async Task<List<MediaItem>> ImportMediaCoreAsync(IEnumerable<string> paths)
    {
        var project = _project;
        var imported = new List<MediaItem>();
        MediaProber? prober = null;
        bool warnedMissingProbe = false;
        foreach (var raw in paths)
        {
            string path = Path.GetFullPath(raw);
            if (Path.GetExtension(path).Equals(".avsi", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus($"{Path.GetFileName(path)} is a script library. Import an .avs file that returns a video clip instead.");
                continue;
            }
            if (_project.Media.FirstOrDefault(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                SetStatus($"{Path.GetFileName(path)} is already in the project.");
                imported.Add(existing);
                continue;
            }
            bool script = MediaItem.IsScriptPath(path);
            if (script && IsOwnGeneratedScript(path))
            {
                SetStatus("Can't import this project's own generated script.");
                continue;
            }
            if (!script && prober == null)
            {
                if (Tools.Ffprobe is { } ffprobe) prober = new MediaProber(ffprobe);
                else
                {
                    if (!warnedMissingProbe)
                        MessageBox.Show(this, "ffprobe.exe was not found. Set its location in File → Options.", "Import", MessageBoxButton.OK, MessageBoxImage.Warning);
                    warnedMissingProbe = true;
                    continue;
                }
            }

            SetStatus($"Reading {Path.GetFileName(path)}…");
            MediaInfo info;
            int? nativeFrames = null;
            try
            {
                if (script)
                {
                    var avs = await _measurer.MeasureAsync(path);
                    if (!ReferenceEquals(project, _project)) return imported;
                    if (!avs.HasVideo || avs.FrameCount <= 0 || avs.Fps <= 0)
                    {
                        SetStatus($"{Path.GetFileName(path)} must return a clip with video frames.");
                        continue;
                    }
                    info = MediaInfoFromScript(avs);
                    nativeFrames = avs.FrameCount;
                }
                else info = await prober!.ProbeAsync(path);
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(project, _project)) return imported;
                SetStatus($"Could not import {Path.GetFileName(path)}: {FirstLine(ex.Message)}");
                continue;
            }
            if (!ReferenceEquals(project, _project)) return imported;
            // Another import may have finished first: reuse what it added.
            if (_project.Media.FirstOrDefault(m => SamePath(m.Path, path)) is { } raced)
            {
                imported.Add(raced);
                continue;
            }
            if (script && IsOwnGeneratedScript(path))
            {
                SetStatus("Can't import this project's own generated script.");
                continue;
            }
            var kind = script ? MediaKind.Video : MediaProber.GuessKind(path, info);
            if (kind != MediaKind.Audio && !info.HasVideo || kind == MediaKind.Audio && !info.HasAudio)
            {
                SetStatus($"{Path.GetFileName(path)} has no usable video or audio stream.");
                continue;
            }

            Checkpoint("Import media");
            var item = new MediaItem { Id = _project.NewId("m"), Path = path, Kind = kind, Info = info };
            item.CaptureFileStamp(path);
            _project.Media.Add(item);
            if (_matchFirstClip && kind == MediaKind.Video)
            {
                SetMatchFirstClip(false);
                Edits.ApplySettings(_project, Edits.MatchMedia(_project.Settings, info));
                SetStatus($"Project format set from {item.FileName}: {_project.Settings.Width}×{_project.Settings.Height} @ {Dialogs.ProjectSettingsDialog.FormatFps(_project.Settings.Fps)} fps"
                          + (info.IsVariableFrameRate ? " (variable frame rate source – kept the project frame rate)" : ""));
            }
            else SetStatus($"Imported {item.FileName}.");
            if (nativeFrames != null && info.Fps == _project.Settings.Fps)
            {
                item.FrameCount = nativeFrames;
                item.FrameCountFps = info.Fps;
            }
            imported.Add(item);
            ProjectChanged();
            SelectMedia(item.Id);
            if (!item.IsMeasured(_project.Settings.Fps)) _ = MeasureAsync(item);
        }
        return imported;
    }

    private void MeasureUnmeasured(bool preserveRanges = false)
    {
        foreach (var m in _project.Media.ToList())
            if (!m.IsMeasured(_project.Settings.Fps) && File.Exists(m.Path)) _ = MeasureAsync(m, preserveRanges);
    }

    /// <summary>Builds the persisted summary for an AviSynth script source from its measured clip.</summary>
    private static MediaInfo MediaInfoFromScript(ScriptInfo avs) => new()
    {
        Container = "AviSynth", HasVideo = true, Width = avs.Width, Height = avs.Height,
        Fps = new Rational(avs.FpsNumerator, avs.FpsDenominator), DurationSeconds = avs.FrameCount / avs.Fps,
        HasAudio = avs.HasAudio, AudioRate = avs.AudioRate, AudioChannels = avs.AudioChannels,
    };

    /// <summary>Keep timeline ranges inside a media item's real length (after measuring or reloading).</summary>
    private void ClampSegmentsToMedia(MediaItem item, int frameCount)
    {
        foreach (var tl in _project.AllTimelines().ToList())
            foreach (var seg in tl.Main.Where(s => s.MediaId == item.Id))
                if (seg.Out >= frameCount) seg.Out = Math.Max(seg.In, frameCount - 1);
    }

    private readonly Dictionary<MediaItem, Guid> _measurementRequests = [];

    /// <summary>Gets the exact frame count by opening the normalized source (also indexes ordinary files).</summary>
    private async Task MeasureAsync(MediaItem item, bool preserveRanges = false)
    {
        try { await MeasureItemAsync(item, preserveRanges, CancellationToken.None); }
        catch (OperationCanceledException) { /* superseded or cancelled */ }
    }

    /// <summary>
    /// Shared measurement body for UI and automation imports/relinks/refreshes. Returns the outcome
    /// and never turns a failure into an exception; cancellation is rethrown after clearing status.
    /// </summary>
    private async Task<MediaMeasureOutcome> MeasureItemAsync(MediaItem item, bool preserveRanges, CancellationToken ct)
    {
        // Images have no length; audio-only files have no picture to open (ffprobe's duration is used).
        if (item.Kind is MediaKind.Image or MediaKind.Audio)
            return new MediaMeasureOutcome(item.IsMeasured(_project.Settings.Fps), null);
        var fps = _project.Settings.Fps;
        var loader = _project.Settings.SourceLoader;
        var request = Guid.NewGuid();
        _measurementRequests[item] = request;
        bool IsCurrent() => _project.Settings.Fps == fps && _project.Settings.SourceLoader == loader &&
            ReferenceEquals(_project.FindMedia(item.Id), item) && _measurementRequests.GetValueOrDefault(item) == request;
        string path = Path.Combine(_tempDir, $"measure_{item.Id}_{request:N}.avs");
        _mediaStatus[item.Id] = (item.IsScript ? "Measuring…" : "Indexing…", false);
        RefreshBin();
        try
        {
            ct.ThrowIfCancellationRequested();
            var g = ScriptGenerator.GenerateMediaPreview(_project, item, options: GeneratorOptions());
            await File.WriteAllTextAsync(path, g.Text, ct);
            ct.ThrowIfCancellationRequested();
            var info = await _measurer.MeasureAsync(path, ct);
            ct.ThrowIfCancellationRequested();
            if (!IsCurrent())
                return new MediaMeasureOutcome(item.IsMeasured(_project.Settings.Fps), null);
            _mediaStatus.Remove(item.Id);
            item.FrameCount = info.FrameCount;
            item.FrameCountFps = fps;

            // Segments added from the duration estimate may run past the real end.
            if (!preserveRanges) ClampSegmentsToMedia(item, info.FrameCount);
            RefreshAll();
            ScheduleRegenerate();
            return new MediaMeasureOutcome(true, null);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent())
            {
                _mediaStatus.Remove(item.Id);
                RefreshBin();
            }
            throw;
        }
        catch (Exception ex)
        {
            if (!IsCurrent())
                return new MediaMeasureOutcome(item.IsMeasured(_project.Settings.Fps), null);
            string error = FirstLine(ex.Message);
            _mediaStatus[item.Id] = ("Can't load: " + error, true);
            RefreshBin();
            return new MediaMeasureOutcome(false, error);
        }
        finally
        {
            if (_measurementRequests.GetValueOrDefault(item) == request) _measurementRequests.Remove(item);
            try { File.Delete(path); } catch { /* temp directory is cleaned on exit */ }
        }
    }

    private static string FirstLine(string s) => s.Split('\n', 2)[0].Trim();

    // ---- Reloading media whose files changed on disk ---------------------------------------

    /// <summary>
    /// Cheap stat-based check: any media file whose size or write time differs from the stamp
    /// taken when it was probed is read again (and re-measured when its timing changed). Called
    /// after opening a project and when the window regains focus, so externally replaced files
    /// eventually show their new details without reopening the project. The stats themselves run
    /// off the UI thread: a slow or dead network share must not freeze the window just because a
    /// dialog closed or the window was activated.
    /// </summary>
    private void QueueMediaFileCheck()
    {
        if (_mediaFileCheckRunning) return;
        if (DateTime.UtcNow - _lastMediaFileCheckUtc < TimeSpan.FromSeconds(2)) return;
        _lastMediaFileCheckUtc = DateTime.UtcNow;
        _ = CheckMediaFilesAsync();
    }

    /// <summary>What the background stat pass found for one row (paths are snapshotted too).</summary>
    private enum MediaFileState { Missing, Unchanged, Changed }

    private async Task CheckMediaFilesAsync()
    {
        if (_mediaFileCheckRunning) return;
        _mediaFileCheckRunning = true;
        var project = _project;
        try
        {
            // Snapshot on the UI thread; the stat pass itself touches no editor state but the
            // model rows, so an unavailable path cannot block the window or race an import.
            var snapshot = project.Media.Select(m => (Media: m, Path: m.Path)).ToList();
            var stats = await Task.Run(() => snapshot
                .Select(x => (x.Media, x.Path, State: !File.Exists(x.Path) ? MediaFileState.Missing
                    : x.Media.HasFileStamp && x.Media.FileStampMatches(x.Path) ? MediaFileState.Unchanged
                    : MediaFileState.Changed))
                .ToList());

            MediaProber? prober = null;
            var changed = new List<MediaItem>();
            foreach (var (m, path, state) in stats)
            {
                if (!ReferenceEquals(project, _project)) return;
                // Relink/replace or an edit during the stat pass wins over its verdict.
                if (!ReferenceEquals(_project.FindMedia(m.Id), m) || m.Path != path) continue;
                if (state == MediaFileState.Missing)
                {
                    if (_mediaStatus.GetValueOrDefault(m.Id).Text != "File not found")
                    {
                        _mediaStatus[m.Id] = ("File not found", true);
                        RefreshBin();
                    }
                    continue;
                }
                if (state == MediaFileState.Unchanged)
                {
                    // A file that was missing on open may have come back unchanged.
                    if (_mediaStatus.Remove(m.Id)) RefreshBin();
                    continue;
                }
                if (!m.IsScript && prober == null)
                {
                    if (Tools.Ffprobe is not { } ffprobe)
                    {
                        _mediaStatus[m.Id] = ("ffprobe not found", true);
                        RefreshBin();
                        continue;
                    }
                    prober = new MediaProber(ffprobe);
                }
                if (await ReloadMediaFromDiskAsync(m, prober)) changed.Add(m);
                if (!ReferenceEquals(project, _project)) return;
            }

            if (changed.Count == 0) return;
            _dirty = true;
            TouchProject();
            _openTimelineScript = null; // the file itself changed, so re-evaluate the same script text
            RefreshAll();
            ScheduleRegenerate();
            if (_sourceMedia is { } source && changed.Contains(source) && _mode == PreviewMode.Source)
                ShowSource(source, _sourceSegment, keepFrame: Preview.CurrentFrame);
            SetStatus(changed.Count == 1
                ? $"{changed[0].FileName}: media info updated from the file on disk."
                : $"{changed.Count} media files updated from disk.");
        }
        catch (Exception ex)
        {
            App.Log($"Check media files: {ex}");
        }
        finally
        {
            _mediaFileCheckRunning = false;
        }
    }

    /// <summary>
    /// Reads one media file again and updates its info and file stamp. Returns true when the
    /// details changed. Frame counts survive a resolution-only change; when the file's timing
    /// changed the exact count is measured again (that also clamps ranges past the new end).
    /// </summary>
    private async Task<bool> ReloadMediaFromDiskAsync(MediaItem m, MediaProber? prober)
    {
        if (!_reloadingMedia.Add(m.Id)) return false;
        var project = _project;
        string sourcePath = m.Path; // a relink while this runs must win over the old file's details
        _mediaStatus[m.Id] = ("Reading…", false);
        RefreshBin();
        try
        {
            MediaInfo info;
            int? scriptFrames = null;
            if (m.IsScript)
            {
                var avs = await _measurer.MeasureAsync(m.Path);
                if (!Live()) return false;
                if (!avs.HasVideo || avs.FrameCount <= 0 || avs.Fps <= 0)
                {
                    _mediaStatus[m.Id] = ("Script returns no video frames", true);
                    RefreshBin();
                    return false;
                }
                info = MediaInfoFromScript(avs);
                scriptFrames = avs.FrameCount;
            }
            else
            {
                if (prober == null) return false;
                info = await prober.ProbeAsync(m.Path);
                if (!Live()) return false;
            }

            var before = m.Info;
            m.Info = info;
            m.CaptureFileStamp(m.Path);
            bool changed = !info.SameAs(before);
            if (changed)
            {
                bool timingChanged = before == null || before.Fps != info.Fps ||
                                     Math.Abs(before.DurationSeconds - info.DurationSeconds) > 0.001;
                if (scriptFrames is int frames && info.Fps == _project.Settings.Fps)
                {
                    m.FrameCount = frames;
                    m.FrameCountFps = info.Fps;
                    ClampSegmentsToMedia(m, frames);
                }
                else if (m.Kind == MediaKind.Video &&
                         (timingChanged || m.FrameCount == null || m.FrameCountFps != _project.Settings.Fps))
                {
                    m.FrameCount = null;
                    m.FrameCountFps = null;
                    _ = MeasureAsync(m);
                }
            }
            _mediaStatus.Remove(m.Id);
            RefreshBin();
            return changed;

            bool Live() => ReferenceEquals(project, _project) && ReferenceEquals(_project.FindMedia(m.Id), m) && m.Path == sourcePath;
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(project, _project) || m.Path != sourcePath) return false;
            _mediaStatus[m.Id] = ("Can't read file: " + FirstLine(ex.Message), true);
            RefreshBin();
            return false;
        }
        finally
        {
            _reloadingMedia.Remove(m.Id);
        }
    }

    /// <summary>Media bin command: read the selected file's current details, even if the stamp matches.</summary>
    private async void OnReloadMediaInfo(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } m) return;
        if (!File.Exists(m.Path))
        {
            _mediaStatus[m.Id] = ("File not found", true);
            RefreshBin();
            SetStatus($"{m.FileName}: file not found.");
            return;
        }
        MediaProber? prober = null;
        if (!m.IsScript)
        {
            if (Tools.Ffprobe is not { } ffprobe)
            {
                SetStatus("ffprobe.exe was not found. Set its location in File → Options.");
                return;
            }
            prober = new MediaProber(ffprobe);
        }
        var project = _project;
        bool changed = await ReloadMediaFromDiskAsync(m, prober);
        if (!ReferenceEquals(project, _project)) return;
        if (changed)
        {
            _dirty = true;
            TouchProject();
            _openTimelineScript = null; // the file itself changed, so re-evaluate the same script text
            RefreshAll();
            ScheduleRegenerate();
            if (_sourceMedia == m && _mode == PreviewMode.Source)
                ShowSource(m, _sourceSegment, keepFrame: Preview.CurrentFrame);
            SetStatus($"{m.FileName}: media info updated.");
        }
        else if (_mediaStatus.TryGetValue(m.Id, out var status) && status.Error)
            SetStatus($"{m.FileName}: {status.Text}.");
        else SetStatus($"{m.FileName}: file is unchanged.");
    }

    // ---- Media bin ---------------------------------------------------------------------------------

    /// <summary>Segments, audio clips and audio replacements using a media item.</summary>
    private int Uses(MediaItem m)
    {
        int uses = _project.Media.Count(o => o.AudioReplacementId == m.Id);
        foreach (var tl in _project.AllTimelines())
            uses += tl.Main.Count(s => s.MediaId == m.Id) + tl.Audio.Count(a => a.MediaId == m.Id)
                    + tl.Overlays.Count(o => o.MediaId == m.Id || o.MaskMediaId == m.Id);
        return uses;
    }

    private void SelectMedia(string id) => MediaBin.SelectMedia(id);

    private MediaItem? SelectedMedia => MediaBin.SelectedMediaId is { } id ? _project.FindMedia(id) : null;

    /// <summary>
    /// The media bin highlight and the timeline selection are separate things, and the inspector's
    /// Media info follows the bin — so it could describe a file that is not the clip on screen.
    /// Picking a timeline item therefore drops the highlight, except when that item uses exactly
    /// the highlighted media (adding several clips of one file from the bin keeps working).
    /// The Source tab keeps its media: <see cref="UpdateSourceTab"/> falls back to it.
    /// </summary>
    private void DropMediaHighlightForTimelinePick()
    {
        if (Timeline.Selection.Kind == TimelineItemKind.None) return;
        if (SelectedMedia is not { } highlighted) return;
        if (TimelineSelectionMediaId() == highlighted.Id) return;
        MediaBin.ClearSelection(notify: false); // keep the open Source tab unchanged
    }

    /// <summary>Media id behind the selected timeline item (null for groups, blank clips and text).</summary>
    private string? TimelineSelectionMediaId()
    {
        var (kind, idx) = Timeline.Selection;
        var tl = CurrentTimeline;
        return kind switch
        {
            TimelineItemKind.Segment when (uint)idx < tl.Main.Count => tl.Main[idx].MediaId,
            TimelineItemKind.Overlay when (uint)idx < tl.Overlays.Count => tl.Overlays[idx].MediaId,
            TimelineItemKind.Audio when (uint)idx < tl.Audio.Count => tl.Audio[idx].MediaId,
            _ => null,
        };
    }

    private void ActivateSelectedMedia()
    {
        if (SelectedMedia is not { } m) return;
        // A row whose file is gone has nothing to show, so double-click offers to locate it.
        if (File.Exists(m.Path)) ShowSource(m, null);
        else _ = LocateMediaAsync(promptSiblings: true);
    }

    private void SetAudioReplacement(MediaItem m, string? id)
    {
        if (m.AudioReplacementId == id) return;
        Checkpoint("Replace audio");
        m.AudioReplacementId = id;
        ProjectChanged();
        SetStatus(id == null ? $"{m.FileName} uses its own audio." : $"{m.FileName} now uses the audio of {_project.FindMedia(id)?.FileName}.");
    }

    private void OnAddSelectedMedia(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } m) { SetStatus("Select media in the bin first."); return; }
        if (m.Kind == MediaKind.Audio) AddAudioClip(m, Timeline.Playhead, lane: null);
        else AddToTimeline(m, 0, null);
    }

    private void OnAddSelectedMediaAudio(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is { } m) AddAudioClip(m, Timeline.Playhead, lane: null);
    }

    private void OnMediaDroppedOnTimeline(string mediaId, int index)
    {
        if (_project.FindMedia(mediaId) is { } m) AddToTimeline(m, 0, null, index);
    }

    /// <summary>
    /// Files dragged from Explorer onto the video track: import them (they land in the bin too) and
    /// insert them where they were dropped, in the order dropped. Files dropped anywhere else on
    /// the timeline still just import into the bin.
    /// </summary>
    private async void OnFilesDroppedOnTimeline(string[] files, int index)
    {
        var project = _project;
        var target = CurrentTimeline;
        var items = await ImportMediaCoreAsync(files);
        if (!ReferenceEquals(project, _project)) return;
        if (!ReferenceEquals(target, CurrentTimeline))
        {
            SetStatus("Imported; added to the media bin (not the timeline because you switched views).");
            return;
        }
        foreach (var m in items)
        {
            if (m.Kind == MediaKind.Audio)
            {
                SetStatus($"{m.FileName} is audio-only: it was added to the media bin, not the video track.");
                continue;
            }
            int before = CurrentTimeline.Main.Count;
            AddToTimeline(m, 0, null, index);
            if (CurrentTimeline.Main.Count > before) index++; // only advance when it was really added
        }
    }

    private void OnAudioDroppedOnTimeline(string mediaId, int lane, int frame)
    {
        if (_project.FindMedia(mediaId) is { } m) AddAudioClip(m, frame, lane);
    }

    private void OnOverlayDroppedOnTimeline(string mediaId, int lane, int frame)
    {
        if (_project.FindMedia(mediaId) is { } m) AddOverlay(m, frame, lane);
    }

    /// <summary>Puts a media item over the picture (above the video, below the text), centred in the frame.</summary>
    private void AddOverlay(MediaItem m, int frame, int? lane = null)
    {
        if (SimpleMode) return;
        if (!EnsureFormatDecided("Adding an overlay")) return;
        if (m.Kind == MediaKind.Audio) { SetStatus($"{m.FileName} is audio-only: it cannot be an overlay."); return; }
        Checkpoint("Add overlay");
        var o = Edits.AddOverlay(_project, m, frame, lane: lane, timeline: CurrentTimeline);
        CentreOverlay(o);
        Timeline.Selection = new TimelineSel(TimelineItemKind.Overlay, CurrentTimeline.Overlays.IndexOf(o));
        ProjectChanged();
        SetStatus($"Added {m.FileName} as an overlay on overlay lane {o.Lane + 1} at {Timecode.Format(_project.Settings.Fps.SecondsFor(o.Start))}.");
    }

    /// <summary>Default placement: centred in the frame.</summary>
    private void CentreOverlay(OverlayItem o)
    {
        var s = _project.Settings;
        int? w = o.Width, h = o.Height;
        if (o.Kind == OverlayKind.Media)
        {
            var info = _project.FindMedia(o.MediaId)?.Info;
            w ??= info?.Width > 0 ? info.Width : null;
            h ??= info?.Height > 0 ? info.Height : null;
        }
        if (w is > 0 && h is > 0)
        {
            o.X = (s.Width - w.Value) / 2;
            o.Y = (s.Height - h.Value) / 2;
        }
    }

    /// <summary>Adds a semi-transparent colour plate at the playhead (a backing bar for text, a dimmed region, …).</summary>
    private void AddBox()
    {
        if (SimpleMode) return;
        if (!EnsureFormatDecided("Adding a box")) return;
        var s = _project.Settings;
        int width = Math.Max(16, s.Width / 2), height = Math.Max(16, s.Height / 6);
        int start = Timeline.Playhead;
        Checkpoint("Add box");
        var o = Edits.AddBox(_project, start, width: width, height: height, timeline: CurrentTimeline);
        o.X = (s.Width - width) / 2;
        o.Y = (int)(s.Height * 0.72);
        o.Opacity = 0.7;
        Timeline.Selection = new TimelineSel(TimelineItemKind.Overlay, CurrentTimeline.Overlays.IndexOf(o));
        ProjectChanged();
        SetStatus($"Added a {width}×{height} box on overlay lane {o.Lane + 1} at {Timecode.Format(s.Fps.SecondsFor(start))}.");
    }

    private void OnAddOverlay(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } m) { SetStatus("Select media in the bin first (or drop it on an overlay lane)."); return; }
        AddOverlay(m, Timeline.Playhead);
    }

    private void OnAddBox(object sender, RoutedEventArgs e) => AddBox();

    /// <summary>Adds a blur box (blurs the picture beneath it, not the text) at the playhead, centred.</summary>
    private void AddBlur()
    {
        if (SimpleMode) return;
        if (!EnsureFormatDecided("Adding a blur box")) return;
        var s = _project.Settings;
        int start = Timeline.Playhead;
        Checkpoint("Add blur box");
        var o = Edits.AddBlur(_project, start, timeline: CurrentTimeline);
        Timeline.Selection = new TimelineSel(TimelineItemKind.Overlay, CurrentTimeline.Overlays.IndexOf(o));
        ProjectChanged();
        SetStatus($"Added a {o.Width}×{o.Height} blur box on overlay lane {o.Lane + 1} at {Timecode.Format(s.Fps.SecondsFor(start))}.");
    }

    private void OnAddBlur(object sender, RoutedEventArgs e) => AddBlur();

    /// <summary>The "Add ▾" button opens its menu below itself.</summary>
    private void OnAddButtonClick(object sender, RoutedEventArgs e)
    {
        AddMenu.PlacementTarget = AddButton;
        AddMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        AddMenu.IsOpen = true;
    }

    private void OnAddMenuOpened(object sender, RoutedEventArgs e)
    {
        var m = SelectedMedia;
        AddMenuOverlay.IsEnabled = m is { Kind: MediaKind.Video or MediaKind.Image };
        AddMenuAudio.IsEnabled = m is { CanProvideAudio: true };
        AddMenuOverlay.ToolTip = AddMenuOverlay.IsEnabled ? null : "Select a video or image in the media bin first";
        AddMenuAudio.ToolTip = AddMenuAudio.IsEnabled ? null : "Select media with audio in the media bin first";
        ToolTipService.SetShowOnDisabled(AddMenuOverlay, true);
        ToolTipService.SetShowOnDisabled(AddMenuAudio, true);
    }

    private void OnAddSelectedMediaOverlay(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is { } m) AddOverlay(m, Timeline.Playhead);
    }

    /// <summary>Puts a media item's audio on an audio lane (the first free one when <paramref name="lane"/> is null).</summary>
    private void AddAudioClip(MediaItem m, int frame, int? lane)
    {
        if (!EnsureFormatDecided("Adding an audio clip")) return;
        if (!m.CanProvideAudio) { SetStatus($"{m.FileName} has no audio."); return; }
        Checkpoint("Add audio clip");
        var clip = Edits.AddAudio(_project, m, frame, lane: lane, timeline: CurrentTimeline);
        Timeline.Selection = new TimelineSel(TimelineItemKind.Audio, CurrentTimeline.Audio.IndexOf(clip));
        ProjectChanged();
        SetStatus($"Added the audio of {m.FileName} on audio lane {clip.Lane + 1} at {Timecode.Format(_project.Settings.Fps.SecondsFor(clip.Start))}.");
    }

    private void AddBlankClip()
    {
        if (!EnsureFormatDecided("Adding a blank clip")) return;
        int index = Timeline.SelectedIndex >= 0 ? Timeline.SelectedIndex + 1 : -1;
        Checkpoint("Add blank clip");
        var seg = Edits.AddBlankClip(_project, index: index, timeline: CurrentTimeline);
        Timeline.SelectedIndex = CurrentTimeline.Main.IndexOf(seg);
        int start = CurrentTimeline.LayoutMain().Starts[Timeline.SelectedIndex];
        _modeFrames[PreviewMode.Timeline] = start;
        ShowTimeline();
        ProjectChanged();
        SetStatus($"Added a blank clip ({seg.Length} frames). Change its length and colour in the inspector.");
    }

    private void OnAddBlankClip(object sender, RoutedEventArgs e) => AddBlankClip();

    /// <summary>Adds a range of media after the selected segment (or at <paramref name="index"/>, or the end).</summary>
    private void AddToTimeline(MediaItem m, int @in, int? @out, int index = -1)
    {
        if (!EnsureFormatDecided($"Adding {m.FileName} to the timeline")) return;
        if (_mediaStatus.TryGetValue(m.Id, out var st) && st.Error)
        {
            SetStatus($"{m.FileName}: {st.Text}");
            return;
        }
        if (index < 0 && Timeline.SelectedIndex >= 0) index = Timeline.SelectedIndex + 1;
        Checkpoint("Add to timeline");
        var seg = Edits.AddSegment(_project, m, @in, @out, index, CurrentTimeline);
        int idx = CurrentTimeline.Main.IndexOf(seg);
        Timeline.SelectedIndex = idx;
        ProjectChanged();
        var (starts, _) = CurrentTimeline.LayoutMain();
        SetStatus($"Added {m.FileName} [{seg.In}..{seg.Out}] at {Timecode.Format(_project.Settings.Fps.SecondsFor(starts[idx]))}.");
        if (_mode == PreviewMode.Timeline) _modeFrames[PreviewMode.Timeline] = starts[idx];
    }

    private void RemoveSelectedMedia()
    {
        if (SelectedMedia is not { } m) return;
        int uses = Uses(m);
        if (uses > 0 && MessageBox.Show(this, $"{m.FileName} is used {uses} time(s) on the timeline(s). Remove it and those uses?", "Remove media",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Checkpoint("Remove media");
        Edits.RemoveMedia(_project, m);
        if (_sourceMedia == m)
        {
            _sourceMedia = null;
            _sourceSegment = null;
        }
        ProjectChanged();
    }

    // ---- Source viewer ---------------------------------------------------------------------------------

    private static bool CanShowSource(MediaItem? media) => media != null && File.Exists(media.Path);

    private void UpdateSourceTab()
    {
        // Fall back to the open source: the bin highlight is dropped when a timeline item is
        // picked, and that must not close (or switch) a Source tab the user is working in.
        var media = SelectedMedia ?? _sourceMedia;
        if (!CanShowSource(media))
        {
            if (SourceTab.IsSelected) ShowTimeline();
            SourceTab.Visibility = Visibility.Collapsed;
            return;
        }

        SourceTab.Visibility = Visibility.Visible;
        if (SourceTab.IsSelected)
        {
            if (media != _sourceMedia) ShowSource(media!, null);
            else UpdateMarks();
        }
    }

    private void ShowSelectedSource()
    {
        if (SelectedMedia is { } media)
            ShowSource(media, media == _sourceMedia && _sourceSegment != null && CurrentTimeline.Main.Contains(_sourceSegment) ? _sourceSegment : null);
        else SetStatus("Select a file in the media bin to preview it on its own.");
    }

    private void EditSegmentInSource(int idx)
    {
        if (idx < 0 || idx >= CurrentTimeline.Main.Count) return;
        var seg = CurrentTimeline.Main[idx];
        if (seg.IsGroup) { OpenGroup(seg, idx); return; }
        if (_project.FindMedia(seg.MediaId) is { } m) ShowSource(m, seg, editSegment: true);
    }

    private async void ShowSource(MediaItem m, Segment? segment, int keepFrame = -1, bool editSegment = false)
    {
        TouchView();
        if (!CanShowSource(m))
        {
            SetStatus($"{m.FileName}: file not found.");
            UpdateSourceTab();
            return;
        }

        Preview.Stop();
        bool sameMedia = _sourceMedia == m;
        _sourceMedia = m;
        _sourceSegment = segment;
        SelectMedia(m.Id);
        SetMode(PreviewMode.Source);
        _openTimelineScript = null;
        if (editSegment && segment != null)
        {
            _markIn = segment.In;
            _markOut = segment.Out;
        }
        else if (!sameMedia)
        {
            _markIn = _markOut = null;
        }
        Preview.Badge = "Source: " + m.FileName + (segment != null ? "  (editing segment)" : "");

        var fps = _project.Settings.Fps;
        var loader = _project.Settings.SourceLoader;
        var g = ScriptGenerator.GenerateMediaPreview(_project, m, segment?.Fit, GeneratorOptions());
        string path = Path.Combine(_tempDir, "source.avs");
        File.WriteAllText(path, g.Text);
        int frame = keepFrame >= 0 ? keepFrame : editSegment && segment != null ? segment.In : sameMedia ? _modeFrames[PreviewMode.Source] : 0;
        int loadId = ++_previewLoadId;
        var open = Preview.OpenAsync(path, frame, $"Loading {m.FileName}… (first open may index the file)",
            clearPrevious: true, pictureNote: m.Kind == MediaKind.Audio ? "Audio-only preview" : null,
            workingDir: ProjectWorkingDirectory);
        UpdateMarks();
        string? err = await open;
        if (loadId != _previewLoadId || _sourceMedia != m ||
            _project.Settings.Fps != fps || _project.Settings.SourceLoader != loader) return;
        if (err != null) SetStatus($"{m.FileName}: {FirstLine(err.Replace("Script error:", "").Trim())}");
        else if (Preview.Info is { } info && m.Kind == MediaKind.Video && !m.IsMeasured(_project.Settings.Fps))
        {
            m.FrameCount = info.FrameCount;
            m.FrameCountFps = _project.Settings.Fps;
            RefreshBin();
        }
        UpdateMarks();
    }

    private void UpdateMarks()
    {
        bool audioOnly = _sourceMedia?.Kind == MediaKind.Audio;
        SourceRangeBar.Visibility = audioOnly ? Visibility.Collapsed : Visibility.Visible;
        Preview.SetMarks(audioOnly ? null : _markIn, audioOnly ? null : _markOut);
        int? len = _markIn != null || _markOut != null
            ? (_markOut ?? (Preview.Info?.FrameCount - 1 ?? 0)) - (_markIn ?? 0) + 1 : null;
        MarkText.Text = $"in {(_markIn?.ToString() ?? "start")}  out {(_markOut?.ToString() ?? "end")}" +
                        (len is int l && l > 0 ? $"  ({Timecode.Format(_project.Settings.Fps.SecondsFor(l))})" : "");
        MarkInButton.IsEnabled = MarkOutButton.IsEnabled = UpdateSegmentButton.IsEnabled = Preview.Info is { FrameCount: > 0 };
        SourceAddButton.IsEnabled = !_matchFirstClip && Preview.Info is { FrameCount: > 0 };
        UpdateSegmentButton.Visibility = _sourceSegment != null && CurrentTimeline.Main.Contains(_sourceSegment)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetMarkIn()
    {
        _markIn = Preview.CurrentFrame;
        if (_markOut < _markIn) _markOut = null;
        UpdateMarks();
    }

    private void SetMarkOut()
    {
        _markOut = Preview.CurrentFrame;
        if (_markIn > _markOut) _markIn = null;
        UpdateMarks();
    }

    private void OnMarkIn(object sender, RoutedEventArgs e) => SetMarkIn();
    private void OnMarkOut(object sender, RoutedEventArgs e) => SetMarkOut();

    private (int In, int Out)? SourceRange()
    {
        if (_sourceMedia?.Kind == MediaKind.Audio || Preview.Info is not { FrameCount: > 0 } || !SourceTab.IsSelected) return null;
        int last = Preview.Info.FrameCount - 1;
        int a = Math.Clamp(_markIn ?? 0, 0, last), b = Math.Clamp(_markOut ?? last, 0, last);
        return a <= b ? (a, b) : (b, a);
    }

    private void OnSourceAdd(object sender, RoutedEventArgs e)
    {
        if (_sourceMedia == null || SourceRange() is not { } r) return;
        AddToTimeline(_sourceMedia, r.In, r.Out);
        _sourceSegment = null;
        UpdateMarks();
    }

    private void OnSourceUpdate(object sender, RoutedEventArgs e)
    {
        if (_sourceSegment == null || _sourceSegment.IsGroup || SourceRange() is not { } r ||
            !CurrentTimeline.Main.Contains(_sourceSegment)) return;
        Checkpoint("Change segment range");
        _sourceSegment.In = r.In;
        _sourceSegment.Out = r.Out;
        Timeline.SelectedIndex = CurrentTimeline.Main.IndexOf(_sourceSegment);
        ProjectChanged();
        SetStatus($"Segment set to [{r.In}..{r.Out}].");
    }

    private void OnEditSegmentInSource(object sender, RoutedEventArgs e) => EditSegmentInSource(Timeline.SelectedIndex);

    // ---- Timeline edits ------------------------------------------------------------------------------------

    private void Split()
    {
        int frame = Timeline.Playhead;
        if (!Edits.CanSplitAt(_project, frame, CurrentTimeline))
        {
            int at = Edits.HitTest(_project, frame, CurrentTimeline);
            SetStatus(at >= 0 && CurrentTimeline.Main[at].IsGroup
                ? "A group clip can't be split. Open it and split a clip inside, or trim the group's In/Out."
                : at >= 0 && CurrentTimeline.Main[at].Loops > 1
                ? (SimpleMode ? "A looped segment can't be split. Switch to Advanced mode to change its Loop setting."
                    : "A looped segment can't be split: set its Loop back to 1 first.")
                : "Nothing to split here (the playhead is on a segment boundary or outside the timeline).");
            return;
        }
        Checkpoint("Split");
        var b = Edits.SplitAt(_project, frame, CurrentTimeline)!;
        Timeline.SelectedIndex = CurrentTimeline.Main.IndexOf(b);
        ProjectChanged();
        SetStatus($"Split at frame {frame}; the second clip is {b.Length} frames.");
    }

    private void OnSplit(object sender, RoutedEventArgs e) => Split();

    private void TrimAtPlayhead(bool before)
    {
        string label = before ? "Trim before" : "Trim after";
        if (!EnsureFormatDecided(label)) return;
        Preview.Stop();
        int frame = Timeline.Playhead;
        var tl = CurrentTimeline;
        // Validate with all lanes first so an other-lane-only trim is also available.
        if (!Edits.CanTrimAtPlayhead(_project, frame, before, true, out var reason, tl))
        {
            SetStatus(reason!);
            return;
        }
        bool include = false;
        if (Edits.PlayheadTrimAffectsOtherLanes(tl, frame, before))
        {
            string message = before
                ? "Also trim overlays, text and audio before the playhead and shift ALL remaining items towards start?"
                : "Also trim overlays, text and audio after the playhead?";
            var result = MessageBox.Show(this, message, label, MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (result == MessageBoxResult.Cancel) return;
            include = result == MessageBoxResult.Yes;
        }
        if (!Edits.CanTrimAtPlayhead(_project, frame, before, include, out reason, tl))
        {
            SetStatus(reason!);
            return;
        }
        Checkpoint(label);
        Edits.TrimAtPlayhead(_project, frame, before, include, tl);
        Timeline.ClearMultiSelection();
        Timeline.Selection = TimelineSel.None;
        if (before) Timeline.Playhead = 0;
        _modeFrames[PreviewMode.Timeline] = Timeline.Playhead;
        ProjectChanged();
        SetStatus($"{label} playhead at frame {frame}" + (include ? " (all lanes)." : " (video lane only)."));
        FocusTimeline();
    }

    private void OnTrimBefore(object sender, RoutedEventArgs e) => TrimAtPlayhead(true);
    private void OnTrimAfter(object sender, RoutedEventArgs e) => TrimAtPlayhead(false);

    /// <summary>Deletes the selected segment, text item or audio clip (or cuts it when <paramref name="cut"/>).</summary>
    private void DeleteSelectedSegment(bool cut = false)
    {
        var (kind, idx) = Timeline.Selection;
        var tl = CurrentTimeline;
        string verb = cut ? "Cut" : "Delete";
        string? status = null;
        switch (kind)
        {
            case TimelineItemKind.Segment:
            {
                if (idx < 0 || idx >= tl.Main.Count) return;
                var seg = tl.Main[idx];
                string name = _project.ClipName(seg);
                if (seg.IsGroup &&
                    MessageBox.Show(this,
                        cut ? $"Cut the group clip \"{name}\" (and everything inside it) to the clipboard?"
                            : $"Delete the group clip \"{name}\" and everything inside it?",
                        cut ? "Cut group" : "Delete group",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                Checkpoint(seg.IsGroup ? verb + " group" : verb + " segment");
                Edits.DeleteSegment(_project, tl, idx);
                Timeline.Selection = tl.Main.Count > 0
                    ? new TimelineSel(TimelineItemKind.Segment, Math.Min(idx, tl.Main.Count - 1))
                    : TimelineSel.None;
                status = cut
                    ? seg.IsGroup ? $"Cut the group clip \"{name}\" to the clipboard (Ctrl+V pastes it)."
                        : $"Cut the clip \"{name}\" to the clipboard (Ctrl+V pastes it)."
                    : seg.IsGroup ? $"Deleted the group clip \"{name}\" and everything inside it."
                        : $"Deleted the clip \"{name}\".";
                break;
            }
            case TimelineItemKind.Overlay:
                if (SimpleMode) return;
                Checkpoint(verb + " overlay");
                tl.Overlays.RemoveAt(idx);
                Timeline.Selection = TimelineSel.None;
                status = cut ? "Cut the overlay to the clipboard (Ctrl+V pastes it)." : "Deleted the overlay.";
                break;
            case TimelineItemKind.Text:
                Checkpoint(verb + " text");
                tl.Texts.RemoveAt(idx);
                Timeline.Selection = TimelineSel.None;
                status = cut ? "Cut the text to the clipboard (Ctrl+V pastes it)." : "Deleted the text.";
                break;
            case TimelineItemKind.Audio:
                Checkpoint(verb + " audio clip");
                tl.Audio.RemoveAt(idx);
                Timeline.Selection = TimelineSel.None;
                status = cut ? "Cut the audio clip to the clipboard (Ctrl+V pastes it)." : "Deleted the audio clip.";
                break;
            default:
                return;
        }
        UpdateClipboardMenu();
        ProjectChanged();
        SetStatus(status);
    }

    private void AddText()
    {
        if (!EnsureFormatDecided("Adding text")) return;
        var fps = _project.Settings.Fps;
        int start = Timeline.Playhead;
        Checkpoint("Add text");
        var t = Edits.AddText(_project, start, Math.Max(1, _project.Settings.DefaultImageFrames), "Text", CurrentTimeline);
        Timeline.Selection = new TimelineSel(TimelineItemKind.Text, CurrentTimeline.Texts.IndexOf(t));
        ProjectChanged();
        SetStatus($"Added text at {Timecode.Format(fps.SecondsFor(start))} on text lane {t.Lane + 1}.");
        // Ready to type.
        Dispatcher.BeginInvoke(Inspector.FocusTextBody, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnAddText(object sender, RoutedEventArgs e) => AddText();

    private void OnTimelineItemDoubleClicked(TimelineSel item)
    {
        if (item.Kind == TimelineItemKind.Segment) EditSegmentInSource(item.Index);
        else if (item.Kind == TimelineItemKind.Text) Inspector.FocusTextBody();
    }

    private void OnDeleteSegment(object sender, RoutedEventArgs e) => DeleteSelectedSegment();
}
