using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KitePhone.UI;

/// <summary>A finger on the touchscreen in the Phone window (owner, 2026-12-10: "I cannot scroll the ui with the
/// touchscreen, its just keep selecting element, in all tab"): a swipe scrolls, a tap chooses or opens as a click
/// does, and press and hold is Windows' own right click (the menu). Dragging out is the mouse's only (owner: "forget
/// drag and drop"). Two parts: the app takes touch through Windows' pointer messages (EnablePointerSupport in
/// KitePhone.csproj; through the old tablet service the finger came only as a mouse), and every scroll area pans
/// by touch (PanningMode, None by default outside the lists). WPF then holds a touch back from the mouse until it
/// is clear it is a tap, so a swipe scrolls and a tap still chooses.</summary>
internal static class TouchScroll
{
    public static void Enable()
    {
        // SizeChanged, not Loaded: WPF raises Loaded only on elements that have a handler of their own, so the
        // lists' scroll areas never heard it; every scroll area gets a size before it can be touched
        EventManager.RegisterClassHandler(typeof(ScrollViewer), FrameworkElement.SizeChangedEvent,
            new SizeChangedEventHandler((s, _) => Pan((ScrollViewer)s)));
        // the end of a list: no bounce of the whole window
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.ManipulationBoundaryFeedbackEvent,
            new EventHandler<ManipulationBoundaryFeedbackEventArgs>((_, e) => e.Handled = true));
    }

    static void Pan(ScrollViewer sv)
    {
        if (sv.PanningMode == PanningMode.None)
            sv.PanningMode = sv.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled
                ? PanningMode.VerticalOnly : PanningMode.VerticalFirst;
    }

    /// <summary>A mouse event WPF made from a finger: it never starts a drag out (that is the mouse's).</summary>
    public static bool FromTouch(MouseEventArgs e) => e.StylusDevice is not null;
}
