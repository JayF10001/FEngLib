using System;
using System.Drawing;
using System.Linq;
using System.Numerics;
using FEngRender.Data;

namespace FEngViewer;

internal enum SelectionTransformField { Position, Size, Rotation, Pivot }

internal readonly record struct SelectionTransformValues(
    Vector2 Position, Vector2 Size, float Angle, Vector2 Pivot);

public partial class GLRenderControl
{
    private SelectionPivot? _selectionPivot;
    private Vector2 _batchEffectPivot;

    internal SelectionPivot? BatchPivot
    {
        get => _selectionPivot;
        set
        {
            if (_selectionPivot == value) return;
            _selectionPivot = value;
            _batchHandlePivot = null;
            RequestFrame();
        }
    }

    internal SelectionTransformValues GetSelectionTransformValues()
    {
        var points = SelectedObjects.SelectMany(RenderGeometry.Polygon).Where(IsFinite).ToArray();
        if (points.Length == 0)
            points = SelectedObjects.Select(PivotPoint).Where(IsFinite).ToArray();
        var bounds = RenderGeometry.Bounding(points);
        var position = new Vector2(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        var angle = 0f;
        foreach (var node in SelectedObjects)
        {
            var world = node.Transform;
            if (float.IsFinite(world.M11) && float.IsFinite(world.M12) &&
                (Math.Abs(world.M11) > 0.000001f || Math.Abs(world.M12) > 0.000001f))
            {
                angle = MathF.Atan2(world.M12, world.M11) * 180 / MathF.PI;
                break;
            }
        }
        return new SelectionTransformValues(position, new Vector2(bounds.Width, bounds.Height), angle, GetSelectionPivot(position));
    }

    internal void SetSelectionPivot(Vector2 point)
    {
        foreach (var node in SelectedObjects)
        {
            if (!Matrix3x2.Invert(SelectionAnchorPlane(node), out var inverse)) continue;
            var local = Vector2.Transform(point, inverse);
            if (!float.IsFinite(local.X) || !float.IsFinite(local.Y)) continue;
            BatchPivot = new SelectionPivot(node.GetObject().Guid, local);
            return;
        }
        throw new InvalidOperationException(EditorStrings.T("选区中没有可定位旋转中心的对象。",
            "No object in the selection can anchor the pivot."));
    }

    private Vector2 GetSelectionPivot(Vector2 fallback)
    {
        if (BatchPivot is not { } pivot) return fallback;
        var anchor = SelectedObjects.FirstOrDefault(node => node.GetObject().Guid == pivot.AnchorGuid);
        if (anchor == null) return fallback;
        var point = Vector2.Transform(pivot.LocalPoint, SelectionAnchorPlane(anchor));
        return float.IsFinite(point.X) && float.IsFinite(point.Y) ? point : fallback;
    }

    private Vector2 ToCanvasPoint(RectangleF screenBounds)
    {
        var point = ScreenToFe(new PointF(screenBounds.Left + screenBounds.Width / 2,
            screenBounds.Top + screenBounds.Height / 2));
        return new Vector2(point.X, point.Y);
    }

    private static Matrix3x2 SelectionAnchorPlane(RenderTreeNode node)
    {
        var matrix = node.Transform;
        return new Matrix3x2(matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M41, matrix.M42);
    }

    private static bool IsFinite(PointF point) => float.IsFinite(point.X) && float.IsFinite(point.Y);
}
