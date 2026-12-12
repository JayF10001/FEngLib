using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace FEngViewer;

internal sealed class WheelContextMenuStrip : ContextMenuStrip, IMessageFilter
{
    private const int WmMouseWheel = 0x020A;
    private static readonly Action<ToolStripDropDownMenu, bool> ScrollItem =
        typeof(ToolStripDropDownMenu).GetMethod("ScrollInternal", BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, types: new[] { typeof(bool) }, modifiers: null)
        ?.CreateDelegate<Action<ToolStripDropDownMenu, bool>>();
    private int _wheelRemainder;

    public WheelContextMenuStrip(IContainer container) : base(container) { }

    protected override void OnOpened(EventArgs e)
    {
        _wheelRemainder = 0;
        Application.AddMessageFilter(this);
        base.OnOpened(e);
    }

    protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
    {
        Application.RemoveMessageFilter(this);
        base.OnClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Application.RemoveMessageFilter(this);
        base.Dispose(disposing);
    }

    bool IMessageFilter.PreFilterMessage(ref Message message)
    {
        if (message.Msg != WmMouseWheel || !Visible) return false;
        // A dropdown does not take focus. Windows may deliver the wheel to its source control.
        var coordinates = message.LParam.ToInt64();
        var location = PointToClient(new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16))));
        if (!ClientRectangle.Contains(location)) return false;
        ScrollWheel(unchecked((short)(message.WParam.ToInt64() >> 16)), location);
        return true;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        ScrollWheel(e.Delta, e.Location);
    }

    private void ScrollWheel(int delta, Point location)
    {
        if (ScrollItem == null || Items.Count == 0) return;
        var ticks = Math.DivRem(_wheelRemainder + delta, SystemInformation.MouseWheelScrollDelta, out _wheelRemainder);
        var lines = SystemInformation.MouseWheelScrollLines;
        if (ticks == 0 || lines == 0) return;

        // Use the same WinForms item scrolling as the menu's arrow buttons.
        var viewport = DisplayRectangle;
        if (lines < 0)
            lines = Math.Max(1, Items.Cast<ToolStripItem>().Count(item => viewport.IntersectsWith(item.Bounds)) - 1);
        var steps = Math.Min(Items.Count, (long)Math.Abs(ticks) * lines);
        var up = ticks > 0;
        for (var i = 0; i < steps; i++)
        {
            if (up ? Items[0].Bounds.Top >= viewport.Top : Items[^1].Bounds.Bottom <= viewport.Bottom) break;
            ScrollItem(this, up);
        }

        // Re-run hover tracking for the item now underneath a stationary mouse.
        if (viewport.Contains(location)) base.OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, location.X, location.Y, 0));
        else base.OnMouseLeave(EventArgs.Empty);
    }
}
