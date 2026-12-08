// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace AvsSplice.App.Controls;

/// <summary>
/// UI Automation peer for <see cref="TimelineView"/>. A bare <c>FrameworkElement</c> has no peer at
/// all, so the timeline used to be invisible to screen readers and to UI-automation drivers.
/// One child peer is exposed per clip/overlay/text/audio item: the timeline paints itself, so these
/// peers are the only way to name an item, ask where it is, or select it without clicking pixels.
/// </summary>
internal sealed class TimelineAutomationPeer(TimelineView timeline) : FrameworkElementAutomationPeer(timeline)
{
    protected override string GetClassNameCore() => nameof(TimelineView);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

    protected override List<AutomationPeer>? GetChildrenCore()
    {
        var items = timeline.AutomationItems();
        if (items.Count == 0) return null;
        var peers = new List<AutomationPeer>(items.Count);
        foreach (var item in items)
            peers.Add(new TimelineItemAutomationPeer(timeline, item, timeline.AutomationItemName(item)));
        return peers;
    }
}

/// <summary>One timeline item as a ListItem: named, bounded, selectable and invokable.</summary>
internal sealed class TimelineItemAutomationPeer(TimelineView timeline, TimelineSel item, string name)
    : AutomationPeer, ISelectionItemProvider, IInvokeProvider
{
    public TimelineSel Item => item;

    protected override string GetNameCore() => name;

    protected override string GetAutomationIdCore() => $"TimelineItem:{item.Kind}:{item.Index}";

    protected override string GetClassNameCore() => "TimelineItem";

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

    protected override string GetAcceleratorKeyCore() => "";

    protected override string GetAccessKeyCore() => "";

    protected override string GetHelpTextCore() => "";

    protected override string GetItemStatusCore() => "";

    protected override string GetItemTypeCore() => item.Kind.ToString();

    protected override AutomationPeer? GetLabeledByCore() => null;

    protected override AutomationOrientation GetOrientationCore() => AutomationOrientation.None;

    protected override Point GetClickablePointCore()
    {
        var r = GetBoundingRectangleCore();
        return r.IsEmpty ? new Point(double.NaN, double.NaN) : new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
    }

    protected override bool IsKeyboardFocusableCore() => false;

    protected override bool IsPasswordCore() => false;

    protected override bool IsRequiredForFormCore() => false;

    protected override void SetFocusCore() { }

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    protected override bool IsEnabledCore() => timeline.IsEnabled;

    protected override bool IsOffscreenCore() => !timeline.IsVisible;

    protected override bool HasKeyboardFocusCore() => timeline.Selection == item;

    protected override List<AutomationPeer>? GetChildrenCore() => null;

    protected override Rect GetBoundingRectangleCore()
    {
        var local = timeline.AutomationItemBounds(item);
        if (local.IsEmpty || PresentationSource.FromVisual(timeline) is null) return Rect.Empty;
        try
        {
            var screen = timeline.PointToScreen(new Point(local.Left, local.Top));
            return new Rect(screen, new Size(local.Width, local.Height));
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty; // not connected to a presentation source yet
        }
    }

    public override object? GetPattern(PatternInterface patternInterface) => patternInterface switch
    {
        PatternInterface.SelectionItem or PatternInterface.Invoke => this,
        _ => null,
    };

    // ---- ISelectionItemProvider ----------------------------------------------------------

    bool ISelectionItemProvider.IsSelected => timeline.AutomationIsSelected(item);

    IRawElementProviderSimple ISelectionItemProvider.SelectionContainer =>
        ProviderFromPeer(UIElementAutomationPeer.CreatePeerForElement(timeline));

    void ISelectionItemProvider.Select() => timeline.AutomationSelect(item, add: false);

    void ISelectionItemProvider.AddToSelection() => timeline.AutomationSelect(item, add: true);

    void ISelectionItemProvider.RemoveFromSelection() => timeline.AutomationDeselect(item);

    // ---- IInvokeProvider -----------------------------------------------------------------

    void IInvokeProvider.Invoke() => timeline.AutomationSelect(item, add: false);
}
