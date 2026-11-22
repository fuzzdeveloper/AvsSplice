using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AvsEditor.App.Preview;
using AvsEditor.Core;
using AvsEditor.Core.Generation;
using AvsEditor.Core.Model;
using AvsEditor.FrameServer;

namespace AvsEditor.App;

public enum PreviewMode { Timeline, Source, Script }

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly MediaMeasurer _measurer = new();
    private readonly DispatcherTimer _regenTimer;
    private readonly DispatcherTimer _scriptReloadDebounce;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "AvsEditor", Environment.ProcessId.ToString());

    private PreviewMode _mode = PreviewMode.Timeline;
    private readonly Dictionary<PreviewMode, int> _modeFrames = new() { [PreviewMode.Timeline] = 0, [PreviewMode.Source] = 0, [PreviewMode.Script] = 0 };

    // Timeline preview state.
    private string? _openTimelineScript;   // script text currently loaded in the preview
    private GeneratedScript? _lastGenerated;

    // External script ("Script" mode, the M0 player).
    private string? _scriptPath;
    private FileSystemWatcher? _watcher;

    public MainWindow()
    {
        InitializeComponent();
        Tools.Settings = _settings;
        Directory.CreateDirectory(_tempDir);

        _regenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _regenTimer.Tick += (_, _) => { _regenTimer.Stop(); RegenerateTimeline(); };
        _scriptReloadDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _scriptReloadDebounce.Tick += (_, _) => { _scriptReloadDebounce.Stop(); if (_mode == PreviewMode.Script) OpenScript(_scriptPath!, Preview.CurrentFrame); };

        if (Enum.TryParse<PreviewMatrix>(_settings.PreviewMatrix, out var m)) Preview.Matrix = m;
        SyncMatrixMenu();
        Preview.Volume = _settings.Volume;
        Preview.VolumeChanged += v => _settings.Volume = v;
        Preview.FrameChanged += OnPreviewFrameChanged;
        AutoReloadItem.IsChecked = _settings.AutoReload;
        RebuildRecentMenu();

        Timeline.SeekRequested += OnTimelineSeek;
        Timeline.SelectionChanged += RefreshInspector;
        Timeline.EditStarting += label => Checkpoint(label);
        Timeline.Edited += () => ProjectChanged(regenerate: false);
        Timeline.EditCompleted += ScheduleRegenerate;
        Timeline.ItemDoubleClicked += OnTimelineItemDoubleClicked;
        Timeline.MediaDropped += OnMediaDroppedOnTimeline;
        Timeline.AudioDropped += OnAudioDroppedOnTimeline;
        Timeline.OverlayDropped += OnOverlayDroppedOnTimeline;
        Timeline.ViewChanged += SyncTimelineScroll;

        HookInspector();
        PreviewKeyDown += OnPreviewKeyDown;
        Closing += OnClosing;
        Closed += OnClosed;
        Loaded += (_, _) =>
        {
            SetProject(new Project(), null);
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1])) OpenAny(args[1]);
        };
    }

    // ---- Preview modes ---------------------------------------------------------------

    private void SetMode(PreviewMode mode)
    {
        if (_mode != mode) _modeFrames[_mode] = Preview.CurrentFrame;
        _mode = mode;
        _syncingModeButtons = true;
        ModeTimeline.IsChecked = mode == PreviewMode.Timeline;
        ModeSource.IsChecked = mode == PreviewMode.Source;
        ModeScript.IsChecked = mode == PreviewMode.Script;
        _syncingModeButtons = false;
        ModeScript.Visibility = _scriptPath != null ? Visibility.Visible : Visibility.Collapsed;
        SourceBar.Visibility = mode == PreviewMode.Source ? Visibility.Visible : Visibility.Collapsed;
        if (mode != PreviewMode.Source) Preview.SetMarks(null, null);
        CenterTabs.SelectedItem = PreviewTab;
    }

    private void ShowTimeline(int frame = -1)
    {
        Preview.Stop();
        bool switching = _mode != PreviewMode.Timeline;
        SetMode(PreviewMode.Timeline);
        if (switching) _openTimelineScript = null; // force reopen
        if (frame >= 0) _modeFrames[PreviewMode.Timeline] = frame;
        RegenerateTimeline();
    }

    /// <summary>Regenerates the script and reloads the preview if it changed (keeping the current frame).</summary>
    private async void RegenerateTimeline()
    {
        _regenTimer.Stop();
        var g = ScriptGenerator.Generate(_project, GeneratorOptions());
        _lastGenerated = g;
        ShowGeneratedScript(g);
        if (_mode != PreviewMode.Timeline) return;

        Preview.Badge = "Timeline";
        if (g.FrameCount == 0)
        {
            _openTimelineScript = null;
            Preview.ShowPlaceholder(_project.Media.Count == 0
                ? "Import media or .avs clips (Ctrl+I or drop them here),\nthen add them to the timeline."
                : "Drag media from the bin onto the timeline below,\nor double-click media to choose in/out points.");
            return;
        }
        if (g.Text == _openTimelineScript && Preview.Info != null)
        {
            Preview.Seek(_modeFrames[PreviewMode.Timeline]);
            return;
        }

        bool previewShowsTimeline = _openTimelineScript != null && Preview.Info != null;
        _openTimelineScript = g.Text;
        string path = Path.Combine(_tempDir, "timeline.avs");
        await File.WriteAllTextAsync(path, g.Text);
        int keep = previewShowsTimeline ? Preview.CurrentFrame : _modeFrames[PreviewMode.Timeline];
        string? err = await Preview.OpenAsync(path, keep, "Updating preview…");
        if (err != null) _openTimelineScript = null; // retry next time
        else if (Preview.Info is { } info && info.FrameCount != g.FrameCount)
            SetStatus($"Note: the preview has {info.FrameCount} frames but the timeline expects {g.FrameCount} – a segment may extend past the end of its media.");
    }

    private void ScheduleRegenerate()
    {
        _regenTimer.Stop();
        _regenTimer.Start();
    }

    private GeneratorOptions GeneratorOptions() => new() { Ffms2Path = Tools.Ffms2, ProjectPath = _projectPath };

    private void ShowGeneratedScript(GeneratedScript g)
    {
        ScriptText.Text = g.Text;
        var problems = g.Errors.Select(e => "Error: " + e).Concat(g.Warnings.Select(w => "Warning: " + w)).ToList();
        ScriptProblems.Text = string.Join("\n", problems);
        ScriptProblems.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        int len = g.FrameCount;
        TimelineInfo.Text = len > 0
            ? $"{_project.Timeline.Main.Count} segment(s), {len} frames ({Controls.Timecode.Format(_project.Settings.Fps.SecondsFor(len))})"
              + (problems.Count > 0 ? $"  •  {problems.Count} problem(s) – see Script tab" : "")
            : "";
    }

    private void OnPreviewFrameChanged(int frame)
    {
        _modeFrames[_mode] = frame;
        if (_mode == PreviewMode.Timeline) Timeline.Playhead = frame;
    }

    private void OnTimelineSeek(int frame)
    {
        if (_mode != PreviewMode.Timeline) ShowTimeline(frame);
        else
        {
            Timeline.Playhead = frame;
            Preview.Seek(frame);
        }
    }

    // ---- External scripts (Script mode) ---------------------------------------------------

    private async void OpenScript(string path, int keepFrame = -1)
    {
        path = Path.GetFullPath(path);
        _scriptPath = path;
        SetMode(PreviewMode.Script);
        Preview.Badge = "Script: " + Path.GetFileName(path);
        WatchFile(path);
        bool same = Preview.Info != null && keepFrame >= 0;
        string? err = await Preview.OpenAsync(path, keepFrame,
            same ? "Reloading…" : $"Loading {Path.GetFileName(path)}… (first open may index sources)");
        if (_mode != PreviewMode.Script) return;
        if (err == null)
        {
            _settings.AddRecent(path);
            _settings.Save();
            RebuildRecentMenu();
            if (Preview.Info is { } info)
                SetStatus($"{Path.GetFileName(path)}: {info.SourceFormat}  •  {info.Fps:0.###} fps  •  {info.FrameCount} frames");
        }
        else SetStatus("Script error – fix the script and save (auto-reload) or press F5");
    }

    private void WatchFile(string path)
    {
        if (_watcher != null && string.Equals(Path.Combine(_watcher.Path, _watcher.Filter), path, StringComparison.OrdinalIgnoreCase))
            return;
        _watcher?.Dispose();
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        FileSystemEventHandler h = (_, _) => Dispatcher.BeginInvoke(ScheduleScriptReload);
        _watcher.Changed += h;
        _watcher.Created += h;
        _watcher.Renamed += (_, _) => Dispatcher.BeginInvoke(ScheduleScriptReload);
        _watcher.EnableRaisingEvents = true;
    }

    private void ScheduleScriptReload()
    {
        if (AutoReloadItem.IsChecked != true || _mode != PreviewMode.Script) return;
        _scriptReloadDebounce.Stop();
        _scriptReloadDebounce.Start();
    }

    private void ReloadPreview()
    {
        switch (_mode)
        {
            case PreviewMode.Timeline: _openTimelineScript = null; RegenerateTimeline(); break;
            case PreviewMode.Source when _sourceMedia != null: ShowSource(_sourceMedia, _sourceSegment, keepFrame: Preview.CurrentFrame); break;
            case PreviewMode.Script when _scriptPath != null: OpenScript(_scriptPath, Preview.CurrentFrame); break;
        }
    }

    // ---- Keyboard ------------------------------------------------------------------------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.F2: ShowTimeline(); e.Handled = true; return;
            case Key.F3: ShowSelectedSource(); e.Handled = true; return;
            case Key.F4: CenterTabs.SelectedItem = ScriptTab; e.Handled = true; return;
            case Key.F5: ReloadPreview(); e.Handled = true; return;
        }

        // Let text fields keep their keys.
        if (Keyboard.FocusedElement is TextBox || (Keyboard.FocusedElement is ComboBox { IsEditable: true })) return;

        if (ctrl && e.Key == Key.Z) { Undo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Y) { Redo(); e.Handled = true; return; }

        if (!ctrl)
        {
            switch (e.Key)
            {
                case Key.S when _mode == PreviewMode.Timeline: Split(); e.Handled = true; return;
                case Key.T: AddText(); e.Handled = true; return;
                case Key.B: AddBox(); e.Handled = true; return;
                case Key.U: AddBlur(); e.Handled = true; return;
                // Up/Down step through the timeline items (1-frame segments are hard to click),
                // unless a list, combo box, slider or menu has the keys.
                case Key.Up or Key.Down when Keyboard.FocusedElement is not (ListBoxItem or ListBox or ComboBox or ComboBoxItem or Slider or MenuItem):
                    Timeline.SelectAdjacentItem(e.Key == Key.Up ? -1 : 1); e.Handled = true; return;
                case Key.Delete when Keyboard.FocusedElement is not ListBoxItem && Keyboard.FocusedElement != MediaList:
                    DeleteSelectedSegment(); e.Handled = true; return;
                case Key.Delete:
                    RemoveSelectedMedia(); e.Handled = true; return;
            }
        }

        if (Preview.HandleKey(e)) e.Handled = true;
    }

    // ---- Misc UI -----------------------------------------------------------------------------------

    private void SetStatus(string text) => StatusText.Text = text;

    private void RebuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var path in _settings.RecentFiles)
        {
            var item = new MenuItem { Header = path.Replace("_", "__") };
            item.Click += (_, _) => OpenAny(path);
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
    private void OnExit(object sender, RoutedEventArgs e) => Close();
    private void OnShowTimeline(object sender, RoutedEventArgs e) => ShowTimeline();
    private void OnShowSource(object sender, RoutedEventArgs e) => ShowSelectedSource();
    private void OnShowScriptTab(object sender, RoutedEventArgs e) => CenterTabs.SelectedItem = ScriptTab;

    private bool _syncingModeButtons;

    private void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (_syncingModeButtons) return;
        if (sender == ModeTimeline) ShowTimeline();
        else if (sender == ModeSource) ShowSelectedSource();
        else if (_scriptPath != null) OpenScript(_scriptPath, _modeFrames[PreviewMode.Script]);
        else SetMode(_mode);
    }

    /// <summary>Clicking the active mode button keeps it active.</summary>
    private void OnModeUnchecked(object sender, RoutedEventArgs e)
    {
        if (!_syncingModeButtons) SetMode(_mode);
    }

    private void OnOptions(object sender, RoutedEventArgs e)
    {
        if (new Dialogs.OptionsDialog(_settings) { Owner = this }.ShowDialog() == true)
        {
            _openTimelineScript = null;
            RegenerateTimeline();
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

    private void OnShortcuts(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "Space\tPlay / pause\n" +
        "Left / Right\tPrevious / next frame (Shift: 1 s, Ctrl: 10 s)\n" +
        "Home / End\tFirst / last frame\n" +
        "Ctrl+G\tGo to frame\n\n" +
        "F2 / F3\tTimeline / source preview\n" +
        "F4\tGenerated script\n" +
        "F5\tReload preview\n" +
        "S\tSplit segment at playhead\n" +
        "Up / Down\tSelect the previous / next item (video, overlays, text, audio)\n" +
        "T\tAdd text at the playhead\n" +
        "B\tAdd a colour box (plate) at the playhead\n" +
        "U\tAdd a blur box at the playhead\n" +
        "Del\tDelete the selected segment / overlay / text / audio clip\n" +
        "Ctrl+Z / Ctrl+Y\tUndo / redo\n\n" +
        "Ctrl+N / O / S\tNew / open / save project\n" +
        "Ctrl+I\tImport media\n\n" +
        "Timeline: drag edges to trim (on a looped segment they change the loop count),\n" +
        "drag segments to reorder, drag overlay/text/audio\n" +
        "items to move them (also to another lane), drop media on an audio lane to add\n" +
        "its audio, or on an overlay lane to place a picture over the video (higher\n" +
        "lanes are drawn on top, text always on top of that), double-click a segment to\n" +
        "edit it in the source viewer, Ctrl+wheel to zoom.",
        "Keyboard shortcuts");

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
            if (files.FirstOrDefault(IsProjectPath) is { } projectPath) OpenAny(projectPath);
            else if (files.Length == 1 && IsScriptLibraryPath(files[0])) OpenAny(files[0]);
            else ImportMedia(files);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _settings.AutoReload = AutoReloadItem.IsChecked;
        _settings.Save();
        _watcher?.Dispose();
        Preview.Shutdown();
        _measurer.Dispose();
        try { Directory.Delete(_tempDir, true); } catch { /* ignore */ }
    }
}
