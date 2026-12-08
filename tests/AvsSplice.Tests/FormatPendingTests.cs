// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.App;
using AvsSplice.App.Controls;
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
            foreach (var add in new[] { "AddEmptyClip", "AddText", "AddBox", "AddBlur" })
            {
                Call(window, add);
                Assert.Equal(before, ProjectFile.Serialize(project));
                Assert.Contains("will follow the first video clip", ((TextBlock)window.FindName("StatusText")).Text);
            }

            Call(window, "SetMatchFirstClip", false);
            Assert.True(addButton.IsEnabled);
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
