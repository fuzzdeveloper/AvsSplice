// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Dialogs;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// "Match the first video clip added" leaves the project format undecided, so edits that would
/// place or size items against it must wait (they used to be allowed and the preview could crash).
/// </summary>
public class FormatPendingTests
{
    [Fact]
    public void TimelineAddsAreRefusedUntilTheFirstVideoClipDecidesTheFormat() => OnSta(() =>
    {
        var previousToolsSettings = Tools.Settings;
        var window = new MainWindow(); // Never shown: no first-run dialog, project loading or settings save.
        var settings = (AppSettings)Field(window, "_settings")!;
        bool? previousMode = settings.SimpleMode;
        try
        {
            settings.SimpleMode = false;
            var project = new Project();
            typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            ((TimelineView)window.FindName("Timeline")).Project = project;
            Call(window, "SetMatchFirstClip", true);

            var addButton = (Button)window.FindName("AddButton");
            Assert.False(addButton.IsEnabled);
            Assert.Contains("follows it", addButton.ToolTip?.ToString() ?? "");

            string before = ProjectFile.Serialize(project);
            Assert.False(((MenuItem)window.FindName("EditAddEmptyGroup")).IsEnabled);
            Assert.False(((MenuItem)window.FindName("AddMenuEmptyGroup")).IsEnabled);
            foreach (var add in new[] { "AddBlankClip", "AddText", "AddBox", "AddBlur", "AddEmptyGroup" })
            {
                Call(window, add);
                Assert.Equal(before, ProjectFile.Serialize(project));
                Assert.Contains("will follow the first video clip", ((TextBlock)window.FindName("StatusText")).Text);
            }

            Call(window, "SetMatchFirstClip", false);
            Assert.True(addButton.IsEnabled);
            Assert.True(((MenuItem)window.FindName("EditAddEmptyGroup")).IsEnabled);
            Assert.True(((MenuItem)window.FindName("AddMenuEmptyGroup")).IsEnabled);
            Assert.Equal(true, Call(window, "EnsureFormatDecided", "Adding a clip"));
        }
        finally
        {
            settings.SimpleMode = previousMode;
            Tools.Settings = previousToolsSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)typeof(MainWindow).GetField("_measurer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Dispose();
        }
    });

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void MatchFirstClipOnlyLocksMatchedFieldsAndKeepsOtherChoices(bool ffms2, bool lsmash) => OnSta(() =>
    {
        var dialog = new ProjectSettingsDialog(new(), isNew: true,
            ffms2Available: ffms2, lsmashAvailable: lsmash);
        var match = (CheckBox)dialog.FindName("MatchFirstClip");
        var loader = (ComboBox)dialog.FindName("SourceLoaderBox");
        var grid = (Grid)dialog.FindName("FormatGrid");
        foreach (bool enabledMatch in new[] { true, false, true })
        {
            match.IsChecked = enabledMatch;
            foreach (string name in new[] { "WidthBox", "HeightBox", "SizePresets", "FpsBox", "AudioRateBox", "ChannelsBox" })
                Assert.Equal(!enabledMatch, ((UIElement)dialog.FindName(name)).IsEnabled);
            foreach (string name in new[] { "FitBox", "ResizerBox", "ImageSecondsBox", "PixelTypeBox" })
            {
                var field = (UIElement)dialog.FindName(name);
                Assert.True(field.IsEnabled);
                Assert.Equal(1d, field.Opacity);
                Assert.Equal(1d, grid.Opacity);
            }
            // Toggling match must not override the plugin-availability restriction.
            Assert.Equal(ffms2 && lsmash, loader.IsEnabled);
        }
        ((ComboBox)dialog.FindName("FitBox")).SelectedIndex = 1; // Fill
        ((ComboBox)dialog.FindName("ResizerBox")).SelectedIndex = 3; // LanczosResize
        ((TextBox)dialog.FindName("ImageSecondsBox")).Text = "7.5";
        dialog.Loaded += (_, _) => typeof(ProjectSettingsDialog)
            .GetMethod("OnOk", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(dialog, [dialog, new RoutedEventArgs()]);
        Assert.True(dialog.ShowDialog());
        Assert.True(dialog.MatchFirstClipChecked);

        var matched = Edits.MatchMedia(dialog.Result, new() { Fps = new(60, 1) });
        Assert.Equal(FitMode.Fill, matched.Fit);
        Assert.Equal("LanczosResize", matched.Resizer);
        Assert.Equal(450, matched.DefaultImageFrames);
        Assert.Equal(225, dialog.Result.DefaultImageFrames);
    });

    [Theory]
    [InlineData(30, 1, 150, 60, 1, 300)]
    [InlineData(60, 1, 450, 24, 1, 180)]
    [InlineData(30000, 1001, 150, 60000, 1001, 300)]
    [InlineData(30, 1, 150, 24000, 1001, 120)]
    [InlineData(60, 1, 1, 24, 1, 1)]
    public void MatchingFrameRatePreservesDefaultContentSeconds(
        int oldNum, int oldDen, int frames, int newNum, int newDen, int expected)
    {
        var project = new Project { Settings = new() { Fps = new(oldNum, oldDen), DefaultImageFrames = frames } };
        var initial = project.Settings;
        var matched = Edits.MatchMedia(initial, new() { Fps = new(newNum, newDen) });
        Assert.Equal(frames, initial.DefaultImageFrames);
        Assert.Equal(new Rational(oldNum, oldDen), initial.Fps);
        Edits.ApplySettings(project, matched);
        Assert.Equal(new Rational(newNum, newDen), project.Settings.Fps);
        Assert.Equal(expected, project.Settings.DefaultImageFrames);
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(0, false)]
    [InlineData(30, false)]
    public void MatchingWithoutAFrameRateChangePreservesDefaultFrames(int fps, bool variable)
    {
        var initial = new ProjectSettings { DefaultImageFrames = 217 };
        var matched = Edits.MatchMedia(initial, new() { Fps = new(fps, 1), IsVariableFrameRate = variable });
        Assert.Equal(initial.Fps, matched.Fps);
        Assert.Equal(217, matched.DefaultImageFrames);
    }

    private static object? Field(MainWindow window, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);

    private static object? Call(MainWindow window, string method, params object[] args) =>
        typeof(MainWindow).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(m => m.Name == method && m.GetParameters().Length == args.Length)
            .Invoke(window, args);

    /// <summary>WPF needs STA. These tests exercise properties/dialog OK, never mouse gestures.</summary>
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
