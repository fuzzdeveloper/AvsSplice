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

public class SplitBySceneAppTests
{
    private static object? Field(MainWindow w, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);

    private static object? Invoke(MainWindow w, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, args);

    private static TimelineView TimelineOf(MainWindow w) => (TimelineView)w.FindName("Timeline");

    private static MenuItem SplitBySceneMenu(MainWindow w) =>
        (MenuItem)w.FindName("EditSplitByScene");

    private static void SetProject(MainWindow w, Project project)
    {
        typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, project);
        typeof(MainWindow).GetField("_mode", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(w, PreviewMode.Source);
        TimelineOf(w).Project = project;
    }

    [Fact]
    public void MenuItemIsEnabledOnlyForASelectedVideoClip() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            string video = Path.Combine(Path.GetTempPath(), "avsed-scene-" + Guid.NewGuid().ToString("N") + ".mp4");
            File.WriteAllBytes(video, []);
            try
            {
                var project = new Project();
                project.Media.Add(new MediaItem { Id = "video", Path = video, Kind = MediaKind.Video });
                project.Media.Add(new MediaItem { Id = "audio", Path = video, Kind = MediaKind.Audio });
                project.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "video", Out = 99 });
                project.Timeline.Main.Add(new Segment { Id = "s2", MediaId = "video", GroupId = "g", Out = 99 });
                project.Timeline.Main.Add(new Segment { Id = "s3", MediaId = "video", Out = 99, Loops = 2 });
                project.Timeline.Main.Add(new Segment { Id = "s4", BlankColor = 0, Out = 99 });
                project.Timeline.Main.Add(new Segment { Id = "s5", MediaId = "audio", Out = 99 });
                SetProject(window, project);
                var timeline = TimelineOf(window);
                timeline.Selection = TimelineSel.None;
                Invoke(window, "UpdateClipboardMenu");
                Assert.False(SplitBySceneMenu(window).IsEnabled);

                timeline.Selection = new TimelineSel(TimelineItemKind.Segment, 0);
                Invoke(window, "UpdateClipboardMenu");
                Assert.True(SplitBySceneMenu(window).IsEnabled);

                foreach (int i in new[] { 1, 2, 3, 4 })
                {
                    timeline.Selection = new TimelineSel(TimelineItemKind.Segment, i);
                    Invoke(window, "UpdateClipboardMenu");
                    Assert.False(SplitBySceneMenu(window).IsEnabled);
                }
            }
            finally { File.Delete(video); }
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
