// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Controls;

/// <summary>The media bin's presentation, selection, context menus and drag initiation.</summary>
public partial class MediaBinPanel : UserControl
{
    private IMediaBinEditor? _editor;
    private IMediaBinEditor Editor => _editor ?? throw new InvalidOperationException("The media bin is not attached.");
    private readonly ObservableCollection<MediaRow> _mediaRows = [];
    private bool _refreshingBin;

    public MediaBinPanel()
    {
        InitializeComponent();
        MediaList.ItemsSource = _mediaRows;
        UpdateFilterPresentation();
    }

    internal void Attach(IMediaBinEditor editor)
    {
        _editor = editor;
        ApplyPresentation();
    }

    /// <summary>Only deliberate selection changes notify the editor, not row rebuilding.</summary>
    public event Action? SelectionChanged;
    public string? SelectedMediaId => (MediaList.SelectedItem as MediaRow)?.Id;
    public bool IsListFocused => Keyboard.FocusedElement == MediaList;
    private MediaItem? SelectedMedia => SelectedMediaId is { } id ? _editor?.Project.FindMedia(id) : null;

    internal void Refresh()
    {
        if (_editor == null) return;
        _refreshingBin = true;
        try { RebuildMediaRows(); }
        finally { _refreshingBin = false; }
        ApplyPresentation();
    }

    internal void ApplyPresentation()
    {
        if (_editor == null) return;
        AddMediaButton.IsEnabled = AddToTimelineMenu.IsEnabled = !Editor.FormatPending;
        AddAsOverlayMenu.Visibility = Editor.SimpleMode ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The bin's in-memory name filter. It is not part of the project (no undo step, not saved);
    /// New/Open clear it so a stale filter cannot hide a freshly opened project's media.
    /// </summary>
    public void ClearFilter() => FilterBox.Clear();

    public void SelectMedia(string id)
    {
        var row = _mediaRows.FirstOrDefault(r => r.Id == id);
        if (row != null) MediaList.SelectedItem = row;
    }

    public void ClearSelection(bool notify = true)
    {
        bool wasRefreshing = _refreshingBin;
        _refreshingBin |= !notify;
        try { MediaList.SelectedItem = null; }
        finally { _refreshingBin = wasRefreshing; }
    }

    private void OnMediaSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingBin) SelectionChanged?.Invoke();
    }

    /// <summary>The project's media narrowed by the name filter (the project list itself when empty).</summary>
    private List<MediaItem> VisibleMedia()
    {
        string filter = FilterBox.Text.Trim();
        if (filter.Length == 0) return Editor.Project.Media;
        return Editor.Project.Media.Where(m => MatchesFilter(m, filter)).ToList();
    }

    /// <summary>Case-insensitive match on the row title (the file name), not the path.</summary>
    private static bool MatchesFilter(MediaItem m, string filter) =>
        m.FileName.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnClearFilter(object sender, RoutedEventArgs e) => ClearFilter();

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        // Escape clears the filter; an empty box leaves Escape to the window (group close etc.).
        if (e.Key != Key.Escape || FilterBox.Text.Length == 0) return;
        e.Handled = true;
        ClearFilter();
    }

    private void ApplyFilter()
    {
        UpdateFilterPresentation();
        if (_editor == null) return;
        // A row disappearing (like a removed media item) clears its highlight without notifying
        // the editor, so switching the filter cannot bounce the Source tab.
        bool wasRefreshing = _refreshingBin;
        _refreshingBin = true;
        try { RebuildMediaRows(); }
        finally { _refreshingBin = wasRefreshing; }
        ApplyPresentation();
    }

    private void UpdateFilterPresentation()
    {
        bool empty = FilterBox.Text.Length == 0;
        FilterHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearFilterButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RebuildMediaRows()
    {
        // Replacing rows on every edit made WPF destroy the item under the mouse and cleared
        // its selection for a moment. Keep the same row objects while the ids are unchanged.
        var visible = VisibleMedia();
        bool sameIds = _mediaRows.Count == visible.Count;
        for (int i = 0; sameIds && i < _mediaRows.Count; i++)
            sameIds = _mediaRows[i].Id == visible[i].Id;

        if (!sameIds)
        {
            string? selected = (MediaList.SelectedItem as MediaRow)?.Id;
            _mediaRows.Clear();
            foreach (var m in visible)
            {
                var row = new MediaRow(m.Id);
                UpdateMediaRow(row, m);
                _mediaRows.Add(row);
            }
            if (selected != null) SelectMedia(selected);
            return;
        }

        for (int i = 0; i < visible.Count; i++) UpdateMediaRow(_mediaRows[i], visible[i]);
    }

    private void UpdateMediaRow(MediaRow row, MediaItem m)
    {
        string details = m.Info?.ToString() ?? "";
        if (m.IsScript) details = $"AviSynth script, {details}";
        if (m.Kind == MediaKind.Image) details = $"image, {m.Info?.Width}×{m.Info?.Height}" + (m.Info?.HasAlpha == true ? ", alpha" : "");
        if (m.FramesAt(Editor.Project.Settings.Fps) is int n) details += $"\n{(m.IsMeasured(Editor.Project.Settings.Fps) ? "" : "~")}{n} frames";
        var (status, error) = Editor.MediaStatus(m.Id);
        int uses = Editor.Uses(m);
        if (status == "" && uses > 0) status = $"used {uses}×";
        if (m.AudioReplacementId != null && Editor.Project.FindMedia(m.AudioReplacementId) is { } rep)
            status = (status.Length > 0 ? status + ", " : "") + $"audio from {rep.FileName}";
        row.Title = m.FileName;
        row.Details = details;
        row.Status = status;
        row.StatusBrush = (Brush)FindResource(error ? "DarkError" : "DarkAccent");
        row.Path = m.Path;
    }

    private void OnReplaceAudioMenuOpened(object sender, RoutedEventArgs e)
    {
        if (_editor == null) return;
        ReplaceAudioMenu.Items.Clear();
        var m = SelectedMedia;
        if (m == null || m.Kind != MediaKind.Video) return;
        void Add(string header, string? id, bool enabled = true)
        {
            var item = new MenuItem { Header = header.Replace("_", "__"), IsCheckable = true, IsChecked = m.AudioReplacementId == id, IsEnabled = enabled };
            item.Click += (_, _) => Editor.ReplaceAudio(m.Id, id);
            ReplaceAudioMenu.Items.Add(item);
        }
        Add(m.Info?.HasAudio == false ? "(none – silence)" : "(the file's own audio)", null);
        var others = Editor.Project.Media.Where(o => o != m && o.CanProvideAudio).ToList();
        if (others.Count > 0) ReplaceAudioMenu.Items.Add(new Separator());
        foreach (var o in others) Add(o.FileName, o.Id);
    }

    private void OnMediaContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_editor == null) return;
        var selected = SelectedMedia;
        ReplaceAudioMenu.IsEnabled = !Editor.FormatPending && selected is { Kind: MediaKind.Video };
        // Media file ▸: Reload reads the same file again; the next entry relinks this row and
        // renames itself; the last one (only when several files are missing, so it is never a
        // duplicate of the row command) relinks the whole bin from one folder.
        int missing = Editor.Project.Media.Count(m => !File.Exists(m.Path));
        bool batch = missing > 1;
        MediaFileMenu.IsEnabled = selected != null || batch;
        ReloadMediaMenu.IsEnabled = selected is { } media && File.Exists(media.Path);
        RelinkMediaMenu.IsEnabled = selected != null;
        RelinkMediaMenu.Header = selected is { } relink && !File.Exists(relink.Path) ? "Locate file…" : "Replace file…";
        LocateMissingMediaMenu.Visibility = batch ? Visibility.Visible : Visibility.Collapsed;
        LocateMissingMediaMenu.Header = $"Locate all missing media ({missing})…";
        AddToTimelineMenu.IsEnabled = AddAsAudioMenu.IsEnabled = !Editor.FormatPending;
        AddAsOverlayMenu.IsEnabled = !Editor.FormatPending && selected is { Kind: MediaKind.Video or MediaKind.Image };
        AddAsAudioMenu.Visibility = selected is { Kind: MediaKind.Video, CanProvideAudio: true } ? Visibility.Visible : Visibility.Collapsed;
        // Keep the submenu arrow: it is filled when opened.
        if (ReplaceAudioMenu.Items.Count == 0) ReplaceAudioMenu.Items.Add(new MenuItem { Header = "(none)" });
    }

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

    private void OnImport(object sender, RoutedEventArgs e) => _editor?.ImportMedia();
    private void OnAddSelectedMedia(object sender, RoutedEventArgs e) => _editor?.AddSelectedMedia();
    private void OnAddSelectedMediaAudio(object sender, RoutedEventArgs e) => _editor?.AddSelectedAudio();
    private void OnAddSelectedMediaOverlay(object sender, RoutedEventArgs e) => _editor?.AddSelectedOverlay();
    private void OnMediaShowSource(object sender, RoutedEventArgs e) => _editor?.ShowSelectedSource();
    private void OnMediaDoubleClick(object sender, MouseButtonEventArgs e) => _editor?.ActivateSelectedMedia();
    private void OnReloadMediaInfo(object sender, RoutedEventArgs e) => _editor?.ReloadSelectedMedia();
    private void OnLocateMedia(object sender, RoutedEventArgs e) => _editor?.RelinkSelectedMedia();
    private void OnLocateMissingMedia(object sender, RoutedEventArgs e) => _editor?.LocateMissingMedia();
    private void OnRemoveMedia(object sender, RoutedEventArgs e) => _editor?.RemoveSelectedMedia();
}
