using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Assets;
using FEngLib.Packages;
using FEngRender.Data;

namespace FEngViewer;

internal enum WorkspaceLeftMode
{
    Files,
    ObjectTree
}

public partial class PackageView
{
    private const int WorkspaceNodeLimit = 1200;

    private sealed class RenderCache
    {
        public RenderCache(RenderTree tree, int version)
        {
            Tree = tree;
            Version = version;
        }

        public RenderTree Tree { get; }
        public int Version { get; }
    }

    /// <summary>Forwards the workspace's UI questions to this form; keeps the state layer UI-neutral.</summary>
    private sealed class WorkspacePrompts : IWorkspacePrompts
    {
        private readonly PackageView _view;

        public WorkspacePrompts(PackageView view) => _view = view;

        public Package ReadPackage(string path, bool isJson) =>
            isJson ? AppService.Instance.ReadJson(path) : AppService.Instance.ReadFile(path);

        public bool WritePackage(WorkspaceDocument document, string path, bool isJson, bool offerOpenFolder) =>
            _view.WriteDocumentFile(document, path, isJson, offerOpenFolder);

        public string ChooseSaveTarget(WorkspaceDocument document, out bool isJson) =>
            _view.ChooseSaveTarget(document, out isJson);

        public bool SaveContainerProject(bool chooseTarget) => _view.SaveContainerProject(chooseTarget);

        public SavePromptResult AskToSave(WorkspaceDocument document, string reason) =>
            _view.AskToSaveDocument(document, reason);

        public bool ConfirmDiscard(WorkspaceDocument document, string reason) =>
            _view.ConfirmDiscardDocument(document, reason);

        public void ShowError(string title, string message) =>
            MessageBox.Show(_view, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private DocumentWorkspace _workspace;
    private ContainerWriteBackCoordinator _writeBack;
    private DocumentTabBar _tabBar;
    private TreeView _workspaceTree;
    private TreeNode _workspaceTopNode;
    private Panel _leftStack;
    private Label _pageHeading;
    private Panel _statusBar;
    private Label _statusLeft;
    private Label _statusRight;
    private ContextMenuStrip _workspaceMenu;
    private ContextMenuStrip _tabContextMenu;
    private ToolStripMenuItem _recentDocumentsMenu;
    private ToolStripMenuItem _saveMenu;
    private ToolStripMenuItem _saveAsMenu;
    private ToolStripMenuItem _saveAllMenu;
    private ToolStripMenuItem _exportFngMenu;
    private ToolStripSeparator _exportGroupSeparator;
    private ToolStripMenuItem _toolsMenu;
    private ToolStripMenuItem _legacyWriteBackMenu;
    private ToolStripMenuItem _cleanupMenu;
    private ToolStripMenuItem _containerIndexMenu;
    private ToolStripMenuItem _closeContainerMenu;
    private ToolStripMenuItem _projectWriteBackMenu;
    private ToolStripMenuItem _standaloneWriteBackMenu;
    private ToolStripMenuItem _restoreBackupMenu;
    private readonly StandaloneFileBackupService _standaloneBackups = new();
    private readonly HashSet<string> _legacyFiles = new(StringComparer.OrdinalIgnoreCase);
    private Font _boldNodeFont;
    private ImageList _workspaceIcons;

    private readonly Dictionary<WorkspaceDocument, RenderCache> _documentTrees = new();
    private readonly Dictionary<string, TreeNode> _workspaceNodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<TreeNode, string> _workspaceNodeCaptions = new();
    private readonly Dictionary<TreeNode, int> _workspaceNodeWidths = new();
    private readonly List<RecentEntry> _recentEntries = new();
    private WorkspaceDocument _boundDocument;
    private WorkspaceLeftMode _leftMode = WorkspaceLeftMode.Files;
    private string _fileFilterText = "";
    private bool _syncingSearch;
    private bool _bindingFailed;

    private WorkspaceDocument ActiveDocument => _workspace?.Active;

    private void InitializeWorkspace()
    {
        _workspace = new DocumentWorkspace(new WorkspacePrompts(this));
        _writeBack = new ContainerWriteBackCoordinator();
        _writeBack.PendingChanged += (_, _) => RefreshWorkspaceStructure();
        _workspace.Saving += (_, save) =>
        {
            if (_legacyFiles.Contains(save.Document.SourcePath)) _writeBack.PrepareSave(save);
        };
        _workspace.SaveFinished += (_, save) => _writeBack.FinishSave(save);
        _writeBack.ConfirmVersionSwitch = message => MessageBox.Show(this, message,
            EditorStrings.T("切换待写回版本","Switch pending write-back version"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        _boldNodeFont = new Font(treeView1.Font, FontStyle.Bold);

        BuildShell();
        BuildTabBar();
        BuildLeftPanel();
        BuildStatusBar();
        BuildMenus();
        BuildProjectPages();

        _workspace.Changed += (_, _) => RefreshWorkspaceStructure();
        _workspace.StateChanged += (_, _) => RefreshWorkspaceState();
        _workspace.ActiveChanged += (_, document) => BindDocument(document);

        objectPropertyGrid.PropertyValueChanged += (_, _) =>
        {
            if ((_boundDocument ?? _workspace.Active) is { } document)
            {
                document.History?.Commit(EditorStrings.T("编辑高级属性","Edit advanced properties"));
                CurrentPackageWasModified(treeView1.SelectedNode?.Name);
            }
        };

        TxtSearch.TextChanged += TxtSearch_TextChanged;
        TxtSearch.KeyDown += TxtSearch_KeyDown;
        FormClosing += PackageView_FormClosing;
        ApplyMetricHeights();
        ShowEmptyEditor();
        FinishLayoutToolTips();
        SetFormDetails();
    }

    #region UI construction

    private void BuildTabBar()
    {
        _tabBar = new DocumentTabBar { Dock = DockStyle.Top, Height = 32, Margin = Padding.Empty };
        _host.Controls.Add(_tabBar, 0, 0);

        _tabBar.WorkspaceRequested += () => _workspace.ShowWorkspace();
        _tabBar.SelectionRequested += index =>
        {
            if (index < 0 || index >= _workspace.Documents.Count) return;
            // A failed activation keeps the previous document; the strip must show that, not the click.
            if (!_workspace.Activate(_workspace.Documents[index]))
                _tabBar.SelectedIndex = _workspace.IndexOfDocument(_workspace.Active);
        };
        _tabBar.CloseRequested += index =>
        {
            if (index < 0 || index >= _workspace.Documents.Count) return;
            _workspace.Close(_workspace.Documents[index]);
        };
        _tabBar.ContextMenuRequested += ShowTabContextMenu;
        _tabBar.ReorderRequested += (from, to) => _workspace.Move(from, to);
    }

    private void BuildLeftPanel()
    {
        _pageHeading = new Label
        {
            Dock = DockStyle.Fill, AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Padding = new Padding(5, 6, 3, 6), Margin = Padding.Empty
        };

        _fileSortCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(2, 0, 0, 0)
        };
        _fileSortCombo.Items.AddRange(new object[] { EditorStrings.T("导入顺序","Import order"), EditorStrings.T("按名称","By name") });
        _fileSortCombo.SelectedIndex = 0;
        _fileSortCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_syncingLanguageChoice) return;
            if (_leftMode == WorkspaceLeftMode.Files) RebuildWorkspaceTree();
        };
        _fileExtras = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty
        };
        _fileExtras.Controls.Add(_fileSortCombo);

        ConfigureToolButton(BtnPrevious, "◀");
        ConfigureToolButton(BtnNext, "▶");
        _expandTreeButton = new Button();
        ConfigureToolButton(_expandTreeButton, "⊞");
        _expandTreeButton.Click += (_, _) => ToggleTreeExpansion();
        _treeExtras = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty
        };
        _treeExtras.Controls.Add(BtnPrevious);
        _treeExtras.Controls.Add(BtnNext);
        _treeExtras.Controls.Add(_expandTreeButton);

        TxtSearch.Dock = DockStyle.Fill;
        TxtSearch.Margin = Padding.Empty;

        _searchRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty
        };
        _searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _searchRow.Controls.Add(TxtSearch, 0, 0);
        _searchRow.Controls.Add(_fileExtras, 1, 0);
        _searchRow.Controls.Add(_treeExtras, 1, 0);

        _leftToolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(0, 0, 0, 2),
            Margin = Padding.Empty
        };
        _leftToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _leftToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _leftToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _leftToolbar.Controls.Add(_pageHeading, 0, 0);
        _leftToolbar.Controls.Add(_searchRow, 0, 1);

        _workspaceTree = new TreeView
        {
            Name = "workspaceTree",
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            HideSelection = false,
            FullRowSelect = true,
            ShowLines = false,
            ShowRootLines = true,
            ShowNodeToolTips = true,
            // Keep vertical scrolling enabled; long names are shortened separately below.
            Scrollable = true,
            BorderStyle = BorderStyle.FixedSingle
        };
        BuildWorkspaceIcons();
        _workspaceTree.ImageList = _workspaceIcons;
        _workspaceTree.ClientSizeChanged += (_, _) => ApplyWorkspaceNodeTextWidths();
        treeView1.Dock = DockStyle.Fill;
        treeView1.Margin = new Padding(0);

        _leftStack = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        _leftStack.Controls.Add(_workspaceTree);
        _leftStack.Controls.Add(treeView1);
        _splitOuter.Panel1.Controls.Add(_leftStack);
        _splitOuter.Panel1.Controls.Add(_leftToolbar);

        _workspaceTree.NodeMouseClick += WorkspaceTree_NodeMouseClick;
        _workspaceTree.NodeMouseDoubleClick += WorkspaceTree_NodeMouseDoubleClick;
        _workspaceTree.KeyDown += WorkspaceTree_KeyDown;
        _workspaceTree.MouseDown += WorkspaceTree_MouseDown;
        _workspaceTree.AfterSelect += (_, e) =>
        {
            UpdateWorkspaceMenuState();
            if (e.Action == TreeViewAction.ByKeyboard && e.Node?.Tag is WorkspaceFile file)
                PreviewWorkspaceFile(file);
        };

        BuildWorkspaceMenu();
    }

    private void ToggleTreeExpansion()
    {
        if (treeView1.Nodes.Count == 0) return;
        var expand = !FlattenTree(treeView1).Any(node=>node.Nodes.Count>0 && node.IsExpanded);
        if (expand) treeView1.ExpandAll();
        else treeView1.CollapseAll();
        _expandTreeButton.Text = expand ? "⊟" : "⊞";
    }

    private void ConfigureToolButton(Button button, string text)
    {
        button.Text = text;
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.MinimumSize = new Size(LineHeight + 12, LineHeight + 8);
        button.Margin = new Padding(0, 0, 2, 0);
        button.TabStop = false;
    }

    private void BuildWorkspaceIcons()
    {
        _workspaceIcons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
        _workspaceIcons.Images.Add("group", DrawFolderIcon());
        _workspaceIcons.Images.Add("idle", DrawStatusIcon(Color.FromArgb(176, 176, 176)));
        _workspaceIcons.Images.Add("open", DrawStatusIcon(Color.FromArgb(46, 160, 67)));
        _workspaceIcons.Images.Add("active", DrawStatusIcon(Color.FromArgb(28, 105, 212)));
        _workspaceIcons.Images.Add("missing", DrawStatusIcon(Color.FromArgb(200, 60, 50)));
        _workspaceIcons.Images.Add("pending", DrawPendingCheckIcon());
    }

    /// <summary>Green outline with a check mark: the file holds saved changes waiting for write-back.</summary>
    private static Image DrawPendingCheckIcon()
    {
        var bitmap = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var outline = new Pen(Color.FromArgb(46, 160, 67), 1.6f);
        g.DrawEllipse(outline, 3, 3, 10, 10);
        using var check = new Pen(Color.FromArgb(46, 160, 67), 2f);
        check.StartCap = LineCap.Round;
        check.EndCap = LineCap.Round;
        g.DrawLine(check, 5, 8, 7, 10);
        g.DrawLine(check, 7, 10, 11, 5);
        return bitmap;
    }

    private static Image DrawStatusIcon(Color color)
    {
        var bitmap = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 3, 3, 10, 10);
        return bitmap;
    }

    private static Image DrawFolderIcon()
    {
        var bitmap = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var tab = new SolidBrush(Color.FromArgb(196, 154, 46));
        using var body = new SolidBrush(Color.FromArgb(226, 186, 78));
        g.FillRectangle(tab, 1, 3, 7, 3);
        g.FillRectangle(body, 1, 5, 14, 9);
        return bitmap;
    }

    private void BuildStatusBar()
    {
        _statusLeft = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Margin = new Padding(4, 0, 4, 0)
        };
        _statusRight = new Label
        {
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleRight,
            Margin = new Padding(4, 0, 6, 0)
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(_statusLeft, 0, 0);
        layout.Controls.Add(_statusRight, 1, 0);

        _statusBar = new Panel { Dock = DockStyle.Bottom, Height = 24, Margin = Padding.Empty };
        _statusBar.Controls.Add(layout);
        _statusBar.Paint += (_, e) => e.Graphics.DrawLine(SystemPens.ControlDark, 0, 0, _statusBar.Width, 0);
        _host.Controls.Add(_statusBar, 0, 2);
    }

    private void BuildMenus()
    {
        var items = FileMenuItem.DropDownItems;
        items.Clear();
        items.Add(CreateMenuItem(EditorStrings.T("打开 FNG…","Open FNG…"), Keys.Control | Keys.O, (_, _) => OpenFilesDialog()));
        items.Add(CreateMenuItem(EditorStrings.T("打开容器或工程…","Open container or project…"), Keys.None, OpenContainerMenuItem_Click));
        items.Add(CreateMenuItem(EditorStrings.T("加入 FNG 文件夹…","Add FNG folder…"), Keys.None, (_, _) => OpenFngFolder()));
        _recentDocumentsMenu = new ToolStripMenuItem(EditorStrings.T("最近打开(&R)","Recent(&R)")) { Enabled = false };
        items.Add(_recentDocumentsMenu);
        FileMenuItem.DropDownOpening += (_, _) => RefreshRecentDocumentsMenu();
        items.Add(new ToolStripSeparator());
        _saveMenu = CreateMenuItem(EditorStrings.T("保存","Save"), Keys.Control | Keys.S, (_, _) => SaveActiveDocument(false));
        _saveAsMenu = CreateMenuItem(EditorStrings.T("另存为…","Save as…"), Keys.Control | Keys.Shift | Keys.S, (_, _) => SaveActiveDocument(true));
        _saveAllMenu = CreateMenuItem(EditorStrings.T("全部保存","Save all"), Keys.None, (_, _) => SaveAllModifiedDocuments());
        items.AddRange(new ToolStripItem[] { _saveMenu, _saveAsMenu, _saveAllMenu });
        items.Add(new ToolStripSeparator());
        _exportFngMenu = CreateMenuItem(EditorStrings.T("导出 FNG…","Export FNG…"), Keys.None, (_, _) => ExportFng(_workspace.Active));
        items.Add(_exportFngMenu);
        _projectWriteBackMenu = CreateMenuItem(EditorStrings.T("导出容器…","Export container…"), Keys.None, (_, _) => GenerateContainerCopy());
        items.Add(_projectWriteBackMenu);
        _standaloneWriteBackMenu = CreateMenuItem(EditorStrings.T("写回容器…", "Write back to container…"),
            Keys.None, async (_, _) => await WriteBackActiveStandaloneFng());
        items.Add(_standaloneWriteBackMenu);
        _exportGroupSeparator = new ToolStripSeparator();
        items.Add(_exportGroupSeparator);
        items.Add(CreateMenuItem(EditorStrings.T("重新加载","Reload"), Keys.Control | Keys.Shift | Keys.R, (_, _) => ReloadActiveDocument()));
        _restoreBackupMenu = CreateMenuItem(EditorStrings.T("从备份恢复…","Restore from backup…"), Keys.None, (_, _) => RestoreActiveBackup());
        items.Add(_restoreBackupMenu);
        items.Add(new ToolStripSeparator());
        items.Add(CreateMenuItem(EditorStrings.T("关闭标签","Close tab"), Keys.Control | Keys.W, (_, _) => CloseActiveDocument()));
        items.Add(CreateMenuItem(EditorStrings.T("关闭全部标签","Close all tabs"), Keys.Control | Keys.Shift | Keys.W, (_, _) => CloseWorkspaceTabs()));
        _closeContainerMenu = CreateMenuItem(EditorStrings.T("关闭容器工程","Close container project"), Keys.None, (_, _) => LeaveContainerProject());
        items.Add(_closeContainerMenu);
        items.Add(new ToolStripSeparator());
        items.Add(CreateMenuItem(EditorStrings.T("退出","Exit"), Keys.None, (_, _) => Close()));

        _containerIndexMenu = CreateMenuItem(EditorStrings.T("查看容器块索引…","View container block index…"), Keys.None, (_, _) => ShowContainerBlockIndex());
        _cleanupMenu = CreateMenuItem(EditorStrings.T("清理名称并另存为…","Cleanup names and save as…"), Keys.None, CleanupAndSaveToolStripMenuItem_Click);
        _toolsMenu = new ToolStripMenuItem(EditorStrings.T("工具(&T)","&Tools"));
        if (!BinaryRuntime.HasBundledRuntime)
        {
            _toolsMenu.DropDownItems.Add(CreateMenuItem(EditorStrings.T("配置 Binary 运行库…","Configure Binary runtime…"), Keys.None, (_, _) => ConfigureBinaryRuntime()));
            _toolsMenu.DropDownItems.Add(new ToolStripSeparator());
        }
        _toolsMenu.DropDownItems.Add(_cleanupMenu);
        _toolsMenu.DropDownItems.Add(CreateMenuItem(EditorStrings.T("旧版容器 FNG 提取…","Legacy container FNG extraction…"), Keys.None, OpenLegacyContainerMenuItem_Click));
        _legacyWriteBackMenu = CreateMenuItem(EditorStrings.T("写回容器副本…","Write back container copy…"), Keys.None, (_, _) => WriteBackCurrentContainer());
        _toolsMenu.DropDownItems.Add(_legacyWriteBackMenu);
    }

    private static ToolStripMenuItem CreateMenuItem(string text, Keys shortcut, EventHandler onClick)
    {
        var item = new ToolStripMenuItem(text, null, onClick);
        if (shortcut != Keys.None) item.ShortcutKeys = shortcut;
        return item;
    }

    private void BuildWorkspaceMenu()
    {
        _workspaceMenu = new ContextMenuStrip(components);
        _workspaceMenu.Items.Add(new ToolStripMenuItem(EditorStrings.T("打开","Open")) { Font = new Font(_workspaceTree.Font, FontStyle.Bold) });
        _workspaceMenu.Items.Add(new ToolStripMenuItem(EditorStrings.T("关闭文档标签","Close document tab")));
        _workspaceMenu.Items.Add(new ToolStripSeparator());
        _workspaceMenu.Items.Add(new ToolStripMenuItem(EditorStrings.T("在文件夹中显示","Show in folder")));
        _workspaceMenu.Items.Add(new ToolStripMenuItem(EditorStrings.T("查看来源信息","View source information")));
        _workspaceMenu.Items.Add(new ToolStripSeparator());
        _workspaceMenu.Items.Add(new ToolStripMenuItem(EditorStrings.T("从工作区移除","Remove from workspace")));
        _workspaceMenu.Items.Add(new ToolStripMenuItem(EditorStrings.T("刷新状态","Refresh status")));

        _workspaceMenu.Items[0].Click += (_, _) => OpenWorkspaceFile(SelectedWorkspaceFile);
        _workspaceMenu.Items[1].Click += (_, _) =>
        {
            var document = FindWorkspaceDocument(SelectedWorkspaceFile);
            if (document != null) _workspace.Close(document);
        };
        _workspaceMenu.Items[3].Click += (_, _) => RevealWorkspaceFile(SelectedWorkspaceFile);
        _workspaceMenu.Items[4].Click += (_, _) => ShowSourceInfo(SelectedWorkspaceFile);
        _workspaceMenu.Items[6].Click += (_, _) =>
        {
            var file = SelectedWorkspaceFile;
            if (file == null || file.Project != null) return;
            if (_workspace.RemoveFile(file))
                _workspace.StatusMessage = file.Caption + EditorStrings.T(" 已从工作区移除（已打开的标签保持不变）"," was removed from the workspace (open tabs stay open)");
        };
        _workspaceMenu.Items[7].Click += (_, _) =>
        {
            var missing = _workspace.RefreshPresence();
            _workspace.StatusMessage = missing == 0 ? EditorStrings.T("工作区文件均存在","All workspace files are present") :
                string.Format(EditorStrings.T("{0} 个文件已缺失","{0} files are missing"), missing);
        };
        _workspaceTree.ContextMenuStrip = _workspaceMenu;
        UpdateWorkspaceMenuState();
    }

    private WorkspaceFile SelectedWorkspaceFile => _workspaceTree?.SelectedNode?.Tag as WorkspaceFile;

    private void UpdateWorkspaceMenuState()
    {
        if (_workspaceMenu == null) return;
        var file = SelectedWorkspaceFile;
        var document = FindWorkspaceDocument(file);
        _workspaceMenu.Items[0].Enabled = file != null;
        _workspaceMenu.Items[1].Enabled = document != null;
        _workspaceMenu.Items[3].Enabled = file != null;
        _workspaceMenu.Items[4].Enabled = file != null && (file.Project != null || File.Exists(file.Path + ".source.json"));
        _workspaceMenu.Items[6].Enabled = file != null && file.Project == null;
        _workspaceMenu.Items[7].Enabled = _containerProject == null;
    }

    #endregion

    #region Workspace refresh and binding

    private void RefreshWorkspaceStructure()
    {
        var opened = _workspace.Documents.ToHashSet();
        foreach(var document in _documentTrees.Keys.Where(d=>!opened.Contains(d)).ToArray()) _documentTrees.Remove(document);
        foreach(var key in _treeViews.Keys.Where(k=>!opened.Contains(k.Item1)).ToArray()) _treeViews.Remove(key);
        UpdateTabBar();
        RebuildWorkspaceTree();
        UpdateFileCountHint();
        RefreshPreviewAfterWorkspaceChange();
        UpdateProjectPage();
        SetFormDetails();
    }

    private void RefreshWorkspaceState()
    {
        UpdateTabBar();
        UpdateWorkspaceNodeStates();
        UpdateWorkspaceMenuState();
        UpdateFileCountHint();
        RefreshPreviewAfterWorkspaceChange();
        UpdateProjectPage();
        var active = _workspace.Active;
        _saveMenu.Enabled = _saveAsMenu.Enabled = _containerProject != null || active != null;
        _saveMenu.Text = _containerProject != null ? EditorStrings.T("保存工程","Save project") : EditorStrings.T("保存","Save");
        _saveAsMenu.Text = _containerProject != null ? EditorStrings.T("工程另存为…","Save project as…") : EditorStrings.T("另存为…","Save as…");
        _exportFngMenu.Visible = _containerProject != null;
        _exportFngMenu.Enabled = active?.Package != null;
        _cleanupMenu.Enabled = active != null && active.Project == null;
        _saveAllMenu.Enabled = _containerProject == null && _workspace.DirtyCount > 0;
        _restoreBackupMenu.Enabled = active != null && active.Project == null &&
                                     _standaloneBackups.TryReadBackupInfo(active.FilePath) != null;
        _containerIndexMenu.Visible = _closeContainerMenu.Visible = _projectWriteBackMenu.Visible = _containerProject != null;
        var canWriteStandalone = _containerProject == null && active is { Project: null, Package: not null };
        _standaloneWriteBackMenu.Visible = canWriteStandalone;
        _standaloneWriteBackMenu.Enabled = canWriteStandalone && !_writingStandaloneFng;
        _exportGroupSeparator.Visible = _exportFngMenu.Visible || _projectWriteBackMenu.Visible || canWriteStandalone;
        _legacyWriteBackMenu.Visible = active != null && active.Project == null && _legacyFiles.Contains(active.SourcePath);
        SetFormDetails();
    }

    private void UpdateTabBar()
    {
        if (_tabBar == null) return;
        var items = _workspace.Documents
            .Select(document => new DocumentTabBar.Item(document.Caption, document.ToolTip, document.LoadError != null))
            .ToArray();
        if (_tabBar.ItemCount == items.Length) _tabBar.UpdateItems(items);
        else _tabBar.SetItems(items);
        var index = _workspace.IndexOfDocument(_workspace.Active);
        _tabBar.SelectedIndex = index;
        _tabBar.Visible = true;
    }

    private void PackageView_FormClosing(object sender, FormClosingEventArgs e)
    {
        if (_workspace == null) return;
        if (!CloseWorkspaceTabs())
        {
            e.Cancel = true;
            return;
        }

        SaveLayoutState();
    }

    private void BindDocument(WorkspaceDocument document)
    {
        if (!_bindingFailed)
        {
            ValidateChildren();
            RememberEditorState();
            RememberWorkspaceView();
        }
        _bindingFailed = false;
        try { BindPreparedPage(document); }
        catch { _bindingFailed = true; throw; }
    }

    private void BindPreparedPage(WorkspaceDocument document)
    {
        if (document?.Package == null)
        {
            ShowEmptyEditor();
            return;
        }

        // Prepare the render data before changing any page bindings. Exceptions propagate to
        // DocumentWorkspace, which restores Active and rebinds the previous page.
        var tree = GetRenderTree(document);
        RenderGeometry.Prepare(tree);
        viewOutput.CancelInteraction();
        viewOutput.ResetPreview();
        PrepareTextureSources(document);
        viewOutput.Init(document.TextureDirectory);
        _boundDocument = document;
        _currentPackage = document.Package;
        _currentRenderTree = tree;
        viewOutput.ReadOnly = false;
        AppService.Instance.ActivatePackage(document.Package, document.FilePath, document.IsJson);
        _packageViewExtensions.ObjectSelected = null;
        _packageViewExtensions.ShouldCopyObject = false;
        _packageViewExtensions.SearchText = document.SearchText;
        _packageViewExtensions.SearchIndex = document.SearchIndex;
        SetLeftMode(WorkspaceLeftMode.ObjectTree);
        viewOutput.SelectedNode = null;
        SetPropertyTarget(null);
        PopulateTreeView(document.Package, tree);
        var batch = document.BatchSelectionGuids;
        if (batch.Length < 2) RestoreTreeSelection(document.SelectedTreeKey);
        RestoreTreeView();
        RestoreBatchSelection(batch, document.SelectedTreeKey);
        Render();
        RestoreEditorPreview(document);
        viewOutput.SetView(document.CanvasZoom <= 0 ? 1 : document.CanvasZoom, document.CanvasPan, document.CanvasFit);
        RememberRecentDocument(document);
        RefreshWorkspaceState();
    }

    private RenderTree GetRenderTree(WorkspaceDocument document)
    {
        if (_documentTrees.TryGetValue(document, out var cache) && cache.Version == document.ModelVersion)
            return cache.Tree;
        var tree = RenderTree.Create(document.Package);
        _documentTrees[document] = new RenderCache(tree, document.ModelVersion);
        return tree;
    }

    private void RestoreTreeSelection(string treeKey)
    {
        if (string.IsNullOrWhiteSpace(treeKey)) return;
        var node = treeView1.Nodes.Find(treeKey, true).FirstOrDefault();
        if (node == null) return;
        treeView1.SelectedNode = node;
        node.EnsureVisible();
    }

    private void RememberEditorState()
    {
        var document = _boundDocument;
        if (document == null) return;
        document.PreviewState = viewOutput.CapturePreviewState();
        viewOutput.CancelInteraction();
        document.CanvasZoom = viewOutput.Zoom;
        document.CanvasPan = viewOutput.Pan;
        document.CanvasFit = viewOutput.Fit;
        RememberTreeView();
        document.SelectedTreeKey = treeView1.SelectedNode?.Name;
        if (_leftMode == WorkspaceLeftMode.ObjectTree) document.SearchText = TxtSearch.Text;
        document.SearchIndex = _packageViewExtensions.SearchIndex;
    }

    private void ShowEmptyEditor()
    {
        viewOutput.CancelInteraction();
        viewOutput.ResetPreview();
        _boundDocument = null;
        _currentPackage = null;
        _currentRenderTree = null;
        AppService.Instance.ActivatePackage(null, null, false);
        _packageViewExtensions.ObjectSelected = null;
        _packageViewExtensions.ShouldCopyObject = false;
        _packageViewExtensions.SearchText = null;
        _packageViewExtensions.SearchIndex = -1;
        _syncingSearch = true;
        try { TxtSearch.Text = _fileFilterText; }
        finally { _syncingSearch = false; }
        treeView1.BeginUpdate();
        treeView1.Nodes.Clear();
        treeView1.EndUpdate();
        SetPropertyTarget(null);
        viewOutput.SelectedNode = null;
        viewOutput.ReadOnly = true;
        viewOutput.Render(null);
        SetLeftMode(WorkspaceLeftMode.Files);
        RestoreWorkspacePreview();
        LblItemIndex.Text = EditorStrings.T("索引：00000","Index: 00000");
        LblChildsCount.Text = EditorStrings.T("子对象：00000","Children: 00000");
        RefreshWorkspaceState();
    }

    private void RememberRecentDocument(WorkspaceDocument document)
    {
        if (document.Project == null)
            RememberRecent(RecentEntryKind.LooseFng, document.FilePath);
    }

    private void RememberRecentProject(string path) => RememberRecent(RecentEntryKind.Project, path);
    private void RememberRecentContainer(string path) => RememberRecent(RecentEntryKind.Container, path);

    private void RememberRecent(RecentEntryKind kind, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        path = Path.GetFullPath(path);
        _recentEntries.RemoveAll(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
        _recentEntries.Insert(0, new RecentEntry(kind, path, DateTimeOffset.UtcNow));
        foreach (var value in Enum.GetValues<RecentEntryKind>())
        {
            var extra = _recentEntries.Where(entry => entry.Kind == value).Skip(10).ToArray();
            foreach (var entry in extra) _recentEntries.Remove(entry);
        }
        SortRecentEntries();
        PersistRecentEntries();
    }

    private void SortRecentEntries() => _recentEntries.Sort((left, right) =>
    {
        var byTime = SortTimestamp(right).CompareTo(SortTimestamp(left));
        return byTime != 0 ? byTime : string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>Uses the actual open/activation timestamp; file write time only for legacy entries.</summary>
    private static DateTimeOffset SortTimestamp(RecentEntry entry) =>
        entry.LastUsedUtc == default ? FileTimestamp(entry.Path) : entry.LastUsedUtc;

    private void LoadRecentEntries()
    {
        _recentEntries.Clear();
        var state = ViewerSettings.Load();
        _standaloneContainerFolder = state.StandaloneContainerFolder;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(RecentEntryKind kind, string path, DateTimeOffset lastUsedUtc)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var full = Path.GetFullPath(path);
            if (!seen.Add(full)) return;
            _recentEntries.Add(new RecentEntry(kind, full, lastUsedUtc));
        }

        if (state.RecentEntries is { Length: > 0 })
        {
            // Newest format: one globally ordered list with per-entry timestamps.
            foreach (var entry in state.RecentEntries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Path)) continue;
                var kind = Enum.TryParse<RecentEntryKind>(entry.Kind, true, out var parsed)
                    ? parsed
                    : ClassifyRecentPath(entry.Path);
                Add(kind, entry.Path,
                    entry.LastUsedUtc == default ? FileTimestamp(entry.Path) : entry.LastUsedUtc);
            }
        }
        else
        {
            // Older settings grouped by kind; use each file's modification time so the first run
            // after upgrading already shows one global order instead of projects/containers/FNGs.
            foreach (var path in state.RecentProjects ?? Array.Empty<string>())
                Add(ClassifyRecentPath(path), path, FileTimestamp(path));
            foreach (var path in state.RecentContainers ?? Array.Empty<string>())
                Add(RecentEntryKind.Container, path, FileTimestamp(path));
            foreach (var path in state.RecentFiles ?? Array.Empty<string>())
                Add(RecentEntryKind.LooseFng, path, FileTimestamp(path));
        }

        SortRecentEntries();
    }

    private static DateTimeOffset FileTimestamp(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTimeOffset.MinValue; }
        catch (Exception) { return DateTimeOffset.MinValue; }
    }

    private static RecentEntryKind ClassifyRecentPath(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.Equals(extension, ContainerProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
            return RecentEntryKind.Project;
        if (string.Equals(extension, ".fng", StringComparison.OrdinalIgnoreCase))
            return RecentEntryKind.LooseFng;
        return RecentEntryKind.Container;
    }

    private void PersistRecentEntries()
    {
        var state = ViewerSettings.Load();
        state.RecentEntries = _recentEntries.Select(entry => new RecentEntryState
        {
            Kind = entry.Kind.ToString(),
            Path = entry.Path,
            LastUsedUtc = entry.LastUsedUtc
        }).ToArray();
        // Keep the per-kind arrays for older builds and for hand-edited settings.
        state.RecentProjects = _recentEntries.Where(entry => entry.Kind == RecentEntryKind.Project)
            .Select(entry => entry.Path).Take(10).ToArray();
        state.RecentContainers = _recentEntries.Where(entry => entry.Kind == RecentEntryKind.Container)
            .Select(entry => entry.Path).Take(10).ToArray();
        state.RecentFiles = _recentEntries.Where(entry => entry.Kind == RecentEntryKind.LooseFng)
            .Select(entry => entry.Path).Take(10).ToArray();
        ViewerSettings.Save(state);
    }

    private void OpenRecentEntry(RecentEntry entry)
    {
        if (entry == null) return;
        if (!File.Exists(entry.Path))
        {
            MessageBox.Show(this, EditorStrings.T("文件不存在：\n\n","The file does not exist:\n\n") + entry.Path, EditorStrings.T("最近打开","Recent"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            _recentEntries.Remove(entry);
            PersistRecentEntries();
            RefreshRecentProjects();
            return;
        }
        OpenWorkspacePath(entry.Path);
    }

    #endregion

    #region Workspace file list

    private void SetLeftMode(WorkspaceLeftMode mode)
    {
        var previous = _leftMode;
        if (previous == WorkspaceLeftMode.Files && mode != previous && _workspaceTree != null)
            _workspaceTopNode = _workspaceTree.TopNode;
        if (_leftToolbar != null && !_syncingSearch && previous != mode)
        {
            if (previous == WorkspaceLeftMode.Files) _fileFilterText = TxtSearch.Text;
            else PersistNodeSearchText();
        }

        _leftMode = mode;
        if (_workspaceTree == null || treeView1 == null) return;

        _workspaceTree.Visible = mode == WorkspaceLeftMode.Files;
        treeView1.Visible = mode == WorkspaceLeftMode.ObjectTree;
        var files = mode == WorkspaceLeftMode.Files;
        _fileExtras.Visible = files;
        _treeExtras.Visible = !files;
        UpdateFileCountHint();

        _syncingSearch = true;
        try { TxtSearch.Text = files ? _fileFilterText : (NodeSearchText() ?? ""); }
        finally { _syncingSearch = false; }

        if (files)
        {
            // Switching views must not rebuild, expand groups or scroll to the active file.
            ApplyWorkspaceNodeTextWidths();
            if (previous != mode && _workspaceTopNode?.TreeView == _workspaceTree)
                _workspaceTree.TopNode = _workspaceTopNode;
        }
        else
        {
            _packageViewExtensions.SearchText = TxtSearch.Text;
            _packageViewExtensions.SearchIndex = _workspace.Active?.SearchIndex ?? -1;
        }
        UpdatePagePanels();
        UpdatePackagePreviewControls();
    }

    private string NodeSearchText() => _workspace?.Active?.SearchText;

    private void PersistNodeSearchText()
    {
        var document = _workspace?.Active;
        if (document == null) return;
        document.SearchText = TxtSearch.Text;
        document.SearchIndex = _packageViewExtensions.SearchIndex;
    }

    private void TxtSearch_TextChanged(object sender, EventArgs e)
    {
        if (_syncingSearch) return;
        if (_leftMode == WorkspaceLeftMode.Files)
        {
            _fileFilterText = TxtSearch.Text;
            RebuildWorkspaceTree();
            return;
        }

        // Object-tree search is explicit: typing starts a new query, Enter (or ◀/▶) runs it.
        _packageViewExtensions.SearchText = TxtSearch.Text;
        _packageViewExtensions.SearchIndex = -1;
    }

    private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter || _leftMode != WorkspaceLeftMode.ObjectTree || _currentPackage == null)
            return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        FindNode(TxtSearch.Text, +1);
    }

    /// <summary>Counts belong to the global page; the editor heading names only its document.</summary>
    private void UpdateFileCountHint()
    {
        if (TxtSearch == null) return;
        var count = _containerGroup?.Files.Count ?? _workspace?.FileCount ?? 0;
        var groups = _containerGroup == null ? _workspace?.Groups.Count ?? 0 : 1;
        var opened = _workspace?.DocumentCount ?? 0;
        TxtSearch.PlaceholderText = _leftMode == WorkspaceLeftMode.Files
            ? string.Format(EditorStrings.T("搜索 FNG 文件（共 {0} 个）","Search FNG files ({0} total)"), count)
            : EditorStrings.T("搜索节点（Enter 查找）","Search nodes (Enter to find)");
        if (_pageHeading != null)
            _pageHeading.Text = _leftMode == WorkspaceLeftMode.Files
                ? string.Format(EditorStrings.T("工作区\n{0} 个来源 · {1} 个文件 · 已打开 {2} · 已修改 {3}",
                    "Workspace\n{0} sources · {1} files · {2} open · {3} modified"),
                    groups, count, opened, _workspace?.DirtyCount ?? 0)
                : EditorStrings.T("对象树 · ","Object tree · ") + (_boundDocument?.CaptionName ?? "");
    }

    private bool MatchesWorkspaceFilter(WorkspaceFile file, string filter)
    {
        if (string.IsNullOrEmpty(filter)) return true;
        return file.Caption.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               file.Location.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildWorkspaceTree()
    {
        if (_workspaceTree == null) return;
        var filter = (_leftMode == WorkspaceLeftMode.Files ? TxtSearch.Text : _fileFilterText)?.Trim() ?? "";
        var expandedGroups = _workspaceTree.Nodes.Cast<TreeNode>()
            .ToDictionary(node => node.Name, node => node.IsExpanded, StringComparer.OrdinalIgnoreCase);
        var selectedKey = _workspaceTree.SelectedNode?.Name;
        var topKey = (_leftMode == WorkspaceLeftMode.Files ? _workspaceTree.TopNode : _workspaceTopNode)?.Name;
        var sortByName = _fileSortCombo != null && _fileSortCombo.SelectedIndex == 1;
        var groups = DisplayedWorkspaceGroups;
        var duplicateNames = new HashSet<string>(
            groups.SelectMany(group => group.Files).GroupBy(file => file.Caption, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key),
            StringComparer.OrdinalIgnoreCase);

        _workspaceTree.BeginUpdate();
        try
        {
            _workspaceTree.Nodes.Clear();
            _workspaceNodes.Clear();
            _workspaceNodeCaptions.Clear();
            _workspaceNodeWidths.Clear();
            foreach (var group in groups)
            {
                var files = group.Files.Where(file => MatchesWorkspaceFilter(file, filter)).ToList();
                if (sortByName) files = files.OrderBy(file => file.Caption, StringComparer.OrdinalIgnoreCase).ToList();
                if (files.Count == 0 && filter.Length > 0) continue;
                var pendingInGroup = _writeBack?.PendingCount(group.Files.Where(file => file.Project == null && _legacyFiles.Contains(file.Path))) ?? 0;
                var groupName = DisplayGroupName(group.Name);
                var rootCaption = $"{groupName} ({files.Count})" +
                                  (pendingInGroup > 0 ? EditorStrings.T("　· 待写回 ","   · pending write-back ") + pendingInGroup : "");
                var root = new TreeNode(rootCaption)
                {
                    Name = "group:" + group.Name,
                    ImageKey = "group",
                    SelectedImageKey = "group",
                    ToolTipText = string.Format(EditorStrings.T("{0}：{1} 个 FNG","{0}: {1} FNG files"), groupName, group.Files.Count) +
                                  (pendingInGroup > 0 ? string.Format(EditorStrings.T("，{0} 个已保存待写回","; {0} saved and waiting for write-back"), pendingInGroup) : "")
                };
                _workspaceTree.Nodes.Add(root);
                RememberNodeCaption(root, rootCaption);
                foreach (var file in files.Take(WorkspaceNodeLimit))
                {
                    var caption = file.Caption;
                    // Same file name in different folders must stay distinguishable without hovering.
                    if (duplicateNames.Contains(file.Caption))
                        caption += "  ·  " + (file.Project == null ? ParentFolderName(file.Path) : $"0x{file.Block.Offset:X8}");
                    var node = new TreeNode(caption) { Name = file.Key, Tag = file };
                    RememberNodeCaption(node, caption);
                    ApplyWorkspaceNodeState(node, file);
                    root.Nodes.Add(node);
                    _workspaceNodes[file.Key] = node;
                }

                if (files.Count > WorkspaceNodeLimit)
                {
                    var more = string.Format(EditorStrings.T("— 其余 {0} 个文件，请用搜索过滤 —","— {0} more files; use the search filter —"), files.Count - WorkspaceNodeLimit);
                    root.Nodes.Add(new TreeNode(more) { ForeColor = SystemColors.GrayText });
                    RememberNodeCaption(root.Nodes[^1], more);
                }

                if (!expandedGroups.TryGetValue(root.Name, out var expanded) || expanded)
                    root.Expand();
            }
        }
        finally
        {
            _workspaceTree.EndUpdate();
        }

        ApplyWorkspaceNodeTextWidths();
        if (selectedKey != null)
            _workspaceTree.SelectedNode = _workspaceTree.Nodes.Find(selectedKey, true).FirstOrDefault();
        // Selecting a hidden child can expand its parent in the native tree. Preserve the
        // user's collapsed groups even when a workspace refresh restores that selection.
        foreach (TreeNode root in _workspaceTree.Nodes)
            if (expandedGroups.TryGetValue(root.Name, out var expanded) && !expanded) root.Collapse();
        _workspaceTopNode = topKey == null ? null : _workspaceTree.Nodes.Find(topKey, true).FirstOrDefault();
        if (_workspaceTopNode != null) _workspaceTree.TopNode = _workspaceTopNode;
    }

    private static string ParentFolderName(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(directory) ? "" : new DirectoryInfo(directory).Name;
        }
        catch (Exception)
        {
            return "";
        }
    }

    private void RememberNodeCaption(TreeNode node, string caption)
    {
        _workspaceNodeCaptions[node] = caption;
        var width = TextRenderer.MeasureText(caption, _workspaceTree.Font,
            new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
        _workspaceNodeWidths[node] = width;
    }

    /// <summary>Long names are shortened with an ellipsis; the full name stays in the tooltip.</summary>
    private void ApplyWorkspaceNodeTextWidths()
    {
        if (_workspaceTree == null || _workspaceNodeCaptions.Count == 0) return;
        if (!_workspaceTree.Visible) return;
        var available = Math.Max(60, _workspaceTree.ClientSize.Width - 26);
        var changed = false;
        foreach (var pair in _workspaceNodeCaptions)
        {
            var node = pair.Key;
            var caption = pair.Value;
            var width = _workspaceNodeWidths.TryGetValue(node, out var measured) ? measured : 0;
            var text = Ellipsize(caption, width, available);
            if (!string.Equals(node.Text, text, StringComparison.Ordinal))
            {
                node.Text = text;
                changed = true;
            }
        }

        if (changed) _workspaceTree.Invalidate();
    }

    private static string Ellipsize(string text, int measuredWidth, int maxWidth)
    {
        if (measuredWidth <= maxWidth || text.Length <= 2) return text;
        var keep = (int)Math.Floor((text.Length - 1) * Math.Max(8, maxWidth - 8) / (double)measuredWidth);
        keep = Math.Clamp(keep, 1, text.Length - 1);
        return text[..keep] + "…";
    }

    private void UpdateWorkspaceNodeStates()
    {
        if (_workspaceTree == null) return;
        foreach (var pair in _workspaceNodes)
        {
            if (pair.Value.Tag is not WorkspaceFile file) continue;
            ApplyWorkspaceNodeState(pair.Value, file);
        }

        ApplyWorkspaceNodeTextWidths();
        _workspaceTree.Invalidate();
    }

    private void ApplyWorkspaceNodeState(TreeNode node, WorkspaceFile file)
    {
        var document = FindWorkspaceDocument(file);
        var isActive = document != null && ReferenceEquals(document, _workspace.Active);
        var caption = _workspaceNodeCaptions.TryGetValue(node, out var stored) ? stored : node.Text;
        if (caption.EndsWith(" *", StringComparison.Ordinal)) caption = caption[..^2];
        if (document?.IsDirty == true) caption += " *";
        if (!string.Equals(caption, stored, StringComparison.Ordinal))
        {
            RememberNodeCaption(node, caption);
            node.Text = caption;
        }
        // The check mark means "saved changes pending write-back"; unsaved edits keep the
        // existing open-state dot and the * suffix, so the two states never blend into one icon.
        var pending = !file.IsMissing && document?.IsDirty != true &&
                      file.Project == null && _legacyFiles.Contains(file.Path) && _writeBack.IsPending(file.Path);
        node.ImageKey = node.SelectedImageKey = file.IsMissing ? "missing"
            : pending ? "pending"
            : document == null ? "idle"
            : isActive ? "active" : "open";
        node.NodeFont = document == null ? null : _boldNodeFont;
        var tooltip = file.Caption + "\n" + file.Location;
        if (file.IsMissing) tooltip += "\n" + EditorStrings.T("状态：文件缺失（红点）","Status: file missing (red dot)");
        else if (pending) tooltip += "\n" + EditorStrings.T("状态：有已保存修改，待写回容器副本（绿色勾）","Status: saved changes waiting for container write-back (green check)");
        else if (document == null) tooltip += "\n" + EditorStrings.T("状态：未打开（灰点）","Status: not open (grey dot)");
        else if (isActive) tooltip += document.IsDirty ? "\n" + EditorStrings.T("状态：当前文档，未保存（蓝点）","Status: current document, unsaved (blue dot)") : "\n" + EditorStrings.T("状态：当前文档（蓝点）","Status: current document (blue dot)");
        else tooltip += document.IsDirty ? "\n" + EditorStrings.T("状态：已打开，未保存（绿点）","Status: open, unsaved (green dot)") : "\n" + EditorStrings.T("状态：已打开（绿点）","Status: open (green dot)");
        node.ToolTipText = tooltip;
    }

    private void WorkspaceTree_NodeMouseClick(object sender, TreeNodeMouseClickEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Node?.Tag is WorkspaceFile file)
            PreviewWorkspaceFile(file);
    }

    private void WorkspaceTree_NodeMouseDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Node?.Tag is WorkspaceFile file)
            OpenWorkspaceFile(file);
    }

    private void WorkspaceTree_MouseDown(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right) return;
        var node = _workspaceTree.GetNodeAt(e.X, e.Y);
        _workspaceTree.SelectedNode = node;
        UpdateWorkspaceMenuState();
    }

    private void WorkspaceTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            OpenWorkspaceFile(SelectedWorkspaceFile);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Delete && SelectedWorkspaceFile is { Project: null } loose)
        {
            _workspace.RemoveFile(loose);
            e.Handled = true;
        }
    }

    private bool OpenWorkspaceFile(WorkspaceFile file)
    {
        if (file == null) return false;
        if (file.IsMissing && _workspace.FindDocument(file.Path)?.IsLoaded != true)
        {
            MessageBox.Show(this, string.Format(EditorStrings.T("文件已不在磁盘上：\n{0}\n\n请重新导入，或从工作区移除。","The file is no longer on disk:\n{0}\n\nRe-import it, or remove it from the workspace."), file.Path),
                EditorStrings.T("文件缺失","File missing"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var document = file.Project == null ? _workspace.OpenFile(file) :
            _workspace.OpenDocument(FindWorkspaceDocument(file) ?? CreateWorkspaceDocument(file), activate: true, reportError: true);
        ResolveWorkspaceCaption(file, document);
        SetFormDetails();
        return document != null && ReferenceEquals(_boundDocument, document);
    }

    private void RevealWorkspaceFile(WorkspaceFile file)
    {
        if (file == null) return;
        try
        {
            var source = file.Project?.Index.SourcePath ?? file.Path;
            var path = File.Exists(source) ? source : Path.GetDirectoryName(source) ?? source;
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, EditorStrings.T("无法打开资源管理器","Cannot open File Explorer"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowSourceInfo(WorkspaceFile file)
    {
        if (file == null) return;
        if (file.Project != null)
        {
            var index = file.Project.Index;
            MessageBox.Show(this,
                string.Format(EditorStrings.T("{0}\n\n来源容器 SHA256\n{1}\n\n块 ID 0x{2:X8} · {3:N0} 字节",
                        "{0}\n\nSource container SHA256\n{1}\n\nChunk ID 0x{2:X8} · {3:N0} bytes"),
                    file.Location, index.SourceSha256, file.Block.ChunkId, file.Block.TotalLength),
                file.Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var manifest = file.Path + ".source.json";
        if (!File.Exists(manifest))
        {
            MessageBox.Show(this, string.Format(EditorStrings.T("没有来源记录：\n{0}","No source record:\n{0}"), manifest),
                EditorStrings.T("来源信息","Source information"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
            var root = document.RootElement;
            string Value(string name) => root.TryGetProperty(name, out var value) ? value.ToString() : "—";
            var offsetText = root.TryGetProperty("Offset", out var offset) && offset.TryGetInt64(out var offsetValue)
                ? string.Format(EditorStrings.T("{0}（0x{1:X}）","{0} (0x{1:X})"), offsetValue, offsetValue)
                : "—";
            var text = string.Format(EditorStrings.T("容器: {0}\n容器 SHA256: {1}\n块偏移: {2}\n块长度: {3}\n包名: {4}\n提取 SHA256: {5}\n提取时间: {6}",
                    "Container: {0}\nContainer SHA256: {1}\nChunk offset: {2}\nChunk length: {3}\nPackage name: {4}\nExtracted SHA256: {5}\nExtracted at: {6}"),
                Value("SourcePath"), Value("SourceSha256"), offsetText, Value("StoredLength"), Value("PackageName"),
                Value("ExtractedSha256"), Value("ExtractedAt"));
            MessageBox.Show(this, text, EditorStrings.T("来源信息 — ","Source information — ") + file.Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, EditorStrings.T("来源记录无法解析：\n","The source record cannot be parsed:\n") + error.Message,
                EditorStrings.T("来源信息","Source information"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    #endregion

    #region Commands

    private void OpenFilesDialog()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = EditorStrings.T("FNG 文件 (*.fng, *.bin)|*.fng;*.bin|JSON 文件 (*.json)|*.json",
                "FNG files (*.fng, *.bin)|*.fng;*.bin|JSON files (*.json)|*.json"),
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ImportAndOpen(dialog.FileNames, dialog.FilterIndex == 2, activateAll: true);
    }

    private void OpenFngFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = EditorStrings.T("选择已经包含 FNG 的文件夹","Choose a folder that contains FNG files"), UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string[] paths;
        try
        {
            paths = Directory.EnumerateFiles(dialog.SelectedPath, "*.fng")
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, EditorStrings.T("打开 FNG 文件夹失败","Cannot open the FNG folder"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (paths.Length == 0)
        {
            MessageBox.Show(this, EditorStrings.T("此文件夹中没有 FNG 文件。请选择直接包含 FNG 的文件夹。","This folder contains no FNG files. Choose a folder that directly contains FNG files."),
                EditorStrings.T("打开 FNG 文件夹","Open FNG folder"));
            return;
        }

        if (!LeaveContainerProject()) return;
        var name = new DirectoryInfo(dialog.SelectedPath).Name;
        var import = _workspace.Import(paths, false, name);
        _workspace.ShowWorkspace();
        _workspace.StatusMessage = string.Format(EditorStrings.T("文件夹 {0}：加入 {1} 个文件（工作区共 {2} 个）",
            "Folder {0}: added {1} files ({2} in the workspace)"), name, import.Added.Count, _workspace.FileCount);
        PreviewFirstAvailable(import.Added.Concat(import.Existing));

        RefreshWorkspaceStructure();
    }

    /// <summary>Adds the paths to the workspace, then opens documents only when the user asked to see them.</summary>
    private string ImportAndOpen(IReadOnlyList<string> paths, bool isJson, bool activateAll, string groupName = null)
    {
        if (!LeaveContainerProject()) return null;
        groupName ??= GroupNameForFiles(paths);
        var import = _workspace.Import(paths, isJson, groupName);
        var candidates = import.Added.Concat(import.Existing).ToList();
        var opened = 0;
        var failed = 0;
        WorkspaceDocument first = null;
        foreach (var file in candidates)
        {
            var document = _workspace.OpenFile(file, activate: !activateAll, reportError: candidates.Count <= 5);
            if (document == null)
            {
                failed++;
                continue;
            }

            opened++;
            first ??= document;
            if (!activateAll) break;
        }

        if (activateAll && first != null) _workspace.Activate(first);
        RefreshWorkspaceStructure();

        var summary = import.Added.Count == 0 && import.Existing.Count == 0
            ? EditorStrings.T("没有可加入工作区的 FNG。","No FNG files can be added to the workspace.")
            : string.Format(EditorStrings.T("加入工作区 {0} 个文件","Added {0} files to the workspace"), import.Added.Count) +
              (import.Existing.Count > 0 ? string.Format(EditorStrings.T("，已在工作区 {0} 个","; {0} already in the workspace"), import.Existing.Count) : "") +
              (opened > 0 ? string.Format(EditorStrings.T("，已打开 {0} 个文档","; opened {0} documents"), opened) : "") +
              (failed > 0 ? string.Format(EditorStrings.T("，{0} 个无法解析","; {0} could not be parsed"), failed) : "");
        _workspace.StatusMessage = summary;
        SetFormDetails();
        return summary;
    }

    private static string GroupNameForFiles(IEnumerable<string> paths)
    {
        try
        {
            var directories = paths.Select(Path.GetDirectoryName).Where(d => !string.IsNullOrEmpty(d))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (directories.Count == 1) return new DirectoryInfo(directories[0]).Name;
        }
        catch (Exception)
        {
            // fall through to the generic group name
        }

        return EditorStrings.T("已打开的文件","Opened files");
    }

    /// <summary>Called by the extraction progress window once blocks are on disk.</summary>
    private string ImportExtractedFiles(string containerPath, string extractionDirectory, string groupName,
        IReadOnlyList<string> paths)
    {
        // Bind provenance before opening documents: saves must already have their session,
        // independently of how the extraction/browser dialogs are subsequently closed.
        var registration = _writeBack.RegisterAfterExtraction(containerPath, extractionDirectory);
        _legacyFiles.UnionWith(paths);
        var import = _workspace.Import(paths, false, groupName, refreshExisting: true);
        _workspace.ShowWorkspace();
        var previewed = PreviewFirstAvailable(import.Added.Concat(import.Existing));
        var text = string.Format(EditorStrings.T("已加入工作区 {0} 个文件","Added {0} files to the workspace"), import.Added.Count);
        if (import.Existing.Count > 0) text += string.Format(EditorStrings.T("，已在工作区 {0} 个","; {0} already in the workspace"), import.Existing.Count);
        if (import.Refreshed > 0) text += string.Format(EditorStrings.T("，已重新读取 {0} 个已打开文档","; re-read {0} open documents"), import.Refreshed);
        if (import.KeptDirty > 0) text += string.Format(EditorStrings.T("，保留 {0} 个未保存文档","; kept {0} unsaved documents"), import.KeptDirty);
        text += previewed ? EditorStrings.T("；已预览首个可读文件","; previewed the first readable file") : EditorStrings.T("；没有可预览的文件","; no previewable files");
        text += "；" + registration;
        _workspace.StatusMessage = text;
        RefreshWorkspaceStructure();
        return text;
    }

    private void OpenContainerMenuItem_Click(object sender, EventArgs e)
        => ChooseContainer(OpenContainerProject, includeProject: true);

    private void OpenLegacyContainerMenuItem_Click(object sender, EventArgs e)
        => ChooseContainer(OpenLegacyContainer);

    private void ChooseContainer(Action<string> open, bool includeProject = false)
    {
        using var dialog = new OpenFileDialog
        {
            Filter = includeProject
                ? EditorStrings.T("容器或工程 (*.bun, *.lzc, *.fengproj)|*.bun;*.lzc;*.fengproj","Container or project (*.bun, *.lzc, *.fengproj)|*.bun;*.lzc;*.fengproj")
                : EditorStrings.T("MW05 容器 (*.bun, *.lzc)|*.bun;*.lzc","MW05 container (*.bun, *.lzc)|*.bun;*.lzc"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        open(dialog.FileName);
    }

    private void OpenLegacyContainer(string path)
    {
        if (!LeaveContainerProject()) return;
        using var browser = new ContainerBrowser(path, ImportExtractedFiles) { Icon = Icon };
        if (browser.ShowDialog(this) != DialogResult.OK) return;
        if (!string.IsNullOrWhiteSpace(browser.ExtractionSummary)) _workspace.StatusMessage = browser.ExtractionSummary;
        SetFormDetails();
    }

    private void SaveActiveDocument(bool chooseTarget)
    {
        if (_containerProject != null)
        {
            SaveContainerProject(chooseTarget);
            return;
        }
        if (_workspace.Active == null)
        {
            MessageBox.Show(this, EditorStrings.T("当前没有打开的文档。","There is no open document."), EditorStrings.T("保存","Save"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _workspace.Save(_workspace.Active, chooseTarget);
    }

    /// <summary>
    /// Batch save of every dirty document. Documents that fail (or get cancelled) stay dirty;
    /// already-saved ones are not reset when a later save fails.
    /// </summary>
    private void SaveAllModifiedDocuments()
    {
        var dirty = _workspace.Documents.Where(d => d.IsDirty).ToList();
        if (dirty.Count == 0)
        {
            _workspace.StatusMessage = EditorStrings.T("没有需要保存的文档","There are no documents to save");
            return;
        }

        var saved = 0;
        var failed = new List<string>();
        foreach (var document in dirty)
        {
            if (_workspace.Save(document)) saved++;
            else failed.Add(document.CaptionName);
        }

        _workspace.StatusMessage = string.Format(EditorStrings.T("保存全部：{0}/{1} 个已保存","Save all: {0}/{1} saved"), saved, dirty.Count) +
                                   (failed.Count > 0 ? string.Format(EditorStrings.T("，{0} 个未保存","; {0} not saved"), failed.Count) : "");
        if (failed.Count > 0)
            MessageBox.Show(this,
                EditorStrings.T("以下文档保存失败或被取消，仍保留未保存修改：\n","These documents failed to save or were cancelled and keep their unsaved changes:\n") + string.Join("\n", failed),
                EditorStrings.T("保存全部已修改 FNG","Save all modified FNG"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>
    /// Collects every saved-but-pending change of the active document's container (not just the
    /// current tab), previews the plan, then publishes it to the working copy as one transaction.
    /// </summary>
    private void WriteBackCurrentContainer()
    {
        var document = _workspace.Active;
        if (document == null)
        {
            MessageBox.Show(this, EditorStrings.T("当前没有打开的文档。","There is no open document."), EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ContainerSession session;
        try { session = _writeBack.SessionForDocument(document); }
        catch (Exception error)
        {
            MessageBox.Show(this, EditorStrings.T("容器来源或恢复记录无法读取：\n","The container source or recovery record cannot be read:\n") + error.Message,
                EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (session == null)
        {
            MessageBox.Show(this,
                EditorStrings.T("当前文档没有容器写回会话（其所在目录没有 container.session.json）。\n" +
                    "只有从容器提取并登记过的 FNG 才能写回；来源不明的文件不能按名称猜测关联。",
                    "This document has no container write-back session (its folder has no container.session.json).\n" +
                    "Only FNG files extracted from a container and registered there can be written back; files with unknown provenance cannot be matched by name."),
                EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        List<WorkspaceDocument> unsaved;
        try
        {
            unsaved = _workspace.Documents
                .Where(d => d.IsDirty && ContainerSession.PathsEqual(
                    _writeBack.SessionForDocument(d)?.SessionDirectory, session.SessionDirectory))
                .ToList();
        }
        catch (Exception error)
        {
            MessageBox.Show(this, EditorStrings.T("无法核对未保存文档的来源，写回已取消：\n","The origin of unsaved documents could not be checked; write-back was cancelled:\n") + error.Message,
                EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (unsaved.Count > 0)
        {
            var answer = MessageBox.Show(this,
                string.Format(EditorStrings.T("此容器还有 {0} 个 FNG 存在未保存修改：\n","{0} FNG files in this container still have unsaved changes:\n"), unsaved.Count) +
                string.Join("\n", unsaved.Select(d => "  " + d.Caption)) +
                EditorStrings.T("\n\n先保存这些 FNG，再重新生成写回清单？","\n\nSave these FNG files first and regenerate the write-back list?"),
                EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                _workspace.StatusMessage = EditorStrings.T("已取消容器写回（存在未保存修改）","Container write-back cancelled (unsaved changes exist)");
                return;
            }
            foreach (var pending in unsaved)
                if (!_workspace.Save(pending))
                {
                    _workspace.StatusMessage = EditorStrings.T("已取消容器写回：有 FNG 未能保存","Container write-back cancelled: an FNG file could not be saved");
                    return;
                }
        }

        if (session.WorkingCopyPath == null)
        {
            using var copyDialog = new SaveFileDialog
            {
                Title = EditorStrings.T("选择工作副本保存位置（来源容器的完整副本，写回只修改它）",
                    "Choose where to save the working copy (a full copy of the source container; write-back only modifies it)"),
                Filter = EditorStrings.T("容器文件 (*.bun, *.lzc)|*.bun;*.lzc|所有文件 (*.*)|*.*",
                    "Container files (*.bun, *.lzc)|*.bun;*.lzc|All files (*.*)|*.*"),
                FileName = Path.GetFileNameWithoutExtension(session.OriginalPath) +
                           ".work" + Path.GetExtension(session.OriginalPath),
                InitialDirectory = session.SessionDirectory
            };
            if (copyDialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                session.CreateWorkingCopy(copyDialog.FileName);
                _workspace.StatusMessage = EditorStrings.T("工作副本已创建并校验：","Working copy created and verified: ") + session.WorkingCopyPath;
            }
            catch (Exception error)
            {
                MessageBox.Show(this, EditorStrings.T("工作副本创建失败：\n","The working copy could not be created:\n") + error.Message,
                    EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        ContainerWritePlan plan;
        try
        {
            plan = ContainerWritePlanner.Build(session);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, EditorStrings.T("生成写回计划失败：\n","Could not build the write-back plan:\n") + error.Message,
                EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (!plan.HasPendingChanges && !plan.IsBlocked)
        {
            MessageBox.Show(this, EditorStrings.T("此容器当前没有待写回的已保存修改。","This container has no saved changes waiting for write-back."),
                EditorStrings.T("写回容器副本","Write back container copy"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using (var preview = new WriteBackPreviewDialog(plan))
        {
            if (preview.ShowDialog(this) != DialogResult.OK) return;
        }

        ContainerWriteBackReport report;
        try
        {
            UseWaitCursor = true;
            report = ContainerWriteBackExecutor.Execute(session, plan,
                message => _workspace.StatusMessage = EditorStrings.T("容器写回：","Container write-back: ") + message);
        }
        catch (Exception error)
        {
            var evidence = (error as ContainerWriteBackException)?.Report;
            var detail = evidence?.Published == true
                ? EditorStrings.T("副本已发布，但后续验证或登记未完成。请核对恢复记录，不要盲目重复写回。",
                    "The copy was published, but the follow-up verification or ledger update did not finish. Check the recovery record instead of repeating the write-back blindly.")
                : EditorStrings.T("本次操作未发布候选副本。","This operation did not publish a candidate copy.");
            if (evidence?.BackupPath != null) detail += EditorStrings.T("\n备份: ","\nBackup: ") + evidence.BackupPath;
            if (evidence != null) detail += EditorStrings.T("\n副本: ","\nCopy: ") + evidence.WorkingCopyPath + EditorStrings.T("\n日志 ID: ","\nJournal ID: ") + evidence.JournalId;
            detail += EditorStrings.T("\n恢复日志: ","\nRecovery log: ") + WriteBackJournal.JournalFilePath(session.SessionDirectory);
            _writeBack.Invalidate(session);
            _writeBack.NotifyPendingChanged();
            MessageBox.Show(this,
                detail + "\n" + error.Message,
                EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            _workspace.StatusMessage = evidence?.Published == true
                ? EditorStrings.T("副本已发布，后续验证或登记待恢复","The copy was published; follow-up verification or ledger update is pending recovery")
                : EditorStrings.T("本次写回未发布候选副本","This write-back did not publish a candidate copy");
            return;
        }
        finally
        {
            UseWaitCursor = false;
        }

        _writeBack.Invalidate(session);
        _writeBack.NotifyPendingChanged();
        var summary = report.LedgerComplete
            ? string.Format(EditorStrings.T("容器写回成功：{0} 个 FNG 已写入工作副本，{1} 个块验证通过",
                "Container write-back succeeded: {0} FNG files written to the working copy, {1} chunks verified"), report.Items.Count, report.VerifiedBlockCount)
            : EditorStrings.T("容器写回已发布，但状态登记未完成，下次写回前会自动核对恢复",
                "Container write-back was published, but the ledger update did not finish; recovery is checked automatically before the next write-back");
        if (report.Warnings.Count > 0) summary += EditorStrings.T("（"," (") + string.Join(EditorStrings.T("；","; "), report.Warnings) + "）";
        _workspace.StatusMessage = summary;
        MessageBox.Show(this,
            string.Format(EditorStrings.T("{0}\n\n工作副本: {1}\n备份: {2}","{0}\n\nWorking copy: {1}\nBackup: {2}"),
                summary, report.WorkingCopyPath, report.BackupPath),
            EditorStrings.T("写回容器副本","Write back container copy"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ReloadActiveDocument()
    {
        if (_workspace.Active == null) return;
        _workspace.Reload(_workspace.Active);
    }

    private void CloseActiveDocument()
    {
        if (_workspace.Active != null) _workspace.Close(_workspace.Active);
    }

    private void ShowTabContextMenu(int index)
    {
        if (index < 0 || index >= _workspace.Documents.Count) return;
        var document = _workspace.Documents[index];
        var menu = PrepareTabMenu(ref _tabContextMenu);
        var close = new ToolStripMenuItem(EditorStrings.T("关闭标签","Close tab"));
        close.Click += (_, _) => _workspace.Close(document);
        var closeOthers = new ToolStripMenuItem(EditorStrings.T("关闭其他标签","Close other tabs")) { Enabled = _workspace.Documents.Count > 1 };
        closeOthers.Click += (_, _) => _workspace.CloseOthers(document);
        var closeAll = new ToolStripMenuItem(EditorStrings.T("关闭所有标签","Close all tabs")) { Enabled = _workspace.Documents.Count > 0 };
        closeAll.Click += (_, _) => CloseWorkspaceTabs();
        var reveal = new ToolStripMenuItem(document.Project == null ? EditorStrings.T("在文件夹中显示","Show in folder") : EditorStrings.T("导出 FNG…","Export FNG…"));
        reveal.Click += (_, _) =>
        {
            if (document.Project != null) ExportFng(document);
            else RevealWorkspaceFile(new WorkspaceFile(document.FilePath, document.IsJson));
        };
        menu.Items.AddRange(new ToolStripItem[] { close, closeOthers, closeAll, new ToolStripSeparator(), reveal });
        EditorTheme.Apply(menu);
        menu.Show(Cursor.Position);
    }

    private void RefreshRecentDocumentsMenu()
    {
        SortRecentEntries();
        while (_recentDocumentsMenu.DropDownItems.Count > 0)
            _recentDocumentsMenu.DropDownItems[0].Dispose();
        _recentDocumentsMenu.Enabled = _recentEntries.Count > 0;
        foreach (var entry in _recentEntries.Take(12))
        {
            var item = new ToolStripMenuItem($"{entry.KindLabel} · {entry.DisplayName}")
            {
                ToolTipText = entry.Path
            };
            item.Click += (_, _) => OpenRecentEntry(entry);
            _recentDocumentsMenu.DropDownItems.Add(item);
        }
        EditorTheme.Apply(_recentDocumentsMenu.DropDown);
    }

    private ContextMenuStrip PrepareTabMenu(ref ContextMenuStrip menu)
    {
        // WinForms still reparents the dropdown after raising Closed. Disposing it in that
        // event breaks the active menu message filter. Keep it owned by the form instead.
        menu ??= new ContextMenuStrip(components);
        while (menu.Items.Count > 0) menu.Items[0].Dispose();
        return menu;
    }

    private void OpenWorkspacePath(string path)
    {
        if (IsContainerPath(path) || IsProjectPath(path))
        {
            OpenContainerProject(path);
            return;
        }
        if (!LeaveContainerProject()) return;
        var file = _workspace.FindFile(path);
        if (file == null)
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(this, string.Format(EditorStrings.T("文件已不在磁盘上：\n{0}","The file is no longer on disk:\n{0}"), path),
                    EditorStrings.T("文件缺失","File missing"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var isJson = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            var import = _workspace.Import(new[] { path }, isJson, GroupNameForFiles(new[] { path }));
            file = import.Added.FirstOrDefault() ?? import.Existing.FirstOrDefault();
        }

        if (file != null) OpenWorkspaceFile(file);
    }

    private void CleanupAndSaveToolStripMenuItem_Click(object sender, EventArgs e)
    {
        var document = _workspace.Active;
        if (document?.Package == null) return;
        foreach (var fngObject in document.Package.Objects.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
            fngObject.Name = null;
        _workspace.MarkDirty(document);
        _workspace.Save(document, chooseTarget: true);
    }

    #endregion

    #region Prompts and file IO

    private bool WriteDocumentFile(WorkspaceDocument document, string path, bool isJson, bool offerOpenFolder)
    {
        try
        {
            var content = isJson ? EncodePackageJson(document.Package) : EncodePackageChunk(document.Package);
            var result = _standaloneBackups.Save(path, content, new StandaloneSaveOptions
            {
                // Save-as already asked for the target; snapshot it instead of asking a second time.
                SnapshotInsteadOfPrompt = offerOpenFolder,
                ResolveConflict = offerOpenFolder ? null : ResolveStandaloneConflict
            });
            if (result.Cancelled) return false;
            if (result.Warnings.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, result.Warnings),
                    EditorStrings.T("保存完成，但备份记录未更新","Saved, but the backup record was not updated"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, EditorStrings.T("保存失败","Save failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        if (offerOpenFolder) OpenRecentlySaved(path, isJson);
        return true;
    }

    private StandaloneConflictAction ResolveStandaloneConflict(StandaloneExternalChange change)
    {
        var message =
            EditorStrings.T("文件在磁盘上的内容与编辑器上次写入的版本不一致，本次保存尚未写入。\n\n",
                "The file on disk no longer matches the version the editor last wrote; this save was not written.\n\n") +
            change.Path + "\n\n" +
            string.Format(EditorStrings.T("编辑器上次写入：{0}\n磁盘当前修改：{1}\n\n",
                "Editor last wrote: {0}\nDisk modified: {1}\n\n"), FormatBackupMoment(change.ExpectedWriteUtc), FormatBackupMoment(change.ActualModifiedUtc)) +
            EditorStrings.T("选择“是”：先把磁盘上的当前版本另存为备份快照，再写入编辑器内容。\n选择“否”：取消本次保存。",
                "Yes: save the current disk version as a backup snapshot first, then write the editor content.\nNo: cancel this save.");
        return MessageBox.Show(this, message, EditorStrings.T("文件已被外部修改","File modified externally"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning)
               == DialogResult.Yes
            ? StandaloneConflictAction.BackupAndSave
            : StandaloneConflictAction.Cancel;
    }

    private void RestoreActiveBackup()
    {
        var document = _workspace?.Active;
        if (document == null)
        {
            MessageBox.Show(this, EditorStrings.T("当前没有打开的独立 FNG 文档。","There is no standalone FNG document open."), EditorStrings.T("从备份恢复","Restore from backup"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (document.Project != null)
        {
            MessageBox.Show(this, EditorStrings.T("容器工程文档使用工程基线，不适用独立 FNG 的备份恢复。","Container project documents use the project baseline; standalone FNG backup restore does not apply."),
                EditorStrings.T("从备份恢复","Restore from backup"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var info = _standaloneBackups.TryReadBackupInfo(document.FilePath);
        if (info == null)
        {
            MessageBox.Show(this,
                EditorStrings.T("没有找到该文件的有效备份，可能备份已被删除或元数据已损坏。\n\n",
                    "No valid backup was found for this file; the backup may have been deleted or its metadata damaged.\n\n") + document.FilePath,
                EditorStrings.T("从备份恢复","Restore from backup"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new RestoreBackupDialog(info, document.FilePath, document.IsDirty);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var result = _standaloneBackups.Restore(document.FilePath);
            _workspace.Reload(document, confirmDiscard: false);
            var message = result.Written
                ? string.Format(EditorStrings.T("已从备份恢复 {0}","Restored {0} from backup"), Path.GetFileName(document.FilePath))
                : EditorStrings.T("当前文件已与原始备份一致，没有写入","The current file already matches the original backup; nothing was written");
            if (!string.IsNullOrWhiteSpace(result.SnapshotPath))
                message += EditorStrings.T("；恢复前版本已保存为快照","; the pre-restore version was saved as a snapshot");
            _workspace.StatusMessage = message;
            if (result.Warnings.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, result.Warnings),
                    EditorStrings.T("恢复完成，但备份记录未更新","Restored, but the backup record was not updated"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            RefreshWorkspaceState();
        }
        catch (Exception error)
        {
            MessageBox.Show(this, EditorStrings.T("恢复失败：\n","Restore failed:\n") + error.Message, EditorStrings.T("从备份恢复","Restore from backup"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string FormatBackupMoment(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";

    private string ChooseSaveTarget(WorkspaceDocument document, out bool isJson)
    {
        using var dialog = new SaveFileDialog
        {
            Title = EditorStrings.T("保存 FNG 文件","Save FNG file"),
            Filter = EditorStrings.T("FNG 文件 (*.fng)|*.fng|BIN 文件 (*.bin)|*.bin|JSON 文件 (*.json)|*.json",
                "FNG files (*.fng)|*.fng|BIN files (*.bin)|*.bin|JSON files (*.json)|*.json"),
            FileName = Path.GetFileNameWithoutExtension(document.CaptionName),
            AddExtension = true,
            InitialDirectory = Path.GetDirectoryName(document.FilePath)
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            isJson = document.IsJson;
            return null;
        }

        isJson = dialog.FilterIndex == 3;
        return dialog.FileName;
    }

    private SavePromptResult AskToSaveDocument(WorkspaceDocument document, string reason)
    {
        var answer = MessageBox.Show(this, $"{reason}\n\n{document.Location}", string.Format(EditorStrings.T("未保存的修改 — {0}","Unsaved changes — {0}"), document.CaptionName),
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return answer switch
        {
            DialogResult.Yes => SavePromptResult.Save,
            DialogResult.No => SavePromptResult.Discard,
            _ => SavePromptResult.Cancel
        };
    }

    private bool ConfirmDiscardDocument(WorkspaceDocument document, string reason)
    {
        return MessageBox.Show(this, $"{reason}\n\n{document.Location}", EditorStrings.T("重新读取","Reload"), MessageBoxButtons.YesNo,
            MessageBoxIcon.Question) == DialogResult.Yes;
    }

    #endregion

    #region Layout refresh

    private void SetFormDetails()
    {
        if (_statusLeft == null || _workspace == null) return;
        var active = _workspace.Active;
        var parts = new List<string>
        {
            string.IsNullOrWhiteSpace(_workspace.StatusMessage) ? EditorStrings.T("就绪","Ready") : _workspace.StatusMessage
        };
        if (_containerProject == null && (_workspace.FileCount > 0 || _workspace.Groups.Count > 0))
        {
            parts.Add(string.Format(EditorStrings.T("工作区: {0} 个来源","Workspace: {0} sources"), _workspace.Groups.Count));
            parts.Add(string.Format(EditorStrings.T("文件: {0}","Files: {0}"), _workspace.FileCount));
        }

        parts.Add(string.Format(EditorStrings.T("打开的文档: {0}","Open documents: {0}"), _workspace.DocumentCount));
        if (_workspace.DirtyCount > 0) parts.Add(string.Format(EditorStrings.T("已修改: {0}","Modified: {0}"), _workspace.DirtyCount));
        if (_textureOverridesDirty) parts.Add(EditorStrings.T("工程贴图覆盖未保存","Project texture overrides are unsaved"));
        if (active != null && NeedsTextureWarning(active)) parts.Add(EditorStrings.T("无预览贴图","No preview textures"));
        var displayed = active ?? _previewDocument;
        if (displayed != null && _textureResolver != null)
        {
            var archiveCount = _textureResolver.Sources.OfType<ArchiveTextureSource>().Sum(source => source.Archives.Count);
            if (archiveCount > 0) parts.Add(string.Format(EditorStrings.T("贴图来源: {0} 档案","Texture sources: {0} archives"), archiveCount));
        }
        _statusLeft.Text = string.Join(EditorStrings.T("  |  ","  |  "), parts);
        _statusRight.Text = active == null
            ? (_previewDocument == null ? EditorStrings.T("工作区","Workspace") : EditorStrings.T("预览：","Preview: ") + _previewDocument.CaptionName)
            : $"{active.Caption}    {active.Location}";

        var title = "FEngEditor";
        if (_containerProject != null)
            title += string.Format(EditorStrings.T(" - 容器工程 · {0}"," - Container project · {0}"), Path.GetFileName(_containerProject.Index.SourcePath));
        else if (_workspace.FileCount > 0)
            title += string.Format(EditorStrings.T(" - FNG 工程（{0} 个文件）"," - FNG project ({0} files)"), _workspace.FileCount);
        else if (active != null)
            title += $" - {active.CaptionName}";
#if DEBUG
        title += " - Debug";
#endif
        Text = title;
    }

    private bool NeedsTextureWarning(WorkspaceDocument document)
    {
        if (_textureResolver?.Sources.OfType<ArchiveTextureSource>().Any(source => source.TextureCount > 0) == true)
            return false;
        if (_textureResolver?.Sources.OfType<ProjectTextureOverrideSource>().Any(source => source.Count > 0) == true)
            return false;
        var requests = document.Package?.ResourceRequests;
        if (requests?.Any(request => request.Type is ResourceType.Image or ResourceType.MultiImage) != true)
            return false;
        return !Directory.Exists(document.TextureDirectory);
    }

    #endregion
}
