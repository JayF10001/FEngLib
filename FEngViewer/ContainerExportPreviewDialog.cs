using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Assets;

namespace FEngViewer;

/// <summary>
/// Structured confirmation surface for a container copy. The technical data stays available under
/// "技术详细信息"; the main view follows the user's decision order: output, counts, items, warnings.
/// </summary>
internal sealed class ContainerExportPreviewDialog : Form
{
    private readonly ContainerExportPlan plan;
    private readonly Label warningLabel;
    private readonly LinkLabel technicalLink;
    private readonly Panel technicalPanel;
    private readonly TableLayoutPanel technicalContent;
    private readonly ToolTip technicalToolTip = new();
    private readonly ListView detailList;
    private readonly Label detailCountLabel;
    private readonly Button exportButton;
    private readonly Button cancelButton;
    private readonly Panel contentScroll;
    private readonly int collapsedHeight;
    private bool technicalExpanded;

    public ContainerExportPreviewDialog(ContainerExportPlan plan)
    {
        this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
        var executable = plan.IsExecutable;

        Text = executable
            ? EditorStrings.T("导出容器", "Export container")
            : EditorStrings.T("导出容器 — 存在阻断项", "Export container — blocking issues present");
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(LogicalToDeviceUnits(780), LogicalToDeviceUnits(560));
        MinimumSize = new Size(LogicalToDeviceUnits(680), LogicalToDeviceUnits(480));
        collapsedHeight = ClientSize.Height;

        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = Padding.Empty
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var contentScroll = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = new Padding(0),
            Padding = Padding.Empty
        };
        this.contentScroll = contentScroll;
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(24, 16, 24, 8)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var row = 0; row < 4; row++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(130)));
        for (var row = 5; row < 8; row++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 10)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.Controls.Add(new Label
        {
            Text = executable
                ? EditorStrings.T("确认导出内容", "Confirm export contents")
                : EditorStrings.T("导出被阻断", "Export blocked"),
            AutoSize = true,
            Font = new Font(Font.FontFamily, 15f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 4)
        }, 0, 0);
        header.Controls.Add(new Label
        {
            Text = executable
                ? EditorStrings.T("请检查输出位置和资源修改内容，确认后生成容器文件。",
                    "Review the output location and resource changes, then create the container file.")
                : EditorStrings.T("请先处理以下阻断项；技术详细信息中保留了完整检查结果。",
                    "Resolve the following blocking issues first; the full check results are kept under technical details."),
            AutoSize = true,
            ForeColor = EditorTheme.Muted,
            Margin = new Padding(0, 0, 0, 0)
        }, 0, 1);
        root.Controls.Add(header, 0, 0);

        var outputSection = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 10)
        };
        outputSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outputSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputSection.Controls.Add(new Label
        {
            Text = EditorStrings.T("输出文件", "Output file"),
            AutoSize = true,
            ForeColor = EditorTheme.Muted,
            Margin = new Padding(0, 0, 0, 4)
        }, 0, 0);

        var outputCard = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = EditorTheme.Input,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(14, 12, 14, 10),
            Margin = new Padding(0)
        };
        var outputRows = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 3
        };
        outputRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outputRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outputRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outputRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var filename = new Label
        {
            Text = Path.GetFileName(plan.OutputPath),
            AutoSize = false,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Height = LogicalToDeviceUnits(24),
            Font = new Font(Font.FontFamily, 11f, FontStyle.Bold),
            Margin = new Padding(0, 0, 8, 2)
        };
        var copyPath = new Button
        {
            Text = EditorStrings.T("复制路径", "Copy path"),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 0)
        };
        copyPath.Click += (_, _) => CopyOutputPath();
        outputRows.Controls.Add(filename, 0, 0);
        outputRows.Controls.Add(copyPath, 1, 0);
        var directory = new Label
        {
            Text = Path.GetDirectoryName(plan.OutputPath) ?? "",
            AutoSize = false,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            ForeColor = EditorTheme.Muted,
            Height = LogicalToDeviceUnits(20),
            Margin = new Padding(0, 0, 0, 6)
        };
        outputRows.Controls.Add(directory, 0, 1);
        outputRows.SetColumnSpan(directory, 2);
        var outputHint = new Label
        {
            Text = EditorStrings.T("ⓘ 将生成容器副本，不会修改游戏目录或基线容器。",
                "ⓘ A container copy will be created; the game directory and baseline container are not modified."),
            AutoSize = true,
            ForeColor = EditorTheme.Muted,
            Margin = new Padding(0, 0, 0, 0)
        };
        outputRows.Controls.Add(outputHint, 0, 2);
        outputRows.SetColumnSpan(outputHint, 2);
        outputCard.Controls.Add(outputRows);
        outputSection.Controls.Add(outputCard, 0, 1);
        root.Controls.Add(outputSection, 0, 1);

        var overviewSection = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 8)
        };
        overviewSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        overviewSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        overviewSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        overviewSection.Controls.Add(new Label
        {
            Text = EditorStrings.T("修改概览", "Modification overview"),
            AutoSize = true,
            ForeColor = EditorTheme.Muted,
            Margin = new Padding(0, 0, 0, 4)
        }, 0, 0);
        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1
        };
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var fngCount = plan.FngPlan?.Items.Count ?? 0;
        var textureCaption = plan.DdsTextureCount == 0
            ? EditorStrings.T("贴图替换", "Texture replacements")
            : plan.PngTextureCount == 0
                ? string.Format(EditorStrings.T("贴图替换（DDS {0}）", "Texture replacements (DDS {0})"),
                    plan.DdsTextureCount)
                : string.Format(EditorStrings.T("贴图替换（DDS {0} / PNG {1}）", "Texture replacements (DDS {0} / PNG {1})"),
                    plan.DdsTextureCount, plan.PngTextureCount);
        cards.Controls.Add(BuildCountCard(fngCount, EditorStrings.T("FNG 修改", "FNG modifications"), new Padding(0, 0, 8, 0)), 0, 0);
        cards.Controls.Add(BuildCountCard(plan.Textures.Count, textureCaption, new Padding(8, 0, 0, 0)), 1, 0);
        overviewSection.Controls.Add(cards, 0, 1);
        root.Controls.Add(overviewSection, 0, 2);

        var detailHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 4)
        };
        detailHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        detailHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        detailHeader.Controls.Add(new Label
        {
            Text = EditorStrings.T("修改明细", "Modification details"),
            AutoSize = true,
            ForeColor = EditorTheme.Muted,
            Margin = new Padding(0, 0, 0, 0)
        }, 0, 0);
        detailCountLabel = new Label
        {
            Text = string.Format(EditorStrings.T("共 {0} 项", "{0} items total"), fngCount + plan.Textures.Count),
            AutoSize = true,
            ForeColor = EditorTheme.Muted,
            TextAlign = ContentAlignment.MiddleRight,
            Margin = new Padding(0, 0, 0, 0)
        };
        detailHeader.Controls.Add(detailCountLabel, 1, 0);
        root.Controls.Add(detailHeader, 0, 3);

        detailList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle,
            ShowItemToolTips = true,
            MinimumSize = new Size(0, LogicalToDeviceUnits(96)),
            Margin = new Padding(0, 0, 0, 8)
        };
        detailList.Columns.Add(EditorStrings.T("名称", "Name"), LogicalToDeviceUnits(280));
        detailList.Columns.Add(EditorStrings.T("修改类型", "Change type"), LogicalToDeviceUnits(120));
        detailList.Columns.Add(EditorStrings.T("大小 / 信息", "Size / info"), LogicalToDeviceUnits(240));
        AddDetailRows();
        root.Controls.Add(detailList, 0, 4);

        warningLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(LogicalToDeviceUnits(700), 0),
            Visible = false,
            Margin = new Padding(0, 0, 0, 6)
        };
        root.Controls.Add(warningLabel, 0, 5);

        technicalLink = new LinkLabel
        {
            Text = EditorStrings.T("▸ 技术详细信息", "▸ Technical details"),
            AutoSize = true,
            LinkBehavior = LinkBehavior.NeverUnderline,
            LinkColor = EditorTheme.Accent,
            ActiveLinkColor = EditorTheme.Accent,
            Margin = new Padding(0, 0, 0, 6)
        };
        technicalLink.LinkClicked += (_, _) => ToggleTechnicalDetails();
        root.Controls.Add(technicalLink, 0, 6);

        technicalPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Height = LogicalToDeviceUnits(120),
            Visible = false,
            AutoScroll = true,
            Margin = new Padding(0, 0, 0, 6)
        };
        root.Controls.Add(technicalPanel, 0, 7);
        contentScroll.Controls.Add(root);
        shell.Controls.Add(contentScroll, 0, 0);

        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            Height = LogicalToDeviceUnits(54),
            Padding = new Padding(16, 8, 16, 12),
            Margin = new Padding(0)
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Padding = new Padding(0)
        };
        exportButton = new Button
        {
            Text = EditorStrings.T("导出容器", "Export container"),
            AutoSize = true,
            Enabled = executable,
            DialogResult = DialogResult.OK,
            Margin = new Padding(8, 0, 0, 0)
        };
        cancelButton = new Button
        {
            Text = EditorStrings.T("取消", "Cancel"),
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(0)
        };
        buttons.Controls.Add(exportButton);
        buttons.Controls.Add(cancelButton);
        footer.Controls.Add(buttons);
        shell.Controls.Add(footer, 0, 1);

        Controls.Add(shell);
        AcceptButton = exportButton;
        CancelButton = cancelButton;
        Disposed += (_, _) => technicalToolTip.Dispose();
        Shown += (_, _) =>
        {
            contentScroll.AutoScrollPosition = new Point(0, 0);
            if (executable) exportButton.Focus();
            else cancelButton.Focus();
        };

        EditorTheme.Apply(this);
        outputCard.BackColor = EditorTheme.Input;
        foreach (Control card in cards.Controls)
        {
            card.BackColor = EditorTheme.Input;
        }
        detailList.BackColor = EditorTheme.Input;
        detailList.ForeColor = EditorTheme.Text;
        technicalContent = BuildTechnicalContent(plan);
        technicalPanel.Controls.Add(technicalContent);
        technicalPanel.BackColor = EditorTheme.Surface;
        EditorTheme.Apply(technicalContent);
        StyleTechnicalContent(technicalContent);
        exportButton.BackColor = executable ? EditorTheme.Accent : EditorTheme.Input;
        exportButton.ForeColor = executable ? Color.White : EditorTheme.Muted;
        exportButton.FlatAppearance.BorderColor = executable ? EditorTheme.Accent : EditorTheme.Border;
        exportButton.FlatAppearance.MouseOverBackColor = executable
            ? Color.FromArgb(0, 110, 180)
            : EditorTheme.Input;
        UpdateWarning();
    }

    private static Panel BuildCountCard(int count, string caption, Padding margin)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            Height = 76,
            BackColor = EditorTheme.Input,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = margin
        };
        card.Height = card.LogicalToDeviceUnits(76);
        card.Controls.Add(new Label
        {
            Text = count.ToString(),
            AutoSize = true,
            Font = new Font("Segoe UI", 20f, FontStyle.Bold),
            Location = new Point(card.LogicalToDeviceUnits(14), card.LogicalToDeviceUnits(5)),
            Margin = new Padding(0)
        });
        card.Controls.Add(new Label
        {
            Text = caption,
            AutoSize = true,
            ForeColor = EditorTheme.Muted,
            Location = new Point(card.LogicalToDeviceUnits(14), card.LogicalToDeviceUnits(46)),
            Margin = new Padding(0)
        });
        return card;
    }

    private void AddDetailRows()
    {
        if (plan.FngPlan != null)
        {
            foreach (var item in plan.FngPlan.Items)
            {
                var row = new ListViewItem(string.IsNullOrWhiteSpace(item.PackageName)
                    ? $"FNG 0x{item.BlockOffset:X}"
                    : item.PackageName);
                row.SubItems.Add(item.IsRunnable
                    ? plan.FngPlan.RebuildWithBinary
                        ? EditorStrings.T("Binary 重建", "Binary rebuild")
                        : EditorStrings.T("等长替换", "Same-length replacement")
                    : EditorStrings.T("FNG 阻断", "FNG blocked"));
                row.SubItems.Add(string.Format(
                    EditorStrings.T("{0:N0} 字节 · 块 0x{1:X}", "{0:N0} bytes · block 0x{1:X}"),
                    item.StoredLength, item.BlockOffset));
                row.ToolTipText = string.Format(
                    EditorStrings.T("块 0x{0:X} · {1:N0} 字节", "Block 0x{0:X} · {1:N0} bytes"),
                    item.BlockOffset, item.StoredLength);
                detailList.Items.Add(row);
            }
        }
        foreach (var texture in plan.Textures)
        {
            var name = string.IsNullOrWhiteSpace(texture.RequestName)
                ? texture.RequestId.ToString("X8")
                : texture.RequestName;
            var row = new ListViewItem(name);
            row.SubItems.Add(texture.IsDds
                ? EditorStrings.T("DDS 贴图", "DDS texture")
                : EditorStrings.T("PNG 贴图", "PNG texture"));
            row.SubItems.Add(texture.IsDds
                ? string.Format(
                    EditorStrings.T("DDS {0} · {1} × {2} · {3} mip · {4:N0} 字节",
                        "DDS {0} · {1} × {2} · {3} mip · {4:N0} bytes"),
                    texture.Format, texture.Width, texture.Height, texture.MipCount, texture.StoredLength)
                : string.Format(
                    EditorStrings.T("{0} × {1} · {2:N0} 字节", "{0} × {1} · {2:N0} bytes"),
                    texture.Width, texture.Height, texture.StoredLength));
            row.ToolTipText = $"{texture.TargetTpkName} / {texture.TargetTextureName} · {texture.TargetCompression}";
            detailList.Items.Add(row);
        }
    }

    private void ToggleTechnicalDetails()
    {
        technicalExpanded = !technicalExpanded;
        technicalPanel.Visible = technicalExpanded;
        technicalLink.Text = technicalExpanded
            ? EditorStrings.T("▾ 技术详细信息", "▾ Technical details")
            : EditorStrings.T("▸ 技术详细信息", "▸ Technical details");
        if (technicalExpanded)
        {
            var width = Math.Max(LogicalToDeviceUnits(200),
                ClientSize.Width - LogicalToDeviceUnits(48) - SystemInformation.VerticalScrollBarWidth - 4);
            technicalContent.Width = width;
            technicalContent.PerformLayout();
            var preferred = technicalContent.GetPreferredSize(new Size(width, 0)).Height;
            technicalPanel.Height = Math.Min(Math.Max(preferred, LogicalToDeviceUnits(80)),
                LogicalToDeviceUnits(320));
            var desired = collapsedHeight + technicalPanel.Height + LogicalToDeviceUnits(24);
            var workingArea = Screen.FromControl(this).WorkingArea;
            var maxClientHeight = workingArea.Height - LogicalToDeviceUnits(80);
            ClientSize = new Size(ClientSize.Width, Math.Min(desired, maxClientHeight));
            var maxTop = workingArea.Bottom - Height - LogicalToDeviceUnits(20);
            if (Top > maxTop) Top = Math.Max(workingArea.Top + LogicalToDeviceUnits(20), maxTop);
        }
        else
        {
            ClientSize = new Size(ClientSize.Width, collapsedHeight);
        }
        PerformLayout();
        if (technicalExpanded) contentScroll.ScrollControlIntoView(technicalPanel);
        else contentScroll.AutoScrollPosition = new Point(0, 0);
    }

    private void UpdateWarning()
    {
        if (!plan.IsExecutable)
        {
            var blockers = plan.Blockers
                .Concat(plan.FngPlan?.Blockers ?? new System.Collections.Generic.List<string>())
                .Concat(plan.FngPlan?.Items.SelectMany(item => item.Blockers) ??
                        Array.Empty<string>())
                .Where(blocker => !string.IsNullOrWhiteSpace(blocker))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            warningLabel.Text = blockers.Length == 0
                ? EditorStrings.T("无法导出：计划中存在未处理的阻断项。",
                    "Cannot export: the plan contains unresolved blocking issues.")
                : EditorStrings.T("无法导出：", "Cannot export: ") +
                  string.Join(EditorStrings.T("；", "; "), blockers.Take(3)) +
                  (blockers.Length > 3
                      ? EditorStrings.T("；更多信息见技术详细信息。", "; see technical details for more information.")
                      : "");
            warningLabel.ForeColor = Color.Firebrick;
            warningLabel.Visible = true;
            exportButton.Enabled = false;
            return;
        }

        if (plan.Skipped.Count > 0)
        {
            var names = plan.Skipped.Take(3).Select(item => item.Name).ToArray();
            warningLabel.Text = string.Format(
                                    EditorStrings.T("有 {0} 个贴图未包含在本次导出中：",
                                        "{0} textures were not included in this export: "),
                                    plan.Skipped.Count) +
                                string.Join(EditorStrings.T("、", ", "), names) +
                                (plan.Skipped.Count > 3 ? EditorStrings.T(" 等", " and others") : "") +
                                EditorStrings.T("。完整原因见技术详细信息。",
                                    ". See technical details for the full reasons.");
            warningLabel.ForeColor = Color.FromArgb(180, 90, 0);
            warningLabel.Visible = true;
        }
        else
        {
            warningLabel.Visible = false;
        }
    }

    private void CopyOutputPath()
    {
        try
        {
            Clipboard.SetText(plan.OutputPath);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, EditorStrings.T("复制输出路径失败：", "Failed to copy the output path: ") + error.Message,
                EditorStrings.T("导出容器", "Export container"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private TableLayoutPanel BuildTechnicalContent(ContainerExportPlan plan)
    {
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            BackColor = EditorTheme.Surface
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var rowIndex = 0;

        void AddGroup(string title, Action<TableLayoutPanel> addRows)
        {
            content.RowCount = rowIndex + 1;
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.Controls.Add(new Label
            {
                Text = title,
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
                ForeColor = EditorTheme.Text,
                Tag = "group",
                Margin = new Padding(0, rowIndex == 0 ? 0 : LogicalToDeviceUnits(10), 0, 6)
            }, 0, rowIndex++);

            var table = CreateTechnicalTable();
            addRows(table);
            content.RowCount = rowIndex + 1;
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.Controls.Add(table, 0, rowIndex++);
        }

        AddGroup(EditorStrings.T("输出信息", "Output information"), table =>
        {
            AddTechnicalRow(table, EditorStrings.T("输出文件", "Output file"), Path.GetFileName(plan.OutputPath));
            AddTechnicalRow(table, EditorStrings.T("输出目录", "Output directory"), Path.GetDirectoryName(plan.OutputPath), copy: true, mono: true);
        });

        AddGroup(EditorStrings.T("基线信息", "Baseline information"), table =>
        {
            AddTechnicalRow(table, EditorStrings.T("基线容器", "Baseline container"), Path.GetFileName(plan.SourcePath));
            AddTechnicalRow(table, EditorStrings.T("基线路径", "Baseline path"), plan.SourcePath, copy: true, mono: true);
            AddTechnicalRow(table, EditorStrings.T("基线大小", "Baseline size"),
                string.Format(EditorStrings.T("{0:N0} 字节", "{0:N0} bytes"), plan.SourceLength));
            AddTechnicalRow(table, "SHA256", plan.SourceSha256, copy: true, mono: true);
        });

        if (!string.IsNullOrWhiteSpace(plan.FngPlan?.BackupPath) ||
            !string.IsNullOrWhiteSpace(plan.LedgerDirectory))
        {
            AddGroup(EditorStrings.T("备份与写回", "Backup and write-back"), table =>
            {
                if (!string.IsNullOrWhiteSpace(plan.FngPlan?.BackupPath))
                    AddTechnicalRow(table, EditorStrings.T("FNG 阶段备份", "FNG stage backup"), plan.FngPlan.BackupPath, copy: true, mono: true);
                if (!string.IsNullOrWhiteSpace(plan.LedgerDirectory))
                {
                    AddTechnicalRow(table, EditorStrings.T("写回账本", "Write-back ledger"), plan.LedgerDirectory, copy: true, mono: true);
                    AddTechnicalRow(table, EditorStrings.T("写回版本", "Write-back version"), Path.GetFileName(plan.LedgerDirectory));
                }
            });
        }

        var hasModificationDetails = (plan.FngPlan?.Items.Count ?? 0) > 0 || plan.Textures.Count > 0;
        if (hasModificationDetails)
        {
            AddGroup(EditorStrings.T("修改技术信息", "Technical modification details"), table =>
            {
                if (plan.FngPlan != null)
                {
                    foreach (var item in plan.FngPlan.Items)
                    {
                        var name = string.IsNullOrWhiteSpace(item.PackageName)
                            ? $"FNG 0x{item.BlockOffset:X}"
                            : item.PackageName;
                        AddTechnicalRow(table, name + EditorStrings.T(" 替换摘要", " replacement digest"), item.ReplacementSha256, copy: true, mono: true);
                        AddTechnicalRow(table, name + EditorStrings.T(" 块内摘要", " in-block digest"), item.CurrentBlockSha256, copy: true, mono: true);
                        AddTechnicalRow(table, name + EditorStrings.T(" 写入方式", " write method"),
                            (plan.FngPlan.RebuildWithBinary
                                ? EditorStrings.T("Binary 重建", "Binary rebuild")
                                : EditorStrings.T("等长替换", "Same-length replacement")) + " · " +
                            string.Format(EditorStrings.T("{0:N0} → {1:N0} 字节", "{0:N0} → {1:N0} bytes"),
                                item.StoredLength, item.ReplacementStoredLength));
                        foreach (var blocker in item.Blockers)
                            AddTechnicalRow(table, name + EditorStrings.T(" 阻断", " blocker"), blocker);
                    }
                }
                foreach (var texture in plan.Textures)
                {
                    var name = string.IsNullOrWhiteSpace(texture.RequestName)
                        ? texture.RequestId.ToString("X8")
                        : texture.RequestName;
                    AddTechnicalRow(table, name + EditorStrings.T(" 覆盖类型", " override type"),
                        texture.IsDds
                            ? EditorStrings.T("DDS（原始字节，不重新编码）", "DDS (raw bytes, not re-encoded)")
                            : "PNG");
                    AddTechnicalRow(table, name + EditorStrings.T(" 格式", " format"),
                        texture.IsDds ? "DDS " + texture.Format : "PNG");
                    AddTechnicalRow(table, name + EditorStrings.T(" 尺寸", " size"),
                        $"{texture.Width} × {texture.Height}" +
                        (texture.IsDds ? $" · {texture.MipCount} mip" : ""));
                    AddTechnicalRow(table, name + EditorStrings.T(" 目标", " target"),
                        $"{texture.TargetTpkName} / {texture.TargetTextureName} · {texture.TargetCompression}");
                    AddTechnicalRow(table, name + EditorStrings.T(" 载荷 SHA256", " payload SHA256"), texture.Sha256, copy: true, mono: true);
                }
            });
        }

        var hasDiagnostics = plan.Skipped.Count > 0 || plan.Blockers.Count > 0 ||
                             plan.FngPlan?.Blockers.Count > 0 || plan.Warnings.Count > 0;
        if (hasDiagnostics)
        {
            AddGroup(EditorStrings.T("未包含与警告", "Excluded and warnings"), table =>
            {
                foreach (var skipped in plan.Skipped)
                    AddTechnicalRow(table, EditorStrings.T("未包含", "Not included"),
                        string.Format(EditorStrings.T("{0}：{1}", "{0}: {1}"), skipped.Name, skipped.Reason));
                foreach (var blocker in plan.Blockers)
                    AddTechnicalRow(table, EditorStrings.T("阻断", "Blocker"), blocker, copy: true);
                if (plan.FngPlan != null)
                    foreach (var blocker in plan.FngPlan.Blockers)
                        AddTechnicalRow(table, EditorStrings.T("FNG 阻断", "FNG blocker"), blocker, copy: true);
                foreach (var warning in plan.Warnings)
                    AddTechnicalRow(table, EditorStrings.T("警告", "Warning"), warning, copy: true);
            });
        }

        return content;
    }

    private TableLayoutPanel CreateTechnicalTable()
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            BackColor = EditorTheme.Surface
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(150)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(62)));
        return table;
    }

    private void AddTechnicalRow(TableLayoutPanel table, string label, string value,
        bool copy = false, bool mono = false)
    {
        var row = table.RowCount;
        table.RowCount = row + 1;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(30)));
        var displayValue = SingleLine(value);
        var field = new EllipsisLabel
        {
            Text = label,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = EditorTheme.Muted,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular),
            Tag = "field",
            Margin = new Padding(0, 0, LogicalToDeviceUnits(8), 0)
        };
        var valueLabel = new EllipsisLabel
        {
            Text = displayValue,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = EditorTheme.Text,
            Font = mono
                ? new Font("Consolas", 9f, FontStyle.Regular)
                : new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular),
            Tag = "value",
            Margin = new Padding(0, 0, LogicalToDeviceUnits(4), 0)
        };
        technicalToolTip.SetToolTip(valueLabel, displayValue);
        table.Controls.Add(field, 0, row);
        table.Controls.Add(valueLabel, 1, row);
        if (copy && !string.IsNullOrWhiteSpace(value))
        {
            var button = new Button
            {
                Text = EditorStrings.T("复制", "Copy"),
                AutoSize = false,
                Width = LogicalToDeviceUnits(58),
                Height = LogicalToDeviceUnits(24),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, LogicalToDeviceUnits(3), 0, LogicalToDeviceUnits(3)),
                Tag = "copy"
            };
            button.Click += (_, _) => CopyTechnicalValue(value);
            table.Controls.Add(button, 2, row);
        }
        else
        {
            table.Controls.Add(new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty }, 2, row);
        }
    }

    private static string SingleLine(string value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Replace("\r", " ").Replace("\n", " ");

    private static void StyleTechnicalContent(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is Label label && string.Equals(label.Tag as string, "field", StringComparison.Ordinal))
                label.ForeColor = EditorTheme.Muted;
            if (child.HasChildren) StyleTechnicalContent(child);
        }
    }

    private void CopyTechnicalValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        try
        {
            Clipboard.SetText(value);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, EditorStrings.T("复制失败：", "Copy failed: ") + error.Message,
                EditorStrings.T("导出容器", "Export container"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Single-line label that always ellipsizes instead of wrapping long paths.</summary>
    private sealed class EllipsisLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            using var background = new SolidBrush(BackColor);
            e.Graphics.FillRectangle(background, ClientRectangle);
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                                          TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                                          TextFormatFlags.Left;
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, BackColor, flags);
        }
    }
}
