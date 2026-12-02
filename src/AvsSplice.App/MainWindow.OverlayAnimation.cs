using System.Windows;
using System.Windows.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Overlay inspector bindings for the shared motion UI.</summary>
public partial class MainWindow
{
    private MotionControls OverlayMotionControls => new(OverlayX, OverlayY, OverlayAnimate,
        OverlayAnimPanel, OverlayAnimInfo, OverlayPrevKey, OverlayNextKey, OverlayAddKey,
        OverlayDeleteKey, OverlayEasingBox);

    private void RefreshOverlayMotion(OverlayItem item) => RefreshMotion(item, OverlayMotionControls);
    private bool MoveSelectedOverlay(OverlayItem item, int x, int y, string label) =>
        MoveSelectedMotion(item, x, y, label);
    private void DeleteOverlayKeyframe(OverlayItem item, int local) => DeleteMotionKeyframe(item, local);

    private void OnOverlayAnimateClick(object sender, RoutedEventArgs e) => ToggleMotion(SelectedOverlay, OverlayAnimate);
    private void OnOverlayAddKeyframe(object sender, RoutedEventArgs e) => AddMotionKeyframe(SelectedOverlay);
    private void OnOverlayDeleteKeyframe(object sender, RoutedEventArgs e) => DeleteMotionKeyframe(SelectedOverlay);
    private void OnOverlayPrevKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedOverlay, next: false);
    private void OnOverlayNextKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedOverlay, next: true);
    private void OnOverlayEasingChanged(object sender, SelectionChangedEventArgs e) => ChangeMotionEasing(SelectedOverlay, OverlayEasingBox);
}
