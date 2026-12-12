using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace FEngViewer;

/// <summary>Measures the inspector rows once per width.</summary>
internal sealed class InspectorRows : Panel
{
    private readonly List<(Label Label, Control Value)> _rows = new();
    private int _measuredWidth = -1;
    private bool _arranging;

    public InspectorRows()
    {
        Dock = DockStyle.Top;
        Padding = new Padding(8);
    }

    public void AddRow(Label label, Control value)
    {
        value.Dock = DockStyle.None;
        _rows.Add((label, value));
        if (label != null) Controls.Add(label);
        Controls.Add(value);
    }

    public void Relayout()
    {
        _measuredWidth = -1;
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_arranging || _measuredWidth == ClientSize.Width || ClientSize.Width <= Padding.Horizontal)
            return;

        _arranging = true;
        _measuredWidth = ClientSize.Width;
        try
        {
            var width = ClientSize.Width - Padding.Horizontal;
            var labelWidth = width * 38 / 100;
            var top = Padding.Top;
            foreach (var (label, value) in _rows)
            {
                if (!value.Visible) continue;
                var height = label == null ? 0 : Place(label, Padding.Left, top, labelWidth);
                var offset = label == null ? 0 : labelWidth;
                height = Math.Max(height, Place(value, Padding.Left + offset, top, width - offset));
                top += height;
            }
            Height = top + Padding.Bottom;
        }
        finally { _arranging = false; }
    }

    private static int Place(Control control, int left, int top, int width)
    {
        var margin = control.Margin;
        width = Math.Max(1, width - margin.Horizontal);
        var height = control.AutoSize ? control.GetPreferredSize(new Size(width, 0)).Height : control.Height;
        control.SetBounds(left + margin.Left, top + margin.Top, width, height);
        return height + margin.Vertical;
    }
}
