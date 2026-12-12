using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using FEngRender.Data;

namespace FEngViewer;

public partial class GLRenderControl
{
    private Point? _boxStart;
    private RectangleF _selectionBox;
    private bool _extendBoxSelection;
    private RenderTreeNode _boxPreviewNode;

    private void BeginBoxSelection(Point location, bool extend)
    {
        ResetPreview();
        _boxStart = location;
        _extendBoxSelection = extend;
        openglControl1.Cursor = Cursors.Cross;
        openglControl1.Capture = true;
    }

    private void UpdateBoxSelection(Point location)
    {
        var viewport = SurfaceBounds;
        var end = ScreenToFe(new Point(Math.Clamp(location.X, viewport.Left, viewport.Right),
            Math.Clamp(location.Y, viewport.Top, viewport.Bottom)));
        var start = ScreenToFe(_boxStart.Value);
        _selectionBox = RectangleF.FromLTRB(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
            Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
        RequestFrame();
    }

    private void EndBoxSelection(Point location)
    {
        var origin = _boxStart.Value;
        UpdateBoxSelection(location);
        var box = _selectionBox;
        _selectionBox = RectangleF.Empty;
        _boxStart = null;
        var minimum = Math.Max(3, LogicalToDeviceUnits(3));
        openglControl1.Capture = false;
        if (box.Width * Zoom >= minimum && box.Height * Zoom >= minimum)
        {
            var matches = FindBoxMatches(box);
            SetObjectSelection(_extendBoxSelection ? SelectedObjects.Concat(matches) : matches, notify: true);
            if (SelectedObjects.Count == 0)
                EditorStatus?.Invoke(EditorStrings.T("选区没有完整包含的对象", "The box did not fully contain any objects"));
        }
        else if (Distance(origin, location) < minimum)
        {
            if (_extendBoxSelection) ToggleObjectAt(location);
            else PickPoint(location);
        }
        RequestFrame();
    }

    private void ClearBoxGesture()
    {
        if (!_boxStart.HasValue && _boxPreviewNode == null) return;
        var wasDrawing = _boxStart.HasValue;
        _boxStart = null;
        _selectionBox = RectangleF.Empty;
        _boxPreviewNode = null;
        if (wasDrawing && openglControl1.Capture) openglControl1.Capture = false;
        RequestFrame();
    }

    internal bool TryGetBoxSelection(out IReadOnlyList<RenderTreeNode> matches)
    {
        matches = SelectedObjects;
        return !ReadOnly && matches.Count > 0 && (Tool == CanvasTool.BoxSelect || matches.Count > 1);
    }

    private IReadOnlyList<RenderTreeNode> FindBoxMatches(RectangleF box) =>
        PickableNodes().Where(node =>
        {
            var polygon = RenderGeometry.Polygon(node);
            return polygon.Length >= 3 && polygon.All(point => point.X >= box.Left &&
                point.X <= box.Right && point.Y >= box.Top && point.Y <= box.Bottom);
        }).ToList();

    internal void HighlightBoxSelection(RenderTreeNode node)
    {
        if (ReferenceEquals(_boxPreviewNode, node)) return;
        _boxPreviewNode = node;
        RequestFrame();
    }

    private void DrawBoxSelection(Graphics graphics)
    {
        if (_selectionBox.IsEmpty) return;
        var start = FeToScreen(_selectionBox.Location);
        var end = FeToScreen(new PointF(_selectionBox.Right, _selectionBox.Bottom));
        var bounds = RectangleF.FromLTRB(start.X, start.Y, end.X, end.Y);
        using var contrast = new Pen(Color.FromArgb(190, 14, 22, 32), 3);
        using var line = new Pen(Color.LightSkyBlue, 1.5f) { DashStyle = DashStyle.Dash };
        graphics.DrawRectangle(contrast, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        graphics.DrawRectangle(line, bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
}
