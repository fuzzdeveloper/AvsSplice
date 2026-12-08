// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Preview;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// Text, boxes and blur boxes take their initial length from the project's default content
/// length (Project settings), like still images and empty clips. STA, no dialogs or drags.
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
