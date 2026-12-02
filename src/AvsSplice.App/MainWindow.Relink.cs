using System.IO;
using System.Windows;
using AvsSplice.Core;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>
/// Media files that moved or were replaced. The bin's "Media file" submenu locates one item's
/// file (or swaps it for a newer encode), the bin-wide command matches every missing item by
/// file name in a chosen folder. Because everything references media by id, a relink only swaps
/// the item's path (<see cref="Edits.RelinkMedia"/>) and stores freshly probed details.
/// </summary>
public partial class MainWindow
{
    /// <summary>A file just probed for a relink: its details, the kind it stands for and, for scripts, its exact frame count.</summary>
    internal sealed record ProbedMedia(MediaInfo Info, MediaKind Kind, int? Frames);

    // ---- Single item: Locate file… / Replace file… ------------------------------------------

    private async void OnLocateMedia(object sender, RoutedEventArgs e) => await LocateMediaAsync(promptSiblings: true);

    /// <summary>
    /// Asks for the file that stands in for the selected bin item (the file itself when it is
    /// missing, another encode when it exists), probes it and applies the relink.
    /// </summary>
    private async Task LocateMediaAsync(bool promptSiblings)
    {
        if (SelectedMedia is not { } m) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Locate “{m.FileName}”",
            Filter = MediaFileFilter,
            CheckFileExists = true,
            FileName = m.FileName,
            InitialDirectory = FolderOf(m.Path) ?? (_projectPath != null ? Path.GetDirectoryName(_projectPath) : null)
                ?? (_project.Media.FirstOrDefault(x => File.Exists(x.Path)) is { } first ? Path.GetDirectoryName(first.Path) : null),
        };
        if (dlg.ShowDialog(this) != true) return;
        string path = Path.GetFullPath(dlg.FileName);
        if (!AcceptedFile(path)) return;

        var project = _project;
        SetStatus($"Reading {Path.GetFileName(path)}…");
        var probed = await ProbeForRelinkAsync(path);
        if (probed == null || !ReferenceEquals(project, _project) || !_project.Media.Contains(m)) return;

        if (!ApplyRelink(m, path, probed.Info, probed.Kind, probed.Frames)) return;
        // RefreshBin follows ProjectChanged; MeasureAsync gets the exact count and clamps ranges.
        ProjectChanged();
        ReopenSourceIfShowing(m);
        MeasureIfNeeded(m);
        SelectMedia(m.Id);
        SetStatus($"“{m.FileName}” now points at {path}.");
        if (promptSiblings) await OfferSiblingsAsync(path);
    }

    // ---- All missing items: Locate missing media… ------------------------------------------

    private async void OnLocateMissingMedia(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Locate missing media – choose the folder that now holds the files",
        };
        if (dlg.ShowDialog(this) != true) return;
        await LocateMissingInFolderAsync(dlg.FolderName);
    }

    /// <summary>
    /// After a manual locate: if the chosen folder also holds files for other missing bin items,
    /// offers to relink those too (one confirmation for the whole group).
    /// </summary>
    private async Task OfferSiblingsAsync(string locatedPath)
    {
        string folder = Path.GetDirectoryName(locatedPath)!;
        var others = MissingWithFileInFolder(folder);
        if (others.Count > 0) await LocateMissingInFolderAsync(folder, others);
    }

    /// <summary>
    /// Missing bin items whose file name exists in <paramref name="folder"/> and is not already
    /// used by another row. Exact names only (no recursion, no near-matches): a batch locate must
    /// never guess, because a wrong file silently replaces every clip that uses the item.
    /// </summary>
    internal List<MediaItem> MissingWithFileInFolder(string folder)
    {
        var found = new List<MediaItem>();
        foreach (var m in _project.Media)
        {
            if (string.IsNullOrWhiteSpace(m.Path) || File.Exists(m.Path)) continue;
            string candidate = Path.Combine(folder, m.FileName);
            if (!File.Exists(candidate)) continue;
            if (_project.Media.Any(o => o != m && SameFilePath(o.Path, candidate))) continue;
            found.Add(m);
        }
        return found;
    }

    /// <summary>
    /// Relinks every missing item whose file name sits in <paramref name="folder"/> (optionally
    /// only those in <paramref name="only"/>), after one confirmation listing the matches. Items
    /// of another kind and files that fail to probe are skipped and named in the summary.
    /// </summary>
    private async Task LocateMissingInFolderAsync(string folder, IReadOnlyCollection<MediaItem>? only = null)
    {
        var project = _project;
        var candidates = MissingWithFileInFolder(folder);
        if (only != null) candidates = candidates.Where(only.Contains).ToList();
        int missing = _project.Media.Count(m => !File.Exists(m.Path));
        if (candidates.Count == 0)
        {
            SetStatus($"No missing media file was found in {folder}.");
            return;
        }

        string names = string.Join(", ", candidates.Select(c => c.FileName));
        if (names.Length > 400) names = names[..400] + "…";
        if (MessageBox.Show(this,
                $"Found {candidates.Count} of {missing} missing file(s) in {folder}:\n\n{names}\n\nLocate them?",
                "Locate missing media", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        // Probe everything first, so the batch is one undo step that always changes something and
        // the files are read while the project is still untouched.
        SetStatus($"Reading {candidates.Count} media file(s)…");
        var failed = new List<string>();
        var usable = new List<(MediaItem Media, string Path, ProbedMedia Probed)>();
        foreach (var m in candidates)
        {
            if (!ReferenceEquals(project, _project)) return;
            string path = Path.Combine(folder, m.FileName);
            if (!AcceptedFile(path)) { failed.Add(m.FileName); continue; }
            var probed = await ProbeForRelinkAsync(path);
            if (probed == null || !ReferenceEquals(project, _project) || !_project.Media.Contains(m))
            {
                failed.Add(m.FileName);
                continue;
            }
            if (probed.Kind != m.Kind) { failed.Add(m.FileName); continue; }
            usable.Add((m, path, probed));
        }

        var relinked = new List<MediaItem>();
        if (usable.Count > 0)
        {
            Checkpoint("Locate missing media");
            foreach (var (m, path, probed) in usable)
                if (ApplyRelink(m, path, probed.Info, probed.Kind, probed.Frames, checkpoint: false)) relinked.Add(m);
            ProjectChanged();
            foreach (var m in relinked) { MeasureIfNeeded(m); ReopenSourceIfShowing(m); }
        }

        int done = relinked.Count;
        int left = _project.Media.Count(m => !File.Exists(m.Path));
        string skipped = failed.Count > 0 ? $" Could not use: {string.Join(", ", failed)}." : "";
        if (done == 0) SetStatus($"Nothing was located; {left} media file(s) still missing.{skipped}");
        else if (left == 0) SetStatus($"Located {done} media file(s); every file is in place again.");
        else SetStatus($"Located {done} media file(s); {left} still missing.{skipped}");
    }

    // ---- Relink plumbing ------------------------------------------------------------------

    /// <summary>
    /// Swaps the item's file and stores the details that were just probed. Returns false without
    /// touching the project when the file cannot stand in for the item (a different kind of media,
    /// a file another bin row already uses, or the item's current file).
    /// </summary>
    private bool ApplyRelink(MediaItem m, string path, MediaInfo info, MediaKind kind, int? frames = null, bool checkpoint = true)
    {
        if (!_project.Media.Contains(m)) return false;
        string name = Path.GetFileName(path);
        if (kind != m.Kind)
        {
            SetStatus($"{name} is {KindName(kind)} and “{m.FileName}” is {KindName(m.Kind)}. Import the file instead of relinking.");
            return false;
        }
        if (_project.Media.Any(o => o != m && SameFilePath(o.Path, path)))
        {
            SetStatus($"{name} is already in the project.");
            return false;
        }
        if (SameFilePath(m.Path, path))
        {
            SetStatus($"{name} is already this item's file. Use Reload media info to read it again.");
            return false;
        }
        if (checkpoint) Checkpoint(File.Exists(m.Path) ? "Replace media" : "Locate media");
        Edits.RelinkMedia(_project, m, path);
        m.Info = info;
        m.CaptureFileStamp(path);
        if (frames is int count && m.Kind != MediaKind.Image && info.Fps == _project.Settings.Fps)
        {
            m.FrameCount = count;
            m.FrameCountFps = info.Fps;
        }
        _mediaStatus.Remove(m.Id);
        _openTimelineScript = null;
        return true;
    }

    /// <summary>Gets the new file's exact frame count and clamps ranges past its end, like an import.</summary>
    private void MeasureIfNeeded(MediaItem m)
    {
        if (m.Kind != MediaKind.Image && !m.IsMeasured(_project.Settings.Fps)) _ = MeasureAsync(m);
    }

    /// <summary>Reopens the source viewer when the item it shows is the one that just changed.</summary>
    private void ReopenSourceIfShowing(MediaItem m)
    {
        if (_sourceMedia == m && _mode == PreviewMode.Source)
            ShowSource(m, _sourceSegment, keepFrame: Preview.CurrentFrame);
    }

    /// <summary>Probes a candidate file the same way an import would.</summary>
    private async Task<ProbedMedia?> ProbeForRelinkAsync(string path)
    {
        string name = Path.GetFileName(path);
        try
        {
            if (MediaItem.IsScriptPath(path))
            {
                var avs = await _measurer.MeasureAsync(path);
                if (!avs.HasVideo || avs.FrameCount <= 0 || avs.Fps <= 0)
                {
                    SetStatus($"{name} must return a clip with video frames.");
                    return null;
                }
                return new ProbedMedia(MediaInfoFromScript(avs), MediaKind.Video, avs.FrameCount);
            }
            if (Tools.Ffprobe is not { } ffprobe)
            {
                SetStatus("ffprobe.exe was not found. Set its location in File → Options.");
                return null;
            }
            var info = await new MediaProber(ffprobe).ProbeAsync(path);
            var kind = MediaProber.GuessKind(path, info);
            if (kind != MediaKind.Audio && !info.HasVideo || kind == MediaKind.Audio && !info.HasAudio)
            {
                SetStatus($"{name} has no usable video or audio stream.");
                return null;
            }
            return new ProbedMedia(info, kind, null);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not read {name}: {FirstLine(ex.Message)}");
            return null;
        }
    }

    /// <summary>Rejects files a bin item must not point at, before anything changes.</summary>
    private bool AcceptedFile(string path)
    {
        if (Path.GetExtension(path).Equals(".avsi", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus($"{Path.GetFileName(path)} is a script library. Choose an .avs file that returns a video clip, or the media file itself.");
            return false;
        }
        if (MediaItem.IsScriptPath(path) && IsOwnGeneratedScript(path))
        {
            SetStatus("Can't point a bin item at this project's own generated script.");
            return false;
        }
        return true;
    }

    private static string KindName(MediaKind kind) =>
        kind == MediaKind.Audio ? "audio-only" : kind == MediaKind.Image ? "a still image" : "a video";

    private static bool SameFilePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; } // a malformed saved path is simply not a match
    }

    /// <summary>The item's folder when it still exists, else null (the dialog picks another start).</summary>
    private static string? FolderOf(string path)
    {
        try { return Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir && Directory.Exists(dir) ? dir : null; }
        catch (Exception) { return null; }
    }
}
