using System;
using System.Drawing;
using System.Windows.Forms;

namespace FEngViewer;

/// <summary>
/// Changes the value only when wheel editing is enabled and this field has focus and the pointer.
/// Otherwise, the wheel scrolls the inspector.
/// </summary>
internal sealed class InspectorNumericUpDown : NumericUpDown
{
    private readonly Func<bool> wheelEditingEnabled;

    public InspectorNumericUpDown(Func<bool> wheelEditingEnabled)
    {
        this.wheelEditingEnabled = wheelEditingEnabled;
    }

    public event EventHandler WheelValueChanged;
    internal bool HasPendingEdit => UserEdit || Tag is decimal committed && Value != committed;

    internal void BindValue(decimal value)
    {
        UserEdit = false;
        Value = value;
        UpdateEditText();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
        => HandleWheel(e, e.Location);

    private void HandleWheel(MouseEventArgs e, Point location)
    {
        if (wheelEditingEnabled() && ContainsFocus && !ReadOnly && ClientRectangle.Contains(location))
        {
            var previous = Value;
            base.OnMouseWheel(e);
            if (Value != previous) WheelValueChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        WheelScroll.Forward(this, e.Delta);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        foreach (Control child in Controls)
        {
            child.MouseWheel -= ChildMouseWheel;
            child.MouseWheel += ChildMouseWheel;
        }
    }

    private void ChildMouseWheel(object sender, MouseEventArgs e)
    {
        var child = (Control)sender;
        HandleWheel(e, PointToClient(child.PointToScreen(e.Location)));
    }
}
