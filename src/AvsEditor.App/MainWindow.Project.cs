using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AvsEditor.App.Controls;
using AvsEditor.Core;
using AvsEditor.Core.Generation;
using AvsEditor.Core.Media;
using AvsEditor.Core.Model;

namespace AvsEditor.App;

/// <summary>Row in the media bin.</summary>
public sealed record MediaRow(string Id, string Title, string Details, string Status, Brush StatusBrush, string Path);

public partial class MainWindow
{
    private Project _project = new();
    private string? _projectPath;
    private bool _dirty;
    private bool _matchFirstClip;
    private readonly UndoHistory _history = new();
    private readonly ObservableCollection<MediaRow> _mediaRows = [];
    /// <summary>Transient per-media status ("Indexing…", errors).</summary>
    private readonly Dictionary<string, (string Text, bool Error)> _mediaStatus = [];

    // Source viewer state.
    private MediaItem? _sourceMedia;
    private Segment? _sourceSegment;
    private int? _markIn, _markOut;

    // ---- Project lifecycle -------------------------------------------------------------

    private void SetProject(Project project, string? path)
    {
        _project = project;
        _projectPath = path;
        _dirty = false;
        _history.Clear();
        _mediaStatus.Clear();
        _sourceMedia = null;
        _sourceSegment = null;
        MediaList.ItemsSource = _mediaRows;
        Timeline.Project = project;
        Timeline.SelectedIndex = -1;
        Timeline.Playhead = 0;
        _modeFrames[PreviewMode.Timeline] = 0;
        _modeFrames[PreviewMode.Source] = 0;
        RefreshAll();
        ShowTimeline(0);
        MeasureUnmeasured();
    }

    private void RefreshAll()
    {
        UpdateTitle();
        RefreshBin();
        Timeline.Refresh();
        RefreshInspector();
    }

    /// <summary>Call before modifying the project (records an undo step).</summary>
    private void Checkpoint(string label, string? coalesceKey = null) => _history.Checkpoint(_project, label, coalesceKey);

    /// <summary>Call after modifying the project.</summary>
    private void ProjectChanged(bool regenerate = true)
    {
        _dirty = true;
        RefreshAll();
        if (regenerate) ScheduleRegenerate();
    }

    private void UpdateTitle()
    {
        string name = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : "Untitled";
        Title = $"{(_dirty ? "• " : "")}{name} – AvsEditor";
        UndoItem.Header = _history.UndoLabel is { } u ? $"_Undo {u}" : "_Undo";
        RedoItem.Header = _history.RedoLabel is { } r ? $"_Redo {r}" : "_Redo";
        var s = _project.Settings;
        StatusRight.Text = $"{s.Width}×{s.Height}  {Dialogs.ProjectSettingsDialog.FormatFps(s.Fps)} fps  {s.PixelType}  {s.AudioRate} Hz {(s.AudioChannels == 1 ? "mono" : s.AudioChannels == 2 ? "stereo" : s.AudioChannels + "ch")}";
    }

    private void Undo()
    {
        var p = _history.Undo(_project);
        if (p != null) ReplaceProject(p);
    }

    private void Redo()
    {
        var p = _history.Redo(_project);
        if (p != null) ReplaceProject(p);
    }

    private void ReplaceProject(Project p)
    {
        int sel = Timeline.SelectedIndex;
        _project = p;
        Timeline.Project = p;
        Timeline.SelectedIndex = sel;
        if (_sourceMedia != null) _sourceMedia = p.FindMedia(_sourceMedia.Id);
        _sourceSegment = null;
        ProjectChanged();
    }

    private void OnUndo(object sender, ExecutedRoutedEventArgs e) => Undo();
    private void OnRedo(object sender, ExecutedRoutedEventArgs e) => Redo();
    private void CanUndo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _history.CanUndo;
    private void CanRedo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _history.CanRedo;

    private bool ConfirmDiscard()
    {
        if (!_dirty) return true;
        var r = MessageBox.Show(this, "Save changes to the current project?", "AvsEditor",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return SaveProject(saveAs: false);
        return true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscard()) e.Cancel = true;
    }

    private void OnNew(object sender, ExecutedRoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dlg = new Dialogs.ProjectSettingsDialog(new ProjectSettings(), isNew: true) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        SetProject(new Project { Settings = dlg.Result }, null);
        _matchFirstClip = dlg.MatchFirstClipChecked;
        SetStatus(_matchFirstClip ? "New project – its format will match the first video you add." : "New project.");
    }

    private void OnOpen(object sender, ExecutedRoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Projects and scripts (*.avsproj;*.avs;*.avsi)|*.avsproj;*.avs;*.avsi|AvsEditor projects (*.avsproj)|*.avsproj|AviSynth scripts (*.avs;*.avsi)|*.avs;*.avsi|All files (*.*)|*.*",
            InitialDirectory = _projectPath != null ? Path.GetDirectoryName(_projectPath) : null,
        };
        if (dlg.ShowDialog(this) == true) OpenAny(dlg.FileName);
    }

    private static bool IsProjectOrScript(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ProjectFile.Extension or ".avs" or ".avsi";

    private void OpenAny(string path)
    {
        if (Path.GetExtension(path).Equals(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            if (!ConfirmDiscard()) return;
            try
            {
                var p = ProjectFile.Load(path);
                SetProject(p, Path.GetFullPath(path));
                _settings.AddRecent(_projectPath!);
                _settings.Save();
                RebuildRecentMenu();
                var missing = p.Media.Where(m => !File.Exists(m.Path)).ToList();
                foreach (var m in missing) _mediaStatus[m.Id] = ("File not found", true);
                if (missing.Count > 0) RefreshBin();
                SetStatus(missing.Count > 0 ? $"Opened {Path.GetFileName(path)} – {missing.Count} media file(s) missing." : $"Opened {Path.GetFileName(path)}.");
            }
            catch (Exception ex)
            {
                App.Log($"Open project {path}: {ex}");
                if (Timeline.Project == null) SetProject(new Project(), null);
                MessageBox.Show(this, $"Could not open the project:\n\n{ex.Message}", "AvsEditor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        else if (IsProjectOrScript(path))
        {
            OpenScript(path);
        }
        else
        {
            ImportMedia([path]);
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
                Filter = "AvsEditor project (*.avsproj)|*.avsproj",
                FileName = path != null ? Path.GetFileName(path) : "project.avsproj",
                InitialDirectory = path != null ? Path.GetDirectoryName(path)
                    : _project.Media.FirstOrDefault() is { } m ? Path.GetDirectoryName(m.Path) : null,
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            ProjectFile.Save(_project, path);
            _projectPath = Path.GetFullPath(path);
            string avs = Path.ChangeExtension(_projectPath, ".avs");
            var g = ScriptGenerator.Generate(_project, GeneratorOptions());
            File.WriteAllText(avs, g.Text);
            _dirty = false;
            _settings.AddRecent(_projectPath);
            _settings.Save();
            RebuildRecentMenu();
            UpdateTitle();
            ShowGeneratedScript(g);
            SetStatus($"Saved {Path.GetFileName(_projectPath)} and {Path.GetFileName(avs)}.");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save:\n\n{ex.Message}", "AvsEditor", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void OnProjectSettings(object sender, RoutedEventArgs e)
    {
        var dlg = new Dialogs.ProjectSettingsDialog(_project.Settings, isNew: false) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        bool fpsChanged = dlg.Result.Fps != _project.Settings.Fps;
        Checkpoint("Change project settings");
        Edits.ApplySettings(_project, dlg.Result);
        _matchFirstClip = false;
        ProjectChanged();
        if (fpsChanged) MeasureUnmeasured();
    }

    // ---- Importing media ----------------------------------------------------------------------

    private void OnImport(object sender, ExecutedRoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = "Video and images|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.m4v;*.ts;*.mts;*.m2ts;*.wmv;*.flv;*.mpg;*.mpeg;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true) ImportMedia(dlg.FileNames);
    }

    private async void ImportMedia(IEnumerable<string> paths)
    {
        string? ffprobe = Tools.Ffprobe;
        if (ffprobe == null)
        {
            MessageBox.Show(this, "ffprobe.exe was not found. Set its location in File → Options.", "Import", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var prober = new MediaProber(ffprobe);
        foreach (var raw in paths)
        {
            string path = Path.GetFullPath(raw);
            if (_project.Media.Any(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                SetStatus($"{Path.GetFileName(path)} is already in the project.");
                continue;
            }
            SetStatus($"Reading {Path.GetFileName(path)}…");
            MediaInfo info;
            try
            {
                info = await prober.ProbeAsync(path);
            }
            catch (Exception ex)
            {
                SetStatus($"Could not import {Path.GetFileName(path)}: {ex.Message}");
                continue;
            }
            var kind = MediaProber.GuessKind(path, info);
            if (kind == MediaKind.Audio)
            {
                SetStatus($"{Path.GetFileName(path)} is audio-only – audio tracks arrive in a later version.");
                continue;
            }
            if (!info.HasVideo)
            {
                SetStatus($"{Path.GetFileName(path)} has no video stream.");
                continue;
            }

            Checkpoint("Import media");
            var item = new MediaItem { Id = _project.NewId("m"), Path = path, Kind = kind, Info = info };
            _project.Media.Add(item);
            if (_matchFirstClip && kind == MediaKind.Video)
            {
                _matchFirstClip = false;
                Edits.ApplySettings(_project, Edits.MatchMedia(_project.Settings, info));
                SetStatus($"Project format set from {item.FileName}: {_project.Settings.Width}×{_project.Settings.Height} @ {Dialogs.ProjectSettingsDialog.FormatFps(_project.Settings.Fps)} fps"
                          + (info.IsVariableFrameRate ? " (variable frame rate source – kept the project frame rate)" : ""));
            }
            else SetStatus($"Imported {item.FileName}.");
            ProjectChanged();
            SelectMedia(item.Id);
            _ = MeasureAsync(item);
        }
    }

    private void MeasureUnmeasured()
    {
        foreach (var m in _project.Media.ToList())
            if (!m.IsMeasured(_project.Settings.Fps) && File.Exists(m.Path)) _ = MeasureAsync(m);
    }

    /// <summary>Gets the exact frame count by opening the normalized source (FFMS2 indexes here).</summary>
    private async Task MeasureAsync(MediaItem item)
    {
        if (item.Kind == MediaKind.Image) return;
        var fps = _project.Settings.Fps;
        _mediaStatus[item.Id] = ("Indexing…", false);
        RefreshBin();
        try
        {
            var g = ScriptGenerator.GenerateMediaPreview(_project, item, options: GeneratorOptions());
            string path = Path.Combine(_tempDir, $"measure_{item.Id}.avs");
            await File.WriteAllTextAsync(path, g.Text);
            var info = await _measurer.MeasureAsync(path);
            _mediaStatus.Remove(item.Id);
            if (_project.Settings.Fps != fps) return; // settings changed meanwhile; re-measured separately
            item.FrameCount = info.FrameCount;
            item.FrameCountFps = fps;

            // Segments added from the duration estimate may run past the real end.
            foreach (var seg in _project.Timeline.Main.Where(s => s.MediaId == item.Id))
            {
                if (seg.Out >= info.FrameCount) seg.Out = Math.Max(seg.In, info.FrameCount - 1);
            }
            RefreshAll();
            ScheduleRegenerate();
        }
        catch (Exception ex)
        {
            _mediaStatus[item.Id] = ("Can't load: " + FirstLine(ex.Message), true);
            RefreshBin();
        }
    }

    private static string FirstLine(string s) => s.Split('\n', 2)[0].Trim();

    // ---- Media bin ---------------------------------------------------------------------------------

    private void RefreshBin()
    {
        string? selected = (MediaList.SelectedItem as MediaRow)?.Id;
        _mediaRows.Clear();
        foreach (var m in _project.Media)
        {
            string details = m.Info?.ToString() ?? "";
            if (m.Kind == MediaKind.Image) details = $"image, {m.Info?.Width}×{m.Info?.Height}" + (m.Info?.HasAlpha == true ? ", alpha" : "");
            if (m.Info?.IsVariableFrameRate == true) details += " (variable frame rate)";
            if (m.FramesAt(_project.Settings.Fps) is int n) details += $"\n{(m.IsMeasured(_project.Settings.Fps) ? "" : "~")}{n} frames";
            var (status, error) = _mediaStatus.TryGetValue(m.Id, out var st) ? st : ("", false);
            int uses = _project.Timeline.Main.Count(s => s.MediaId == m.Id);
            if (status == "" && uses > 0) status = $"used {uses}×";
            _mediaRows.Add(new MediaRow(m.Id, m.FileName, details, status, error ? Brushes.Firebrick : Brushes.SteelBlue, m.Path));
        }
        if (selected != null) SelectMedia(selected);
    }

    private void SelectMedia(string id)
    {
        var row = _mediaRows.FirstOrDefault(r => r.Id == id);
        if (row != null) MediaList.SelectedItem = row;
    }

    private MediaItem? SelectedMedia => MediaList.SelectedItem is MediaRow r ? _project.FindMedia(r.Id) : null;

    private void OnMediaSelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshMediaInfo();

    private void OnMediaDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedMedia is { } m) ShowSource(m, null);
    }

    private void OnMediaShowSource(object sender, RoutedEventArgs e) => ShowSelectedSource();

    private Point _binDragStart;
    private void OnMediaMouseDown(object sender, MouseButtonEventArgs e) => _binDragStart = e.GetPosition(MediaList);

    private void OnMediaMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || SelectedMedia is not { } m) return;
        var d = e.GetPosition(MediaList) - _binDragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (e.OriginalSource is DependencyObject src && FindAncestor<ListBoxItem>(src) == null) return;
        DragDrop.DoDragDrop(MediaList, new DataObject(TimelineView.MediaDragFormat, m.Id), DragDropEffects.Copy);
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void OnAddSelectedMedia(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } m) { SetStatus("Select media in the bin first."); return; }
        AddToTimeline(m, 0, null);
    }

    private void OnMediaDroppedOnTimeline(string mediaId, int index)
    {
        if (_project.FindMedia(mediaId) is { } m) AddToTimeline(m, 0, null, index);
    }

    /// <summary>Adds a range of media after the selected segment (or at <paramref name="index"/>, or the end).</summary>
    private void AddToTimeline(MediaItem m, int @in, int? @out, int index = -1)
    {
        if (_mediaStatus.TryGetValue(m.Id, out var st) && st.Error)
        {
            SetStatus($"{m.FileName}: {st.Text}");
            return;
        }
        if (index < 0 && Timeline.SelectedIndex >= 0) index = Timeline.SelectedIndex + 1;
        Checkpoint("Add to timeline");
        var seg = Edits.AddSegment(_project, m, @in, @out, index);
        int idx = _project.Timeline.Main.IndexOf(seg);
        Timeline.SelectedIndex = idx;
        ProjectChanged();
        var (starts, _) = _project.Timeline.LayoutMain();
        SetStatus($"Added {m.FileName} [{seg.In}..{seg.Out}] at {Timecode.Format(_project.Settings.Fps.SecondsFor(starts[idx]))}.");
        if (_mode == PreviewMode.Timeline) _modeFrames[PreviewMode.Timeline] = starts[idx];
    }

    private void OnRemoveMedia(object sender, RoutedEventArgs e) => RemoveSelectedMedia();

    private void RemoveSelectedMedia()
    {
        if (SelectedMedia is not { } m) return;
        int uses = _project.Timeline.Main.Count(s => s.MediaId == m.Id);
        if (uses > 0 && MessageBox.Show(this, $"{m.FileName} is used by {uses} segment(s). Remove it and those segments?", "Remove media",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Checkpoint("Remove media");
        Edits.RemoveMedia(_project, m);
        if (_sourceMedia == m)
        {
            _sourceMedia = null;
            if (_mode == PreviewMode.Source) ShowTimeline();
        }
        ProjectChanged();
    }

    // ---- Source viewer ---------------------------------------------------------------------------------

    private void ShowSelectedSource()
    {
        var m = SelectedMedia ?? _sourceMedia;
        if (m == null)
        {
            SetStatus("Select media in the bin to view it.");
            SetMode(_mode);
            return;
        }
        ShowSource(m, m == _sourceMedia ? _sourceSegment : null);
    }

    private void EditSegmentInSource(int idx)
    {
        if (idx < 0 || idx >= _project.Timeline.Main.Count) return;
        var seg = _project.Timeline.Main[idx];
        if (_project.FindMedia(seg.MediaId) is { } m) ShowSource(m, seg);
    }

    private async void ShowSource(MediaItem m, Segment? segment, int keepFrame = -1)
    {
        Preview.Stop();
        bool sameMedia = _sourceMedia == m;
        _sourceMedia = m;
        _sourceSegment = segment;
        SetMode(PreviewMode.Source);
        _openTimelineScript = null;
        if (segment != null)
        {
            _markIn = segment.In;
            _markOut = segment.Out;
        }
        else if (!sameMedia)
        {
            _markIn = _markOut = null;
        }
        UpdateMarks();
        Preview.Badge = "Source: " + m.FileName + (segment != null ? "  (editing segment)" : "");
        SelectMedia(m.Id);

        var g = ScriptGenerator.GenerateMediaPreview(_project, m, segment?.Fit, GeneratorOptions());
        string path = Path.Combine(_tempDir, "source.avs");
        await File.WriteAllTextAsync(path, g.Text);
        int frame = keepFrame >= 0 ? keepFrame : segment?.In ?? (sameMedia ? _modeFrames[PreviewMode.Source] : 0);
        string? err = await Preview.OpenAsync(path, frame, $"Loading {m.FileName}… (first open may index the file)");
        if (_mode != PreviewMode.Source) return;
        if (err != null) SetStatus($"{m.FileName}: {FirstLine(err.Replace("Script error:", "").Trim())}");
        else if (Preview.Info is { } info && !m.IsMeasured(_project.Settings.Fps) && m.Kind != MediaKind.Image)
        {
            m.FrameCount = info.FrameCount;
            m.FrameCountFps = _project.Settings.Fps;
            RefreshBin();
        }
        UpdateMarks();
    }

    private void UpdateMarks()
    {
        Preview.SetMarks(_markIn, _markOut);
        int? len = _markIn != null || _markOut != null
            ? (_markOut ?? (Preview.Info?.FrameCount - 1 ?? 0)) - (_markIn ?? 0) + 1 : null;
        MarkText.Text = $"in {(_markIn?.ToString() ?? "start")}  out {(_markOut?.ToString() ?? "end")}" +
                        (len is int l && l > 0 ? $"  ({Timecode.Format(_project.Settings.Fps.SecondsFor(l))})" : "");
        UpdateSegmentButton.Visibility = _sourceSegment != null && _project.Timeline.Main.Contains(_sourceSegment)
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
        if (Preview.Info == null || _mode != PreviewMode.Source) return null;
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
        if (_sourceSegment == null || SourceRange() is not { } r || !_project.Timeline.Main.Contains(_sourceSegment)) return;
        Checkpoint("Change segment range");
        _sourceSegment.In = r.In;
        _sourceSegment.Out = r.Out;
        Timeline.SelectedIndex = _project.Timeline.Main.IndexOf(_sourceSegment);
        ProjectChanged();
        SetStatus($"Segment set to [{r.In}..{r.Out}].");
    }

    private void OnEditSegmentInSource(object sender, RoutedEventArgs e) => EditSegmentInSource(Timeline.SelectedIndex);

    // ---- Timeline edits ------------------------------------------------------------------------------------

    private void Split()
    {
        int frame = Timeline.Playhead;
        if (!Edits.CanSplitAt(_project, frame))
        {
            SetStatus("Nothing to split here (the playhead is on a segment boundary or outside the timeline).");
            return;
        }
        Checkpoint("Split");
        var b = Edits.SplitAt(_project, frame)!;
        Timeline.SelectedIndex = _project.Timeline.Main.IndexOf(b);
        ProjectChanged();
    }

    private void OnSplit(object sender, RoutedEventArgs e) => Split();

    private void DeleteSelectedSegment()
    {
        int idx = Timeline.SelectedIndex;
        if (idx < 0) return;
        Checkpoint("Delete segment");
        _project.Timeline.Main.RemoveAt(idx);
        Timeline.SelectedIndex = Math.Min(idx, _project.Timeline.Main.Count - 1);
        ProjectChanged();
    }

    private void OnDeleteSegment(object sender, RoutedEventArgs e) => DeleteSelectedSegment();
}
