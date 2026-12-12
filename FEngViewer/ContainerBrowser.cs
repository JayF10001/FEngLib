using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using FEngLib.Assets;

namespace FEngViewer;

/// <summary>
/// Container selection and extraction. Extraction only writes working copies; the imported FNGs
/// are handed to the workspace as an index, so no tabs are created here.
/// </summary>
internal sealed class ContainerBrowser : Form
{
    private readonly Func<string, string, string, IReadOnlyList<string>, string> _importFiles;
    private string _sourcePath;
    private FngContainer _container;
    private bool _busy;
    private bool _outputEdited;

    private readonly TextBox _containerPath = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly Button _browseContainer = new() { Text = EditorStrings.T("浏览…", "Browse…"), AutoSize = true };
    private readonly TextBox _filter = new() { Dock = DockStyle.Fill, PlaceholderText = EditorStrings.T("按名称过滤 FNG", "Filter FNGs by name") };
    private readonly Label _filterCount = new() { AutoSize = true, TextAlign = ContentAlignment.MiddleRight };
    private readonly ListView _entries = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = true,
        HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable
    };
    private readonly TextBox _output = new() { Dock = DockStyle.Fill };
    private readonly Button _browseOutput = new() { Text = EditorStrings.T("浏览…", "Browse…"), AutoSize = true };
    private readonly ComboBox _existing = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly Label _policyHint = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoSize = true, MaximumSize = new Size(980, 0) };
    private readonly Button _extractSelected = new() { Text = EditorStrings.T("提取选中项并打开", "Extract selected and open"), AutoSize = true, Enabled = false };
    private readonly Button _extractAll = new() { Text = EditorStrings.T("提取全部并打开标签", "Extract all and open tabs"), AutoSize = true, Enabled = false };
    private readonly Button _cancel = new() { Text = EditorStrings.T("取消", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly Button _binaryRuntime = new() { Text = EditorStrings.T("配置 Binary…", "Configure Binary…"), AutoSize = true };

    public string ExtractionSummary { get; private set; }

    /// <summary>The container this browser was opened on; the write-back session binds to it.</summary>
    public string SourceContainerPath => _sourcePath;

    /// <summary>Extraction output of the last successful run; null until then.</summary>
    public string ExtractionOutputDirectory { get; private set; }

    public ContainerBrowser(string sourcePath, Func<string, string, string, IReadOnlyList<string>, string> importFiles)
    {
        _sourcePath = sourcePath;
        _importFiles = importFiles ?? throw new ArgumentNullException(nameof(importFiles));
        Text = EditorStrings.T("容器 FNG · ", "Container FNG · ") + Path.GetFileName(sourcePath);
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1000, 620);
        MinimumSize = new Size(760, 460);
        ShowInTaskbar = false;
        Shown += (_,_) => EditorTheme.Apply(this);

        _entries.Columns.Add(EditorStrings.T("名称", "Name"), 280);
        _entries.Columns.Add(EditorStrings.T("类型", "Type"), 100);
        _entries.Columns.Add(EditorStrings.T("大小", "Size"), 90);
        _entries.Columns.Add(EditorStrings.T("状态", "Status"), 300);

        _existing.Items.AddRange(new object[]
        {
            EditorStrings.T("停止提取（不覆盖）", "Stop extraction (do not overwrite)"),
            EditorStrings.T("跳过已有文件", "Skip existing files"),
            EditorStrings.T("覆盖同名文件", "Overwrite files with the same name")
        });
        _existing.SelectedIndexChanged += (_, _) =>
        {
            _policyHint.Text = _existing.SelectedIndex switch
            {
                1 => EditorStrings.T("保留输出目录中已有的 FNG 与来源记录，并把已有 FNG 一起加入工作区。",
                    "Keep the existing FNGs and source records in the output folder, and add the existing FNGs to the workspace as well."),
                2 => EditorStrings.T("用来源容器中的原始 FNG 替换输出文件及来源记录，已有编辑会被覆盖。",
                    "Replace the output files and source records with the original FNGs from the source container; existing edits will be overwritten."),
                _ => EditorStrings.T("发现同名 FNG 或来源记录时，停止整批提取，不写入任何文件。",
                    "If an FNG or source record with the same name is found, stop the whole batch and write no files.")
            };
        };
        _existing.SelectedIndex = 1;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(12) };
        for (var i = 0; i < 8; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles[3] = new RowStyle(SizeType.Percent, 100);

        layout.Controls.Add(BuildPathRow(EditorStrings.T("来源容器：", "Source container:"), _containerPath, _browseContainer), 0, 0);
        layout.Controls.Add(BuildFilterRow(), 0, 1);
        layout.Controls.Add(_status, 0, 2);
        layout.Controls.Add(_entries, 0, 3);
        layout.Controls.Add(BuildPathRow(EditorStrings.T("输出文件夹：", "Output folder:"), _output, _browseOutput), 0, 4);
        layout.Controls.Add(BuildPolicyRow(), 0, 5);
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(960, 0),
            ForeColor = SystemColors.GrayText,
            Text = EditorStrings.T("提取只写入工作副本，不会修改来源容器或游戏目录。",
                "Extraction writes only to working copies; the source container and game directory are not modified.")
        }, 0, 6);
        layout.Controls.Add(BuildButtonRow(), 0, 7);
        Controls.Add(layout);

        CancelButton = _cancel;
        _filter.TextChanged += (_, _) => Populate();
        _entries.SelectedIndexChanged += (_, _) => UpdateButtons();
        _entries.DoubleClick += async (_, _) => await Extract(allEntries: false);
        _extractSelected.Click += async (_, _) => await Extract(allEntries: false);
        _extractAll.Click += async (_, _) => await Extract(allEntries: true);
        _browseContainer.Click += async (_, _) => await BrowseContainer();
        _browseOutput.Click += (_, _) => BrowseOutput();
        _binaryRuntime.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = EditorStrings.T("选择 Binary 2.9 安装目录（包含 Nikki.dll）",
                    "Select the Binary 2.9 installation folder (contains Nikki.dll)")
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { BinaryRuntime.Configure(dialog.SelectedPath); await Scan(); }
            catch (Exception error) { MessageBox.Show(this, error.Message, EditorStrings.T("Binary 运行库", "Binary runtime")); }
        };
        _output.TextChanged += (_, _) =>
        {
            if (!_settingOutput) _outputEdited = true;
        };
        FormClosing += (_, e) =>
        {
            if (_busy) e.Cancel = true;
        };
        Shown += async (_, _) => await Scan();
    }

    private static Control BuildPathRow(string label, TextBox textBox, Button browse)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, AutoSize = true, Margin = new Padding(0, 2, 0, 4) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0) }, 0, 0);
        panel.Controls.Add(textBox, 1, 0);
        panel.Controls.Add(browse, 2, 0);
        return panel;
    }

    private Control BuildFilterRow()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.Controls.Add(_filter, 0, 0);
        panel.Controls.Add(_filterCount, 1, 0);
        return panel;
    }

    private Control BuildPolicyRow()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 2, 0, 4) };
        panel.Controls.Add(new Label { Text = EditorStrings.T("同名文件：", "Existing files:"), AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
        panel.Controls.Add(_existing);
        panel.Controls.Add(_policyHint);
        return panel;
    }

    private Control BuildButtonRow()
    {
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 6, 0, 0) };
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_extractAll);
        buttons.Controls.Add(_extractSelected);
        buttons.Controls.Add(_binaryRuntime);
        _binaryRuntime.Visible = !BinaryRuntime.HasBundledRuntime;
        return buttons;
    }

    private bool _settingOutput;

    private void SetOutput(string value)
    {
        _settingOutput = true;
        try { _output.Text = value; }
        finally { _settingOutput = false; }
    }

    private async Task BrowseContainer()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = EditorStrings.T("MW05 容器 (*.bun, *.lzc)|*.bun;*.lzc", "MW05 containers (*.bun, *.lzc)|*.bun;*.lzc"),
            CheckFileExists = true,
            FileName = _sourcePath
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _sourcePath = dialog.FileName;
        Text = EditorStrings.T("容器 FNG · ", "Container FNG · ") + Path.GetFileName(_sourcePath);
        await Scan();
    }

    private void BrowseOutput()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = EditorStrings.T("选择提取输出的目标文件夹（已存在的同名文件按右侧策略处理）",
                "Select the destination folder for extraction (existing files with the same name follow the policy on the right)"),
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_output.Text) ? _output.Text : Path.GetDirectoryName(_sourcePath)
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) SetOutput(dialog.SelectedPath);
    }

    private async Task Scan()
    {
        SetBusy(true);
        _status.Text = EditorStrings.T("正在扫描容器（只读）", "Scanning container (read-only)");
        _container = null;
        _entries.Items.Clear();
        UpdateButtons();
        try
        {
            var container = await Task.Run(() => FngContainer.Open(_sourcePath));
            if (IsDisposed) return;
            _container = container;
            _containerPath.Text = _sourcePath;
            if (!_outputEdited || string.IsNullOrWhiteSpace(_output.Text)) SetOutput(DefaultOutput(container));
            Populate();
            _status.Text = string.Format(
                               EditorStrings.T("总计 {0} 个 FNG 块 · 可提取 {1} 个。", "Total {0} FNG blocks · {1} extractable."),
                               container.Entries.Count, container.Entries.Count(entry => entry.CanExtract)) +
                           EditorStrings.T("压缩块暂不支持；损坏条目会在结果中说明原因。",
                               "Compressed blocks are not supported yet; damaged entries explain the reason in the results.");
        }
        catch (Exception error)
        {
            if (!IsDisposed) _status.Text = EditorStrings.T("容器扫描失败：", "Container scan failed: ") + error.Message;
        }
        finally
        {
            if (!IsDisposed) SetBusy(false);
        }
    }

    private static string DefaultOutput(FngContainer container)
    {
        var directory = Path.GetDirectoryName(container.SourcePath) ?? "";
        var name = Path.GetFileNameWithoutExtension(container.SourcePath);
        var hash = container.SourceSha256.Length >= 12 ? container.SourceSha256[..12] : container.SourceSha256;
        return Path.Combine(directory, $"{name}-{hash}");
    }

    private void Populate()
    {
        _entries.BeginUpdate();
        try
        {
            _entries.Items.Clear();
            if (_container == null) return;
            var filter = _filter.Text?.Trim() ?? "";
            var shown = 0;
            foreach (var entry in _container.Entries)
            {
                var name = entry.Name ?? EditorStrings.T("(名称不可用)", "(name unavailable)");
                if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var item = new ListViewItem(new[]
                {
                    name,
                    entry.Storage switch
                    {
                        FngStorageKind.Uncompressed => EditorStrings.T("未压缩", "Uncompressed"),
                        FngStorageKind.Compressed => EditorStrings.T("压缩", "Compressed"),
                        _ => EditorStrings.T("损坏", "Damaged")
                    },
                    FormatSize(entry.StoredLength),
                    entry.Storage switch
                    {
                        FngStorageKind.Uncompressed => EditorStrings.T("可提取", "Extractable"),
                        FngStorageKind.Compressed => entry.Diagnostic ?? EditorStrings.T("压缩：暂不支持", "Compressed: not supported yet"),
                        _ => entry.Diagnostic ?? EditorStrings.T("损坏", "Damaged")
                    }
                })
                {
                    Tag = entry,
                    ForeColor = entry.CanExtract ? SystemColors.ControlText
                        : entry.Storage == FngStorageKind.Compressed ? SystemColors.GrayText : Color.FromArgb(186, 40, 30)
                };

                item.ToolTipText = string.Format(
                                       EditorStrings.T("0x{0:X} · {1:N0} 字节", "0x{0:X} · {1:N0} bytes"),
                                       entry.Offset, entry.StoredLength) +
                                   (string.IsNullOrEmpty(entry.Diagnostic) ? "" : "\n" + entry.Diagnostic);
                _entries.Items.Add(item);
                shown++;
            }

            _filterCount.Text = string.Format(
                EditorStrings.T("总计 {0} 个 FNG 块 · 显示 {1} 个", "Total {0} FNG blocks · {1} shown"),
                _container.Entries.Count, shown);
        }
        finally
        {
            _entries.EndUpdate();
        }

        UpdateButtons();
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return string.Format(EditorStrings.T("{0:N0} 字节", "{0:N0} bytes"), bytes);
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / 1048576.0:0.#} MB";
    }

    private void UpdateButtons()
    {
        if (_busy)
        {
            _extractSelected.Enabled = false;
            _extractAll.Enabled = false;
            return;
        }

        var selection = _entries.SelectedItems.Cast<ListViewItem>().Select(item => (FngContainerEntry)item.Tag).ToArray();
        _extractSelected.Enabled = selection.Length > 0 && selection.All(entry => entry.CanExtract);
        _extractAll.Enabled = _container != null && _container.Entries.Any(entry => entry.CanExtract);
    }

    private ExistingFilePolicy Policy => _existing.SelectedIndex switch
    {
        1 => ExistingFilePolicy.Skip,
        2 => ExistingFilePolicy.Overwrite,
        _ => ExistingFilePolicy.Fail
    };

    private async Task Extract(bool allEntries)
    {
        if (_container == null) return;
        var selection = allEntries
            ? _container.Entries.Where(entry => entry.CanExtract).ToArray()
            : _entries.SelectedItems.Cast<ListViewItem>().Select(item => (FngContainerEntry)item.Tag)
                .Where(entry => entry.CanExtract).ToArray();
        if (selection.Length == 0)
        {
            MessageBox.Show(this,
                allEntries
                    ? EditorStrings.T("容器中没有可原样提取的 FNG。", "The container has no FNGs that can be extracted as-is.")
                    : EditorStrings.T("请选择至少一个可提取的 FNG。", "Select at least one extractable FNG."),
                EditorStrings.T("提取", "Extract"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var directory = _output.Text?.Trim();
        if (string.IsNullOrWhiteSpace(directory))
        {
            MessageBox.Show(this, EditorStrings.T("请先选择输出文件夹。", "Select an output folder first."),
                EditorStrings.T("提取", "Extract"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            directory = Path.GetFullPath(directory);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, EditorStrings.T("提取", "Extract"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        ExtractionOutputDirectory = directory;

        SetBusy(true);
        try
        {
            using var progress = new ExtractionProgressDialog(_container, selection, directory, Policy,
                Path.GetFileNameWithoutExtension(_sourcePath), allEntries, _importFiles);
            progress.ShowDialog(this);
            ExtractionSummary = progress.SummaryText;
            if (progress.Succeeded)
            {
                // Extraction is complete. Otherwise our FormClosing guard vetoes the OK
                // close and the caller sees Cancel even though files were imported.
                SetBusy(false);
                DialogResult = DialogResult.OK;
                Close();
            }
        }
        finally
        {
            if (!IsDisposed) SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _entries.Enabled = !busy;
        _filter.Enabled = !busy;
        _existing.Enabled = !busy;
        _output.Enabled = !busy;
        _browseContainer.Enabled = !busy;
        _browseOutput.Enabled = !busy;
        _cancel.Enabled = !busy;
        _binaryRuntime.Enabled = !busy;
        UpdateButtons();
    }
}
