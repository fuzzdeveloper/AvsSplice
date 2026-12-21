// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AvsSplice.App.Controls;
using AvsSplice.App.Preview;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;
using AvsSplice.FrameServer;

namespace AvsSplice.App;

public enum PreviewMode { Timeline, Source }

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly MediaMeasurer _measurer = new();
    private readonly WaveformCache _waveforms;
    private readonly AudioAnalysisCache _audioAnalysis;
    private readonly DispatcherTimer _regenTimer;
    private readonly string _tempDir = Path.Combine(TempDirs.Root, Environment.ProcessId.ToString());

    private PreviewMode _mode = PreviewMode.Timeline;
    private bool _selectingPreviewTab;
    private int _previewLoadId;
    private readonly Dictionary<PreviewMode, int> _modeFrames = new() { [PreviewMode.Timeline] = 0, [PreviewMode.Source] = 0 };

    // Timeline preview state.
    private string? _openTimelineScript;   // script text currently loaded in the preview
    private GeneratedScript? _lastGenerated;

    public MainWindow()
    {
        InitializeComponent();
        Tools.Settings = _settings;
        Directory.CreateDirectory(_tempDir);
        // Killed/crashed runs never reach OnClosed, so clean up their session folders off the UI
        // thread (deleting large leftover export files must not delay the first paint).
        _ = Task.Run(() => TempDirs.PruneStaleSessions(TempDirs.Root, Environment.ProcessId, TempDirs.IsProcessRunning));

        _regenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _regenTimer.Tick += (_, _) => { _regenTimer.Stop(); _ = RegenerateTimeline(); };
        InitAutosave();

        _waveforms = new WaveformCache(
            _tempDir,
            () => Tools.Ffmpeg,
            () => GeneratorOptions(),
            () => Dispatcher.BeginInvoke(Timeline.InvalidateVisual),
            () => ProjectWorkingDirectory);
        _audioAnalysis = new AudioAnalysisCache(_tempDir, () => Tools.Ffmpeg);
        Timeline.SetWaveformProviders(_waveforms.GetMediaWaveform, _waveforms.GetGroupWaveform);

        if (Enum.TryParse<PreviewMatrix>(_settings.PreviewMatrix, out var m)) Preview.Matrix = m;
        SyncMatrixMenu();
        Preview.Volume = _settings.Volume;
        Preview.VolumeChanged += v => _settings.Volume = v;
        Preview.FrameChanged += OnPreviewFrameChanged;
        Preview.KeyframeNodeClicked += OnPreviewKeyframeNodeClicked;
        Preview.KeyframeNodeDeleteRequested += OnPreviewKeyframeNodeDelete;
        Preview.DragCompleted += OnPreviewDragCompleted;
        Preview.ResizeCompleted += OnPreviewResizeCompleted;
        Preview.FocusReleaseRequested += FocusTimeline;
        Preview.PlaybackRateChanged += OnPlaybackRateChanged;
        CenterTabs.SelectionChanged += OnCenterTabChanged;
        RebuildRecentMenu();

        Timeline.SeekRequested += OnTimelineSeek;
        Timeline.PlayheadChanged += TouchView;
        Timeline.SelectionChanged += () => { TouchView(); DropMediaHighlightForTimelinePick(); RefreshInspector(); UpdateGroupButtons(); UpdateClipboardMenu(); };
        Timeline.MultiSelectionChanged += () => { TouchView(); RefreshInspector(); UpdateGroupButtons(); UpdateClipboardMenu(); };
        Timeline.EditStarting += label => Checkpoint(label);
        Timeline.Edited += () => ProjectChanged(regenerate: false);
        Timeline.EditCompleted += ScheduleRegenerate;
        Timeline.ItemDoubleClicked += OnTimelineItemDoubleClicked;
        Timeline.MediaDropped += OnMediaDroppedOnTimeline;
        Timeline.FilesDropped += OnFilesDroppedOnTimeline;
        Timeline.AudioDropped += OnAudioDroppedOnTimeline;
        Timeline.OverlayDropped += OnOverlayDroppedOnTimeline;
        Timeline.ViewChanged += SyncTimelineScroll;

        Inspector.Attach(this);
        MediaBin.Attach(this);
        MediaBin.SelectionChanged += () => { TouchView(); RefreshMediaInfo(); UpdateSourceTab(); };
        PreviewKeyDown += OnPreviewKeyDown;
        Activated += (_, _) => QueueMediaFileCheck();
        Closing += OnClosing;
        Closed += OnClosed;
        // Recovery is asked about here, after the first paint, not in Loaded (blank window behind it).
        ContentRendered += OnFirstContentRendered;
        Loaded += (_, _) =>
        {
            var args = Environment.GetCommandLineArgs();
            bool automationFlag = args.Skip(1).Any(a => a.Equals("--automation", StringComparison.OrdinalIgnoreCase));
            if (automationFlag) _automationCliFlag = true;
            if (StartupRequirements.Check() is { } warning)
                MessageBox.Show(this, warning, "Missing requirements", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (automationFlag && _settings.SimpleMode == null)
            {
                _settings.SimpleMode = false;
                ApplySimpleMode();
            }
            else ChooseInitialMode();
            SetProject(new Project { Settings = Tools.DefaultProjectSettings() }, null);
            var initialFile = args.Skip(1).FirstOrDefault(a =>
                !a.Equals("--automation", StringComparison.OrdinalIgnoreCase) && File.Exists(a));
            if (initialFile != null)
            {
                if (IsProjectPath(initialFile)) OpenProject(initialFile);
                else ImportMedia([initialFile]);
            }
            InitAutomation();
        }; // Recovery waits for ContentRendered, so a command-line open has happened by then.
    }

    // ---- Preview modes ---------------------------------------------------------------

    private void SetMode(PreviewMode mode)
    {
        // Both preview tabs use one transport/frame server, but each has its own clip and position.
        if (_mode != mode)
        {
            _mode = mode;
            TouchView();
            Preview.SetDragTarget(null);
            if (mode == PreviewMode.Source)
            {
                TimelinePreviewHost.Content = null;
                SourcePreviewHost.Content = Preview;
            }
            else
            {
                SourcePreviewHost.Content = null;
                TimelinePreviewHost.Content = Preview;
                Preview.SetMarks(null, null);
            }
        }
        _selectingPreviewTab = true;
        try { CenterTabs.SelectedItem = mode == PreviewMode.Timeline ? PreviewTab : SourceTab; }
        finally { _selectingPreviewTab = false; }
    }

    private void OnCenterTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != CenterTabs || _selectingPreviewTab) return;
        TouchView();
        if (PreviewTab.IsSelected) ShowTimeline();
        else if (SourceTab.IsSelected) ShowSelectedSource();
        else Preview.Stop(); // no playback behind the Script tab
    }

    private void ShowTimeline(int frame = -1)
    {
        Preview.Stop();
        bool switching = _mode != PreviewMode.Timeline;
        SetMode(PreviewMode.Timeline);
        if (switching) _openTimelineScript = null; // force reopen
        if (frame >= 0) _modeFrames[PreviewMode.Timeline] = frame;
        TouchView();
        _ = RegenerateTimeline();
    }

    /// <summary>Regenerates the script and reloads the preview if it changed (keeping the current frame).</summary>
    private Task RegenerateTimeline()
    {
        var task = RegenerateTimelineAsync();
        _previewReloadTask = task;
        return task;
    }

    private async Task RegenerateTimelineAsync()
    {
        _regenTimer.Stop();
        var profile = Profile.Start();
        var g = CurrentGroup is { } group
            ? ScriptGenerator.GenerateGroup(_project, group, GeneratorOptions())
            : ScriptGenerator.Generate(_project, GeneratorOptions());
        long afterGenerate = Profile.Mark(profile);
        _lastGenerated = g;
        ShowGeneratedScript(g);
        if (_mode != PreviewMode.Timeline) return;

        Preview.Badge = CurrentGroup is { } badgeGroup ? $"Group: {_project.GroupLabel(badgeGroup)}" : "Timeline";
        if (g.FrameCount == 0)
        {
            _openTimelineScript = null;
            ++_previewLoadId;
            Preview.ShowPlaceholder(g.Errors.Count > 0
                ? "Can't build a preview:" + Environment.NewLine + g.Errors[0].Text
                : _project.Media.Count == 0
                    ? "Import media (Ctrl+I or drop them into media bin on left)," + Environment.NewLine + "then add it to the timeline."
                    : CurrentGroup is { } emptyGroup && emptyGroup.Content.Main.Count == 0
                        ? "This group has no video clips." + Environment.NewLine + "Add one to its timeline below."
                        : "Drag media from the media bin on left, to the timeline below.");
            return;
        }
        // The preview script is built in 4:4:4: AviSynth otherwise fetches frame 0 of every trimmed
        // clip while evaluating (Overlay/Subtitle/conversions resolve chroma placement), which costs
        // a GOP decode per overlay on long-GOP media. What is shown and saved is still the project
        // format script, so only the file handed to the host differs.
        bool render444 = _project.Settings.PreviewInYv24;
        var previewScript = CurrentGroup is { } previewGroup
            ? ScriptGenerator.GenerateGroup(_project, previewGroup, GeneratorOptions(render444))
            : ScriptGenerator.Generate(_project, GeneratorOptions(render444));
        if (previewScript.Text == _openTimelineScript && Preview.Info != null)
        {
            Profile.Write($"regen unchanged frames={g.FrameCount}", ("generate", afterGenerate), ("total", Profile.Mark(profile)));
            Preview.Seek(_modeFrames[PreviewMode.Timeline]);
            return;
        }

        bool previewShowsTimeline = _openTimelineScript != null && Preview.Info != null;
        _openTimelineScript = previewScript.Text;
        string path = Path.Combine(_tempDir, "timeline.avs");
        File.WriteAllText(path, previewScript.Text);
        long afterWrite = Profile.Mark(profile);
        int loadId = ++_previewLoadId;
        string? err = await Preview.OpenAsync(path, _modeFrames[PreviewMode.Timeline], "Updating preview…", clearPrevious: !previewShowsTimeline,
            workingDir: ProjectWorkingDirectory);
        Profile.Write($"regen reload frames={g.FrameCount} media={_project.Media.Count} group={CurrentGroup != null} {(err == null ? "ok" : "failed")}",
            ("generate", afterGenerate), ("write", afterWrite - afterGenerate),
            ("open", Profile.Mark(profile) - afterWrite), ("total", Profile.Mark(profile)));
        if (loadId != _previewLoadId) return;
        if (err != null) _openTimelineScript = null; // retry next time
        else if (Preview.Info is { } info && info.FrameCount != g.FrameCount)
            SetStatus($"Note: the preview has {info.FrameCount} frames but the timeline expects {g.FrameCount} – a segment may extend past the end of its media.");
    }

    private void ScheduleRegenerate()
    {
        _regenTimer.Stop();
        _regenTimer.Start();
    }

    /// <param name="render444">Preview scripts only: see <see cref="GeneratorOptions.Render444"/>.
    /// Saved and exported scripts must keep the project format.</param>
    private GeneratorOptions GeneratorOptions(bool render444 = false) => new()
    {
        Ffms2Path = Tools.Ffms2, LsmashPath = Tools.Lsmash, ImageSeqPath = Tools.ImageSeq, ProjectPath = _projectPath,
        Render444 = render444,
    };

    /// <summary>
    /// Base folder for relative paths in generated preview/export scripts. It is the project
    /// folder when saved (failing back to the first media item's folder, then the app's current
    /// folder), so project code and item code resolve assets the same way in preview and export.
    /// </summary>
    private string ProjectWorkingDirectory =>
        _projectPath != null ? Path.GetDirectoryName(Path.GetFullPath(_projectPath))!
        : _project.Media.FirstOrDefault() is { } media && Path.GetDirectoryName(media.Path) is { Length: > 0 } dir ? dir
        : Environment.CurrentDirectory;

    private void ShowGeneratedScript(GeneratedScript g)
    {
        ScriptText.Text = g.Text;
        var problems = g.Errors.Select(e => "Error: " + e.Describe())
            .Concat(g.Warnings.Select(w => "Warning: " + w.Describe())).ToList();
        ScriptProblems.Text = string.Join("\n", problems);
        ScriptProblems.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowTimelineWarning(g);
        // The label describes the timeline on screen, so take the length from that script. Only
        // RegenerateTimeline passes the open timeline's script (the Save path passes the whole
        // project's, which is why it skips this method while a group is open).
        int len = g.FrameCount;
        string where = CurrentGroup is { } openGroup ? $"Group \"{_project.GroupLabel(openGroup)}\": " : "";
        TimelineInfoRun.Text = len > 0
            ? $"{where}{CurrentTimeline.Main.Count} segment(s), {len} frames ({Controls.Timecode.Format(_project.Settings.Fps.SecondsFor(len))})"
            : where;
    }

    /// <summary>
    /// Says what the first problem actually is, in orange, next to the timeline length: the
    /// Script tab has the full list (with script variable names), but Simple mode hides it and
    /// names like "o3" mean nothing to the user anyway. Only the first problem is shown – the
    /// others surface as each one is fixed. Errors win over warnings, so the most serious
    /// message is the one on show.
    /// </summary>
    private void ShowTimelineWarning(GeneratedScript g)
    {
        var first = g.Errors.Count > 0 ? g.Errors[0] : g.Warnings.Count > 0 ? g.Warnings[0] : null;
        string inGroup = first is { Group.Length: > 0 } ? $"In group \"{first.Group}\": " : "";
        TimelineWarningRun.Text = first == null
            ? ""
            : "  •  " + inGroup + (first.IsError ? "Error: " + first.Text : first.Text);
    }

    private void OnPreviewFrameChanged(int frame)
    {
        _modeFrames[_mode] = frame;
        if (_mode == PreviewMode.Timeline) Timeline.Playhead = frame;
        RefreshPreviewDragTarget();
        Inspector.RefreshMotionAtPlayhead();
    }

    private void OnTimelineSeek(int frame)
    {
        if (!PreviewTab.IsSelected) ShowTimeline(frame);
        else
        {
            Timeline.Playhead = frame;
            Preview.Seek(frame);
        }
    }

    private void ReloadPreview()
    {
        _openTimelineScript = null;
        if (SourceTab.IsSelected && _sourceMedia != null)
            ShowSource(_sourceMedia, _sourceSegment, keepFrame: Preview.CurrentFrame);
        else _ = RegenerateTimeline();
    }

    // ---- Keyboard ------------------------------------------------------------------------------

    /// <summary>A text field is taking keys (typing must not trigger shortcuts).</summary>
    private static bool InTextField =>
        Keyboard.FocusedElement is TextBox or ComboBox { IsEditable: true };

    /// <summary>
    /// Hands focus to the timeline after a text field gives it up. Clearing focus instead left
    /// <see cref="Keyboard.FocusedElement"/> null, and then this window's PreviewKeyDown never
    /// fired at all — no Esc, F1-F5, Ctrl+Z, Ctrl+G or T/Ctrl+K/Del until something was clicked.
    /// </summary>
    private void FocusTimeline()
    {
        if (!Timeline.IsVisible)
        {
            Keyboard.Focus(this);
            return;
        }
        FocusManager.SetFocusedElement(this, Timeline);
        Keyboard.Focus(Timeline);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.F1: ShowHelp(); e.Handled = true; return;
            case Key.F2: ShowTimeline(); e.Handled = true; return;
            case Key.F3: if (!SimpleMode) CenterTabs.SelectedItem = ScriptTab; e.Handled = true; return;
            case Key.F4: ShowSelectedSource(); e.Handled = true; return;
            case Key.F5: ReloadPreview(); e.Handled = true; return;
        }

        // Let text fields keep their keys.
        if (InTextField) return;

        if (ctrl && e.Key == Key.Z) { Undo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Y) { Redo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.C) { CopySelection(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.V) { PasteClipboard(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.X) { CutSelection(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.D) { DuplicateSelection(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.K && _mode == PreviewMode.Timeline) { Split(); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.None && _mode == PreviewMode.Timeline && e.Key is Key.Q or Key.W)
        {
            TrimAtPlayhead(e.Key == Key.Q);
            e.Handled = true;
            return;
        }

        // Ctrl+G is grouping now; "go to frame" moved to Ctrl+J in the preview transport.
        if (ctrl && e.Key == Key.G)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) OnUngroup(this, new RoutedEventArgs());
            else GroupCommand();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Timeline.MultiSelectMode && !InTextField)
        {
            SetMultiSelect(false);
            SetStatus("Group selection cancelled.");
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _levels.Count > 0 && !ScriptTab.IsSelected &&
            !InTextField && _mode == PreviewMode.Timeline)
        {
            CloseGroup();
            e.Handled = true;
            return;
        }

        if (!ctrl)
        {
            switch (e.Key)
            {
                case Key.T: AddText(); e.Handled = true; return;
                // Up/Down step through the timeline items (1-frame segments are hard to click),
                // unless a list, combo box, slider or menu has the keys.
                case Key.Up or Key.Down when Keyboard.FocusedElement is not (ListBoxItem or ListBox or ComboBox or ComboBoxItem or Slider or MenuItem):
                    Timeline.SelectAdjacentItem(e.Key == Key.Up ? -1 : 1); e.Handled = true; return;
                case Key.Delete when Keyboard.FocusedElement is not ListBoxItem && !MediaBin.IsListFocused:
                    DeleteSelectedSegment(); e.Handled = true; return;
                case Key.Delete:
                    RemoveSelectedMedia(); e.Handled = true; return;
            }
        }

        if (!ScriptTab.IsSelected && Preview.HandleKey(e)) e.Handled = true;
    }

    // ---- Misc UI -----------------------------------------------------------------------------------

    private void SetStatus(string text) => StatusText.Text = text;

    private void RebuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var path in _settings.RecentFiles.Where(IsProjectPath))
        {
            var item = new MenuItem { Header = path.Replace("_", "__") };
            item.Click += (_, _) => OpenProject(path);
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    private void SyncMatrixMenu()
    {
        foreach (MenuItem item in MatrixMenu.Items)
            item.IsChecked = (string)item.Tag == Preview.Matrix.ToString();
    }

    private void SyncTimelineScroll()
    {
        double extent = Timeline.ExtentFrames, visible = Timeline.VisibleFrames;
        TimelineScroll.Minimum = 0;
        TimelineScroll.Maximum = Math.Max(0, extent - visible);
        TimelineScroll.ViewportSize = visible;
        TimelineScroll.LargeChange = visible * 0.9;
        TimelineScroll.SmallChange = visible * 0.1;
        TimelineScroll.Value = Timeline.ScrollFrames;
        TimelineScroll.Visibility = extent - visible > 1 ? Visibility.Visible : Visibility.Hidden;
    }

    private void OnTimelineScroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e) => Timeline.ScrollFrames = e.NewValue;
    private void OnZoomTimelineFit(object sender, RoutedEventArgs e) => Timeline.FitAll();

    private void OnMatrix(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<PreviewMatrix>(tag, out var m))
        {
            Preview.Matrix = m;
            _settings.PreviewMatrix = tag;
            _settings.Save();
            SyncMatrixMenu();
            ReloadPreview();
        }
    }

    private void OnZoomFit(object sender, RoutedEventArgs e) => Preview.ZoomFit = ZoomFitItem.IsChecked;
    private void OnReload(object sender, RoutedEventArgs e) => ReloadPreview();
    private void OnSlowerPlayback(object sender, RoutedEventArgs e) => Preview.SetPlaybackRate(Preview.PlaybackRate / 2);
    private void OnFasterPlayback(object sender, RoutedEventArgs e) => Preview.SetPlaybackRate(Preview.PlaybackRate * 2);
    private void OnNormalPlaybackSpeed(object sender, RoutedEventArgs e) => Preview.SetPlaybackRate(1f);

    private void OnPlaybackRateChanged(float rate)
    {
        SetStatus(Math.Abs(rate - 1f) < 0.0001f
            ? "Preview speed 1×"
            : $"Preview speed {PreviewPanel.FormatRate(rate)}× (audio disabled)");
    }
    private void OnExit(object sender, RoutedEventArgs e) => Close();
    private void OnShowTimeline(object sender, RoutedEventArgs e) => ShowTimeline();
    private void OnShowSource(object sender, RoutedEventArgs e) => ShowSelectedSource();
    private void OnShowScriptTab(object sender, RoutedEventArgs e)
    {
        if (!SimpleMode) CenterTabs.SelectedItem = ScriptTab;
    }

    private void OnOptions(object sender, RoutedEventArgs e)
    {
        if (new Dialogs.OptionsDialog(_settings, AutomationRequested) { Owner = this }.ShowDialog() == true)
        {
            _automationCliFlag = false;
            ApplyAutosaveInterval();
            SyncAutomationServer();
            _openTimelineScript = null;
            _waveforms.Clear();
            _audioAnalysis.Clear();
            _waveforms.SyncTimeline(_project, CurrentTimeline);
            _ = RegenerateTimeline();
        }
    }

    private void OnCopyScript(object sender, RoutedEventArgs e) => Clipboard.SetText(ScriptText.Text);

    private void OnSaveScriptAs(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "AviSynth script (*.avs)|*.avs",
            FileName = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) + ".avs" : "timeline.avs",
        };
        if (dlg.ShowDialog(this) == true && CanWriteGeneratedScript(dlg.FileName))
            File.WriteAllText(dlg.FileName, ScriptText.Text);
    }

    private void OnHelp(object sender, RoutedEventArgs e) => ShowHelp();

    private void OnAbout(object sender, RoutedEventArgs e) => new Dialogs.AboutDialog { Owner = this }.ShowDialog();

    private void ShowHelp() => MessageBox.Show(this,
        (SimpleMode
            ? "You are in Simple mode. Enter timing (In, Out, Start, Length, transitions and fades) in seconds."
            : "You are in Advanced mode. Enter timing (In, Out, Start, Length, transitions and fades) in video frames (at the project's frame rate).") +
        "\n\nKeyboard shortcuts\n\n" +
        "F1\t\tHelp\n" +
        "Space\t\tPlay / pause\n" +
        "Left / Right\tPrevious / next frame (Shift: 1 s, Ctrl: 10 s)\n" +
        "Home / End\tFirst / last frame\n" +
        "Ctrl+J\t\tGo to frame\n" +
        "Ctrl+Up / Down\tFaster / slower preview (audio only at 1×)\n" +
        "Ctrl+R\t\tReset preview speed to 1×\n" +
        "Ctrl+N / O / S\tNew / open / save project\n" +
        "Ctrl+I\t\tImport media\n\n" +
        "F2\t\tTimeline preview\n" +
        (SimpleMode ? "" : "F3\t\tScript\n") +
        "F4\t\tSource preview\n" +
        "F5\t\tReload preview\n" +
        "T\t\tAdd text\n" +
        "Del\t\tDelete the selected timeline item\n" +
        "Ctrl+K\t\tSplit segment at playhead\n" +
        "Q / W\t\tTrim before / after playhead (optionally all lanes)\n" +
        "Ctrl+C / Ctrl+V\tCopy / paste the selected timeline item\n" +
        "Ctrl+X / Ctrl+D\tCut / duplicate the selected timeline item\n" +
        (SimpleMode ? "" : "Ctrl+G\t\tGroup the selected timeline items\nCtrl+Shift+G\tUngroup the selected group\nEsc\t\tClear selection / leave group\n") +
        "Up / Down\tSelect the previous / next timeline item\n" +
        "Ctrl+wheel\tZoom timeline in/out\n" +
        "Shift+drag\tDisable timeline snapping\n" +
        "Ctrl+drag\tSnap overlay/text moves to frame edges/centre or start position\n" +
        "Ctrl+Z / Ctrl+Y\tUndo / redo\n\n" +
        "While the project has unsaved changes it is autosaved (File → Options to change how often or turn " +
        "it off); if AvsSplice ever closes unexpectedly the last autosave is offered for recovery on the next start.\n\n" +
        "Timeline: drag a video-lane item's right edge to trim; edit its In point in the inspector. " +
        "Drag segments to reorder. Drag either edge of text/audio items to trim, or their bodies to move them (also to another lane). " +
        "Drop media on an audio lane to add its audio. Drag video files from Explorer onto the video track to import and insert them (dropping them elsewhere on the window just imports them into the media bin). " +
        "Double-click a segment to edit it in the source viewer. Ctrl+wheel to zoom. " +
        (SimpleMode ? "" : "A looped segment's right edge drag changes its loop count (not length)." +
        "\n\nOverlay items also move/trim. Drop media on an overlay lane to place a picture over the video (higher lanes draw on top; text stays above overlays). " +
        "With an overlay or text selected at the playhead, drag its box in the preview to set X/Y (Ctrl snaps to the frame's edges/centre or its start position; Esc cancels)." +
        " An overlay's corner grips keep the aspect ratio; hold Shift to resize freely." +
        "\n\nA group clip holds a whole scene (video, overlays, text and audio): double-click it to open the group, use Esc (or the breadcrumb) to leave."),
        "AvsSplice Help");

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            e.Handled = true;
            if (files.FirstOrDefault(IsProjectPath) is { } projectPath) OpenProject(projectPath);
            else ImportMedia(files);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _automationJobs.CancelAll();
        StopAutomationServer();
        _autosaveTimer.Stop();
        _settings.Save();
        Preview.Shutdown();
        _textBounds.Dispose();
        _measurer.Dispose();
        _waveforms.Dispose();
        _audioAnalysis.Dispose();
        try { Directory.Delete(_tempDir, true); } catch { /* ignore */ }
    }
}
