// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Preview;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// The window's relink wiring: swapping a bin item's file updates the row and the project, is a
/// single undo step, and refuses files that cannot stand in for the item. STA, no dialogs and no
/// mouse gestures; the media items are stills so nothing starts probing or measuring.
/// </summary>
public class RelinkAppTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avsed-relink-app-" + Guid.NewGuid().ToString("N"));

    public RelinkAppTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch { /* the test process may still hold a file on slow machines */ }
    }

    private static object? Field(MainWindow w, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);

    private static object? Invoke(MainWindow w, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, args);

    private static Project ProjectOf(MainWindow w) => (Project)Field(w, "_project")!;

    private static UndoHistory HistoryOf(MainWindow w) => (UndoHistory)Field(w, "_history")!;

    private static TimelineView TimelineOf(MainWindow w) => (TimelineView)w.FindName("Timeline");

    private static string StatusOf(MainWindow w) => ((TextBlock)w.FindName("StatusText")).Text;

    private static List<MediaRow> RowsOf(MainWindow w) =>
        ((ListBox)((MediaBinPanel)w.FindName("MediaBin")).FindName("MediaList")).Items.Cast<MediaRow>().ToList();

    /// <summary>Swaps the project in without the window's normal open path (which opens the preview).</summary>
    private static void UseProject(MainWindow w, Project project)
    {
        typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, project);
        typeof(MainWindow).GetField("_mode", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(w, PreviewMode.Source);
        TimelineOf(w).Project = project;
    }

    private static void Touch(string path) => File.WriteAllText(path, "");

    private static MediaItem Still(string id, string path) =>
        new() { Id = id, Path = path, Kind = MediaKind.Image, Info = new MediaInfo { HasVideo = true, Width = 64, Height = 32 } };

    [Fact]
    public void ApplyRelink_SwapsTheFileAndIsOneUndoStep() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            string oldPath = Path.Combine(_root, "old.png");
            string newPath = Path.Combine(_root, "new.png");
            Touch(newPath);
            var project = new Project();
            var media = Still("m1", oldPath);
            project.Media.Add(media);
            project.Timeline.Overlays.Add(new OverlayItem { Id = "o1", Kind = OverlayKind.Media, MediaId = "m1", Start = 0, Length = 10 });
            UseProject(window, project);
            Invoke(window, "ProjectChanged", true);
            Assert.Equal("old.png", RowsOf(window)[0].Title);

            var info = new MediaInfo { HasVideo = true, Width = 640, Height = 480 };
            bool applied = (bool)Invoke(window, "ApplyRelink", media, newPath, info, MediaKind.Image, null, true)!;
            Assert.True(applied);
            Invoke(window, "ProjectChanged", true);

            Assert.Equal(newPath, media.Path);
            Assert.Same(info, media.Info);
            Assert.Same(media, project.FindMedia("m1"));
            Assert.Single(project.Timeline.Overlays);
            Assert.Equal("m1", project.Timeline.Overlays[0].MediaId);
            Assert.Equal("new.png", RowsOf(window)[0].Title);
            Assert.Equal(newPath, RowsOf(window)[0].Path);
            Assert.Equal("Locate media", HistoryOf(window).UndoLabel);

            Invoke(window, "Undo");
            project = ProjectOf(window);
            Assert.Equal(oldPath, project.Media[0].Path);
            Assert.Equal("old.png", RowsOf(window)[0].Title);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void ApplyRelink_RefusesAnotherKindAndAFileThatIsAlreadyInTheProject() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            string oldPath = Path.Combine(_root, "old.png");
            string otherPath = Path.Combine(_root, "other.png");
            string videoPath = Path.Combine(_root, "video.mp4");
            Touch(otherPath);
            Touch(videoPath);
            var project = new Project();
            var media = Still("m1", oldPath);
            var other = Still("m2", otherPath);
            project.Media.Add(media);
            project.Media.Add(other);
            UseProject(window, project);

            // A video file cannot stand in for a still: overlays and clips would change meaning.
            bool applied = (bool)Invoke(window, "ApplyRelink", media, videoPath,
                new MediaInfo { HasVideo = true }, MediaKind.Video, null, true)!;
            Assert.False(applied);
            Assert.Equal(oldPath, media.Path);
            Assert.Contains("Import", StatusOf(window));
            Assert.Null(HistoryOf(window).UndoLabel);

            // Pointing two bin rows at one file would give the project two ids for one file.
            applied = (bool)Invoke(window, "ApplyRelink", media, otherPath,
                new MediaInfo { HasVideo = true, Width = 64, Height = 32 }, MediaKind.Image, null, true)!;
            Assert.False(applied);
            Assert.Equal(oldPath, media.Path);
            Assert.Contains("already in the project", StatusOf(window));
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void MissingWithFileInFolder_MatchesOnlyMissingItemsByName() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            string folder = Path.Combine(_root, "moved");
            Directory.CreateDirectory(folder);
            string presentPath = Path.Combine(_root, "present.png");
            Touch(presentPath);
            Touch(Path.Combine(folder, "found.png"));
            Touch(Path.Combine(folder, "taken.png"));
            var project = new Project();
            project.Media.Add(Still("present", presentPath));
            project.Media.Add(Still("found", Path.Combine(_root, "gone", "found.png")));
            project.Media.Add(Still("absent", Path.Combine(_root, "gone", "absent.png")));
            project.Media.Add(Still("taken", Path.Combine(folder, "taken.png")));
            UseProject(window, project);

            var matched = window.MissingWithFileInFolder(folder);

            Assert.Equal(new[] { "found" }, matched.Select(m => m.Id));
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    private static void Cleanup(MainWindow window)
    {
        ((PreviewPanel)window.FindName("Preview")).Shutdown();
        ((IDisposable)typeof(MainWindow).GetField("_measurer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!).Dispose();
    }

    /// <summary>WPF needs STA. These tests call window methods, never mouse gestures or file dialogs.</summary>
    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA test timed out");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
