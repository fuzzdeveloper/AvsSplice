// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Preview;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// The window's autosave wiring: when it writes, when it stays quiet, how a save clears the
/// recovery copy and what recovering a stale copy does to the open project. STA, no mouse
/// gestures; projects are text-only so nothing starts the preview engine.
/// </summary>
public class AutosaveAppTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avas-app-autosave-" + Guid.NewGuid().ToString("N"));
    private readonly string _dir;

    public AutosaveAppTests() => _dir = Path.Combine(_root, "autosave");

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch { /* the test process may still hold a file on slow machines */ }
    }

    private static object? Field(MainWindow w, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);

    private static void SetField(MainWindow w, string name, object? value) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, value);

    private static object? Invoke(MainWindow w, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, args);

    private static Project ProjectOf(MainWindow w) => (Project)Field(w, "_project")!;

    private static string StatusOf(MainWindow w) => ((TextBlock)w.FindName("StatusText")).Text;

    /// <summary>Swaps the project in without the window's normal open path (which starts a preview).</summary>
    private static void UseProject(MainWindow w, Project project)
    {
        SetField(w, "_project", project);
        SetField(w, "_mode", PreviewMode.Source);
        ((TimelineView)w.FindName("Timeline")).Project = project;
    }

    private static void KeepAutosavesIn(MainWindow w, string dir) => SetField(w, "_autosaveDir", dir);

    [Fact]
    public void DirtyProjectIsAutosaved_CleanOrUnchangedProjectIsNot() => OnSta(() =>
    {
        var window = new MainWindow();
        try
        {
            KeepAutosavesIn(window, _dir);
            var project = new Project();
            project.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "first", Start = 0, Length = 20 });
            UseProject(window, project);

            // Nothing unsaved yet: no file, even though the project is non-empty.
            Assert.Null(Invoke(window, "AutosaveNow"));
            Assert.Empty(Autosave.LoadAll(_dir));

            SetField(window, "_dirty", true);
            string? file = (string?)Invoke(window, "AutosaveNow");
            Assert.NotNull(file);
            Assert.Equal("first", Assert.Single(Assert.Single(Autosave.LoadAll(_dir)).Project.Timeline.Texts).Text);

            // Nothing changed since: the file is left alone (not rewritten every interval).
            var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(file!, stamp);
            Assert.Null(Invoke(window, "AutosaveNow"));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(file!));

            // Changed: written to the same file.
            project.Timeline.Texts.Add(new TextItem { Id = "t2", Text = "second", Start = 20, Length = 20 });
            Assert.Equal(file, Invoke(window, "AutosaveNow"));
            Assert.Equal(2, Assert.Single(Autosave.LoadAll(_dir)).Project.Timeline.Texts.Count);

            // Saved (clean) but edited anyway: no recovery copy is written.
            SetField(window, "_dirty", false);
            project.Timeline.Texts.Add(new TextItem { Id = "t3", Text = "third", Start = 40, Length = 20 });
            Assert.Null(Invoke(window, "AutosaveNow"));
            Assert.Equal(2, Assert.Single(Autosave.LoadAll(_dir)).Project.Timeline.Texts.Count);
        }
        finally { Cleanup(window); }
    });

    [Fact]
    public void DiscardAutosave_RemovesThisSessionsCopy_AndLeavesOtherProjects() => OnSta(() =>
    {
        var window = new MainWindow();
        try
        {
            KeepAutosavesIn(window, _dir);
            UseProject(window, new Project());
            string projectPath = Path.Combine(_dir, "demo.avsproj");
            SetField(window, "_projectPath", projectPath);
            SetField(window, "_dirty", true);

            string? file = (string?)Invoke(window, "AutosaveNow");
            string other = Autosave.Write(_dir, new Project(), Path.Combine(_dir, "other.avsproj"), DateTime.UtcNow);
            Assert.NotNull(file);
            Assert.True(File.Exists(file));

            Invoke(window, "DiscardAutosave");

            Assert.False(File.Exists(file!));
            Assert.True(File.Exists(other));
            Assert.Null(Field(window, "_autosaveFile"));
            Assert.Null(Field(window, "_autosavedJson"));
        }
        finally { Cleanup(window); }
    });

    [Fact]
    public void ApplyRecovery_LoadsTheProjectAsUnsaved_AndKeepsProtectingIt() => OnSta(() =>
    {
        var window = new MainWindow();
        try
        {
            KeepAutosavesIn(window, _dir);
            string original = Path.Combine(_dir, "demo.avsproj");
            var recovered = new Project { Settings = new ProjectSettings { Width = 320, Height = 240 } };
            string file = Autosave.Write(_dir, recovered, original, new DateTime(2026, 2, 9, 12, 0, 0, DateTimeKind.Utc));
            var pending = Assert.Single(Autosave.LoadAll(_dir));
            SetField(window, "_projectPath", original); // as if the command line had opened the project

            Invoke(window, "ApplyRecovery", pending);

            Assert.Equal(320, ProjectOf(window).Settings.Width);
            Assert.Equal(240, ProjectOf(window).Settings.Height);
            Assert.Equal(original, Field(window, "_projectPath"));
            Assert.True((bool)Field(window, "_dirty")!);
            Assert.StartsWith("*demo", window.Title);
            Assert.Contains("Recovered", StatusOf(window));
            Assert.Equal(pending.FilePath, Field(window, "_autosaveFile"));
            // Replacing the project dropped the copy it was about to adopt; adoption wrote it back.
            Assert.True(File.Exists(file));
            Assert.Equal(320, Assert.Single(Autosave.LoadAll(_dir)).Project.Settings.Width);
        }
        finally { Cleanup(window); }
    });

    [Fact]
    public void RecoveredUntitledProject_KeepsWritingItsOwnFile() => OnSta(() =>
    {
        var window = new MainWindow();
        try
        {
            KeepAutosavesIn(window, _dir);
            // A copy left by an earlier process: its name carries that process id, so a recovered
            // session must keep overwriting it instead of starting a second untitled file.
            string earlier = Path.Combine(_dir, "untitled-999999.avsautosave");
            Autosave.WriteTo(earlier, ProjectFile.Serialize(new Project(), null), null, DateTime.UtcNow);
            var pending = Assert.Single(Autosave.LoadAll(_dir));

            Invoke(window, "ApplyRecovery", pending);
            SetField(window, "_dirty", true);
            ProjectOf(window).Timeline.Texts.Add(new TextItem { Id = "t1", Text = "after recovery", Start = 0, Length = 20 });
            Assert.Equal(earlier, (string?)Invoke(window, "AutosaveNow"));

            var only = Assert.Single(Directory.GetFiles(_dir, "*.avsautosave"));
            Assert.Equal(earlier, only);
            Assert.Equal("after recovery", Assert.Single(Assert.Single(Autosave.LoadAll(_dir)).Project.Timeline.Texts).Text);
        }
        finally { Cleanup(window); }
    });

    [Fact]
    public void ChooseRecovery_PrefersTheOpenProjectsCopy_ElseTheNewest()
    {
        var now = DateTime.UtcNow;
        var pending = new List<PendingAutosave>
        {
            new(Path.Combine(_dir, "new.avsautosave"), Path.Combine(_dir, "new.avsproj"), "new", now, new Project()),
            new(Path.Combine(_dir, "demo.avsautosave"), Path.Combine(_dir, "demo.avsproj"), "demo", now.AddMinutes(-5), new Project()),
        };
        var method = typeof(MainWindow).GetMethod("ChooseRecovery", BindingFlags.Static | BindingFlags.NonPublic)!;

        Assert.Equal("demo", ((PendingAutosave)method.Invoke(null, [pending, Path.Combine(_dir, "DEMO.avsproj")])!).Title);
        Assert.Equal("new", ((PendingAutosave)method.Invoke(null, [pending, (string?)null])!).Title);
        Assert.Equal("new", ((PendingAutosave)method.Invoke(null, [pending, Path.Combine(_dir, "other.avsproj")])!).Title);
    }

    [Fact]
    public void AutosaveInterval_FollowsTheSetting() => OnSta(() =>
    {
        var window = new MainWindow();
        try
        {
            var settings = (AppSettings)Field(window, "_settings")!;
            var timer = (DispatcherTimer)Field(window, "_autosaveTimer")!;
            int before = settings.AutosaveSeconds;
            try
            {
                settings.AutosaveSeconds = 0;
                Invoke(window, "ApplyAutosaveInterval");
                Assert.False(timer.IsEnabled);

                settings.AutosaveSeconds = 15;
                Invoke(window, "ApplyAutosaveInterval");
                Assert.True(timer.IsEnabled);
                Assert.Equal(TimeSpan.FromSeconds(15), timer.Interval);
            }
            finally { settings.AutosaveSeconds = before; }
        }
        finally { Cleanup(window); }
    });

    [Fact]
    public void DefaultIntervalIsSixtySeconds() => Assert.Equal(60, new AppSettings().AutosaveSeconds);

    private static void Cleanup(MainWindow window)
    {
        ((DispatcherTimer)Field(window, "_autosaveTimer")!).Stop();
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
