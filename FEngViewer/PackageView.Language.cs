using System;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Objects;
using FEngRender.Data;

namespace FEngViewer;

public partial class PackageView
{
    private ToolStripMenuItem _languageChineseItem;
    private ToolStripMenuItem _languageEnglishItem;
    private bool _syncingLanguageChoice;

    /// <summary>Adds the mutually exclusive language choices to the View menu.</summary>
    private void BuildLanguageMenu(ToolStripMenuItem view)
    {
        var languageMenu = new ToolStripMenuItem(EditorStrings.T("语言 / Language", "Language"));
        _languageChineseItem = new ToolStripMenuItem("简体中文");
        _languageEnglishItem = new ToolStripMenuItem("English");
        _languageChineseItem.Click += (_, _) => SetLanguage(EditorLanguage.Chinese);
        _languageEnglishItem.Click += (_, _) => SetLanguage(EditorLanguage.English);
        languageMenu.DropDownItems.Add(_languageChineseItem);
        languageMenu.DropDownItems.Add(_languageEnglishItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        view.DropDownItems.Add(languageMenu);
        UpdateLanguageChecks();
    }

    private void UpdateLanguageChecks()
    {
        if (_languageChineseItem == null) return;
        _languageChineseItem.Checked = EditorStrings.Language == EditorLanguage.Chinese;
        _languageEnglishItem.Checked = EditorStrings.Language == EditorLanguage.English;
    }

    private void SetLanguage(EditorLanguage language)
    {
        if (EditorStrings.Language == language)
        {
            UpdateLanguageChecks();
            return;
        }

        EditorStrings.Language = language;
        SaveLayoutState();
        ApplyLanguage();
    }

    /// <summary>
    /// Repaints the existing chrome in the current language. Documents, layout and business state
    /// stay untouched: only text, tooltips and the combo boxes owned by the shell are rebuilt.
    /// </summary>
    private void ApplyLanguage()
    {
        EditorTheme.Apply(this);
        EditorTheme.Apply(objectContextMenu);
        EditorTheme.Apply(scriptContextMenu);
        EditorTheme.Apply(viewerContextMenu);
        if (_workspaceMenu != null) EditorTheme.Apply(_workspaceMenu);
        ApplyStartPageTheme();
        ApplyLanguageChoices();
        ApplyStartPageLanguage();
        ApplyLayoutToolTips();

        if (_workspace != null) _workspace.StatusMessage = EditorStrings.T("就绪", "Ready");
        RefreshObjectTreeLanguage();
        RefreshSelectionCounterText();
        RebuildWorkspaceTree();
        UpdateFileCountHint();
        UpdateTabBar();
        UpdateProjectPage();
        UpdatePagePanels();
        UpdateHistoryButtons();
        UpdatePackagePreviewControls();
        _inspector?.RefreshLanguage();
        objectPropertyGrid.Refresh();
        UpdateWorkspaceInformation();
        UpdateLanguageChecks();
        SetFormDetails();
        _tabBar?.RefreshLanguage();
        Refresh();
    }

    /// <summary>Rebuilds the static drop-down choices so their items follow the language.</summary>
    private void ApplyLanguageChoices()
    {
        _syncingLanguageChoice = true;
        try
        {
            if (_fileSortCombo != null)
            {
                var index = Math.Max(0, _fileSortCombo.SelectedIndex);
                _fileSortCombo.Items.Clear();
                _fileSortCombo.Items.AddRange(new object[]
                {
                    EditorStrings.T("导入顺序", "Import order"), EditorStrings.T("按名称", "By name")
                });
                _fileSortCombo.SelectedIndex = index;
            }

            if (_backdropChoice != null)
            {
                var index = Math.Max(0, _backdropChoice.SelectedIndex);
                _backdropChoice.Items.Clear();
                foreach (var backdrop in new[]
                         {
                             WorkspaceBackdrop.DeepGray, WorkspaceBackdrop.Black, WorkspaceBackdrop.Checkerboard
                         })
                {
                    _backdropChoice.Items.Add(CanvasBackdrop.DisplayName(backdrop));
                }

                _backdropChoice.SelectedIndex = index;
                _backdropChoice.AccessibleName = EditorStrings.T("背景", "Backdrop");
                _backdropChoice.ToolTipText = EditorStrings.T("画布外围的工作区背景", "Work-area backdrop around the canvas");
            }

            if (_zoomChoice != null)
                _zoomChoice.Text = viewOutput.Fit ? EditorStrings.T("适应", "Fit") : $"{viewOutput.Zoom * 100:0}%";
        }
        finally
        {
            _syncingLanguageChoice = false;
        }
    }

    /// <summary>
    /// Group names are either generated UI labels (opened/saved files) or user folder names.
    /// Only the generated ones are localized; real folder names are data and stay unchanged.
    /// </summary>
    private static string DisplayGroupName(string name)
    {
        if (name is "已打开的文件" or "另存的文档" or "Opened files" or "Saved documents")
            return EditorStrings.Translate(name);
        return name;
    }

    /// <summary>
    /// Rebuilds object-tree captions, which mix FNG names with localized markers and track labels.
    /// Expansion, selection and scroll position are preserved; no document model is touched.
    /// </summary>
    private void RefreshObjectTreeLanguage()
    {
        if (_currentPackage == null || _currentRenderTree == null || treeView1 == null) return;
        var expanded = FlattenTree(treeView1).Where(node => node.IsExpanded).Select(node => node.Name).ToHashSet();
        var selectedKey = treeView1.SelectedNode?.Name;
        var topKey = treeView1.TopNode?.Name;
        var expandText = _expandTreeButton?.Text;
        var restoring = _restoringTree;
        _restoringTree = true;
        try
        {
            PopulateTreeView(_currentPackage, _currentRenderTree);
            foreach (var node in FlattenTree(treeView1))
                if (node.Name != null && expanded.Contains(node.Name)) node.Expand();
            if (!string.IsNullOrEmpty(selectedKey))
                treeView1.SelectedNode = treeView1.Nodes.Find(selectedKey, true).FirstOrDefault();
            if (!string.IsNullOrEmpty(topKey))
            {
                var top = treeView1.Nodes.Find(topKey, true).FirstOrDefault();
                if (top != null) treeView1.TopNode = top;
            }
        }
        finally
        {
            _restoringTree = restoring;
            if (_expandTreeButton != null && expandText != null) _expandTreeButton.Text = expandText;
        }

        treeView1.Invalidate();
    }

    /// <summary>Re-renders the index/child counters, which are built from templates.</summary>
    private void RefreshSelectionCounterText()
    {
        if (viewOutput.SelectedObjects.Count > 1)
        {
            LblItemIndex.Text = null;
            LblChildsCount.Text = null;
            return;
        }
        var node = treeView1?.SelectedNode;
        if (_currentPackage == null)
        {
            LblItemIndex.Text = EditorStrings.T("索引：00000", "Index: 00000");
            LblChildsCount.Text = EditorStrings.T("子对象：00000", "Children: 00000");
            return;
        }

        if (node?.Tag is not RenderTreeNode viewNode)
        {
            if (node != null)
            {
                LblItemIndex.Text = null;
                LblChildsCount.Text = null;
            }
            else
            {
                LblItemIndex.Text = EditorStrings.T("索引：00000", "Index: 00000");
                LblChildsCount.Text = string.Format(EditorStrings.T("子对象：{0}", "Children: {0}"),
                                        _currentPackage.Objects.Count(x => x.Parent == null).ToString("D5"))
                                    + EditorStrings.T(" | 总计：", " | Total: ") + _currentPackage.Objects.Count;
            }

            return;
        }

        var obj = viewNode.GetObject();
        LblItemIndex.Text = string.Format(EditorStrings.T("索引：{0}", "Index: {0}"),
            _currentPackage.Objects.IndexOf(obj).ToString("D5"));
        var children = _currentPackage.Objects.Count(x =>
            obj.NameHash == x.Parent?.NameHash && obj.Guid == x.Parent?.Guid);
        LblChildsCount.Text = string.Format(EditorStrings.T("子对象：{0}", "Children: {0}"), children.ToString("D5"))
                              + EditorStrings.T(" | 总计：", " | Total: ") + CountChildren(obj);
    }
}
