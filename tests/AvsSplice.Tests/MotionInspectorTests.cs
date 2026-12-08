// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class MotionInspectorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextAndOverlayWrappersUseSharedMotionEditing(bool text) => OnSta(() =>
    {
        var previousToolsSettings = Tools.Settings;
        var window = new MainWindow();
        try
        {
            var settings = (AppSettings)Field(window, "_settings");
            settings.SimpleMode = false;
            Invoke(window, "ApplySimpleMode");
            var project = new Project();
            project.Settings.Width = 320; project.Settings.Height = 240;
            Edits.AddEmptyClip(project, 60);
            IPositionMotion item = text ? Edits.AddText(project, 10, 30, "Title")
                : Edits.AddBox(project, 10, 30, 20, 20, 0xFFFFFF);
            if (!text) item.SetStaticPosition(10, 20);
            typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            var timeline = (TimelineView)window.FindName("Timeline");
            timeline.Project = project;
            timeline.Selection = new TimelineSel(text ? TimelineItemKind.Text : TimelineItemKind.Overlay, 0);
            timeline.Playhead = 10;
            Invoke(window, "RefreshInspector");
            var inspector = (InspectorPanel)window.FindName("Inspector");
            string prefix = text ? "Text" : "Overlay";
            var toggle = (ToggleButton)inspector.FindName(prefix + "Animate");
            var panel = (StackPanel)inspector.FindName(prefix + "AnimPanel");
            if (text) Assert.Equal("", ((TextBox)inspector.FindName("TextX")).Text);
            toggle.IsChecked = true;
            Invoke(inspector, "On" + prefix + "AnimateClick", toggle, new RoutedEventArgs());
            Assert.True(item.IsAnimated);
            Assert.Equal(text ? (160, 238) : (10, 20), item.PositionAt(0));
            Assert.Equal(Visibility.Visible, panel.Visibility);

            // The automatic seed alone can be removed without showing a dialog.
            int confirmationCalls = 0;
            Func<bool> rejectRemoval = () => { confirmationCalls++; return false; };
            toggle.IsChecked = false;
            Invoke(inspector, "ToggleMotion", item, toggle, rejectRemoval);
            Assert.False(item.IsAnimated);
            Assert.Equal(0, confirmationCalls);
            toggle.IsChecked = true;
            Invoke(inspector, "On" + prefix + "AnimateClick", toggle, new RoutedEventArgs());

            // Updating the automatic seed is also an edit worth protecting.
            Invoke(window, "MoveSelectedMotion", item, 50, 60, "Move " + prefix);
            Assert.Single(item.Keyframes);
            toggle.IsChecked = false;
            Invoke(inspector, "ToggleMotion", item, toggle, rejectRemoval);
            Assert.True(item.IsAnimated);
            Assert.True(toggle.IsChecked);
            Assert.Equal(1, confirmationCalls);

            timeline.Playhead = 20;
            Invoke(window, "MoveSelectedMotion", item, 100, 80, "Move " + prefix);
            Assert.Equal((100, 80), item.PositionAt(10));
            Assert.Equal(2, item.Keyframes.Count);
            Assert.Equal("100", ((TextBox)inspector.FindName(prefix + "X")).Text);
            Assert.True(((Button)inspector.FindName(prefix + "DeleteKey")).IsEnabled);
            timeline.Playhead = 10;
            Invoke(window, "RefreshInspector");
            var easing = (ComboBox)inspector.FindName(prefix + "EasingBox");
            Assert.True(easing.IsEnabled);
            easing.SelectedIndex = 1; // Real SelectionChanged forwards to the shared easing commit.
            Assert.Equal(KeyframeEasing.EaseIn, item.Keyframes[0].Easing);
            timeline.Playhead = 20;

            timeline.Playhead = 0;
            Invoke(window, "MoveSelectedMotion", item, 0, 0, "Move " + prefix);
            Assert.Equal(2, item.Keyframes.Count); // Outside the item: no keyframe.
            timeline.Playhead = 20;
            Invoke(inspector, "On" + prefix + "DeleteKeyframe", null, new RoutedEventArgs());
            Assert.Single(item.Keyframes);
            Invoke(inspector, "On" + prefix + "AddKeyframe", null, new RoutedEventArgs());
            Assert.Equal(2, item.Keyframes.Count);

            var shown = item.PositionAt(10);
            string beforeCancel = ProjectFile.Serialize(project);
            var history = Field(window, "_history");
            var undoLabel = history.GetType().GetProperty("UndoLabel")!;
            var previousUndoLabel = undoLabel.GetValue(history);
            toggle.IsChecked = false;
            Invoke(inspector, "ToggleMotion", item, toggle, rejectRemoval);
            Assert.True(toggle.IsChecked);
            Assert.Equal(beforeCancel, ProjectFile.Serialize(project));
            Assert.Equal(previousUndoLabel, undoLabel.GetValue(history));
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.Equal(2, confirmationCalls);

            toggle.IsChecked = false;
            Func<bool> acceptRemoval = () => { confirmationCalls++; return true; };
            Invoke(inspector, "ToggleMotion", item, toggle, acceptRemoval);
            Assert.Equal(3, confirmationCalls);
            Assert.False(item.IsAnimated);
            Assert.Equal(shown, item.PositionAt(0));
            Assert.Equal(Visibility.Collapsed, panel.Visibility);
        }
        finally
        {
            Tools.Settings = previousToolsSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)Field(window, "_measurer")).Dispose();
        }
    });

    private static object Field(MainWindow window, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    private static void Invoke(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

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
