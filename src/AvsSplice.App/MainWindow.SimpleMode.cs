using System.Windows;
using System.Windows.Input;

namespace AvsSplice.App;

public partial class MainWindow
{
    private bool SimpleMode => _settings.SimpleMode == true;

    private void ChooseInitialMode()
    {
        if (_settings.SimpleMode == null)
        {
            var dialog = new Dialogs.ModeChoiceDialog { Owner = this };
            dialog.ShowDialog();
            // Closing the welcome dialog uses the default, Advanced mode.
            _settings.SimpleMode = dialog.SimpleMode;
            _settings.Save();
        }
        ApplySimpleMode();
    }

    private void OnSimpleMode(object sender, RoutedEventArgs e)
    {
        // Commit pending edits using the old units before switching; release both logical
        // and keyboard focus so all fields refresh, including formerly focused fields.
        FocusManager.SetFocusedElement(this, Timeline);
        Keyboard.Focus(Timeline);
        _settings.SimpleMode = SimpleModeItem.IsChecked;
        _settings.Save();
        ApplySimpleMode();
    }

    private void ApplySimpleMode()
    {
        SimpleModeItem.IsChecked = SimpleMode;
        ExportMenu.Header = SimpleMode ? "_Export video…" : "_Export…";
        ExportButton.Content = SimpleMode ? "Export video…" : "Export…";
        ExportButton.ToolTip = SimpleMode ? "Render to video file (Ctrl+E)" : "Render to a video or audio file (Ctrl+E)";
        if (SimpleMode && ScriptTab.IsSelected) ShowTimeline();
        var advanced = SimpleMode ? Visibility.Collapsed : Visibility.Visible;
        foreach (var element in new UIElement[]
        {
            ScriptTab, ViewScript, EditAddOverlay, EditAddBox, EditAddBlur,
            AddMenuOverlay, AddMenuBox, AddMenuBlur, AddAsOverlayMenu,
            GroupButton, EditGroup, EditUngroup, OpenGroupButton, UngroupGroupButton,
            SegmentCodeButton, OverlayCodeButton, TextCodeButton, AudioCodeButton,
            ProjectOpeningCodeButton, ProjectCustomCodeMenu,
        }) element.Visibility = advanced;
        if (SimpleMode) SetMultiSelect(false);
        else UpdateGroupButtons();  // re-enable controls that were disabled in Simple mode
        Timeline.ShowOverlays = !SimpleMode;
        Timeline.ShowCustomCodeIndicators = !SimpleMode;
        TransLengthLabel.Text = SimpleMode ? "Seconds" : "Frames";
        // Also refreshes the Add button's tooltip, which depends on the mode.
        UpdateFormatPendingUi();
        RefreshInspector();
        if (_lastGenerated != null) ShowGeneratedScript(_lastGenerated);
    }
}
