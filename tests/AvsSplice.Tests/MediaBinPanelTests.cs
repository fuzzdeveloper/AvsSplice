// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Preview;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class MediaBinPanelTests
{
    private sealed class Editor : IMediaBinEditor
    {
        public Project Project { get; } = new();
        public bool SimpleMode { get; set; }
        public bool FormatPending { get; set; }
        public (string Text, bool Error) Status { get; set; } = ("", false);
        public List<string> Requests { get; } = [];
        public (string Text, bool Error) MediaStatus(string id) => Status;
        public int Uses(MediaItem media) => 2;
        public void ImportMedia() => Requests.Add("import");
        public void AddSelectedMedia() => Requests.Add("add");
        public void AddSelectedAudio() => Requests.Add("audio");
        public void AddSelectedOverlay() => Requests.Add("overlay");
        public void ShowSelectedSource() => Requests.Add("source");
        public void ActivateSelectedMedia() => Requests.Add("activate");
        public void ReloadSelectedMedia() => Requests.Add("reload");
        public void RelinkSelectedMedia() => Requests.Add("relink");
        public void LocateMissingMedia() => Requests.Add("missing");
        public void RemoveSelectedMedia() => Requests.Add("remove");
        public void ReplaceAudio(string mediaId, string? audioId) => Requests.Add($"replace:{mediaId}:{audioId}");
    }

    private static MediaItem Media(string id, MediaKind kind = MediaKind.Video) => new()
    {
        Id = id, Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + "_" + id + ".mp4"), Kind = kind,
        Info = new MediaInfo { HasVideo = kind != MediaKind.Audio, HasAudio = kind != MediaKind.Image, Width = 64, Height = 32 },
    };
    private static T Find<T>(MediaBinPanel bin, string name) => (T)bin.FindName(name);
    private static void Invoke(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private static void Context(MediaBinPanel bin) => Invoke(bin, "OnMediaContextMenuOpening", bin, null);
    private static void Replacements(MediaBinPanel bin) =>
        Find<MenuItem>(bin, "ReplaceAudioMenu").RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

    [Fact]
    public void StandaloneControlLoadsLocalResourcesWithoutEditor() => OnSta(() =>
    {
        var bin = new MediaBinPanel();
        bin.Refresh();
        bin.ApplyPresentation();
        bin.ClearSelection();
        Assert.Empty(Find<ListBox>(bin, "MediaList").Items);
        Assert.NotNull(Find<Button>(bin, "AddMediaButton").Style);
        Assert.NotNull(bin.FindResource("DarkAccent"));
    });

    [Fact]
    public void RefreshPreservesRowsAndSelectionWithoutIntermediateNotifications() => OnSta(() =>
    {
        var editor = new Editor { Status = ("", false) };
        var a = Media("a");
        var b = Media("b");
        editor.Project.Media.AddRange([a, b]);
        var bin = new MediaBinPanel();
        bin.Attach(editor);
        bin.Refresh();
        var list = Find<ListBox>(bin, "MediaList");
        var row = (MediaRow)list.Items[0];
        int changes = 0;
        bin.SelectionChanged += () => changes++;
        bin.SelectMedia(a.Id);
        Assert.Equal(1, changes);
        Assert.Equal("used 2×", row.Status);
        a.Path += ".new";
        editor.Status = ("failed", true);
        bin.Refresh();
        Assert.Same(row, list.Items[0]);
        Assert.Same(row, list.SelectedItem);
        Assert.Equal(a.FileName, row.Title);
        Assert.Equal(a.Path, row.Path);
        Assert.Equal("failed", row.Status);
        Assert.Equal(((SolidColorBrush)bin.FindResource("DarkError")).Color, ((SolidColorBrush)row.StatusBrush).Color);
        editor.Project.Media.Reverse();
        bin.Refresh();
        Assert.Equal(a.Id, bin.SelectedMediaId);
        Assert.Equal(1, changes); // No transient clear/reselect notifications while rebuilding.
        bin.ClearSelection(notify: false);
        Assert.Null(bin.SelectedMediaId);
        Assert.Equal(1, changes);
        bin.SelectMedia(a.Id);
        editor.Project.Media.Remove(a);
        bin.Refresh();
        Assert.Null(bin.SelectedMediaId);
        Assert.Equal(2, changes);
    });

    [Fact]
    public void ContextMenuTracksMissingFilesKindsModeAndPendingFormat() => OnSta(() =>
    {
        string file = Path.GetTempFileName();
        try
        {
            var editor = new Editor();
            var video = Media("video");
            video.Path = file;
            var audio = Media("audio", MediaKind.Audio);
            editor.Project.Media.AddRange([video, audio, Media("missing")]);
            var bin = new MediaBinPanel();
            bin.Attach(editor);
            bin.Refresh();
            bin.SelectMedia(video.Id);
            Context(bin);
            Assert.True(Find<MenuItem>(bin, "ReloadMediaMenu").IsEnabled);
            Assert.Equal("Replace file…", Find<MenuItem>(bin, "RelinkMediaMenu").Header);
            Assert.Equal(Visibility.Visible, Find<MenuItem>(bin, "AddAsAudioMenu").Visibility);
            Assert.Equal("Locate all missing media (2)…", Find<MenuItem>(bin, "LocateMissingMediaMenu").Header);
            Assert.Equal(Visibility.Visible, Find<MenuItem>(bin, "LocateMissingMediaMenu").Visibility);
            bin.SelectMedia(audio.Id);
            Context(bin);
            Assert.Equal("Locate file…", Find<MenuItem>(bin, "RelinkMediaMenu").Header);
            Assert.False(Find<MenuItem>(bin, "ReloadMediaMenu").IsEnabled);
            Assert.False(Find<MenuItem>(bin, "AddAsOverlayMenu").IsEnabled);
            Assert.False(Find<MenuItem>(bin, "ReplaceAudioMenu").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Find<MenuItem>(bin, "AddAsAudioMenu").Visibility);
            editor.SimpleMode = editor.FormatPending = true;
            bin.ApplyPresentation();
            Context(bin);
            Assert.False(Find<Button>(bin, "AddMediaButton").IsEnabled);
            Assert.False(Find<MenuItem>(bin, "AddToTimelineMenu").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Find<MenuItem>(bin, "AddAsOverlayMenu").Visibility);
            editor.SimpleMode = editor.FormatPending = false;
            editor.Project.Media.RemoveAt(2);
            bin.Refresh();
            Context(bin);
            Assert.True(Find<Button>(bin, "AddMediaButton").IsEnabled);
            Assert.Equal(Visibility.Visible, Find<MenuItem>(bin, "AddAsOverlayMenu").Visibility);
            Assert.Equal(Visibility.Collapsed, Find<MenuItem>(bin, "LocateMissingMediaMenu").Visibility);
        }
        finally { File.Delete(file); }
    });

    [Fact]
    public void AudioReplacementMenuCapturesMediaIdsAndEscapesFileNames() => OnSta(() =>
    {
        var editor = new Editor();
        var video = Media("video");
        var audio = Media("audio", MediaKind.Audio);
        video.AudioReplacementId = audio.Id;
        editor.Project.Media.AddRange([video, audio, Media("image", MediaKind.Image)]);
        var bin = new MediaBinPanel();
        bin.Attach(editor);
        bin.Refresh();
        bin.SelectMedia(video.Id);
        Replacements(bin);
        var items = Find<MenuItem>(bin, "ReplaceAudioMenu").Items.OfType<MenuItem>().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(audio.FileName.Replace("_", "__"), items[1].Header);
        Assert.True(items[1].IsChecked);
        Assert.False(items[0].IsChecked);
        bin.SelectMedia(audio.Id);
        Click(items[1]);
        Click(items[0]);
        Assert.Equal(["replace:video:audio", "replace:video:"], editor.Requests);
    });

    [Fact]
    public void ButtonsAndContextMenuForwardEditorOperations() => OnSta(() =>
    {
        var editor = new Editor();
        var bin = new MediaBinPanel();
        bin.Attach(editor);
        Find<Button>(bin, "ImportButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Find<Button>(bin, "AddMediaButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var context = Find<ListBox>(bin, "MediaList").ContextMenu;
        Click(context.Items.OfType<MenuItem>().First());
        foreach (string name in new[] { "AddAsAudioMenu", "AddAsOverlayMenu", "ReloadMediaMenu", "RelinkMediaMenu", "LocateMissingMediaMenu" })
            Click(Find<MenuItem>(bin, name));
        Click(context.Items.OfType<MenuItem>().Last());
        Invoke(bin, "OnMediaDoubleClick", bin, null);
        Assert.Equal(["import", "add", "source", "audio", "overlay", "reload", "relink", "missing", "remove", "activate"], editor.Requests);
    });

    [Fact]
    public void FilterBoxNarrowsRowsByNameAndSurvivesRefresh() => OnSta(() =>
    {
        var editor = new Editor();
        var alpha = Media("alpha");
        var beta = Media("Beta");
        editor.Project.Media.AddRange([alpha, beta, Media("gamma")]);
        var bin = new MediaBinPanel();
        bin.Attach(editor);
        bin.Refresh();
        var filter = Find<TextBox>(bin, "FilterBox");
        var hint = Find<TextBlock>(bin, "FilterHint");
        var clear = Find<Button>(bin, "ClearFilterButton");
        var list = Find<ListBox>(bin, "MediaList");
        Assert.Equal(3, list.Items.Count);
        Assert.Equal(Visibility.Visible, hint.Visibility);
        Assert.Equal(Visibility.Collapsed, clear.Visibility);

        // Substring, case-insensitive, on the file name; surrounding blanks are ignored.
        filter.Text = "  et";
        var row = Assert.IsType<MediaRow>(Assert.Single(list.Items));
        Assert.Equal(beta.FileName, row.Title);
        Assert.Equal(Visibility.Collapsed, hint.Visibility);
        Assert.Equal(Visibility.Visible, clear.Visibility);

        // Refreshes while filtered update rows in place (identity kept for hover/drag/selection).
        editor.Status = ("failed", true);
        bin.Refresh();
        Assert.Same(row, Assert.Single(list.Items));
        Assert.Equal("failed", row.Status);
        editor.Project.Media.Add(Media("betatron"));
        bin.Refresh();
        Assert.Equal(2, list.Items.Count);

        filter.Text = "nomatch";
        Assert.Empty(list.Items);
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("", filter.Text);
        Assert.Equal(4, list.Items.Count);
        Assert.Equal(Visibility.Visible, hint.Visibility);
        Assert.Equal(Visibility.Collapsed, clear.Visibility);
    });

    [Fact]
    public void FilteringOutTheSelectionDeselectsWithoutNotificationsAndKeepsVisibleSelection() => OnSta(() =>
    {
        var editor = new Editor();
        var alpha = Media("alpha");
        var beta = Media("Beta");
        editor.Project.Media.AddRange([alpha, beta]);
        var bin = new MediaBinPanel();
        bin.Attach(editor);
        bin.Refresh();
        var filter = Find<TextBox>(bin, "FilterBox");
        int changes = 0;
        bin.SelectionChanged += () => changes++;

        // A selected row that stays visible keeps its selection through the filter change.
        bin.SelectMedia(beta.Id);
        filter.Text = "bet";
        Assert.Equal(beta.Id, bin.SelectedMediaId);
        Assert.Equal(1, changes);

        // Hiding the selected row drops the highlight silently (like a removed media item),
        // and clearing the filter shows every row but does not restore that selection.
        filter.Text = "alp";
        Assert.Null(bin.SelectedMediaId);
        bin.ClearFilter();
        Assert.Equal(2, Find<ListBox>(bin, "MediaList").Items.Count);
        Assert.Null(bin.SelectedMediaId);
        Assert.Equal(1, changes);

        // Escape clears a non-empty filter but is left to the window when the box is empty.
        filter.Text = "gam";
        var source = new HwndSource(0, 0, 0, 0, 0, "MediaBinFilterTests", IntPtr.Zero);
        try
        {
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            Invoke(bin, "OnFilterKeyDown", filter, escape);
            Assert.Equal("", filter.Text);
            Assert.True(escape.Handled);
            escape.Handled = false;
            Invoke(bin, "OnFilterKeyDown", filter, escape);
            Assert.False(escape.Handled);
        }
        finally { source.Dispose(); }
    });

    [Fact]
    public void WindowBoundaryAddsToOpenGroupAndUndoesWithoutOwningBinFields() => OnSta(() =>
    {
        var previousSettings = Tools.Settings;
        var window = new MainWindow();
        object Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        void Set(string name, object value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
        try
        {
            Set("_mode", PreviewMode.Source); // No preview startup or dialogs.
            var project = new Project();
            var media = Media("still", MediaKind.Image);
            project.Media.Add(media);
            project.Groups.Add(new Group { Id = "g" });
            project.Timeline.Main.Add(new Segment { GroupId = "g", In = 0, Out = 29 });
            Set("_project", project);
            ((TimelineView)window.FindName("Timeline")).Project = project;
            Invoke(window, "SetGroupPath", "g");
            Invoke(window, "RefreshAll");
            var bin = (MediaBinPanel)window.FindName("MediaBin");
            Assert.Null(window.FindName("MediaList"));
            bin.SelectMedia(media.Id);
            Find<Button>(bin, "AddMediaButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(project.Timeline.Main);
            Assert.Equal(media.Id, Assert.Single(project.Groups[0].Content.Main).MediaId);
            Assert.Equal(media.Id, bin.SelectedMediaId);
            Assert.Equal("Add to timeline", ((UndoHistory)Field("_history")).UndoLabel);
            Invoke(window, "Undo");
            var restored = (Project)Field("_project");
            Assert.Empty(restored.Groups[0].Content.Main);
            Assert.Equal(media.Id, bin.SelectedMediaId);

            // Picking unrelated timeline content drops the highlight silently: it must not
            // run the bin-selection callback and close/switch the current Source tab.
            Set("_sourceMedia", restored.Media[0]);
            var sourceTab = (TabItem)window.FindName("SourceTab");
            sourceTab.Visibility = Visibility.Visible;
            restored.Groups[0].Content.Texts.Add(new TextItem { Text = "Title", Length = 30 });
            ((TimelineView)window.FindName("Timeline")).AutomationSelect(new TimelineSel(TimelineItemKind.Text, 0), add: false);
            Assert.Null(bin.SelectedMediaId);
            Assert.Same(restored.Media[0], Field("_sourceMedia"));
            Assert.Equal(Visibility.Visible, sourceTab.Visibility);
        }
        finally
        {
            Tools.Settings = previousSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)Field("_measurer")).Dispose();
            ((System.Windows.Threading.DispatcherTimer)Field("_regenTimer")).Stop();
        }
    });

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA test timed out");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
