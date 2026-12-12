using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Assets;

namespace FEngViewer;

/// <summary>
/// The write-back manifest: what will be replaced in which copy, where the backup goes, and every
/// blocker that currently prevents execution. OK is only offered when the plan is executable.
/// </summary>
internal sealed class WriteBackPreviewDialog : Form
{
    public WriteBackPreviewDialog(ContainerWritePlan plan)
    {
        if (plan == null) throw new ArgumentNullException(nameof(plan));
        var executable = plan.IsExecutable;

        Text = executable
            ? EditorStrings.T("写回清单 — 确认发布", "Write-back manifest — Confirm publish")
            : EditorStrings.T("写回被阻断", "Write-back blocked");
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Shown += (_,_) => EditorTheme.Apply(this);
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        MaximizeBox = false;
        ClientSize = new Size(760, 460);
        MinimumSize = new Size(560, 340);

        var text = new TextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window,
            Font = new Font(FontFamily.GenericMonospace, 9f),
            Text = BuildManifest(plan)
        };

        var execute = new Button
        {
            Text = executable ? EditorStrings.T("执行写回", "Execute write-back") : EditorStrings.T("关闭", "Close"),
            DialogResult = executable ? DialogResult.OK : DialogResult.Cancel,
            AutoSize = true
        };
        var cancel = new Button
        {
            Text = executable ? EditorStrings.T("取消", "Cancel") : EditorStrings.T("关闭", "Close"),
            DialogResult = DialogResult.Cancel,
            AutoSize = true
        };
        if (!executable) cancel.Visible = false;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8)
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(execute);
        CancelButton = cancel;
        AcceptButton = execute;

        Controls.Add(text);
        Controls.Add(buttons);
    }

    private static string BuildManifest(ContainerWritePlan plan)
    {
        var lines = new System.Collections.Generic.List<string>();
        if (!plan.IsExecutable)
        {
            lines.Add(EditorStrings.T("当前无法写回，以下问题必须先解决：",
                "Write-back cannot proceed; these issues must be resolved first:"));
            lines.Add("");
            foreach (var blocker in plan.Blockers) lines.Add("  ✕ " + blocker);
            foreach (var item in plan.Items.Where(i => !i.IsRunnable))
            {
                lines.Add(string.Format(EditorStrings.T("  ✕ {0}（块 0x{1:X}）：",
                    "  ✕ {0} (chunk 0x{1:X}):"), item.PackageName, item.BlockOffset));
                foreach (var blocker in item.Blockers) lines.Add("      " + blocker);
            }
            lines.Add("");
        }

        lines.Add(EditorStrings.T("来源容器（只读）: ", "Source container (read-only): ") + plan.OriginalPath);
        lines.Add((plan.PublishNewCopy
                ? EditorStrings.T("新容器副本", "New container copy")
                : EditorStrings.T("工作副本（写回目标）", "Working copy (write-back target)")) +
            ": " + (plan.WorkingCopyPath ?? EditorStrings.T("(尚未创建)", "(not created yet)")));
        lines.Add(EditorStrings.T("输入 SHA256        : ", "Input SHA256       : ") +
            (plan.WorkingCopySha256 ?? "—"));
        lines.Add(EditorStrings.T("备份位置           : ", "Backup location    : ") +
            (plan.BackupPath ?? "—"));
        var replaced = plan.Items.Count(i => i.IsRunnable && !i.IsAddition);
        var added = plan.Items.Count(i => i.IsRunnable && i.IsAddition);
        lines.Add(added > 0
            ? string.Format(EditorStrings.T("容器块             : {0} 个，本次替换 {1} 个，新增 {2} 个",
                "Container chunks   : {0} total, {1} replaced, {2} added"), plan.BlockCount, replaced, added)
            : string.Format(EditorStrings.T("容器块             : {0} 个，本次替换 {1} 个",
                "Container chunks   : {0} total, {1} replaced this time"), plan.BlockCount, replaced));
        lines.Add(string.Format(EditorStrings.T("账本待写回         : {0} 个（预检阻断时也会保留计数）",
            "Ledger pending     : {0} (count retained even when preflight blocks)"), plan.PendingChangeCount));
        lines.Add("");
        foreach (var item in plan.Items.Where(i => i.IsRunnable))
        {
            lines.Add(item.IsAddition
                ? string.Format(EditorStrings.T("  ▸ 新增 {0}　{1} 字节（Binary 导入）",
                    "  ▸ Add {0}  {1} bytes (Binary import)"), item.PackageName, item.ReplacementStoredLength)
                : plan.PreserveUntouchedBlocks
                    ? string.Format(EditorStrings.T("  ▸ 替换 {0}　{1} → {2} 字节（Binary 导入）",
                        "  ▸ Replace {0}  {1} → {2} bytes (Binary import)"),
                        item.PackageName, item.StoredLength, item.ReplacementStoredLength)
                : plan.RebuildWithBinary
                ? string.Format(EditorStrings.T("  ▸ {0}　源块 0x{1:X}　{2} → {3} 字节（Binary 重建）",
                    "  ▸ {0}  source chunk 0x{1:X}  {2} → {3} bytes (Binary rebuild)"),
                    item.PackageName, item.BlockOffset, item.StoredLength, item.ReplacementStoredLength)
                : string.Format(EditorStrings.T("  ▸ {0}　块 0x{1:X}　{2} 字节（等长替换）",
                    "  ▸ {0}  chunk 0x{1:X}  {2} bytes (equal-length replacement)"),
                    item.PackageName, item.BlockOffset, item.StoredLength));
            if (!plan.PublishNewCopy) lines.Add(EditorStrings.T("      替换文件 : ", "      Replacement file   : ") + item.ReplacementPath);
            lines.Add(EditorStrings.T("      替换摘要 : ", "      Replacement SHA256 : ") + item.ReplacementSha256);
            if (!item.IsAddition)
                lines.Add(EditorStrings.T("      块内现有 : ", "      Existing in chunk  : ") + item.CurrentBlockSha256);
            lines.Add("");
        }

        if (plan.Items.Any(i => i.IsRunnable))
        {
            lines.Add(plan.PreserveUntouchedBlocks
                ? EditorStrings.T("非目标块的内容及其在解压后容器中的偏移保持原样。",
                    "Untouched chunks keep their contents and offsets in the decoded container.")
                : plan.RebuildWithBinary
                ? EditorStrings.T("重建会调整块偏移、填充和 TPK 编码；逐一核对 FNG，检查贴图像素、属性及其他资源。",
                    "A rebuild changes chunk offsets, padding, and TPK encoding; check every FNG, along with texture pixels, properties, and other resources.")
                : EditorStrings.T("非目标块（含填充与压缩块）逐字节保留，所有块偏移不变。",
                    "Non-target chunks (including padding and compressed chunks) are preserved byte-for-byte; all chunk offsets are unchanged."));
            lines.Add(EditorStrings.T("来源容器与游戏目录不会被修改；未通过候选验证不会发布。",
                "The source container and game directory are not modified; nothing is published until the candidate passes verification."));
        }
        foreach (var note in plan.Notes) lines.Add("  · " + note);
        return string.Join(Environment.NewLine, lines);
    }
}
