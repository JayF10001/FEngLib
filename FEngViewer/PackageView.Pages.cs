using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Packages;
using FEngRender.Data;

namespace FEngViewer;

public partial class PackageView
{
    private WorkspaceFile _previewFile;
    private WorkspaceDocument _previewDocument;
    private RenderTree _previewTree;
    private bool _previewWasOpen;
    private int _previewVersion;
    private float _workspaceZoom = 1;
    private PointF _workspacePan;
    private bool _workspaceFit = true;
    private PreviewPlaybackState _workspacePlayback;
    private Panel _workspaceDetails;
    private TextBox _workspaceInfo;
    private Label _propertyTitle;
    private Button _workspacePause;

    private Package DisplayedPackage => _boundDocument?.Package ?? _previewDocument?.Package;

    private void BuildWorkspaceDetails()
    {
        _workspaceInfo = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
            ScrollBars = ScrollBars.Vertical, WordWrap = true, BackColor = SystemColors.Window,
            Text = EditorStrings.T("选择左侧 FNG 文件以预览。\r\n双击文件进入编辑。","Select an FNG file on the left to preview it.\r\nDouble-click a file to edit it.")
        };
        var controls = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 6, 0, 6)
        };
        var play = new Button { Text = EditorStrings.T("重新预览 30 秒","Preview again for 30 s"), AutoSize = true };
        play.Click += (_, _) => viewOutput.StartPackagePreview(DisplayedPackage);
        _workspacePause = new Button { Text = EditorStrings.T("暂停","Pause"), AutoSize = true };
        _workspacePause.Click += (_, _) =>
        {
            if (viewOutput.PreviewPlaying) viewOutput.PausePreview();
            else viewOutput.ResumePreview();
        };
        var reset = new Button { Text = EditorStrings.T("初始布局","Initial layout"), AutoSize = true };
        reset.Click += (_, _) => viewOutput.ResetPreview();
        controls.Controls.AddRange(new Control[] { play, _workspacePause, reset });
        _workspaceDetails = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10), Visible = false };
        _workspaceDetails.Controls.Add(_workspaceInfo);
        _workspaceDetails.Controls.Add(controls);
        _innerSplit.Panel2.Controls.Add(_workspaceDetails);
        _workspaceDetails.BringToFront();
    }

    private void UpdatePagePanels()
    {
        if (_workspaceDetails == null) return;
        var files = _leftMode == WorkspaceLeftMode.Files;
        _workspaceDetails.Visible = files;
        _inspector.Visible = !files;
        _propertyEmptyLabel.Visible = !files && viewOutput.SelectedObjects.Count < 2 &&
            objectPropertyGrid.SelectedObject == null;
        groupBox1.Visible = !files;
        _propertyTitle.Text = files ? EditorStrings.T("文件信息（预览模式）","File information (preview mode)") : EditorStrings.T("属性","Properties");
        UpdateWorkspaceInformation();
    }

    private void UpdateWorkspaceInformation()
    {
        if (_workspaceInfo == null) return;
        if (_previewDocument?.Package == null || _previewFile == null)
        {
            _workspaceInfo.Text = EditorStrings.T("选择左侧 FNG 文件以预览。\r\n双击文件进入编辑。","Select an FNG file on the left to preview it.\r\nDouble-click a file to edit it.");
            return;
        }
        var file = _previewFile;
        var document = FindWorkspaceDocument(file);
        if (file.Project != null)
        {
            var saved = _savedFngEdits.ContainsKey(file.Block.Offset);
            var state = document?.IsDirty == true ? EditorStrings.T("已修改","Modified") : saved ? EditorStrings.T("工程已保存","Project saved") : EditorStrings.T("未修改","Unmodified");
            var baseline = file.Project.BaselinePath;
            var baselineInfo = string.Equals(baseline, file.Project.Index.SourcePath, StringComparison.OrdinalIgnoreCase)
                ? ""
                : EditorStrings.T("\r\n\r\n工程基线：\r\n","\r\n\r\nProject baseline:\r\n") + baseline;
            _workspaceInfo.Text = string.Format(EditorStrings.T("文件名：{0}\r\n\r\n来源容器：\r\n{1}{2}\r\n\r\n逻辑偏移：0x{3:X8}\r\n块大小：{4:N0} 字节\r\n对象数量：{5}\r\n\r\n文档状态：{6}",
                    "File name: {0}\r\n\r\nSource container:\r\n{1}{2}\r\n\r\nLogical offset: 0x{3:X8}\r\nChunk size: {4:N0} bytes\r\nObject count: {5}\r\n\r\nDocument state: {6}"),
                file.Caption, file.Project.Index.SourcePath, baselineInfo, file.Block.Offset, file.Block.TotalLength,
                _previewDocument.Package.Objects.Count, state) +
                EditorStrings.T("\r\n\r\n预览只读；双击左侧文件进入编辑。","\r\n\r\nPreview is read-only; double-click a file on the left to edit it.");
            return;
        }
        string size;
        try { size = string.Format(EditorStrings.T("{0:N0} 字节","{0:N0} bytes"), new FileInfo(file.Path).Length); }
        catch (IOException) { size = EditorStrings.T("不可用","Unavailable"); }
        catch (UnauthorizedAccessException) { size = EditorStrings.T("无法访问","Access denied"); }
        _workspaceInfo.Text = string.Format(EditorStrings.T("文件名：{0}\r\n\r\n完整工作路径：\r\n{1}\r\n\r\n来源分组：{2}\r\n来源目录：{3}\r\n\r\n格式：{4}\r\n磁盘大小：{5}\r\n对象数量：{6}\r\n\r\n文档状态：{7}",
                "File name: {0}\r\n\r\nFull working path:\r\n{1}\r\n\r\nSource group: {2}\r\nSource folder: {3}\r\n\r\nFormat: {4}\r\nDisk size: {5}\r\nObject count: {6}\r\n\r\nDocument state: {7}"),
            file.Caption, file.Path, DisplayGroupName(_workspace.GroupOf(file)?.Name ?? "—"), Path.GetDirectoryName(file.Path),
            file.IsJson ? "JSON" : "FNG", size, _previewDocument.Package.Objects.Count,
            document == null ? EditorStrings.T("未打开","Not open") : document.IsDirty ? EditorStrings.T("已打开，未保存修改","Open, unsaved changes") : EditorStrings.T("已打开","Open")) +
            (document != null ? EditorStrings.T("\r\n预览使用当前内存模型。","\r\nPreview uses the current in-memory model.") : "") +
            EditorStrings.T("\r\n\r\n预览只读；双击左侧文件进入编辑。","\r\n\r\nPreview is read-only; double-click a file on the left to edit it.");
    }

    private void RememberWorkspaceView()
    {
        if (_leftMode != WorkspaceLeftMode.Files) return;
        _workspaceZoom = viewOutput.Zoom;
        _workspacePan = viewOutput.Pan;
        _workspaceFit = viewOutput.Fit;
        _workspacePlayback = viewOutput.CapturePreviewState();
    }

    private bool PreviewWorkspaceFile(WorkspaceFile file, bool reportError = true)
    {
        if (file == null || _workspace.Active != null) return false;
        var previous = _previewDocument;
        var previousFile = _previewFile;
        var previousTree = _previewTree;
        var previousPlayback = viewOutput.CapturePreviewState();
        var previousWasOpen = _previewWasOpen;
        var previousVersion = _previewVersion;
        try
        {
            // A preview-only document is never registered as an open editor. Prefer an open
            // model even when its disk file has disappeared or contains older, clean data.
            var opened = FindWorkspaceDocument(file);
            var document = opened ?? CreateWorkspaceDocument(file);
            document.EnsureLoaded((path, json) => json ? AppService.Instance.ReadJson(path) : AppService.Instance.ReadFile(path));
            var tree = RenderTree.Create(document.Package); // evaluation state is private to this preview
            RenderGeometry.Prepare(tree);
            PrepareTextureSources(document);
            viewOutput.Init(document.TextureDirectory);
            viewOutput.CancelInteraction();
            viewOutput.ResetPreview();
            _previewFile = file;
            _previewDocument = document;
            _previewTree = tree;
            _previewWasOpen = opened != null;
            _previewVersion = document.ModelVersion;
            viewOutput.ReadOnly = true;
            viewOutput.SelectedNode = null;
            viewOutput.Render(tree);
            viewOutput.StartPackagePreview(document.Package);
            ResolveWorkspaceCaption(file, document);
            UpdateWorkspaceInformation();
            UpdateHistoryButtons();
            SetFormDetails();
            return true;
        }
        catch (Exception error)
        {
            _previewDocument = previous;
            _previewFile = previousFile;
            _previewTree = previousTree;
            _previewWasOpen = previousWasOpen;
            _previewVersion = previousVersion;
            viewOutput.ResetPreview();
            viewOutput.Render(previousTree);
            if (previous?.Package != null)
            {
                try
                {
                    PrepareTextureSources(previous);
                    viewOutput.Init(previous.TextureDirectory);
                    viewOutput.RestorePreviewState(previous.Package, previousPlayback);
                }
                catch (Exception) { /* Keep the original failure and the last available model visible. */ }
            }
            _workspace.StatusMessage = string.Format(EditorStrings.T("预览失败：{0}；已保留上次预览。{1}","Preview failed: {0}; the previous preview was kept. {1}"), file.Caption, error.Message);
            if (_previewFile != null && _workspaceNodes.TryGetValue(_previewFile.Key, out var node))
                _workspaceTree.SelectedNode = node;
            if (reportError) MessageBox.Show(this, file.Location + "\n\n" + error.Message, EditorStrings.T("预览失败","Preview failed"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            UpdateWorkspaceInformation();
            UpdateHistoryButtons();
            SetFormDetails();
            return false;
        }
    }

    private bool PreviewFirstAvailable(IEnumerable<WorkspaceFile> files)
    {
        foreach (var file in files)
            if (PreviewWorkspaceFile(file, reportError: false))
            {
                if (_workspaceNodes.TryGetValue(file.Key, out var node)) _workspaceTree.SelectedNode = node;
                return true;
            }
        return false;
    }

    private void RestoreWorkspacePreview()
    {
        if (_previewFile == null) return;
        if (PreviewWorkspaceFile(_previewFile))
        {
            viewOutput.SetView(_workspaceZoom, _workspacePan, _workspaceFit);
            if (_workspacePlayback != null) viewOutput.RestorePreviewState(DisplayedPackage, _workspacePlayback);
            else viewOutput.ResetPreview();
        }
    }

    private void RestoreEditorPreview(WorkspaceDocument document) =>
        viewOutput.RestorePreviewState(document.Package, document.PreviewState);

    private void ResetWorkspacePreview()
    {
        ReleaseProjectTextureSource();
        _previewFile = null;
        _previewDocument = null;
        _previewTree = null;
        _previewWasOpen = false;
        _workspacePlayback = null;
        _workspaceZoom = 1;
        _workspacePan = PointF.Empty;
        _workspaceFit = true;
        viewOutput.ResetPreview();
        viewOutput.Render(null);
    }

    private void RefreshPreviewAfterWorkspaceChange()
    {
        if (_workspaceInfo == null) return;
        if (_previewFile != null && (_previewFile.Project == null
                ? _containerProject != null || _workspace.FindFile(_previewFile.Path) == null
                : !ReferenceEquals(_previewFile.Project, _containerProject)))
        {
            _previewFile = null;
            _previewDocument = null;
            _previewTree = null;
            if (_leftMode == WorkspaceLeftMode.Files) { viewOutput.ResetPreview(); viewOutput.Render(null); }
        }
        if (_leftMode == WorkspaceLeftMode.Files && _previewFile != null)
        {
            var open = FindWorkspaceDocument(_previewFile);
            if (open != null && (!ReferenceEquals(open, _previewDocument) || _previewVersion != open.ModelVersion) ||
                open == null && _previewWasOpen)
            {
                // Discard/Reload/Save As must not leave a closed model in the global preview.
                if (!PreviewWorkspaceFile(_previewFile, reportError: false))
                {
                    _previewDocument = null;
                    _previewTree = null;
                    viewOutput.ResetPreview(); viewOutput.Render(null);
                }
            }
        }
        UpdateWorkspaceInformation();
        UpdateHistoryButtons();
    }
}
