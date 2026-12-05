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
                TimelineItemKind.Segment => project.Timeline.Main[0].Out,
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
