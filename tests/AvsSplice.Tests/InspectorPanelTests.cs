// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class InspectorPanelTests
{
    [Theory]
    [InlineData(TimelineItemKind.Segment, "SegOut", 40, 50)]
    [InlineData(TimelineItemKind.Segment, "SegLength", 41, 51)]
    [InlineData(TimelineItemKind.Overlay, "OverlayLength", 41, 51)]
    [InlineData(TimelineItemKind.Text, "TextLength", 41, 51)]
    [InlineData(TimelineItemKind.Audio, "AudioLength", 41, 51)]
    public void LostFocusCommitsThroughEditorAndCoalescesUndo(TimelineItemKind kind, string field, int first, int second) => OnSta(() =>
    {
        var previousSettings = Tools.Settings;
        var window = new MainWindow(); // Not shown: no startup/import/recovery dialogs.
        Window? surface = null;
        try
        {
            ((AppSettings)Field(window, "_settings")).SimpleMode = false;
            var project = new Project();
            project.Timeline.Main.Add(new Segment { In = 0, Out = 59 });
            project.Timeline.Overlays.Add(new OverlayItem { Kind = OverlayKind.Box, Length = 60, Width = 20, Height = 20 });
            project.Timeline.Texts.Add(new TextItem { Text = "Title", Length = 60 });
            project.Timeline.Audio.Add(new AudioClip { In = 0, Out = 59 });
            SetField(window, "_project", project);
            var timeline = (TimelineView)window.FindName("Timeline");
            timeline.Project = project;
            timeline.Selection = new TimelineSel(kind, 0);
            var inspector = (InspectorPanel)window.FindName("Inspector");
            Assert.Null(window.FindName(field)); // The shell no longer owns these names.
            Assert.NotNull(inspector.FindName(field));

            // Give the original inspector a visible, off-screen presentation source without
            // showing MainWindow (and triggering its Loaded startup flow). No input simulation.
            ((Panel)VisualTreeHelper.GetParent(inspector)).Children.Remove(inspector);
            surface = new Window { Content = inspector, Width = 400, Height = 700,
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
            surface.Show();
            inspector.RefreshInspector();
            var box = (TextBox)inspector.FindName(field);
            Assert.True(box.IsVisible);
            string before = ProjectFile.Serialize(project);
            void Commit(string value)
            {
                box.Text = value;
                box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null)
                    { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            }
            int Value() => kind switch
            {
                TimelineItemKind.Segment => field == "SegLength" ? project.Timeline.Main[0].Length : project.Timeline.Main[0].Out,
                TimelineItemKind.Overlay => project.Timeline.Overlays[0].Length,
                TimelineItemKind.Text => project.Timeline.Texts[0].Length,
                _ => project.Timeline.Audio[0].Length,
            };
            Commit(first.ToString());
            Assert.Equal(first, Value());
            Commit(second.ToString());
            Assert.Equal(second, Value());
            Assert.Equal(second.ToString(), box.Text);
            Commit("invalid");
            Assert.Equal(second, Value());
            Assert.Equal(second.ToString(), box.Text);

            var history = (UndoHistory)Field(window, "_history");
            Assert.Equal(before, ProjectFile.Serialize(history.Undo(project)!));
            Assert.Null(history.Undo(project)); // Both commits were one coalesced edit.

            // Local styles must resolve at construction, not silently use system defaults.
            var readOnly = (TextBox)inspector.FindName("AudioOut");
            Assert.Equal(Color.FromRgb(0x33, 0x33, 0x37), ((SolidColorBrush)readOnly.Background).Color);
            Assert.False(readOnly.IsTabStop);
        }
        finally
        {
            surface?.Close();
            Tools.Settings = previousSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)Field(window, "_measurer")).Dispose();
            ((System.Windows.Threading.DispatcherTimer)Field(window, "_regenTimer")).Stop();
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SegmentLengthAndOutStayInSyncAndRespectSpeedAndSource(bool group, bool simple) => OnSta(() =>
    {
        var previousSettings = Tools.Settings;
        var window = new MainWindow();
        Window? surface = null;
        try
        {
            ((AppSettings)Field(window, "_settings")).SimpleMode = simple;
            var project = new Project();
            var media = new MediaItem { Id = "m1", FrameCount = 100, FrameCountFps = project.Settings.Fps };
            project.Media.Add(media);
            var seg = new Segment { MediaId = media.Id, In = 10, Out = 29, Speed = 0.5 };
            if (group)
            {
                var definition = new Group { Id = "g1" };
                definition.Content.Main.Add(new Segment { Out = 99 });
                project.Groups.Add(definition);
                seg.MediaId = "";
                seg.GroupId = definition.Id;
            }
            project.Timeline.Main.Add(seg);
            SetField(window, "_project", project);
            var timeline = (TimelineView)window.FindName("Timeline");
            timeline.Project = project;
            timeline.Selection = new TimelineSel(TimelineItemKind.Segment, 0);
            var inspector = (InspectorPanel)window.FindName("Inspector");
            ((Panel)VisualTreeHelper.GetParent(inspector)).Children.Remove(inspector);
            surface = new Window { Content = inspector, Width = 400, Height = 700,
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
            surface.Show();
            inspector.RefreshInspector();
            var length = (TextBox)inspector.FindName("SegLength");
            var end = (TextBox)inspector.FindName("SegOut");
            Assert.False(length.IsReadOnly);
            Assert.True(length.IsTabStop);
            string Display(int frames) => TimingInput.Format(frames, project.Settings.Fps, simple);
            void Commit(TextBox box, string value)
            {
                box.Text = value;
                box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null)
                    { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            }
            void Check(int expectedOut, int expectedLength)
            {
                Assert.Equal(expectedOut, seg.Out);
                Assert.Equal(expectedLength, seg.Length);
                Assert.Equal(Display(expectedOut), end.Text);
                Assert.Equal(Display(expectedLength), length.Text);
                Assert.Equal(10, seg.In);
                Assert.Equal(0.5, seg.Speed);
            }
            Commit(length, Display(20));
            Check(19, 20);
            Commit(length, Display(1)); // A single half-speed source frame lasts two timeline frames.
            Check(10, 2);
            Commit(length, Display(1)); // Clamped no-op must also restore the displayed length.
            Check(10, 2);
            foreach (string invalid in new[] { "0", "-1", "invalid" })
            {
                Commit(length, invalid);
                Check(10, 2);
            }
            Commit(length, Display(1000));
            Check(99, 180);
            if (!simple) // Source range fields are hidden in Simple mode.
            {
                Commit(end, "24");
                Check(24, 30);
                Commit(end, "1000");
                Check(99, 180);
            }
        }
        finally
        {
            surface?.Close();
            Tools.Settings = previousSettings;
            ((PreviewPanel)window.FindName("Preview")).Shutdown();
            ((IDisposable)Field(window, "_measurer")).Dispose();
            ((System.Windows.Threading.DispatcherTimer)Field(window, "_regenTimer")).Stop();
        }
    });

    [Fact]
    public void StandaloneControlCanLoadAndRefreshWithoutAnEditor() => OnSta(() =>
    {
        var inspector = new InspectorPanel();
        inspector.RefreshInspector();
        inspector.RefreshMotionAtPlayhead();
        Assert.NotNull(inspector.FindName("SegmentGroup"));
        Assert.NotNull(inspector.FindName("FadeInColorBox"));
        Assert.NotNull(inspector.FindName("FadeOutColorBox"));
        var kinds = (ComboBox)inspector.FindName("TransKind");
        Assert.Equal(["Cut", "CutFadeIn", "FadeOutCut", "FadeInFadeOut", "Dissolve"],
            kinds.Items.OfType<ComboBoxItem>().Select(i => (string)i.Tag));
    });

    [Theory]
    [InlineData("OverlayCodeButton", "OverlayAnimate", 400)]
    [InlineData("OverlayCodeButton", "OverlayAnimate", 600)]
    [InlineData("TextCodeButton", "TextAnimate", 400)]
    [InlineData("TextCodeButton", "TextAnimate", 600)]
    [InlineData("ProjectOpeningCodeButton", "ProjectSettingsButton", 400)]
    [InlineData("ProjectOpeningCodeButton", "ProjectSettingsButton", 600)]
    public void PairedButtonsShareWidthAndReclaimCollapsedSpace(string firstName, string secondName, double width) => OnSta(() =>
    {
        var inspector = new InspectorPanel();
        var first = (FrameworkElement)inspector.FindName(firstName);
        var second = (FrameworkElement)inspector.FindName(secondName);
        var row = (Panel)first.Parent;
        var content = (FrameworkElement)row.Parent;
        double Left(FrameworkElement button) => button.TranslatePoint(new Point(), content).X;
        double Right(FrameworkElement button) => Left(button) + button.ActualWidth;
        void CheckPair()
        {
            LayoutInspector(inspector, width);
            Assert.True(first.ActualWidth > 0);
            Assert.Equal(first.ActualWidth, second.ActualWidth, 6);
            Assert.Equal(0, Left(first), 6);
            Assert.Equal(4, Left(second) - Right(first), 6);
            Assert.Equal(content.ActualWidth, Right(second), 6);
        }

        CheckPair();
        first.Visibility = Visibility.Collapsed; // Project code is hidden in Simple mode.
        LayoutInspector(inspector, width);
        Assert.Equal(0, Left(second), 6);
        Assert.Equal(content.ActualWidth, second.ActualWidth, 6);
        first.Visibility = Visibility.Visible;
        second.Visibility = Visibility.Collapsed;
        LayoutInspector(inspector, width);
        Assert.Equal(0, Left(first), 6);
        Assert.Equal(content.ActualWidth, first.ActualWidth, 6);
        second.Visibility = Visibility.Visible;
        CheckPair();
    });

    [Theory]
    [InlineData("SegmentCodeButton", 400)]
    [InlineData("SegmentCodeButton", 600)]
    [InlineData("AudioCodeButton", 400)]
    [InlineData("AudioCodeButton", 600)]
    public void StandaloneCodeButtonFillsContentWidth(string name, double width) => OnSta(() =>
    {
        var inspector = new InspectorPanel();
        LayoutInspector(inspector, width);
        var button = (FrameworkElement)inspector.FindName(name);
        var content = (FrameworkElement)button.Parent;
        Assert.True(button.ActualWidth > 0);
        Assert.Equal(0, button.TranslatePoint(new Point(), content).X, 6);
        Assert.Equal(content.ActualWidth, button.ActualWidth, 6);
    });

    [Theory]
    [InlineData("Overlay")]
    [InlineData("Text")]
    public void MotionButtonsGrowEquallyBetweenNaturalWidthArrows(string prefix) => OnSta(() =>
    {
        var inspector = new InspectorPanel();
        var previous = (Button)inspector.FindName(prefix + "PrevKey");
        var add = (Button)inspector.FindName(prefix + "AddKey");
        var delete = (Button)inspector.FindName(prefix + "DeleteKey");
        var next = (Button)inspector.FindName(prefix + "NextKey");
        var row = (Grid)add.Parent;
        var content = (FrameworkElement)row.Parent;
        double Left(Button button) => button.TranslatePoint(new Point(), content).X;
        double Right(Button button) => Left(button) + button.ActualWidth;
        void CheckRow(double width)
        {
            LayoutInspector(inspector, width);
            Assert.True(add.ActualWidth > 0);
            Assert.Equal(add.ActualWidth, delete.ActualWidth, 6);
            foreach (var arrow in new[] { previous, next })
                Assert.Equal(arrow.DesiredSize.Width - arrow.Margin.Left - arrow.Margin.Right, arrow.ActualWidth, 6);
            Assert.Equal(0, Left(previous), 6);
            Assert.Equal(4, Left(add) - Right(previous), 6);
            Assert.Equal(4, Left(delete) - Right(add), 6);
            Assert.Equal(4, Left(next) - Right(delete), 6);
            Assert.Equal(content.ActualWidth, Right(next), 6);
        }

        CheckRow(400);
        double previousWidth = previous.ActualWidth, nextWidth = next.ActualWidth, middleWidth = add.ActualWidth;
        CheckRow(600);
        Assert.Equal(previousWidth, previous.ActualWidth, 6);
        Assert.Equal(nextWidth, next.ActualWidth, 6);
        Assert.Equal(middleWidth + 100, add.ActualWidth, 6);
    });

    [Fact]
    public void ExpandingCaptionsFitWithVerticalScrollbarAndNoHorizontalPadding() => OnSta(() =>
    {
        var inspector = new InspectorPanel();
        inspector.Measure(new Size(320, 200));
        inspector.Arrange(new Rect(0, 0, 320, 200));
        inspector.UpdateLayout();
        Assert.Equal(Visibility.Visible, ((ScrollViewer)inspector.Content).ComputedVerticalScrollBarVisibility);
        foreach (string name in new[] { "SegmentCodeButton", "AudioCodeButton", "OverlayCodeButton", "TextCodeButton",
            "ProjectOpeningCodeButton", "ProjectSettingsButton", "OverlayAnimate", "TextAnimate",
            "OverlayAddKey", "OverlayDeleteKey", "TextAddKey", "TextDeleteKey" })
        {
            var button = (System.Windows.Controls.Primitives.ButtonBase)inspector.FindName(name);
            Assert.Equal(new Thickness(0, 2, 0, 2), button.Padding);
            var caption = new TextBlock
            {
                Text = (string)button.Content, FontFamily = button.FontFamily, FontSize = button.FontSize,
                FontWeight = button.FontWeight, FontStyle = button.FontStyle, FontStretch = button.FontStretch,
            };
            caption.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double available = button.ActualWidth - button.BorderThickness.Left - button.BorderThickness.Right;
            Assert.True(caption.DesiredSize.Width <= available,
                $"{name}: caption needs {caption.DesiredSize.Width}, available {available}");
        }
        foreach (string name in new[] { "OverlayPrevKey", "OverlayNextKey", "TextPrevKey", "TextNextKey" })
            Assert.Equal(new Thickness(8, 2, 8, 2), ((Button)inspector.FindName(name)).Padding);
    });

    private static void LayoutInspector(InspectorPanel inspector, double width)
    {
        inspector.Measure(new Size(width, double.PositiveInfinity));
        inspector.Arrange(new Rect(0, 0, width, inspector.DesiredSize.Height));
        inspector.UpdateLayout();
    }

    private static object Field(MainWindow window, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    private static void SetField(MainWindow window, string name, object value) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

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
