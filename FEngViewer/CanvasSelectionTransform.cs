using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FEngLib.Objects;
using FEngRender.Data;

namespace FEngViewer;

/// <summary>Applies a canvas-space edit to selected roots. Their descendants inherit the edit.</summary>
internal sealed class CanvasSelectionTransform
{
    private readonly List<Target> _targets = new();

    private readonly record struct Target(IObject<ObjectData> Object, Matrix4x4 Inverse,
        Vector2 Pivot, float RotationDirection);

    public CanvasSelectionTransform(IReadOnlyList<RenderTreeNode> selection, CanvasTool tool = CanvasTool.Move)
    {
        var selected = new HashSet<IObject<ObjectData>>(selection.Select(node => node.GetObject()), ReferenceEqualityComparer.Instance);
        if (selection.Any(node => node.GetObject().Flags.HasFlag(ObjectFlags.ObjectLocked)))
            throw new InvalidOperationException(EditorStrings.T("选区包含已锁定对象，无法变换。", "The selection contains a locked object."));

        foreach (var node in selection)
        {
            var obj = node.GetObject();
            if (HasSelectedAncestor(obj, selected)) continue;
            if (node.PoseError != null || !RenderGeometry.TryParentPlaneInverse(node, out var inverse))
                throw new InvalidOperationException(EditorStrings.T("选区中有对象的父变换不可逆或轨道无法求值。",
                    "An object in the selection has a non-invertible parent transform or invalid tracks."));
            var pivot = Vector2.Zero;
            var direction = 1f;
            if (tool is CanvasTool.Scale or CanvasTool.Rotate)
            {
                var pose = node.EvaluatedData;
                var parent = node.ParentTransform;
                if (Math.Abs(pose.Rotation.X) > 0.0001f || Math.Abs(pose.Rotation.Y) > 0.0001f ||
                    Math.Abs(parent.M13) > 0.0001f || Math.Abs(parent.M23) > 0.0001f ||
                    Math.Abs(parent.M31) > 0.0001f || Math.Abs(parent.M32) > 0.0001f)
                    throw new InvalidOperationException(EditorStrings.T("选区中有对象处于 3D 倾斜姿态，无法批量缩放或旋转。",
                        "The selection contains a 3D tilt and cannot be scaled or rotated together."));
                var point = Vector3.Transform(pose.Position + pose.Pivot, parent);
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                    throw new InvalidOperationException(EditorStrings.T("选区包含无效的旋转中心。", "The selection contains an invalid pivot."));
                pivot = new Vector2(point.X, point.Y);
                if (tool == CanvasTool.Rotate) direction = GetRotationDirection(parent);
            }
            _targets.Add(new Target(obj, inverse, pivot, direction));
        }
    }

    private static float GetRotationDirection(Matrix4x4 parent)
    {
        var x = new Vector2(parent.M11, parent.M12);
        var y = new Vector2(parent.M21, parent.M22);
        var tolerance = Math.Max(x.LengthSquared(), y.LengthSquared()) * 0.0001f;
        // Conjugating a world rotation through a non-uniform parent would require shear.
        if (Math.Abs(x.LengthSquared() - y.LengthSquared()) > tolerance ||
            Math.Abs(Vector2.Dot(x, y)) > tolerance)
            throw new InvalidOperationException(EditorStrings.T(
                "选区中有对象的父组带非等比缩放或剪切，无法绕共同中心旋转。可选中父组一起旋转。",
                "A parent has non-uniform scale or shear. Select that parent to rotate its contents together."));
        return x.X * y.Y - x.Y * y.X < 0 ? -1 : 1;
    }

    private static bool HasSelectedAncestor(IObject<ObjectData> obj, HashSet<IObject<ObjectData>> selection)
    {
        for (var parent = obj.Parent; parent != null; parent = parent.Parent)
            if (selection.Contains(parent)) return true;
        return false;
    }

    public void Translate(Vector2 delta)
    {
        foreach (var target in _targets) Translate(target, delta);
    }

    public void Scale(Vector2 center, float factor)
    {
        if (factor == 1) return;
        foreach (var target in _targets)
        {
            ObjectPropertyEditing.Scale(target.Object, new Vector3(factor, factor, 1));
            Translate(target, (target.Pivot - center) * (factor - 1));
        }
    }

    public void Rotate(Vector2 center, float angle)
    {
        if (angle == 0) return;
        var rotation = Matrix3x2.CreateRotation(angle);
        foreach (var target in _targets)
        {
            ObjectPropertyEditing.Rotate(target.Object,
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle * target.RotationDirection));
            var offset = target.Pivot - center;
            Translate(target, Vector2.TransformNormal(offset, rotation) - offset);
        }
    }

    private static void Translate(Target target, Vector2 delta)
    {
        if (delta == Vector2.Zero) return;
        var local = Vector3.TransformNormal(new Vector3(delta, 0), target.Inverse);
        ObjectPropertyEditing.SetPosition(target.Object, target.Object.Data.Position + new Vector3(local.X, local.Y, 0));
    }
}
