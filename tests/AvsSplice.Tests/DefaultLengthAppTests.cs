// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Preview;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// Text, boxes and blur boxes take their initial length from the project's default content
/// length (Project settings), like still images and blank clips. STA, no dialogs or drags.
/// </summary>
public class DefaultLengthAppTests
{
    private static object? Field(MainWindow w, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);

    private static void SetField(MainWindow w, string name, object? value) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, value);

    private static object? Invoke(MainWindow w, string name, params object?[] args) =>
        typeof(MainWindow).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.Name == name && m.GetParameters().Length == args.Length)
            .Invoke(w, args);

    private static void UseProject(MainWindow w, Project project)
    {
        SetField(w, "_project", project);
        SetField(w, "_mode", PreviewMode.Source);
        SetField(w, "_matchFirstClip", false);
        ((TimelineView)w.FindName("Timeline")).Project = project;
    }

    [Fact]
    public void NewTextBoxAndBlur_UseTheDefaultContentLength() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            var project = new Project();
            project.Settings.DefaultImageFrames = 75;
            UseProject(window, project);

            Invoke(window, "AddText");
            Invoke(window, "AddBox");
            Invoke(window, "AddBlur");

            var text = Assert.Single(project.Timeline.Texts);
            Assert.Equal(75, text.Length);
            Assert.Equal(2, project.Timeline.Overlays.Count);
            Assert.All(project.Timeline.Overlays, o => Assert.Equal(75, o.Length));

            project.Settings.DefaultImageFrames = 300;
            Invoke(window, "AddText");
            Invoke(window, "AddBox");
            Invoke(window, "AddBlur");

            Assert.Equal(new[] { 75, 300 }, project.Timeline.Texts.Select(t => t.Length));
            Assert.Equal(new[] { 75, 75, 300, 300 }, project.Timeline.Overlays.Select(o => o.Length));
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void BlankClipMenusAndInspectorUseTheNewName() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            ((AppSettings)Field(window, "_settings")!).SimpleMode = false;
            var project = new Project();
            UseProject(window, project);
            Assert.Equal("Add _blank clip", ((System.Windows.Controls.MenuItem)window.FindName("EditAddBlankClip")).Header);
            Assert.Equal("_Blank clip", ((System.Windows.Controls.MenuItem)window.FindName("AddMenuBlank")).Header);
            // Populate via Core: the shell add command opens preview asynchronously.
            Edits.AddBlankClip(project);
            ((TimelineView)window.FindName("Timeline")).SelectedIndex = 0;
            var inspector = (InspectorPanel)window.FindName("Inspector");
            inspector.RefreshInspector();
            Assert.Equal("(blank clip)", ((System.Windows.Controls.TextBlock)inspector.FindName("SegMedia")).Text);
            Assert.Equal(System.Windows.Visibility.Visible, ((System.Windows.FrameworkElement)inspector.FindName("SegBlankColor")).Visibility);
            Assert.Equal("Duration of the blank clip", ((System.Windows.Controls.TextBox)inspector.FindName("SegLength")).ToolTip);
        }
        finally
        {
            Cleanup(window);
            ((System.Windows.Threading.DispatcherTimer)Field(window, "_regenTimer")!).Stop();
            Tools.Settings = previousTools;
        }
    });

    [Theory]
    [InlineData(false, 75)]
    [InlineData(true, 300)]
    public void AddEmptyGroupUsesCurrentTimelineDefaultLengthAndUndo(bool nested, int frames) => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            ((AppSettings)Field(window, "_settings")!).SimpleMode = false;
            var project = new Project();
            UseProject(window, project);
            var timeline = (TimelineView)window.FindName("Timeline");
            var target = project.Timeline;
            if (nested)
            {
                var parent = Edits.AddEmptyGroup(project);
                target = project.FindGroup(parent.GroupId)!.Content;
                Invoke(window, "SetGroupPath", parent.GroupId!);
                timeline.Context = target;
            }
            var before = Edits.AddBlankClip(project, 10, timeline: target);
            var after = Edits.AddBlankClip(project, 20, timeline: target);
            project.Settings.DefaultImageFrames = frames;
            timeline.SelectedIndex = 0;
            string original = ProjectFile.Serialize(project);
            Invoke(window, "AddEmptyGroup");
            Assert.Equal(3, target.Main.Count);
            Assert.Same(before, target.Main[0]);
            Assert.Same(after, target.Main[2]);
            var added = target.Main[1];
            Assert.True(added.IsGroup);
            Assert.Equal(frames, added.Length);
            Assert.Empty(project.FindGroup(added.GroupId)!.Content.Main);
            Assert.Equal(1, timeline.SelectedIndex);
            Assert.Equal(original, ProjectFile.Serialize(((UndoHistory)Field(window, "_history")!).Undo(project)!));
            var menu = (System.Windows.Controls.ContextMenu)window.FindName("AddMenu");
            Assert.Same(window.FindName("AddMenuEmptyGroup"), menu.Items[menu.Items.Count - 1]);
            Assert.Same(window.FindName("AddMenuBlur"), menu.Items[menu.Items.Count - 2]);
            var edit = (System.Windows.Controls.MenuItem)window.FindName("EditAddEmptyGroup");
            var editItems = System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(edit).Items;
            Assert.Same(window.FindName("EditAddBlur"), editItems[editItems.IndexOf(edit) - 1]);
        }
        finally
        {
            Cleanup(window);
            ((System.Windows.Threading.DispatcherTimer)Field(window, "_regenTimer")!).Stop();
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void EmptyGroupAddIsAdvancedOnly() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            var settings = (AppSettings)Field(window, "_settings")!;
            var project = new Project();
            UseProject(window, project);
            foreach (bool simple in new[] { false, true, false })
            {
                settings.SimpleMode = simple;
                Invoke(window, "ApplySimpleMode");
                foreach (string name in new[] { "EditAddEmptyGroup", "AddMenuEmptyGroup" })
                {
                    var item = (System.Windows.Controls.MenuItem)window.FindName(name);
                    Assert.Equal(simple ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible, item.Visibility);
                    Assert.Equal(!simple, item.IsEnabled);
                }
                if (simple)
                {
                    Invoke(window, "AddEmptyGroup");
                    Assert.Empty(project.Groups);
                    Assert.Empty(project.Timeline.Main);
                }
            }
        }
        finally
        {
            Cleanup(window);
            ((System.Windows.Threading.DispatcherTimer)Field(window, "_regenTimer")!).Stop();
            Tools.Settings = previousTools;
        }
    });

    private static void Cleanup(MainWindow window)
    {
        ((PreviewPanel)window.FindName("Preview")).Shutdown();
        ((IDisposable)typeof(MainWindow).GetField("_measurer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!).Dispose();
    }

    /// <summary>WPF needs STA. This test calls window methods and never simulates mouse gestures.</summary>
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
