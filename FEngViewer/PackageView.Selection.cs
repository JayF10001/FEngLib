using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using FEngLib.Objects;
using FEngRender.Data;

namespace FEngViewer;

public partial class PackageView
{
    private uint? _treeSelectionAnchor;
    private bool _syncingObjectSelection;

    private void CanvasSelectionChanged(IReadOnlyList<RenderTreeNode> nodes)
    {
        if (_boundDocument == null) return;
        if (nodes.Count < 2)
        {
            SelectCanvasObject(nodes.FirstOrDefault());
            return;
        }
        var lead = FindObjectTreeNode(nodes[^1].GetObject().Guid);
        _treeSelectionAnchor = nodes[^1].GetObject().Guid;
        SetBatchSelection(nodes, lead);
    }

    private TreeNode FindObjectTreeNode(uint guid) =>
        treeView1.Nodes.Find($"obj:{guid:X8}", true).FirstOrDefault();

    private void SetBatchSelection(IReadOnlyList<RenderTreeNode> nodes, TreeNode lead)
    {
        var document = _boundDocument;
        if (document == null) return;
        if (viewOutput.CapturePreviewState() != null) viewOutput.ResetPreview();
        var guids = nodes.Select(node => node.GetObject().Guid).ToArray();
        if (!document.BatchSelectionGuids.SequenceEqual(guids)) document.BatchPivot = null;
        viewOutput.SetObjectSelection(nodes);
        viewOutput.BatchPivot = document.BatchPivot;
        document.BatchSelectionGuids = guids;
        document.SelectedGuid = null;
        _syncingObjectSelection = true;
        try
        {
            treeView1.SelectedNode = lead;
            lead?.EnsureVisible();
        }
        finally { _syncingObjectSelection = false; }

        LblItemIndex.Text = null;
        LblChildsCount.Text = null;
        SetPropertyTarget(null);
        treeView1.Invalidate();
        _statusLeft.Text = string.Format(EditorStrings.T(
            "已选中 {0} 个对象 · 右键查看名单 · Esc 清除",
            "{0} objects selected · Right-click for the list · Esc to clear"), nodes.Count);
    }

    private bool SelectTreeRange(TreeNode end)
    {
        if (end?.Tag is not RenderTreeNode || treeView1.Nodes.Count == 0 || !_treeSelectionAnchor.HasValue)
            return false;
        var anchor = FindObjectTreeNode(_treeSelectionAnchor.Value);
        var visible = new List<TreeNode>();
        for (var node = treeView1.Nodes[0]; node != null; node = node.NextVisibleNode)
            if (node.Tag is RenderTreeNode) visible.Add(node);
        var first = visible.IndexOf(anchor);
        var last = visible.IndexOf(end);
        if (first < 0 || last < 0) return false;
        var nodes = visible.Skip(Math.Min(first, last)).Take(Math.Abs(last - first) + 1)
            .Select(node => (RenderTreeNode)node.Tag).ToArray();
        if (nodes.Length < 2) SelectCanvasObject(nodes[0]);
        else SetBatchSelection(nodes, end);
        return true;
    }

    private void ExtendTreeSelection(Keys direction)
    {
        var current = treeView1.SelectedNode;
        _treeSelectionAnchor ??= (current?.Tag as RenderTreeNode)?.GetObject().Guid;
        for (var next = current; next != null;)
        {
            next = direction == Keys.Up ? next.PrevVisibleNode : next.NextVisibleNode;
            if (next?.Tag is not RenderTreeNode) continue;
            if (!SelectTreeRange(next)) treeView1.SelectedNode = next;
            return;
        }
    }

    private bool RestoreBatchSelection(uint[] guids, string leadKey)
    {
        if (guids == null || guids.Length < 2) return false;
        var found = guids.Select(FindObjectTreeNode).Where(node => node?.Tag is RenderTreeNode).ToArray();
        if (found.Length < 2)
        {
            _boundDocument.BatchSelectionGuids = Array.Empty<uint>();
            _boundDocument.BatchPivot = null;
            if (found.Length == 1)
            {
                SelectCanvasObject((RenderTreeNode)found[0].Tag);
                return true;
            }
            return false;
        }
        var lead = found.FirstOrDefault(node => node.Name == leadKey) ?? found[^1];
        _treeSelectionAnchor = ((RenderTreeNode)lead.Tag).GetObject().Guid;
        SetBatchSelection(found.Select(node => (RenderTreeNode)node.Tag).ToArray(), lead);
        return true;
    }

    private void ClearBatchSelectionState(RenderTreeNode anchor = null)
    {
        if (_boundDocument is { } document)
        {
            document.BatchSelectionGuids = Array.Empty<uint>();
            document.BatchPivot = null;
        }
        _treeSelectionAnchor = anchor?.GetObject().Guid;
    }

    private void RefreshBatchInspector()
    {
        if (_inspector == null || _boundDocument == null || viewOutput.SelectedObjects.Count < 2) return;
        var objects = viewOutput.SelectedObjects.Select(node => node.GetObject()).ToArray();
        CheckState Visibility(ObjectFlags flag)
        {
            var hidden = objects.Count(obj => obj.Flags.HasFlag(flag));
            return hidden == 0 ? CheckState.Checked : hidden == objects.Length ? CheckState.Unchecked : CheckState.Indeterminate;
        }
        _inspector.ShowBatchSelection(objects.Length, viewOutput.GetSelectionTransformValues(),
            Visibility(ObjectFlags.Invisible), Visibility(ObjectFlags.HideInEdit));
    }

    private void SetBatchVisibility(ObjectFlags flag, bool visible)
    {
        if (viewOutput.ReadOnly || viewOutput.SelectedObjects.Count < 2) return;
        foreach (var node in viewOutput.SelectedObjects) node.GetObject().SetFlag(flag, !visible);
    }

    private void SetBatchTransform(SelectionTransformField field, int axis, float value)
    {
        if (viewOutput.ReadOnly || viewOutput.SelectedObjects.Count < 2) return;
        var current = viewOutput.GetSelectionTransformValues();
        float Component(Vector2 pair) => axis == 0 ? pair.X : pair.Y;
        Vector2 With(Vector2 pair) => axis == 0 ? new Vector2(value, pair.Y) : new Vector2(pair.X, value);
        switch (field)
        {
            case SelectionTransformField.Position:
                new CanvasSelectionTransform(viewOutput.SelectedObjects).Translate(With(current.Position) - current.Position);
                break;
            case SelectionTransformField.Size:
                var size = Component(current.Size);
                var factor = value / size;
                if (size < 0.000001f || factor < 0.001f || factor > 1000)
                    throw new InvalidOperationException(EditorStrings.T("选区需要有非零尺寸，缩放倍率须在 0.001 到 1000 之间。",
                        "The selection needs a nonzero size and a scale factor between 0.001 and 1000."));
                new CanvasSelectionTransform(viewOutput.SelectedObjects, CanvasTool.Scale).Scale(current.Pivot, factor);
                break;
            case SelectionTransformField.Rotation:
                var delta = MathF.IEEERemainder(value - current.Angle, 360) * MathF.PI / 180;
                new CanvasSelectionTransform(viewOutput.SelectedObjects, CanvasTool.Rotate).Rotate(current.Pivot, delta);
                break;
            case SelectionTransformField.Pivot:
                viewOutput.SetSelectionPivot(With(current.Pivot));
                _boundDocument.BatchPivot = viewOutput.BatchPivot;
                break;
        }
    }

    private void NudgeObjectSelection(Vector3 delta)
    {
        if (viewOutput.ReadOnly || viewOutput.SelectedObjects.Count == 0) return;
        if (viewOutput.SelectedNode is { } single &&
            (single.PoseError != null || single.GetObject().Flags.HasFlag(ObjectFlags.ObjectLocked))) return;
        var label = viewOutput.SelectedObjects.Count > 1 ? EditorStrings.T("批量平移", "Move selected objects") :
            EditorStrings.T("微调位置", "Nudge position");
        PerformPropertyEdit(label, () => new CanvasSelectionTransform(viewOutput.SelectedObjects).Translate(new Vector2(delta.X, delta.Y)));
    }
}
