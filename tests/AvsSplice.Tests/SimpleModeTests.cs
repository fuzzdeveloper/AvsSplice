// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Dialogs;
using AvsSplice.Core;
using AvsSplice.Core.Export;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class SimpleModeTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public void ModeIsAnOptionalPersistedAppSetting(bool? mode)
    {
        var settings = new AppSettings { SimpleMode = mode, FfmpegPath = "custom-ffmpeg.exe" };
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(mode, copy.SimpleMode);
        Assert.Equal(settings.FfmpegPath, copy.FfmpegPath);
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{\"Volume\":0.5}")!.SimpleMode);
    }

    [Theory]
    [InlineData("3.22", true, 97)]
    [InlineData("0.00", true, 0)]
    [InlineData("0.5", true, 15)]
    [InlineData("97", false, 97)]
    [InlineData("0", false, 0)]
    public void TimingInputConvertsOnlySimpleModeToFrames(string text, bool simple, int expected)
    {
        Assert.True(TimingInput.TryParse(text, Rational.Fps30, simple, null, out int frames));
        Assert.Equal(expected, frames);
    }

    [Theory]
    [InlineData("-1", true)]
    [InlineData("NaN", true)]
    [InlineData("Infinity", true)]
    [InlineData("1e100", true)]
    [InlineData("71582789", true)]
    [InlineData("", true)]
    [InlineData("hello", true)]
    [InlineData("3.22", false)]
    [InlineData("-1", false)]
    [InlineData("2147483648", false)]
    public void InvalidTimingInputIsRejected(string text, bool simple) =>
        Assert.False(TimingInput.TryParse(text, Rational.Fps30, simple, null, out _));

    [Theory]
    [InlineData(24, 1)]
    [InlineData(30, 1)]
    [InlineData(60, 1)]
    [InlineData(30000, 1001)]
    public void DisplayedSecondsRoundTripAtCommonRates(long num, long den)
    {
        var fps = new Rational(num, den);
        for (int original = 0; original < 30_000; original++)
        {
            var text = TimingInput.Format(original, fps, true);
            Assert.True(TimingInput.TryParse(text, fps, true, null, out int parsed));
            Assert.Equal(original, parsed);
        }
        Assert.Equal("3.23", TimingInput.Format(97, Rational.Fps30, true));
        Assert.Equal("97", TimingInput.Format(97, Rational.Fps30, false));
    }

    [Fact]
    public void UnchangedRoundedDisplayNeverLosesFramesAtHighRates()
    {
        var fps = new Rational(300, 1);
        for (int original = 0; original < 1_000; original++)
        {
            string display = TimingInput.Format(original, fps, true);
            Assert.True(TimingInput.TryParse(display, fps, true, original, out int parsed));
            Assert.Equal(original, parsed);
        }
    }

    [Fact]
    public void HiddenOverlayLanesCannotBeSelectedAndDoNotChangeTheProject() => OnSta(() =>
    {
        var project = new Project();
        Edits.AddBlankClip(project);
        Edits.AddBox(project, 12, 80, 100, 40);
        Edits.AddText(project, 20, 30, "Visible text");
        var before = ProjectFile.Serialize(project);
        var timeline = new TimelineView { Project = project };
        double advancedHeight = timeline.Height;
        timeline.Selection = new TimelineSel(TimelineItemKind.Overlay, 0);
        int selectionChanges = 0;
        timeline.SelectionChanged += () => selectionChanges++;
        timeline.ShowOverlays = false;
        Assert.Equal(TimelineSel.None, timeline.Selection);
        Assert.Equal(1, selectionChanges);
        Assert.True(timeline.Height < advancedHeight);
        timeline.Selection = new TimelineSel(TimelineItemKind.Overlay, 0);
        Assert.Equal(TimelineSel.None, timeline.Selection);
        timeline.Selection = new TimelineSel(TimelineItemKind.Segment, 0);
        timeline.SelectAdjacentItem(1);
        Assert.Equal(new TimelineSel(TimelineItemKind.Text, 0), timeline.Selection);
        timeline.ShowOverlays = true;
        Assert.Equal(advancedHeight, timeline.Height);
        timeline.Selection = new TimelineSel(TimelineItemKind.Segment, 0);
        timeline.SelectAdjacentItem(1);
        Assert.Equal(new TimelineSel(TimelineItemKind.Overlay, 0), timeline.Selection);
        Assert.Equal(before, ProjectFile.Serialize(project));
    });

    [Theory]
    [InlineData("30", 123, false)]
    [InlineData("60", 246, false)]
    [InlineData("30", 123, true)]
    [InlineData("60", 246, true)]
    public void SimpleProjectSettingsPreserveHiddenValues(string newFps, int expectedDuration, bool isNew) => OnSta(() =>
    {
        var original = new ProjectSettings
        {
            Fps = Rational.Fps30, PixelType = PixelType.RGB32, AudioRate = 96000,
            AudioChannels = 6, Resizer = "CustomResize", DefaultImageFrames = 123, SourceLoader = SourceLoader.LSMASHWorks,
        };
        var dialog = new ProjectSettingsDialog(original, isNew: isNew, simpleMode: true);
        var grid = (Grid)dialog.FindName("FormatGrid");
        var match = (CheckBox)dialog.FindName("MatchFirstClip");
        Assert.Equal(isNew ? Visibility.Visible : Visibility.Collapsed, match.Visibility);
        foreach (bool matching in isNew ? new[] { true, false } : new[] { false })
        {
            match.IsChecked = matching;
            foreach (UIElement element in grid.Children)
                Assert.Equal(Grid.GetRow(element) is 2 or 3 or 4 or 5 or 7 or 8 ? Visibility.Collapsed : Visibility.Visible, element.Visibility);
            var audioPanel = (FrameworkElement)((ComboBox)dialog.FindName("AudioRateBox")).Parent;
            Assert.Equal(Visibility.Collapsed, audioPanel.Visibility);
            Assert.Equal(!matching, audioPanel.IsEnabled);
            Assert.Equal(Visibility.Visible, ((ComboBox)dialog.FindName("FitBox")).Visibility);
            Assert.True(((ComboBox)dialog.FindName("FitBox")).IsEnabled);
        }
        dialog.Dispatcher.BeginInvoke(() =>
        {
            ((ComboBox)dialog.FindName("FpsBox")).Text = newFps;
            // Invoke OK directly, not mouse/drag automation.
            typeof(ProjectSettingsDialog).GetMethod("OnOk", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(dialog, [dialog, new RoutedEventArgs()]);
        });
        Assert.True(dialog.ShowDialog());
        Assert.Equal(original.PixelType, dialog.Result.PixelType);
        Assert.Equal(original.AudioRate, dialog.Result.AudioRate);
        Assert.Equal(original.AudioChannels, dialog.Result.AudioChannels);
        Assert.Equal(original.Resizer, dialog.Result.Resizer);
        Assert.Equal(original.SourceLoader, dialog.Result.SourceLoader);
        Assert.Equal(expectedDuration, dialog.Result.DefaultImageFrames);
    });

    [Fact]
    public void SimpleExportHidesTuneAndAudioAndSelectsNativeAacWithoutChangingPreferences() => OnSta(() =>
    {
        var settings = new AppSettings { SimpleMode = true };
        settings.Export.Tune = "grain";
        settings.Export.Audio = AudioEncoder.Qaac;
        var before = JsonSerializer.Serialize(settings);
        var source = new ExportSource(() => (null, "not exporting in this test"), 1, @"C:\video.mp4", 30);
        var dialog = new ExportDialog(settings, source, @"C:\unused-test-dir");
        foreach (string name in new[] { "TuneLabel", "TunePanel", "AudioLabel", "AudioPanel" })
            Assert.Equal(Visibility.Collapsed, ((UIElement)dialog.FindName(name)).Visibility);
        Assert.Equal(AudioEncoder.FfmpegAac, ((ComboBoxItem)((ComboBox)dialog.FindName("AudioBox")).SelectedItem).Tag);
        Assert.Equal(Visibility.Visible, ((ComboBox)dialog.FindName("PresetBox")).Visibility);
        Assert.Equal(before, JsonSerializer.Serialize(settings));
        dialog.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InspectorTimingBoxesUseTheSameUnitsWhenReadOnly(bool simple) => OnSta(() =>
    {
        var previousToolsSettings = Tools.Settings;
        var window = new MainWindow(); // Never shown: no first-run dialog, project loading or settings save.
        var settings = (AppSettings)typeof(MainWindow).GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        bool? previousMode = settings.SimpleMode;
        try
        {
            settings.SimpleMode = simple;
            var project = new Project();
            project.Timeline.Main.Add(new Segment { In = 0, Out = 89 });
            var segment = new Segment { In = 30, Out = 126 };
            project.Timeline.Main.Add(segment);
            typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            var timeline = (TimelineView)window.FindName("Timeline");
            timeline.Project = project;
            timeline.SelectedIndex = 1;
            void Refresh(string method, object item) => typeof(InspectorPanel)
                .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.FindName("Inspector"), [item]);
            void Check(string name, int frames, bool readOnly)
            {
                var box = (TextBox)((InspectorPanel)window.FindName("Inspector")).FindName(name);
                Assert.Equal(readOnly, box.IsReadOnly);
                Assert.Equal(TimingInput.Format(frames, Rational.Fps30, simple), box.Text);
                Assert.DoesNotContain("frame", box.ToolTip?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
            }
            Refresh("RefreshSegmentPanel", segment);
            Check("SegStart", 90, true);
            Check("SegLength", 97, false);
            Check("SegIn", 30, false);
            Check("SegOut", 126, false);
            var range = ((TextBlock)((InspectorPanel)window.FindName("Inspector")).FindName("SegProjectRange")).Text;
            Assert.Contains("Position: 90–186", range);
            Assert.Contains("Length: 97/", range); // Summaries keep their original frame details.

            Refresh("RefreshAudioPanel", new AudioClip { Start = 90, In = 30, Out = 126 });
            Check("AudioStart", 90, false);
            Check("AudioLength", 97, false);
            Check("AudioIn", 30, false);
            Check("AudioOut", 126, true);

            Refresh("RefreshOverlayPanel", new OverlayItem { Start = 90, In = 30, Length = 97 });
            Check("OverlayStart", 90, false);
            Check("OverlayLength", 97, false);
            Check("OverlayIn", 30, false);
            Check("OverlayOut", 126, true);
        }
        finally
        {
            settings.SimpleMode = previousMode;
            Tools.Settings = previousToolsSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)typeof(MainWindow).GetField("_measurer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Dispose();
        }
    });

    [Fact]
    public void ProjectCustomCode_IsHiddenInSimpleModeButStillGeneratedAndApplied() => OnSta(() =>
    {
        var previousToolsSettings = Tools.Settings;
        var window = new MainWindow();
        var settings = (AppSettings)typeof(MainWindow).GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        bool? previousMode = settings.SimpleMode;
        try
        {
            var project = new Project { Settings = new() { Width = 32, Height = 32, PixelType = PixelType.RGB32 },
                CustomCodeStart = "function avssplice_mode_test(clip c) { return c.Invert() }" };
            Edits.AddBlankClip(project, 5, 0x101010).CustomCode = "avssplice_mode_test()";
            typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            ((TimelineView)window.FindName("Timeline")).Project = project;
            string original = AvsSplice.Core.ProjectFile.Serialize(project);
            string? generated = null;
            foreach (bool simple in new[] { false, true, false })
            {
                settings.SimpleMode = simple;
                typeof(MainWindow).GetMethod("ApplySimpleMode", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                var expected = simple ? Visibility.Collapsed : Visibility.Visible;
                Assert.Equal(expected, ((Button)((InspectorPanel)window.FindName("Inspector")).FindName("ProjectOpeningCodeButton")).Visibility);
                Assert.Equal(expected, ((MenuItem)window.FindName("ProjectCustomCodeMenu")).Visibility);
                Assert.Equal(Visibility.Visible, ((Button)((InspectorPanel)window.FindName("Inspector")).FindName("ProjectSettingsButton")).Visibility);
                if (simple)
                    typeof(MainWindow).GetMethod("OpenProjectCustomCode", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Equal(original, AvsSplice.Core.ProjectFile.Serialize(project));
                string script = AvsSplice.Core.Generation.ScriptGenerator.Generate(project).Text;
                generated ??= script;
                Assert.Equal(generated, script);
                using var env = new AvsSplice.Avs.ScriptEnvironment();
                using var clip = env.Eval(script);
                var pixels = new byte[32 * 32 * 4];
                clip.CopyFrameBgra(0, pixels, 32 * 4);
                Assert.InRange(pixels[0], 235, 245); // Custom opening helper + item code still invert 0x10 to 0xEF.
            }
        }
        finally
        {
            settings.SimpleMode = previousMode;
            Tools.Settings = previousToolsSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)typeof(MainWindow).GetField("_measurer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Dispose();
        }
    });

    [Fact]
    public void GroupInspectorHidesProjectFormatAndUsesParenthesizedLabel() => OnSta(() =>
    {
        var previousToolsSettings = Tools.Settings;
        var window = new MainWindow();
        try
        {
            var project = new Project();
            project.Groups.Add(new Group { Id = "g1" });
            project.Timeline.Main.Add(new Segment { GroupId = "g1", Label = "Clip 05 - usage", In = 0, Out = 29 });
            typeof(MainWindow).GetField("_project", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, project);
            ((TimelineView)window.FindName("Timeline")).Project = project;
            foreach (string path in new[] { "", "g1", "" })
            {
                typeof(MainWindow).GetMethod("SetGroupPath", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [path]);
                typeof(MainWindow).GetMethod("RefreshInspector", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Equal(path == "" ? Visibility.Visible : Visibility.Collapsed,
                    ((TextBlock)((InspectorPanel)window.FindName("Inspector")).FindName("ProjectFormatText")).Visibility);
                Assert.Equal(path == "" ? "Project" : "Group (Clip 05 - usage)",
                    ((GroupBox)((InspectorPanel)window.FindName("Inspector")).FindName("ProjectPanel")).Header);
            }
        }
        finally
        {
            Tools.Settings = previousToolsSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)typeof(MainWindow).GetField("_measurer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Dispose();
        }
    });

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
