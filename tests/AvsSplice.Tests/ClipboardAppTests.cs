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
/// The window-level clipboard wiring: the menu follows the selection and clipboard, a paste is one
/// undo step and the clipboard survives opening another project. STA, but no mouse gestures; the
/// projects are text/box only so no preview or waveform work is started.
/// </summary>
public class ClipboardAppTests
{
    private static object? Field(MainWindow w, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);

    private static object? Invoke(MainWindow w, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, args);

    private static Project ProjectOf(MainWindow w) => (Project)Field(w, "_project")!;

    private static UndoHistory HistoryOf(MainWindow w) => (UndoHistory)Field(w, "_history")!;

    private static TimelineClip? ClipboardOf(MainWindow w) => (TimelineClip?)Field(w, "_clipboard");

    private static TimelineView TimelineOf(MainWindow w) => (TimelineView)w.FindName("Timeline");

    private static string StatusOf(MainWindow w) => ((TextBlock)w.FindName("StatusText")).Text;

    /// <summary>
    /// Swaps the project without the window's normal open path (which opens the preview). Leaving
    /// the preview mode on Source keeps undo's ShowTimeline from regenerating a script here.
    /// </summary>
    private static void SetProject(MainWindow w, Project project)
    {
        typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, project);
        typeof(MainWindow).GetField("_mode", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(w, PreviewMode.Source);
        TimelineOf(w).Project = project;
    }

    [Fact]
    public void CopyPasteText_SelectsTheCopyAndIsOneUndoStep() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            var project = new Project();
            project.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "original", Start = 0, Length = 20 });
            SetProject(window, project);
            var timeline = TimelineOf(window);
            timeline.Selection = new TimelineSel(TimelineItemKind.Text, 0);

            Assert.Equal(true, Invoke(window, "CopySelection", false));
            Assert.NotNull(ClipboardOf(window));
            Assert.True(((MenuItem)window.FindName("EditPaste")).IsEnabled);
            Assert.True(((MenuItem)window.FindName("EditCopy")).IsEnabled);

            Invoke(window, "PasteClipboard");
            Assert.Equal(2, project.Timeline.Texts.Count);
            Assert.Equal("original", project.Timeline.Texts[1].Text);
            Assert.Equal(new TimelineSel(TimelineItemKind.Text, 1), timeline.Selection);
            Assert.Equal("Paste text", HistoryOf(window).UndoLabel);
            Assert.Equal(0, timeline.Playhead);

            Invoke(window, "Undo");
            project = ProjectOf(window); // undo replaces the project instance
            Assert.Single(project.Timeline.Texts);
            timeline = TimelineOf(window);
            timeline.Selection = new TimelineSel(TimelineItemKind.Text, 0);

            // Cut keeps the item in the clipboard and is a single "Cut text" undo step.
            Invoke(window, "CutSelection");
            Assert.Empty(project.Timeline.Texts);
            Assert.NotNull(ClipboardOf(window));
            Assert.Equal("Cut text", HistoryOf(window).UndoLabel);
            Assert.Contains("Ctrl+V", StatusOf(window));

            Invoke(window, "Undo");
            project = ProjectOf(window);
            Assert.Equal("original", Assert.Single(project.Timeline.Texts).Text);

            // Duplicate leaves the clipboard alone and lands immediately after the text.
            timeline = TimelineOf(window);
            timeline.Selection = new TimelineSel(TimelineItemKind.Text, 0);
            TimelineClip? clipboardBefore = ClipboardOf(window);
            Invoke(window, "DuplicateSelection");
            Assert.Same(clipboardBefore, ClipboardOf(window));
            Assert.Equal(2, project.Timeline.Texts.Count);
            Assert.Equal(20, project.Timeline.Texts[1].Start);
            Assert.Equal("Duplicate text", HistoryOf(window).UndoLabel);
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void ClipboardSurvivesProjectSwitch() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        try
        {
            var source = new Project();
            source.Timeline.Texts.Add(new TextItem
            {
                Id = "t1", Text = "style", Start = 10, Length = 30, Font = "Tahoma", Size = 50,
                Color = 0x00FF00, Bold = false, Align = 7,
            });
            SetProject(window, source);
            TimelineOf(window).Selection = new TimelineSel(TimelineItemKind.Text, 0);
            Assert.Equal(true, Invoke(window, "CopySelection", false));

            var target = new Project();
            SetProject(window, target);
            Assert.NotNull(ClipboardOf(window));
            Invoke(window, "PasteClipboard");

            var pasted = Assert.Single(target.Timeline.Texts);
            Assert.Equal("style", pasted.Text);
            Assert.Equal("Tahoma", pasted.Font);
            Assert.Equal(50, pasted.Size);
            Assert.Equal(0x00FF00, pasted.Color);
            Assert.False(pasted.Bold);
            Assert.Equal(7, pasted.Align);
            Assert.Equal(0, pasted.Start); // pasted at the playhead, not at the copied start
        }
        finally
        {
            Cleanup(window);
            Tools.Settings = previousTools;
        }
    });

    [Fact]
    public void SimpleModeRefusesAnOverlayPaste() => OnSta(() =>
    {
        var previousTools = Tools.Settings;
        var window = new MainWindow();
        var settings = (AppSettings)Field(window, "_settings")!;
        bool? previousMode = settings.SimpleMode;
        try
        {
            var project = new Project();
            project.Timeline.Overlays.Add(new OverlayItem { Id = "o1", Kind = OverlayKind.Box, Start = 0, Length = 20 });
            SetProject(window, project);
            settings.SimpleMode = false;
            TimelineOf(window).Selection = new TimelineSel(TimelineItemKind.Overlay, 0);
            Assert.Equal(true, Invoke(window, "CopySelection", false));

            settings.SimpleMode = true;
            Invoke(window, "PasteClipboard");
            Assert.Single(project.Timeline.Overlays);
            Assert.Contains("Advanced", StatusOf(window));
        }
        finally
        {
            settings.SimpleMode = previousMode;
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

    /// <summary>WPF needs STA. These tests call window methods and check panels, never mouse gestures.</summary>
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
