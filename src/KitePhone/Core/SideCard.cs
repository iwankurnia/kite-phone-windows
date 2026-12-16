// Where a phone app's window opens (KiteOS kitephone/sidecard.py, kite-phone 1.3.18): at the right edge of the
// screen, like a side card (owner, 2026-12-16: "always open new app stream window on the right side of the screen
// like a side card"), at the bottom ("the window should align to bottom, especially on landscape"), GAP points from
// the edge and from the taskbar. The size is the window's own. Only a window that opens is put there; after that it
// goes where it is dragged. Pure numbers here (the tests check them); Win/AppFrames.cs moves the window.
namespace KitePhone.Core;

public static class SideCard
{
    /// <summary>Points to the screen's edge and to the taskbar (KiteOS GAP, as the shell's own cards).</summary>
    public const double Gap = 8;

    /// <summary>The top left of a window of WIDTH × HEIGHT (what shows of it, without Windows' invisible resize
    /// borders) in the work area LEFT, TOP, ROOMWIDTH × ROOMHEIGHT, all in physical pixels at SCALE. Too large a window
    /// starts at the room's left or top, so its title bar shows.</summary>
    public static (int X, int Y) Spot(int width, int height, int left, int top, int roomWidth, int roomHeight, double scale)
    {
        int gap = (int)Math.Round(Gap * (scale > 0 ? scale : 1.0));
        return (Math.Max(left, left + roomWidth - gap - width), Math.Max(top, top + roomHeight - gap - height));
    }
}
