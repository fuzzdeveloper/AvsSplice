using System.Windows;
using System.Windows.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Text inspector bindings for the shared motion UI.</summary>
public partial class MainWindow
{
    private MotionControls TextMotionControls => new(TextX, TextY, TextAnimate,
        TextAnimPanel, TextAnimInfo, TextPrevKey, TextNextKey, TextAddKey,
        TextDeleteKey, TextEasingBox);

    private void RefreshTextMotion(TextItem item) => RefreshMotion(item, TextMotionControls);
    private bool MoveSelectedText(TextItem item, int x, int y, string label) =>
        MoveSelectedMotion(item, x, y, label);
    private void DeleteTextKeyframe(TextItem item, int local) => DeleteMotionKeyframe(item, local);

    private void OnTextAnimateClick(object sender, RoutedEventArgs e) => ToggleMotion(SelectedText, TextAnimate);
    private void OnTextAddKeyframe(object sender, RoutedEventArgs e) => AddMotionKeyframe(SelectedText);
    private void OnTextDeleteKeyframe(object sender, RoutedEventArgs e) => DeleteMotionKeyframe(SelectedText);
    private void OnTextPrevKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedText, next: false);
    private void OnTextNextKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedText, next: true);
    private void OnTextEasingChanged(object sender, SelectionChangedEventArgs e) => ChangeMotionEasing(SelectedText, TextEasingBox);
}
