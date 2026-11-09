using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Assets;
using FEngLib.Packages;

namespace FEngViewer;

/// <summary>
/// Read-only view of the texture that the renderer actually resolved for one FNG resource.
/// When the hit came from a TPK, the full catalog is shown and the exact entry is selected by
/// archive path, TPK ordinal and texture ordinal; no archive or project data is written.
/// </summary>
internal sealed class TextureSourceDialog : Form
{
    private readonly TextureLookupResult _resolution;
    private readonly ResourceRequest _request;
    private readonly ArchiveTextureSource _source;
    private readonly string _projectSourcePath;
    private readonly string _documentName;
    private readonly string _objectName;

    private readonly Label _headline = new()
    {
        AutoSize = true,
        Font = new Font(DefaultFont, FontStyle.Bold),
        Margin = new Padding(0, 0, 0, 6)
    };
    private readonly Label _summary = new()
    {
        AutoSize = true,
        MaximumSize = new Size(1000, 0),
        Margin = new Padding(0, 0, 0, 4)
    };
    private readonly Label _sourceKind = new()
    {
        AutoSize = true,
        Font = new Font(DefaultFont, FontStyle.Bold),
        Margin = new Padding(0, 2, 0, 0)
    };
    private readonly Label _externalWarning = new()
    {
        AutoSize = true,
        MaximumSize = new Size(1000, 0),
        ForeColor = Color.FromArgb(190, 100, 20),
        Visible = false,
        Margin = new Padding(0, 2, 0, 0)
    };
    private readonly TextBox _filter = new()
    {
        Dock = DockStyle.Fill,
        PlaceholderText = EditorStrings.T("按贴图名、TPK、BinKey 或档案过滤…", "Filter by texture name, TPK, BinKey, or archive…"),
        Margin = new Padding(0, 0, 6, 4)
    };
    private readonly Label _filterCount = new()
    {
        AutoSize = true,
        TextAlign = ContentAlignment.MiddleRight,
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(0, 6, 0, 0)
    };
    private readonly Label _listHint = new()
    {
        AutoSize = true,
        MaximumSize = new Size(760, 0),
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(0, 0, 0, 4)
    };
    private readonly ListView _entries = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        ShowGroups = true,
        ShowItemToolTips = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        Margin = Padding.Empty
    };
    private readonly PictureBox _preview = new()
    {
        Dock = DockStyle.Fill,
        SizeMode = PictureBoxSizeMode.Zoom,
        BackColor = Color.FromArgb(210, 210, 210),
        BackgroundImageLayout = ImageLayout.Tile,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 0, 0, 4)
    };
    private readonly Label _previewStatus = new()
    {
        AutoSize = true,
        MaximumSize = new Size(560, 0),
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(0, 0, 0, 6)
    };
    private readonly TextBox _details = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        WordWrap = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        BackColor = SystemColors.Window,
        Margin = Padding.Empty,
        TabStop = false
    };
    private readonly SplitContainer _split = new()
    {
        Dock = DockStyle.Fill,
        Orientation = Orientation.Vertical,
        SplitterWidth = 6,
        Margin = Padding.Empty
    };
    private readonly Panel _messagePanel = new() { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(12) };
    private readonly Label _message = new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        MaximumSize = new Size(940, 0)
    };
    private readonly Label _footer = new()
    {
        AutoSize = true,
        MaximumSize = new Size(880, 0),
        ForeColor = SystemColors.GrayText,
        Text = EditorStrings.T(
            "预览棋盘格表示透明区域。只读浏览：不会修改档案、工程或未保存修改。TPK 像素按所选条目解码，并复用已有 PNG 缓存。",
            "The preview checkerboard indicates transparency. Read-only browsing: archives, projects, and unsaved changes are not modified. TPK pixels are decoded from the selected entry and reuse the existing PNG cache.")
    };

    private readonly List<BinaryTextureInfo> _allEntries = new();
    private BinaryTextureInfo _selectedInfo;
    private bool _hasList;
    private bool _populating;

    public TextureSourceDialog(TextureLookupResult resolution, ResourceRequest request,
        ArchiveTextureSource source, string projectSourcePath, string documentName, string objectName)
    {
        _resolution = resolution ?? throw new ArgumentNullException(nameof(resolution));
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _source = source;
        _projectSourcePath = projectSourcePath;
        _documentName = documentName;
        _objectName = objectName;

        Text = string.Format(EditorStrings.T("贴图来源 · {0}", "Texture Source · {0}"),
            request.Name ?? $"0x{request.ID:X8}");
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ClientSize = new Size(1280, 760);
        MinimumSize = new Size(900, 580);
        KeyPreview = true;

        BuildLayout();
        EditorTheme.Apply(this);
        _entries.BackColor = EditorTheme.Input;
        _entries.ForeColor = EditorTheme.Text;
        _details.BackColor = EditorTheme.Input;
        _details.ForeColor = EditorTheme.Text;
        _preview.BackColor = Color.FromArgb(210, 210, 210);
        _preview.BackgroundImage = PreviewBackground.Checkerboard;
        _footer.ForeColor = EditorTheme.Muted;
        _filterCount.ForeColor = EditorTheme.Muted;
        _listHint.ForeColor = EditorTheme.Muted;
        _previewStatus.ForeColor = EditorTheme.Muted;
        Populate();
    }

    private void BuildLayout()
    {
        _entries.Columns.Add(EditorStrings.T("档案", "Archive"), 90);
        _entries.Columns.Add("TPK", 160);
        _entries.Columns.Add(EditorStrings.T("贴图名", "Texture"), 170);
        _entries.Columns.Add("BinKey", 96);
        _entries.Columns.Add(EditorStrings.T("尺寸", "Size"), 72);
        _entries.Columns.Add(EditorStrings.T("格式", "Format"), 120);
        _entries.Columns.Add(EditorStrings.T("条目", "Entry"), 58);

        _summary.Text = EditorStrings.T("对象：", "Object: ") + _objectName + "\r\n" +
                        EditorStrings.T("FNG：", "FNG: ") + _documentName + "\r\n" +
                        EditorStrings.T("FNG 资源请求：", "FNG resource request: ") +
                        (_request.Name ?? EditorStrings.T("(未命名)", "(unnamed)")) +
                        EditorStrings.T(" · FNG 资源请求 ID 0x", " · FNG resource request ID 0x") +
                        $"{_request.ID:X8}\r\n" +
                        EditorStrings.T("结果：", "Result: ") + StatusText();
        _sourceKind.Text = EditorStrings.T("来源类型：", "Source type: ") + SourceKindText();
        _sourceKind.ForeColor = SourceKindColor();

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty
        };
        header.Controls.Add(_headline, 0, 0);
        header.Controls.Add(_summary, 0, 1);
        header.Controls.Add(_sourceKind, 0, 2);
        header.Controls.Add(_externalWarning, 0, 3);

        var filterRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filterRow.Controls.Add(_filter, 0, 0);
        filterRow.Controls.Add(_filterCount, 1, 0);

        var left = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(0, 0, 8, 0),
            Margin = Padding.Empty
        };
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.Controls.Add(_listHint, 0, 0);
        left.Controls.Add(filterRow, 0, 1);
        left.Controls.Add(_entries, 0, 2);
        _split.Panel1.Controls.Add(left);

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(8, 0, 0, 0),
            Margin = Padding.Empty
        };
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        right.Controls.Add(_preview, 0, 0);
        right.Controls.Add(_previewStatus, 0, 1);
        right.Controls.Add(_details, 0, 2);
        _split.Panel2.Controls.Add(right);

        _messagePanel.Controls.Add(_message);
        var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        content.Controls.Add(_split);
        content.Controls.Add(_messagePanel);

        var close = new Button { Text = EditorStrings.T("关闭", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 8, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(_footer, 0, 0);
        footer.Controls.Add(close, 1, 0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(10),
            Margin = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(content, 0, 1);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
        CancelButton = close;

        _filter.TextChanged += (_, _) => PopulateList();
        _entries.SelectedIndexChanged += (_, _) =>
        {
            if (_populating) return;
            if (_entries.SelectedItems.Count == 0) return;
            if (_entries.SelectedItems[0].Tag is BinaryTextureInfo info) ShowEntry(info);
        };
    }

    private void Populate()
    {
        _headline.Text = string.Format(EditorStrings.T("贴图来源 · {0}", "Texture Source · {0}"),
            _request.Name ?? $"0x{_request.ID:X8}");

        if (_resolution.Entry != null)
        {
            var catalog = _source?.GetCatalog(_resolution.Entry.ArchivePath);
            if (catalog != null) _allEntries.AddRange(catalog.Textures);
        }
        else if (_resolution.Status == TextureLookupStatus.Ambiguous)
        {
            _allEntries.AddRange(_resolution.Candidates
                .Where(candidate => candidate.Entry != null)
                .Select(candidate => candidate.Entry));
        }

        _hasList = _allEntries.Count > 0;
        _listHint.Visible = _hasList;
        if (_hasList)
        {
            _listHint.Text = _resolution.Status == TextureLookupStatus.Ambiguous
                ? EditorStrings.T("名称未精确匹配；以下为候选条目（只读）。同名条目请用 BinKey 和条目序号区分。",
                    "The name did not match exactly; the entries below are candidates (read-only). Distinguish entries with the same name by BinKey and entry ordinal.")
                : _resolution.MatchingEntryCount > 1
                    ? string.Format(EditorStrings.T(
                        "当前对象命中已定位；同名条目 {0} 个，按档案顺序命中第 1 个。下方为同一 TPK 的全部条目（只读）。",
                        "The matched entry for the current object has been located; there are {0} entries with the same name, and the first in archive order was matched. All entries from the same TPK are listed below (read-only)."),
                        _resolution.MatchingEntryCount)
                    : EditorStrings.T("当前对象命中已定位；下方为同一 TPK 的全部条目（只读）。可用名称 / TPK / BinKey 过滤。",
                        "The matched entry for the current object has been located; all entries from the same TPK are listed below (read-only). Filter by name / TPK / BinKey.");
            _listHint.ForeColor = _resolution.Status == TextureLookupStatus.Ambiguous
                ? Color.FromArgb(190, 100, 20)
                : EditorTheme.Muted;
        }
        if (_hasList)
        {
            _selectedInfo = _resolution.Entry ?? _allEntries.FirstOrDefault();
            PopulateList();
            _split.Panel1Collapsed = false;
            _messagePanel.Visible = false;
            _split.Visible = true;
            SelectInfo(_selectedInfo);
            if (_selectedInfo != null) ShowEntry(_selectedInfo);
        }
        else if (_resolution.Entry != null)
        {
            // The hit has identity metadata but the catalog is no longer available. Still show the
            // exact entry details and its cached/decoded pixels; do not invent a catalog list.
            _split.Panel1Collapsed = true;
            _messagePanel.Visible = false;
            _split.Visible = true;
            _selectedInfo = _resolution.Entry;
            ShowEntry(_selectedInfo);
        }
        else if (_resolution.IsProjectOverride)
        {
            _split.Panel1Collapsed = true;
            _messagePanel.Visible = false;
            _split.Visible = true;
            ShowProjectOverride();
        }
        else if (_resolution.IsFound)
        {
            _split.Panel1Collapsed = true;
            _messagePanel.Visible = false;
            _split.Visible = true;
            ShowLoosePng();
        }
        else
        {
            _split.Visible = false;
            _messagePanel.Visible = true;
            _message.Text = BuildUnresolvedMessage();
            _message.ForeColor = _resolution.Status == TextureLookupStatus.Ambiguous
                ? Color.FromArgb(190, 100, 20)
                : Color.Firebrick;
        }

        var displayedEntry = _resolution.Entry ?? _selectedInfo;
        var external = displayedEntry != null && IsExternal(displayedEntry.ArchivePath);
        _externalWarning.Visible = external;
        if (external)
        {
            _externalWarning.Text = EditorStrings.T(
                "外部共享包：这是当前容器工程之外的档案。查看只读，当前工程、编辑标签和未保存修改保持不变。",
                "External shared package: this archive is outside the current container project. Viewing is read-only; the current project, editor tabs, and unsaved changes remain unchanged.");
            _externalWarning.ForeColor = Color.FromArgb(190, 100, 20);
        }
        _sourceKind.Text = EditorStrings.T("来源类型：", "Source type: ") + SourceKindText();
        _sourceKind.ForeColor = SourceKindColor();
    }

    private void PopulateList()
    {
        var selected = _selectedInfo;
        var filter = _filter.Text?.Trim() ?? "";
        _populating = true;
        _entries.BeginUpdate();
        try
        {
            _entries.Items.Clear();
            _entries.Groups.Clear();
            var groups = _allEntries
                .GroupBy(info => (info.ArchivePath, info.TpkName, info.TpkOrdinal))
                .OrderBy(group => group.Key.ArchivePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Key.TpkOrdinal)
                .ToArray();
            var shown = 0;
            foreach (var grouping in groups)
            {
                var group = new ListViewGroup(
                    $"{Path.GetFileName(grouping.Key.ArchivePath)} :: {grouping.Key.TpkName} #{grouping.Key.TpkOrdinal}")
                {
                    HeaderAlignment = HorizontalAlignment.Left,
                };
                var items = grouping
                    .OrderBy(info => info.TextureOrdinal)
                    .Where(info => MatchesFilter(info, filter))
                    .ToArray();
                if (items.Length == 0) continue;
                _entries.Groups.Add(group);
                foreach (var info in items)
                {
                    var item = new ListViewItem(new[]
                    {
                        Path.GetFileName(info.ArchivePath),
                        $"{info.TpkName} #{info.TpkOrdinal}",
                        info.Name,
                        $"0x{info.BinKey:X8}",
                        $"{info.Width}×{info.Height}",
                        info.Compression,
                        $"#{info.TextureOrdinal}",
                    })
                    {
                        Tag = info,
                        Group = group,
                        ToolTipText = BuildItemToolTip(info),
                    };
                    _entries.Items.Add(item);
                    shown++;
                }
            }
            _filterCount.Text = string.Format(EditorStrings.T("显示 {0} / {1}", "Showing {0} / {1}"),
                shown, _allEntries.Count);
        }
        finally
        {
            _entries.EndUpdate();
            _populating = false;
        }

        if (selected != null) SelectInfo(selected);
        if (_entries.SelectedItems.Count == 0 && _entries.Items.Count > 0)
            _entries.Items[0].Selected = true;
        if (_entries.SelectedItems.Count > 0 && _entries.SelectedItems[0].Tag is BinaryTextureInfo current)
        {
            _selectedInfo = current;
            ShowEntry(current);
        }
    }

    private static bool MatchesFilter(BinaryTextureInfo info, string filter)
    {
        if (string.IsNullOrEmpty(filter)) return true;
        return Contains(info.Name, filter) ||
               Contains(info.TpkName, filter) ||
               Contains(info.ArchivePath, filter) ||
               Contains(info.Compression, filter) ||
               Contains($"0x{info.BinKey:X8}", filter) ||
               Contains($"#{info.TextureOrdinal}", filter);
    }

    private static bool Contains(string text, string filter) =>
        text != null && text.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private void SelectInfo(BinaryTextureInfo info)
    {
        if (info == null) return;
        var item = FindItem(info);
        if (item == null) return;
        item.Selected = true;
        item.Focused = true;
        try { _entries.TopItem = item; }
        catch (InvalidOperationException) { /* layout is not ready yet */ }
        item.EnsureVisible();
    }

    private ListViewItem FindItem(BinaryTextureInfo info)
    {
        foreach (ListViewItem item in _entries.Items)
            if (ReferenceEquals(item.Tag, info)) return item;
        foreach (ListViewItem item in _entries.Items)
            if (item.Tag is BinaryTextureInfo candidate && SameIdentity(candidate, info)) return item;
        return null;
    }

    private static bool SameIdentity(BinaryTextureInfo left, BinaryTextureInfo right) =>
        ContainerSession.PathsEqual(left.ArchivePath, right.ArchivePath) &&
        left.TpkOrdinal == right.TpkOrdinal &&
        left.TextureOrdinal == right.TextureOrdinal &&
        left.BinKey == right.BinKey &&
        string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);

    private static string BuildItemToolTip(BinaryTextureInfo info)
    {
        var text = $"{info.ArchivePath}\n{info.TpkName} #{info.TpkOrdinal}" +
                   EditorStrings.T(" · 条目 #", " · Entry #") + $"{info.TextureOrdinal}\n" +
                   $"BinKey 0x{info.BinKey:X8} · {info.Width}×{info.Height} · {info.Compression}";
        if (info.TpkBlockOffset.HasValue)
            text += "\n" + EditorStrings.T("TPK 块偏移", "TPK block offset") +
                    $" 0x{info.TpkBlockOffset:X}" +
                    (info.ArchiveHasOuterCompression ? EditorStrings.T("（逻辑偏移）", " (logical offset)") : "");
        return text;
    }

    private void ShowEntry(BinaryTextureInfo info)
    {
        if (info == null) return;
        _selectedInfo = info;
        SetDetailsText(BuildArchiveDetails(info));
        _sourceKind.Text = EditorStrings.T("来源类型：", "Source type: ") + SourceKindText();
        _sourceKind.ForeColor = SourceKindColor();
        var external = IsExternal(info.ArchivePath);
        _externalWarning.Visible = external;
        if (external)
        {
            _externalWarning.Text = EditorStrings.T(
                "外部共享包：这是当前容器工程之外的档案。查看只读，当前工程、编辑标签和未保存修改保持不变。",
                "External shared package: this archive is outside the current container project. Viewing is read-only; the current project, editor tabs, and unsaved changes remain unchanged.");
            _externalWarning.ForeColor = Color.FromArgb(190, 100, 20);
        }

        byte[] png;
        try { png = info.GetPng(); }
        catch (Exception error)
        {
            _previewStatus.Text = EditorStrings.T("像素解码失败：", "Pixel decoding failed: ") + error.Message;
            _previewStatus.ForeColor = Color.Firebrick;
            SetPreview(null);
            return;
        }

        var previewError = SetPreview(png);
        if (previewError != null)
        {
            _previewStatus.Text = EditorStrings.T("像素解码失败：", "Pixel decoding failed: ") + previewError;
            _previewStatus.ForeColor = Color.Firebrick;
            return;
        }
        _previewStatus.Text = string.Format(EditorStrings.T(
            "{0} × {1} · {2} · PNG {3:N0} 字节", "{0} × {1} · {2} · PNG {3:N0} bytes"),
            info.Width, info.Height, info.Compression, png.Length);
        _previewStatus.ForeColor = SystemColors.GrayText;
    }

    private void ShowLoosePng()
    {
        SetDetailsText(BuildLooseDetails());
        _sourceKind.Text = EditorStrings.T("来源类型：", "Source type: ") + SourceKindText();
        _sourceKind.ForeColor = SourceKindColor();
        var previewError = SetPreview(_resolution.PngData);
        if (previewError != null)
        {
            _previewStatus.Text = EditorStrings.T("像素解码失败：", "Pixel decoding failed: ") + previewError;
            _previewStatus.ForeColor = Color.Firebrick;
            return;
        }
        _previewStatus.Text = string.Format(EditorStrings.T("PNG {0:N0} 字节", "PNG {0:N0} bytes"),
            _resolution.PngData.Length);
        _previewStatus.ForeColor = SystemColors.GrayText;
    }

    private void ShowProjectOverride()
    {
        SetDetailsText(BuildProjectOverrideDetails());
        _sourceKind.Text = EditorStrings.T("来源类型：", "Source type: ") + SourceKindText();
        _sourceKind.ForeColor = SourceKindColor();
        if (_resolution.PngData is not { Length: > 0 })
        {
            _previewStatus.Text = _resolution.InputKind == TextureInputKind.Dds
                ? string.Format(EditorStrings.T(
                    "DDS {0} · {1} × {2} · {3} mip · 预览不可用",
                    "DDS {0} · {1} × {2} · {3} mip · preview unavailable"),
                    _resolution.Format, _resolution.Width, _resolution.Height, _resolution.MipCount)
                : EditorStrings.T("PNG 预览不可用", "PNG preview unavailable");
            _previewStatus.ForeColor = Color.FromArgb(190, 100, 20);
            SetPreview(null);
            return;
        }
        var previewError = SetPreview(_resolution.PngData);
        if (previewError != null)
        {
            _previewStatus.Text = EditorStrings.T("像素解码失败：", "Pixel decoding failed: ") + previewError;
            _previewStatus.ForeColor = Color.Firebrick;
            return;
        }
        _previewStatus.Text = _resolution.InputKind == TextureInputKind.Dds
            ? string.Format(EditorStrings.T(
                "{0} × {1} · DDS {2} · {3} mip · 预览 PNG {4:N0} 字节",
                "{0} × {1} · DDS {2} · {3} mip · preview PNG {4:N0} bytes"),
                _resolution.Width, _resolution.Height, _resolution.Format, _resolution.MipCount,
                _resolution.PngData.Length)
            : string.Format(EditorStrings.T(
                "{0} × {1} · PNG · {2:N0} 字节", "{0} × {1} · PNG · {2:N0} bytes"),
                _resolution.Width, _resolution.Height, _resolution.PngData.Length);
        _previewStatus.ForeColor = SystemColors.GrayText;
    }

    private string BuildProjectOverrideDetails()
    {
        var lines = new List<string>
        {
            EditorStrings.T("来源类型：工程贴图覆盖（.fengproj，只影响当前 FNG）",
                "Source type: project texture override (.fengproj, affects only the current FNG)"),
            EditorStrings.T("覆盖文件：", "Override file: ") + _resolution.Source,
            EditorStrings.T("贴图名：", "Texture name: ") +
            (_resolution.SourceTexture ?? _request.Name ?? EditorStrings.T("(未命名)", "(unnamed)")),
            string.Format(EditorStrings.T("尺寸：{0} × {1}", "Size: {0} × {1}"),
                _resolution.Width, _resolution.Height),
        };
        if (_resolution.InputKind == TextureInputKind.Dds)
        {
            lines.Add(EditorStrings.T("格式：DDS ", "Format: DDS ") + _resolution.Format +
                      EditorStrings.T("（原始字节）", " (raw bytes)"));
            lines.Add(string.Format(EditorStrings.T("Mip：{0} 级", "Mip: {0} levels"),
                _resolution.MipCount));
        }
        else
        {
            lines.Add(EditorStrings.T("格式：PNG（覆盖层）", "Format: PNG (override)"));
        }
        lines.Add("");
        lines.Add(EditorStrings.T("FNG 资源请求：", "FNG resource request: ") +
                  (_request.Name ?? EditorStrings.T("(未命名)", "(unnamed)")));
        lines.Add(string.Format(EditorStrings.T("FNG 资源请求 ID：0x{0:X8}", "FNG resource request ID: 0x{0:X8}"),
            _request.ID));
        lines.Add(EditorStrings.T("说明：覆盖优先于松散 PNG、当前容器和共享档案；保存工程后生效。",
            "Note: overrides take precedence over loose PNGs, the current container, and shared archives; they take effect after the project is saved."));
        return string.Join(Environment.NewLine, lines);
    }

    private void SetDetailsText(string text)
    {
        _details.Text = text;
        // Read-only detail text must not open with an all-blue selection.
        if (_details.TextLength > 0) _details.Select(0, 0);
    }

    private string SetPreview(byte[] png)
    {
        var old = _preview.Image;
        _preview.Image = null;
        old?.Dispose();
        if (png == null || png.Length == 0) return EditorStrings.T("没有像素数据", "No pixel data");
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            using var image = Image.FromStream(stream);
            _preview.Image = new Bitmap(image);
            return null;
        }
        catch (Exception error)
        {
            return error.Message;
        }
    }

    private string BuildArchiveDetails(BinaryTextureInfo info)
    {
        var external = IsExternal(info.ArchivePath);
        var lines = new List<string>
        {
            EditorStrings.T("来源类型：", "Source type: ") +
            (external
                ? EditorStrings.T("外部共享包（不属于当前工程）", "External shared package (outside the current project)")
                : EditorStrings.T("当前容器", "Current container")),
            EditorStrings.T("档案：", "Archive: ") + info.ArchivePath,
            EditorStrings.T("档案外层压缩：", "Archive outer compression: ") +
            (info.ArchiveHasOuterCompression
                ? EditorStrings.T("整文件压缩（偏移基于解压后的逻辑流）",
                    "whole-file compression (offsets are relative to the decompressed logical stream)")
                : EditorStrings.T("无（偏移即档案物理偏移）",
                    "none (offsets are physical archive offsets)")),
            "",
            string.Format(EditorStrings.T("TPK：{0} · 目录序号 #{1}", "TPK: {0} · catalog ordinal #{1}"),
                info.TpkName, info.TpkOrdinal),
        };
        if (info.TpkBlockOffset.HasValue)
            lines.Add(string.Format(EditorStrings.T("TPK 块偏移：0x{0:X}", "TPK block offset: 0x{0:X}"),
                          info.TpkBlockOffset.Value) +
                      (info.ArchiveHasOuterCompression ? EditorStrings.T("（逻辑偏移）", " (logical offset)") : ""));
        else
            lines.Add(EditorStrings.T(
                "TPK 块偏移：未确认（容器索引的 TPK 块数量与目录不一致）",
                "TPK block offset: unconfirmed (the container index TPK block count does not match the catalog)"));
        lines.Add("");
        lines.Add(EditorStrings.T("TPK 贴图名：", "TPK texture name: ") + info.Name);
        lines.Add(string.Format(EditorStrings.T("贴图 BinKey：0x{0:X8}", "Texture BinKey: 0x{0:X8}"),
            info.BinKey));
        lines.Add(string.Format(EditorStrings.T("尺寸：{0} × {1}", "Size: {0} × {1}"),
            info.Width, info.Height));
        lines.Add(EditorStrings.T("TPK 存储格式：", "TPK storage format: ") + info.Compression);
        lines.Add(EditorStrings.T("Mip 数：", "Mip count: ") + Math.Max(1, info.MipCount));
        lines.Add(EditorStrings.T("条目序号：#", "Entry ordinal: #") + info.TextureOrdinal);
        lines.Add("");
        lines.Add(EditorStrings.T("FNG 资源请求：", "FNG resource request: ") +
                  (_request.Name ?? EditorStrings.T("(未命名)", "(unnamed)")));
        lines.Add(string.Format(EditorStrings.T("FNG 资源请求 ID：0x{0:X8}", "FNG resource request ID: 0x{0:X8}"),
            _request.ID));
        lines.Add(EditorStrings.T(
            "说明：请求名的 .tga 只是 FNG 资源名/匹配键；实际像素来自 TPK 条目（DDS 风格压缩），预览转为 PNG。",
            "Note: the .tga in the request name is only the FNG resource name/matching key; the actual pixels come from the TPK entry (DDS-style compression), and the preview is converted to PNG."));
        if (!string.IsNullOrEmpty(_resolution.Note))
            lines.Add(EditorStrings.T("命中说明：", "Match note: ") + _resolution.Note);
        if (_resolution.Status == TextureLookupStatus.Ambiguous)
            lines.Add(string.Format(EditorStrings.T(
                "说明：名称未精确匹配，当前是 {0} 个候选之一；未自动选择。",
                "Note: the name did not match exactly; this is one of {0} candidates and none was selected automatically."),
                _resolution.Candidates.Count));
        if (external)
            lines.Add(EditorStrings.T(
                "提示：查看外部共享包不会切换工程、关闭编辑标签或丢失未保存修改。",
                "Tip: viewing an external shared package does not switch projects, close editor tabs, or lose unsaved changes."));
        return string.Join(Environment.NewLine, lines);
    }

    private string BuildLooseDetails()
    {
        var lines = new List<string>
        {
            EditorStrings.T("来源类型：松散 PNG（textures/*.png 覆盖层，优先于档案 TPK）",
                "Source type: loose PNG (textures/*.png override, takes precedence over archive TPKs)"),
            EditorStrings.T("文件：", "File: ") + _resolution.Source,
        };
        try
        {
            var file = new FileInfo(_resolution.Source);
            if (file.Exists)
            {
                lines.Add(string.Format(EditorStrings.T("文件大小：{0:N0} 字节", "File size: {0:N0} bytes"),
                    file.Length));
                lines.Add(EditorStrings.T("修改时间：", "Modified: ") + file.LastWriteTime);
            }
        }
        catch (Exception)
        {
            // Size/time are informative only.
        }
        lines.Add("");
        lines.Add(EditorStrings.T("松散 PNG 名称：", "Loose PNG name: ") +
                  (_resolution.SourceTexture ?? _resolution.RequestedName));
        lines.Add(EditorStrings.T("FNG 资源请求：", "FNG resource request: ") +
                  (_request.Name ?? EditorStrings.T("(未命名)", "(unnamed)")));
        lines.Add(string.Format(EditorStrings.T("FNG 资源请求 ID：0x{0:X8}", "FNG resource request ID: 0x{0:X8}"),
            _request.ID));
        lines.Add(EditorStrings.T(
            "命中说明：松散 PNG 优先，因此本次渲染没有使用容器或共享档案 TPK。",
            "Match note: loose PNGs take precedence, so this render did not use a container or shared-archive TPK."));
        return string.Join(Environment.NewLine, lines);
    }

    private string BuildUnresolvedMessage()
    {
        var lines = new List<string>
        {
            EditorStrings.T("FNG 资源请求：", "FNG resource request: ") +
            (_request.Name ?? EditorStrings.T("(未命名)", "(unnamed)")),
            string.Format(EditorStrings.T("FNG 资源请求 ID：0x{0:X8}", "FNG resource request ID: 0x{0:X8}"),
                _request.ID),
            EditorStrings.T("结果：", "Result: ") + StatusText(),
        };
        if (!string.IsNullOrWhiteSpace(_resolution.Message))
            lines.Add(EditorStrings.T("说明：", "Note: ") + _resolution.Message);
        lines.Add("");
        lines.Add(EditorStrings.T(
            "查找顺序：textures/*.png（松散覆盖） → 当前容器档案 → 用户配置的共享档案。",
            "Lookup order: textures/*.png (loose override) → current container archive → user-configured shared archives."));
        if (_resolution.Status == TextureLookupStatus.Ambiguous)
        {
            lines.Add(string.Format(EditorStrings.T(
                "候选：{0} 个（名称被 TPK 头截断，无法唯一确定）",
                "Candidates: {0} (the name is truncated by the TPK header and cannot be uniquely determined)"),
                _resolution.Candidates.Count));
            foreach (var candidate in _resolution.Candidates.Take(12))
            {
                lines.Add($"  · {Path.GetFileName(candidate.ArchivePath)} :: {candidate.TpkName} / " +
                          $"{candidate.TextureName} / 0x{candidate.BinKey:X8} / {candidate.Width}×{candidate.Height} / {candidate.Compression}");
            }
            if (_resolution.Candidates.Count > 12) lines.Add("  · …");
        }
        if (_resolution.Status == TextureLookupStatus.Error)
            lines.Add(EditorStrings.T("提示：请检查 Binary 运行库配置、档案路径和 TPK 解码错误。",
                "Tip: check the Binary runtime configuration, archive paths, and TPK decoding errors."));
        return string.Join(Environment.NewLine, lines);
    }

    private string StatusText() => _resolution.Status switch
    {
        TextureLookupStatus.Found => _resolution.IsArchiveEntry
            ? EditorStrings.T("已找到（TPK 档案）", "Found (TPK archive)")
            : _resolution.IsProjectOverride
                ? EditorStrings.T("已找到（工程贴图覆盖）", "Found (project texture override)")
                : EditorStrings.T("已找到（松散 PNG）", "Found (loose PNG)"),
        TextureLookupStatus.NoRequest => EditorStrings.T("未设置贴图资源", "No texture resource set"),
        TextureLookupStatus.WrongType => EditorStrings.T("资源类型不是图片", "Resource type is not an image"),
        TextureLookupStatus.NotFound => EditorStrings.T("未找到", "Not found"),
        TextureLookupStatus.Ambiguous => string.Format(EditorStrings.T("存在歧义（{0} 个候选）", "Ambiguous ({0} candidates)"),
            _resolution.Candidates.Count),
        TextureLookupStatus.Error => EditorStrings.T("来源或解码错误", "Source or decoding error"),
        _ => _resolution.Status.ToString(),
    };

    private string SourceKindText()
    {
        if (_resolution.IsProjectOverride) return EditorStrings.T("工程贴图覆盖", "Project texture override");
        if (_resolution.Entry != null)
            return IsExternal(_resolution.Entry.ArchivePath)
                ? EditorStrings.T("外部共享包", "External shared package")
                : EditorStrings.T("当前容器", "Current container");
        if (_selectedInfo != null)
            return IsExternal(_selectedInfo.ArchivePath)
                ? EditorStrings.T("候选：外部共享包", "Candidate: external shared package")
                : EditorStrings.T("候选：当前容器", "Candidate: current container");
        if (_resolution.IsFound) return EditorStrings.T("松散 PNG", "Loose PNG");
        if (_resolution.Status == TextureLookupStatus.Ambiguous)
            return EditorStrings.T("未确定（存在歧义）", "Undetermined (ambiguous)");
        return "—";
    }

    private Color SourceKindColor()
    {
        if (_resolution.IsProjectOverride) return Color.MediumPurple;
        if (_resolution.Entry != null)
            return IsExternal(_resolution.Entry.ArchivePath)
                ? Color.FromArgb(190, 100, 20)
                : Color.ForestGreen;
        if (_selectedInfo != null)
            return IsExternal(_selectedInfo.ArchivePath)
                ? Color.FromArgb(190, 100, 20)
                : Color.ForestGreen;
        if (_resolution.IsFound) return Color.SteelBlue;
        if (_resolution.Status == TextureLookupStatus.Ambiguous) return Color.FromArgb(190, 100, 20);
        return Color.Firebrick;
    }

    private bool IsExternal(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || string.IsNullOrWhiteSpace(_projectSourcePath)) return false;
        try { return !ContainerSession.PathsEqual(archivePath, _projectSourcePath); }
        catch (Exception) { return true; }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            _split.Panel1MinSize = 320;
            _split.Panel2MinSize = 300;
            var available = _split.Width - _split.SplitterWidth;
            if (available > 620)
                _split.SplitterDistance = Math.Clamp((int)(available * 0.64), 320, available - 300);
        }
        catch (InvalidOperationException)
        {
            // The current window is narrower than both minimums; keep the default split.
        }
        // The initial selection happened before layout; scroll it into view now that the list has
        // its final width and height. A posted pass also covers the first handle/layout cycle.
        if (_selectedInfo != null) SelectInfo(_selectedInfo);
        _filter.Focus();
        BeginInvoke(new Action(() =>
        {
            if (!IsDisposed && _selectedInfo != null) SelectInfo(_selectedInfo);
        }));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var image = _preview.Image;
            _preview.Image = null;
            image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
