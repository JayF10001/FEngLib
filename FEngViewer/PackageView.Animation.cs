using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Editing;
using FEngLib.Objects;
using FEngLib.Scripts;
using FEngLib.Utils;

namespace FEngViewer;

public partial class PackageView
{
    private Script CopyAnimationScript(IObject<ObjectData> obj, Script script)
    {
        if (!CanEditAnimationScript(obj, script)) return null;
        var package = _currentPackage;
        Script copy = null;
        viewOutput.CancelInteraction();
        PerformEdit(EditorStrings.T("复制动画脚本", "Duplicate animation script"),
            () => copy = ScriptEditing.Duplicate(package, obj, script));
        return copy;
    }

    private void RenameAnimationScript(IObject<ObjectData> obj, Script script)
    {
        if (!CanEditAnimationScript(obj, script) || script.Id == TwoPointAnimation.InitId) return;
        var label = EditorStrings.T("重命名脚本", "Rename script");
        var input = _packageViewExtensions.ObjectInput(ScriptLabel(script), false, label);
        if (!input.NameHash.HasValue || (input.NameHash.Value == script.Id && input.Name == script.Name)) return;
        var package = _currentPackage;
        viewOutput.CancelInteraction();
        PerformEdit(label, () => ScriptEditing.Rename(package, obj, script, input.Name, input.NameHash.Value));
    }

    private bool CanEditAnimationScript(IObject<ObjectData> obj, Script script) =>
        obj != null && script != null && !viewOutput.ReadOnly && _currentPackage?.Objects.Contains(obj) == true &&
        (_boundDocument ?? ActiveDocument)?.History != null && obj.GetScripts().Contains(script) && ValidateChildren();

    private void DeleteAnimationScript(IObject<ObjectData> obj, Script script)
    {
        if (!CanEditAnimationScript(obj, script)) return;
        var package = _currentPackage;

        var references = ScriptDeletion.Scan(package, obj, script);
        var isInit = script.Id == TwoPointAnimation.InitId;
        var label = EditorStrings.T("删除动画脚本", "Delete animation script");
        if (references.HasReferences || isInit)
        {
            var prompt = string.Format(EditorStrings.T("删除脚本「{0}」？", "Delete script “{0}”?"), ScriptLabel(script));
            if (references.EventIds.Count > 0)
            {
                string EventLabel(uint id)
                {
                    var name = package.MessageDefinitions.FirstOrDefault(item => !string.IsNullOrEmpty(item.Name) &&
                        Hashing.BinHash(item.Name) == id)?.Name ?? AppService.Instance.HashResolver.ResolveNameHash(null, id);
                    return name == null ? $"0x{id:X8}" : AnimationEventLabels.DisplayName(name);
                }
                prompt += "\n\n" + string.Format(EditorStrings.T("引用此脚本的事件（{0}）", "Events referencing this script ({0})"),
                    references.EventIds.Count) + "\n" + string.Join(", ", references.EventIds.Take(4).Select(EventLabel)) +
                    (references.EventIds.Count > 4 ? "…" : "");
            }
            if (references.Predecessors.Count > 0)
                prompt += "\n\n" + string.Format(EditorStrings.T("前序脚本（{0}）", "Preceding scripts ({0})"),
                    references.Predecessors.Count) + "\n" + string.Join(", ", references.Predecessors.Take(4).Select(ScriptLabel)) +
                    (references.Predecessors.Count > 4 ? "…" : "");
            if (isInit)
                prompt += "\n\n" + EditorStrings.T("INIT 在界面加载时自动执行。删除可能改变对象初始布局。",
                    "INIT runs when the interface loads. Deletion may change the object's initial layout.");
            if (references.HasReferences)
                prompt += "\n\n" + (references.ScriptIdRemains
                    ? EditorStrings.T("还有一段脚本使用相同 ID，以上引用会继续使用该 ID。",
                        "Another script uses the same ID. These references will keep using that ID.")
                    : EditorStrings.T("确认后会解除以上引用。", "Confirming detaches these references."));
            prompt += "\n\n" + EditorStrings.T("后续脚本会保留。", "Follow-up scripts are kept.");
            if (MessageBox.Show(this, prompt, label, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        }

        viewOutput.CancelInteraction();
        PerformEdit(label, () => ScriptDeletion.Delete(package, obj, script, detachReferences: references.HasReferences));
    }

    private static string ScriptLabel(Script script) => script.Name ?? $"0x{script.Id:X8}";

    private void OpenAnimationEditor(IObject<ObjectData> obj, Script selected = null)
    {
        if (obj?.Data == null || viewOutput.ReadOnly || _currentPackage?.Objects.Contains(obj) != true ||
            (_boundDocument ?? ActiveDocument)?.History == null || !ValidateChildren()) return;

        viewOutput.CancelInteraction();
        viewOutput.ResetPreview();
        using var dialog = new AnimationScriptDialog(_currentPackage, obj, selected, _inspector.WheelAdjustsValues,
            (tracks, sourceId, duration) => viewOutput.StartDraftPreview(obj, tracks, sourceId, duration),
            viewOutput.ResetPreview);
        // Keep as much of the canvas in view as possible during modal trial playback.
        var area = Screen.FromControl(this).WorkingArea;
        dialog.Height = Math.Min(dialog.Height, area.Height - 16);
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new Point(Math.Max(area.Left, Math.Min(Right, area.Right) - dialog.Width - 12),
            Math.Max(area.Top, Math.Min(Top + 68, area.Bottom - dialog.Height)));
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var label = dialog.SelectedScript == null
            ? EditorStrings.T("新建动画脚本", "Create animation script")
            : EditorStrings.T("编辑动画脚本", "Edit animation script");
        PerformEdit(label, () =>
        {
            var script = dialog.ApplyTracks
                ? TwoPointAnimation.Apply(obj, dialog.SelectedScript, dialog.AppliedName, dialog.Duration, dialog.Replacements)
                : dialog.SelectedScript;
            AnimationTriggers.Apply(_currentPackage, obj, script, dialog.SelectedEventIds, dialog.NextScriptId, dialog.ReplaceEventScripts);
        });
    }
}
