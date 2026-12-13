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

public class PlayheadTrimAppTests
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object Field(MainWindow window, string name) => typeof(MainWindow).GetField(name, Private)!.GetValue(window)!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ButtonsAreInOrderAndEachTrimIsOneUndoStep(bool before) => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            var project = new Project();
            project.Timeline.Main.Add(new Segment { Id = "s", BlankColor = 0, In = 10, Out = 29 });
            typeof(MainWindow).GetField("_project", Private)!.SetValue(window, project);
            // Keep preview regeneration off; raising a button still edits the timeline playhead,
            // not the Source preview's position. No native playback or UI gestures are required.
            typeof(MainWindow).GetField("_mode", Private)!.SetValue(window, PreviewMode.Source);
            typeof(MainWindow).GetField("_matchFirstClip", Private)!.SetValue(window, false);
            var timeline = (TimelineView)window.FindName("Timeline");
            timeline.Project = project;
            timeline.Playhead = 7;
            var split = (Button)window.FindName("SplitButton");
            var trimBefore = (Button)window.FindName("TrimBeforeButton");
            var trimAfter = (Button)window.FindName("TrimAfterButton");
            var group = (FrameworkElement)window.FindName("GroupButton");
            var bar = (StackPanel)split.Parent;
            Assert.Equal(bar.Children.IndexOf(split) + 1, bar.Children.IndexOf(trimBefore));
            Assert.Equal(bar.Children.IndexOf(trimBefore) + 1, bar.Children.IndexOf(trimAfter));
            Assert.Equal(bar.Children.IndexOf(trimAfter) + 1, bar.Children.IndexOf(group));
            Assert.Equal("Trim before [Q]", trimBefore.Content);
            Assert.Equal("Trim after [W]", trimAfter.Content);

            (before ? trimBefore : trimAfter).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(before ? 13 : 8, project.Timeline.LayoutMain().Length);
            Assert.Equal(before ? 0 : 7, timeline.Playhead);
            var history = (UndoHistory)Field(window, "_history");
            Assert.Equal(before ? "Trim before" : "Trim after", history.UndoLabel);
            var step = history.UndoWithContext(project)!;
            Assert.Equal(7, step.View.Playhead);
            Assert.Equal(20, step.Project.Timeline.LayoutMain().Length);
            Assert.False(history.CanUndo);
            var redo = history.RedoWithContext(step.Project)!;
            Assert.Equal(before ? 13 : 8, redo.Project.Timeline.LayoutMain().Length);
        }
        finally
        {
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)Field(window, "_measurer")).Dispose();
            ((WaveformCache)Field(window, "_waveforms")).Dispose();
            ((System.Windows.Threading.DispatcherTimer)Field(window, "_regenTimer")).Stop();
            ((System.Windows.Threading.DispatcherTimer)Field(window, "_autosaveTimer")).Stop();
            Tools.Settings = previousTools;
        }
    });

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA test timed out");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
