using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using FEngLib.Editing;
using FEngLib.Objects;
using FEngRender.Data;
using FEngRender.Utils;

namespace FEngViewer;

public partial class PackageView
{
    private ObjectInspector _inspector;
    private bool _simpleTree=true;
    private bool _restoringTree;
    private ToolStripMenuItem _undoItem,_redoItem;
    private readonly Dictionary<(WorkspaceDocument,bool),(string[] Expanded,string Top,string Selected)> _treeViews=new();
    private ToolStrip _canvasTools;
    private ToolStripComboBox _zoomChoice;
    private ToolStripComboBox _backdropChoice;
    private WorkspaceBackdrop _workspaceBackdrop = WorkspaceBackdrop.DeepGray;
    private bool _syncingZoom;
    private readonly List<ToolStripButton> _toolButtons=new();
    private ToolStripButton _packagePlayButton,_packagePauseButton,_packageResetButton;
    private ToolStripSeparator _editorToolSeparator;
    private readonly List<ToolStripItem> _packagePreviewTools=new();
    private string _cutTreeKey;

    private void InitializeEditorWorkbench()
    {
        var settings = ViewerSettings.Load();
        _simpleTree = settings.SimpleTree;
        _inspector.WheelAdjustsValues = settings.WheelAdjustsInspectorValues;
        FileMenuItem.Text=EditorStrings.T("文件(&F)","&File");
        treeView1.HideSelection=false;
        treeView1.DrawMode=TreeViewDrawMode.OwnerDrawText;
        treeView1.DrawNode+=(_,e)=>
        {
            var selected = viewOutput.SelectedObjects.Count > 1
                ? e.Node.Tag is RenderTreeNode node && viewOutput.SelectedObjects.Contains(node)
                : e.Node == treeView1.SelectedNode;
            if(!selected) {e.DrawDefault=true;return;}
            using var background=new SolidBrush(EditorTheme.Accent);
            e.Graphics.FillRectangle(background,e.Bounds);
            TextRenderer.DrawText(e.Graphics,e.Node.Text,e.Node.NodeFont??treeView1.Font,e.Bounds,Color.White,
                TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter);
        };
        treeView1.NodeMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && (ModifierKeys & Keys.Shift) == 0 &&
                viewOutput.SelectedObjects.Count > 1 && e.Node == treeView1.SelectedNode &&
                e.Node.Tag is RenderTreeNode node) SelectCanvasObject(node);
        };
        EditorTheme.Dark = settings.DarkTheme;
        _inspector.EditRequested+=PerformPropertyEdit;
        _inspector.BatchVisibilityRequested += SetBatchVisibility;
        _inspector.BatchTransformRequested += SetBatchTransform;
        _inspector.PlayRequested+=(obj,id)=>
        {if(viewOutput.IsPreviewOf(obj,id)&&!viewOutput.PreviewPlaying)viewOutput.ResumePreview();else viewOutput.StartPreview(obj,id);};
        _inspector.PauseRequested+=()=>viewOutput.PausePreview();
        _inspector.ResetRequested+=()=>{viewOutput.ResetPreview();_inspector.RefreshGeometry();};
        _inspector.AnimationEditorRequested += OpenAnimationEditor;
        _inspector.AnimationDeleteRequested += DeleteAnimationScript;
        _inspector.AnimationCopyRequested += CopyAnimationScript;
        _inspector.AnimationRenameRequested += RenameAnimationScript;
        scriptContextMenu.Opening += (_, _) =>
            renameScriptMenuItem.Enabled = !viewOutput.ReadOnly &&
                treeView1.SelectedNode?.Tag is FEngLib.Scripts.Script script && script.Id != TwoPointAnimation.InitId;
        scriptContextMenu.Items.Insert(1, new ToolStripMenuItem(EditorStrings.T("编辑动画脚本…", "Edit animation script…"),
            null, (_, _) =>
            {
                if (treeView1.SelectedNode is { Tag: FEngLib.Scripts.Script script, Parent.Tag: RenderTreeNode owner })
                    OpenAnimationEditor(owner.GetObject(), script);
            }));
        _inspector.TextureSourceRequested+=(obj,request)=>ShowTextureSource(obj,request);
        _inspector.TextureReplaceRequested+=(obj,request)=>ShowTextureReplace(obj,request);
        viewOutput.ObjectSelectionChanged += CanvasSelectionChanged;
        viewOutput.CanvasContextRequested += ShowCanvasContextMenu;
        viewOutput.TransformFinished+=(obj,commit)=>
        {
            var document=_boundDocument??ActiveDocument;
            if(document?.History==null)return;
            if(!commit) document.History.CancelPending();
            else if(document.History.Commit(obj != null ? EditorStrings.T("画布变换","Canvas transform") :
                viewOutput.Tool switch
                {
                    CanvasTool.Scale => EditorStrings.T("批量缩放", "Scale selected objects"),
                    CanvasTool.Rotate => EditorStrings.T("批量旋转", "Rotate selected objects"),
                    _ => EditorStrings.T("批量平移", "Move selected objects")
                }))
            {
                _workspace.MarkDirty(document);
                RefreshAfterInPlaceEdit(document);
            }
        };
        viewOutput.TransformUpdated+=()=>_inspector.RefreshGeometry();
        viewOutput.EditorStatus+=message=>{_statusLeft.Text=message;};
        viewOutput.PreviewViewportChanged+=(_,_)=>
        {
            if(_zoomChoice==null || _zoomChoice.ComboBox.ContainsFocus)return;
            _syncingZoom=true;_zoomChoice.Text=viewOutput.Fit?EditorStrings.T("适应","Fit"):$"{viewOutput.Zoom*100:0}%";_syncingZoom=false;
        };
        viewOutput.PreviewStateChanged+=UpdatePackagePreviewControls;
        _workspace.StateChanged+=(_,_)=>UpdateHistoryButtons();
        _workspace.ActiveChanged+=(_,_)=>UpdateHistoryButtons();
        _workspace.Saving+=(_,_)=>{ValidateChildren();viewOutput.CancelInteraction();};

        var edit=new ToolStripMenuItem(EditorStrings.T("编辑(&E)","&Edit"));
        _undoItem=new ToolStripMenuItem(EditorStrings.T("撤销","Undo"),null,(_,_)=>HistoryStep(false));
        _redoItem=new ToolStripMenuItem(EditorStrings.T("重做","Redo"),null,(_,_)=>HistoryStep(true));
        _undoItem.ShortcutKeyDisplayString="Ctrl+Z";_redoItem.ShortcutKeyDisplayString="Ctrl+Y";
        ToolStripMenuItem ShortcutItem(string text,string display,EventHandler handler)
        {
            var item=new ToolStripMenuItem(text,null,handler){ShortcutKeyDisplayString=display};
            return item;
        }
        edit.DropDownItems.AddRange(new ToolStripItem[]
        {
            _undoItem,_redoItem,new ToolStripSeparator(),
            ShortcutItem(EditorStrings.T("复制对象","Copy object"),"Ctrl+C",copyToolStripMenuItem_Click),
            ShortcutItem(EditorStrings.T("剪切对象","Cut object"),"Ctrl+X",cutToolStripMenuItem_Click),
            ShortcutItem(EditorStrings.T("粘贴对象","Paste object"),"Ctrl+V",pasteToolStripMenuItem_Click),
            ShortcutItem(EditorStrings.T("删除对象","Delete object"),"Backspace",deleteToolStripMenuItem_Click)
        });
        edit.DropDownOpening+=(_,_)=>
        {
            var hasObject=SelectedObjectNode()!=null;
            foreach(ToolStripItem item in edit.DropDownItems.Cast<ToolStripItem>().Skip(2))
                if(item is not ToolStripSeparator) item.Enabled=hasObject;
        };
        // The context menu used to own real ShortcutKeys; that steals Ctrl+C/V/X from text
        // fields. ProcessCmdKey handles them only outside text editing, so keep display-only.
        copyToolStripMenuItem.ShortcutKeys=Keys.None;copyToolStripMenuItem.ShortcutKeyDisplayString="Ctrl+C";
        cutToolStripMenuItem.ShortcutKeys=Keys.None;cutToolStripMenuItem.ShortcutKeyDisplayString="Ctrl+X";
        pasteToolStripMenuItem.ShortcutKeys=Keys.None;pasteToolStripMenuItem.ShortcutKeyDisplayString="Ctrl+V";
        deleteToolStripMenuItem.ShortcutKeys=Keys.None;deleteToolStripMenuItem.ShortcutKeyDisplayString="Backspace";
        var objects=new ToolStripMenuItem(EditorStrings.T("对象(&O)","&Object"));
        var newObjectItem=CreateMenuItem(EditorStrings.T("新建对象…","New object…"),Keys.Control|Keys.N,(_,_)=>CreateObject());
        newObjectItem.ShortcutKeyDisplayString="Ctrl+N";objects.DropDownItems.Add(newObjectItem);
        objects.DropDownItems.Add(CreateMenuItem(EditorStrings.T("复制对象…","Duplicate object…"),Keys.None,duplicateToolStripMenuItem_Click));
        objects.DropDownItems.Add(CreateMenuItem(EditorStrings.T("批量复制…","Duplicate until…"),Keys.None,duplicateUntilToolStripMenuItem_Click));
        var renameItem=CreateMenuItem(EditorStrings.T("重命名…","Rename…"),Keys.None,renameToolStripMenuItem_Click);
        renameItem.ShortcutKeyDisplayString="Ctrl+R";objects.DropDownItems.Add(renameItem);
        var deleteItem=CreateMenuItem(EditorStrings.T("删除","Delete"),Keys.None,deleteToolStripMenuItem_Click);
        deleteItem.ShortcutKeyDisplayString="Backspace";objects.DropDownItems.Add(deleteItem);
        objects.DropDownItems.Add(new ToolStripSeparator());
        objects.DropDownItems.Add(ShortcutItem(EditorStrings.T("复制对象到剪贴板","Copy object to clipboard"),"Ctrl+C",copyToolStripMenuItem_Click));
        objects.DropDownItems.Add(ShortcutItem(EditorStrings.T("剪切对象","Cut object"),"Ctrl+X",cutToolStripMenuItem_Click));
        objects.DropDownItems.Add(ShortcutItem(EditorStrings.T("粘贴对象","Paste object"),"Ctrl+V",pasteToolStripMenuItem_Click));
        objects.DropDownItems.Add(new ToolStripSeparator());
        objects.DropDownItems.Add(CreateMenuItem(EditorStrings.T("移动到组…","Move to group…"),Keys.None,(_,_)=>MoveSelectedObjectToGroup()));
        objects.DropDownOpening+=(_,_)=>
        {
            objects.DropDownItems[0].Enabled=_currentPackage!=null;
            var hasObject=SelectedObjectNode()!=null;
            foreach(ToolStripItem item in objects.DropDownItems.Cast<ToolStripItem>().Skip(1))
                item.Enabled=hasObject;
        };
        var view=new ToolStripMenuItem(EditorStrings.T("视图(&V)","&View"));
        var treeMode=new ToolStripMenuItem(EditorStrings.T("简洁对象树","Compact object tree")){CheckOnClick=true,Checked=_simpleTree};
        treeMode.CheckedChanged+=(_,_)=>SwitchTree(treeMode.Checked);view.DropDownItems.Add(treeMode);
        var dark=new ToolStripMenuItem(EditorStrings.T("深色主题","Dark theme")){CheckOnClick=true,Checked=EditorTheme.Dark};
        dark.CheckedChanged+=(_,_)=>{EditorTheme.Dark=dark.Checked;ApplyEditorTheme();SaveLayoutState();};view.DropDownItems.Add(dark);
        var wheelAdjustsValues = new ToolStripMenuItem(EditorStrings.T("滚轮调数值", "Adjust values with mouse wheel"))
        {
            CheckOnClick = true,
            Checked = _inspector.WheelAdjustsValues,
            ToolTipText = EditorStrings.T("鼠标停在已有焦点的属性数值框上时调值",
                "Adjust an inspector field when the pointer is over it and it has focus")
        };
        wheelAdjustsValues.CheckedChanged += (_, _) =>
        {
            _inspector.WheelAdjustsValues = wheelAdjustsValues.Checked;
            var preferences = ViewerSettings.Load();
            preferences.WheelAdjustsInspectorValues = wheelAdjustsValues.Checked;
            ViewerSettings.Save(preferences);
        };
        view.DropDownItems.Add(wheelAdjustsValues);
        view.DropDownItems.Add(CreateMenuItem(EditorStrings.T("适应窗口","Fit to window"),Keys.Control|Keys.D0,(_,_)=>viewOutput.FitToWindow()));
        view.DropDownItems.Add(CreateMenuItem("100%",Keys.Control|Keys.D1,(_,_)=>viewOutput.SetZoom(1)));
        view.DropDownItems.Add(new ToolStripSeparator());
        view.DropDownItems.Add(CreateMenuItem(EditorStrings.T("贴图来源…","Texture sources…"),Keys.None,(_,_)=>ConfigureTextureSources()));
        view.DropDownItems.Add(_containerIndexMenu);
        BuildLanguageMenu(view);
        var help=new ToolStripMenuItem(EditorStrings.T("帮助(&H)","&Help"));
        help.DropDownItems.Add(EditorStrings.T("操作说明","Controls"),null,(_,_)=>MessageBox.Show(this,
            EditorStrings.T(
            "画布滚轮：鼠标中心缩放；中键：平移视图；Alt+点击：轮换重叠对象\n"+
            "V/W/R/E/H：选择/移动/缩放/旋转/平移视图；画布方向键：移动 1，Shift：10\n"+
            "B：框选，松手高亮框内对象。右键看名单，Esc 清除选区\n"+
            "Shift+点击：对象树连选，画布加选或移除。多选时，拖圆点或箭头移动，拖角点等比缩放，拖圆环旋转。\n"+
            "鼠标停在对象树时，上下键切换节点。可在「视图」开启滚轮调数值。\n"+
            "Ctrl+C/X/V：复制/剪切/粘贴；Backspace：删除；对象树可直接拖到目标组\n"+
            "角点等比缩放，边点单轴缩放；Shift+旋转：15°吸附\n"+
            "Esc：取消拖动或输入；Ctrl+Z/Y：撤销/重做\n"+
            "布局变换同步作用于全部已有脚本。开始编辑会回到 INIT 第 0 帧。\n"+
            "高级页可编辑原始字段。文件保存与容器写回不属于撤销范围。",
            "Canvas wheel: zoom around the pointer; middle button: pan; Alt+click: cycle overlapping objects\n"+
            "V/W/R/E/H: select/move/scale/rotate/pan view; canvas arrow keys: move by 1, Shift: by 10\n"+
            "B: box select. Release to highlight objects. Right-click for the list or Esc to clear.\n"+
            "Shift+click: select a tree range, or add/remove a canvas object. With multiple objects, drag an arrow to move, a corner to scale, or the ring to rotate.\n"+
            "Hover over the object tree and press Up or Down to select a node. Turn on wheel editing in View.\n"+
            "Ctrl+C/X/V: copy/cut/paste; Backspace: delete; drag object-tree nodes onto a target group\n"+
            "Corner handles scale proportionally, edge handles scale one axis; Shift+rotate: snap to 15°\n"+
            "Esc: cancel dragging or input; Ctrl+Z/Y: undo/redo\n"+
            "Layout changes also update every existing script. Editing starts at INIT frame 0.\n"+
            "The advanced page edits raw fields. File saving and container write-back are not undoable."),
            EditorStrings.T("操作说明","Controls")));
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add(EditorStrings.T("关于 FEngEditor…","About FEngEditor…"),null,(_,_)=>ShowAbout());
        menuStrip1.Items.AddRange(new ToolStripItem[]{edit,objects,view,_toolsMenu,help});
        BuildCanvasTools();
        var createContext=new ToolStripMenuItem(EditorStrings.T("新建对象…","New object…"),null,(_,_)=>CreateObject());
        objectContextMenu.Items.Insert(0,createContext);
        objectContextMenu.Items.Add(CreateMenuItem(EditorStrings.T("移动到组…","Move to group…"),Keys.None,(_,_)=>MoveSelectedObjectToGroup()));
        objectContextMenu.Opening+=(_,_)=>EditorTheme.Apply(objectContextMenu);
        treeView1.AllowDrop=true;
        treeView1.ItemDrag+=TreeItemDrag;
        treeView1.DragEnter+=TreeDragEnter;
        treeView1.DragOver+=TreeDragOver;
        treeView1.DragDrop+=TreeDragDrop;
        KeyPreview=true;
        ApplyEditorTheme();UpdateHistoryButtons();
    }
    private void BuildCanvasTools()
    {
        _canvasTools=new ToolStrip{Dock=DockStyle.Top,GripStyle=ToolStripGripStyle.Hidden,AutoSize=true,
            CanOverflow=false,LayoutStyle=ToolStripLayoutStyle.Flow,Padding=new Padding(4,3,4,3)};
        ((FlowLayoutSettings)_canvasTools.LayoutSettings).WrapContents=true;
        _packagePlayButton=new ToolStripButton(EditorStrings.T("全体预览 30 秒","Preview all for 30 s"),null,(_,_)=>viewOutput.StartPackagePreview(DisplayedPackage));
        _packagePauseButton=new ToolStripButton(EditorStrings.T("暂停","Pause"),null,(_,_)=>
        {if(viewOutput.PreviewPlaying)viewOutput.PausePreview();else viewOutput.ResumePreview();});
        _packageResetButton=new ToolStripButton(EditorStrings.T("初始布局","Initial layout"),null,(_,_)=>viewOutput.ResetPreview());
        _packagePreviewTools.AddRange(new ToolStripItem[]{_packagePlayButton,_packagePauseButton,_packageResetButton,new ToolStripSeparator()});
        _canvasTools.Items.AddRange(_packagePreviewTools.ToArray());
        foreach(var pair in new[]{
            (EditorStrings.T("选择","Select"),CanvasTool.Select),
            (EditorStrings.T("框选","Box select"),CanvasTool.BoxSelect),
            (EditorStrings.T("移动","Move"),CanvasTool.Move),
            (EditorStrings.T("缩放","Scale"),CanvasTool.Scale),
            (EditorStrings.T("旋转","Rotate"),CanvasTool.Rotate),
            (EditorStrings.T("平移视图","Pan view"),CanvasTool.Pan)})
        {
            var tool=pair.Item2;var b=new ToolStripButton(pair.Item1){Tag=tool,Checked=tool==viewOutput.Tool};
            if (tool == CanvasTool.BoxSelect)
                b.ToolTipText = EditorStrings.T("框选 (B)，松开左键后高亮对象，右键查看名单",
                    "Box select (B). Release to highlight objects, then right-click for the list.");
            b.Click+=(_,_)=>SetCanvasTool(tool);_toolButtons.Add(b);_canvasTools.Items.Add(b);
        }
        _editorToolSeparator=new ToolStripSeparator();
        _canvasTools.Items.Add(_editorToolSeparator);
        _canvasTools.Items.Add(EditorStrings.T("适应","Fit"),null,(_,_)=>viewOutput.FitToWindow());
        _canvasTools.Items.Add("100%",null,(_,_)=>viewOutput.SetZoom(1));
        var zoom=new ToolStripComboBox{Width=78,AutoSize=false};_zoomChoice=zoom;
        zoom.Items.AddRange(new object[]{"25%","50%","100%","200%","400%","800%"});
        zoom.Text=EditorStrings.T("适应","Fit");
        zoom.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter && float.TryParse(zoom.Text.TrimEnd('%'),out var v)){viewOutput.SetZoom(v/100);e.SuppressKeyPress=true;}};
        zoom.SelectedIndexChanged+=(_,_)=>{if(!_syncingZoom && float.TryParse(zoom.Text.TrimEnd('%'),out var v))viewOutput.SetZoom(v/100);};
        _canvasTools.Items.Add(zoom);
        _canvasTools.Items.Add(new ToolStripSeparator());
        _canvasTools.Items.Add(new ToolStripLabel(EditorStrings.T("背景","Backdrop")));
        _backdropChoice=new ToolStripComboBox{Name="canvasBackdropCombo",AccessibleName=EditorStrings.T("背景","Backdrop"),
            AutoSize=false,Width=Math.Max(78,LogicalToDeviceUnits(92)),
            DropDownStyle=ComboBoxStyle.DropDownList,
            ToolTipText=EditorStrings.T("画布外围的工作区背景","Work-area backdrop around the canvas")};
        foreach(var backdrop in new[]{WorkspaceBackdrop.DeepGray,WorkspaceBackdrop.Black,WorkspaceBackdrop.Checkerboard})
            _backdropChoice.Items.Add(CanvasBackdrop.DisplayName(backdrop));
        _backdropChoice.SelectedIndex=0;
        _backdropChoice.SelectedIndexChanged+=(_,_)=>{if(!_syncingLanguageChoice)ApplyWorkspaceBackdrop();};
        _canvasTools.Items.Add(_backdropChoice);
        _canvasTools.Items.Add(new ToolStripSeparator());
        var toggles=new (string Label,Action<bool> Apply)[]{
            (EditorStrings.T("网格","Grid"),on=>viewOutput.ShowGrid=on),
            (EditorStrings.T("外框","Outlines"),on=>viewOutput.ShowOutlines=on),
            (EditorStrings.T("名称","Names"),on=>viewOutput.ShowNames=on),
            (EditorStrings.T("组范围","Group bounds"),on=>viewOutput.ShowGroups=on)};
        foreach(var toggle in toggles)
        {
            var b=new ToolStripButton(toggle.Label){CheckOnClick=true};b.CheckedChanged+=(_,_)=>toggle.Apply(b.Checked);
            _canvasTools.Items.Add(b);
        }
        _innerSplit.Panel1.Controls.Add(_canvasTools);_canvasTools.SendToBack();
        UpdatePackagePreviewControls();
    }
    private void ApplyWorkspaceBackdrop()
    {
        if(_backdropChoice==null)return;
        _workspaceBackdrop=_backdropChoice.SelectedIndex switch
        {
            1=>WorkspaceBackdrop.Black,
            2=>WorkspaceBackdrop.Checkerboard,
            _=>WorkspaceBackdrop.DeepGray
        };
        viewOutput.Backdrop=_workspaceBackdrop;
    }
    private void UpdatePackagePreviewControls()
    {
        if(_packagePlayButton==null)return;
        var files=_leftMode==WorkspaceLeftMode.Files;
        foreach(var item in _packagePreviewTools)item.Visible=files;
        foreach(var item in _toolButtons)item.Visible=!files;
        if(_editorToolSeparator!=null)_editorToolSeparator.Visible=!files;
        _packagePlayButton.Text=viewOutput.PackagePreviewActive?EditorStrings.T("重新预览 30 秒","Preview again for 30 s"):EditorStrings.T("全体预览 30 秒","Preview all for 30 s");
        _packagePlayButton.Enabled=DisplayedPackage!=null;
        _packagePauseButton.Enabled=viewOutput.PackagePreviewActive;
        _packagePauseButton.Text=viewOutput.PreviewPlaying?EditorStrings.T("暂停","Pause"):EditorStrings.T("继续","Resume");
        _packageResetButton.Enabled=viewOutput.PackagePreviewActive;
        _packagePlayButton.ToolTipText=EditorStrings.T("每个对象播放一个展示型脚本；隐藏、离场等脚本不自动播放。","Plays one showcase script per object; hide and outro scripts are not played automatically.");
        if (_workspacePause != null)
        {
            _workspacePause.Enabled = viewOutput.PackagePreviewActive;
            _workspacePause.Text = viewOutput.PreviewPlaying ? EditorStrings.T("暂停","Pause") : EditorStrings.T("继续","Resume");
        }
    }
    private void SetCanvasTool(CanvasTool tool)
    {viewOutput.CancelInteraction();viewOutput.ResetPreview();viewOutput.Tool=tool;foreach(var b in _toolButtons)b.Checked=Equals(b.Tag,tool);}

    private void SelectCanvasObject(RenderTreeNode node)
    {
        if (_boundDocument == null) return;
        if (node == null)
        {
            ClearObjectSelection();
            return;
        }

        var wasBatch = _boundDocument.BatchSelectionGuids.Length > 1;
        viewOutput.SelectedNode = node;
        var found = treeView1.Nodes.Find(PackageViewExtensions.GetObjectTreeKey(node.GetObject()), true).FirstOrDefault();
        if (found == null) return;
        var wasVisible = found.IsVisible;
        if (treeView1.SelectedNode != found) treeView1.SelectedNode = found;
        else if (wasBatch) treeView1_AfterSelect(treeView1, new TreeViewEventArgs(found));
        else _treeSelectionAnchor = node.GetObject().Guid;
        found.EnsureVisible();
        if (!wasVisible)
        {
            var top = found;
            for (var i = 0; i < Math.Max(1, treeView1.VisibleCount / 2) && top.PrevVisibleNode != null; i++)
                top = top.PrevVisibleNode;
            treeView1.TopNode = top;
        }
        treeView1.Invalidate();
    }

    private ContextMenuStrip CreateBoxSelectionMenu(IReadOnlyList<RenderTreeNode> matches)
    {
        var document = _boundDocument;
        var menu = new WheelContextMenuStrip(components) { ShowImageMargin = false };
        var names = matches.Select(node =>
            (Node: node, Text: PackageViewExtensions.GetObjectText(node.GetObject()))).ToArray();
        var duplicates = names.GroupBy(entry => entry.Text, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var heading = string.Format(EditorStrings.T("已选对象（{0}）", "Selected objects ({0})"), names.Length);
        menu.Items.Add(new ToolStripMenuItem(heading) { Enabled = false });
        if (names.Length > 0) menu.Items.Add(new ToolStripSeparator());
        var entries = new List<(ToolStripMenuItem Item, string Text)>();
        foreach (var (node, name) in names)
        {
            var text = duplicates.Contains(name) ? $"{name}  ·  {node.GetObject().Guid:X8}" : name;
            var item = new ToolStripMenuItem();
            item.MouseEnter += (_, _) => viewOutput.HighlightBoxSelection(node);
            item.MouseLeave += (_, _) => viewOutput.HighlightBoxSelection(null);
            item.Click += (_, _) =>
            {
                if (!ReferenceEquals(document, _boundDocument)) return;
                if (_leftMode != WorkspaceLeftMode.ObjectTree) SetLeftMode(WorkspaceLeftMode.ObjectTree);
                SelectCanvasObject(node);
            };
            entries.Add((item, text));
            menu.Items.Add(item);
        }
        EditorTheme.Apply(menu);
        foreach (var (item, name) in entries) item.Text = name.Replace("&", "&&");
        menu.Closed += (_, _) =>
        {
            viewOutput.HighlightBoxSelection(null);
            // WinForms still uses the menu handle after raising Closed.
            if (IsHandleCreated && !Disposing) BeginInvoke((Action)menu.Dispose);
        };
        return menu;
    }

    private void CreateObject()
    {
        if(_currentPackage==null)return;
        ValidateChildren();viewOutput.CancelInteraction();
        using var dialog=new NewFrontendObjectDialog(_currentPackage,viewOutput.SelectedNode?.GetObject());
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        PerformEdit(EditorStrings.T("新建对象","Create object"),()=>
        {
            var obj=FrontendObjectFactory.Create(_currentPackage,dialog.Kind,dialog.ObjectName,dialog.ParentObject,dialog.Resource);
            ActiveDocument.SelectedGuid=obj.Guid;
        });
    }
    private void PerformEdit(string label,Action mutation)
    {
        var document=_boundDocument ?? ActiveDocument;
        if(document?.History==null)return;
        var history=document.History;
        try
        {
            viewOutput.ResetPreview();mutation();history.Commit(label);
            var obj=_currentPackage.Objects.FirstOrDefault(o=>o.Guid==document.SelectedGuid);
            CurrentPackageWasModified(PackageViewExtensions.GetObjectTreeKey(obj));
        }
        catch(Exception ex)
        {
            history.CancelPending();viewOutput.PrepareLayout();
            MessageBox.Show(this,EditorStrings.Translate(ex.Message),EditorStrings.T("无法完成编辑","Unable to apply the edit"),
                MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// Ordinary inspector edits only change one object's data/flags. Re-evaluating the existing
    /// render tree is enough; rebuilding the tree and property panel loses focus, scroll and makes
    /// every checkbox click look like a refresh.
    /// </summary>
    private void PerformPropertyEdit(string label,Action mutation)
    {
        var document=_boundDocument ?? ActiveDocument;
        if(document?.History==null)return;
        var history=document.History;
        try
        {
            viewOutput.ResetPreview();
            mutation();
            if (history.Commit(label)) _workspace.MarkDirty(document);
            RefreshAfterInPlaceEdit(document, label.Contains("资源",StringComparison.Ordinal) ||
                label.Contains("resource",StringComparison.OrdinalIgnoreCase));
        }
        catch(Exception ex)
        {
            history.CancelPending();viewOutput.PrepareLayout();
            RefreshBatchInspector();
            MessageBox.Show(this,ex.Message,EditorStrings.T("无法完成编辑","Unable to apply the edit"),MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    /// <summary>Re-evaluate the current tree and repaint without rebuilding tree nodes or controls.</summary>
    private void RefreshAfterInPlaceEdit(WorkspaceDocument document,bool refreshInspector=false)
    {
        RenderGeometry.Prepare(_currentRenderTree);
        RefreshSelectedTreeNodeText();
        Render();
        SetFormDetails();
        if (viewOutput.SelectedObjects.Count > 1) RefreshBatchInspector();
        else if(refreshInspector)_inspector?.RefreshAll();
    }

    private void RefreshSelectedTreeNodeText()
    {
        foreach (var node in viewOutput.SelectedObjects)
        {
            var obj = node.GetObject();
            var treeNode = FindObjectTreeNode(obj.Guid);
            if (treeNode == null) continue;
            var text = PackageViewExtensions.GetObjectText(obj) +
                (obj.Flags.HasFlag(ObjectFlags.Invisible) ? EditorStrings.T("（隐藏）", " (hidden)") : "");
            if (treeNode.Text != text) treeNode.Text = text;
        }
        treeView1.Invalidate();
    }
    private void HistoryStep(bool redo)
    {
        if (ActiveDocument == null) return;
        ValidateChildren();viewOutput.CancelInteraction();viewOutput.ResetPreview();
        var doc=ActiveDocument;if(doc?.History==null)return;
        if(!(redo?doc.History.Redo():doc.History.Undo()))return;
        doc.SyncHistoryState();
        var obj=_currentPackage.Objects.FirstOrDefault(o=>o.Guid==doc.SelectedGuid);
        CurrentPackageWasModified(PackageViewExtensions.GetObjectTreeKey(obj));
        _workspace.NotifyStateChanged();
    }
    private void UpdateHistoryButtons()
    {
        if(_undoItem==null)return;
        var h=ActiveDocument?.History;
        if(_canvasTools!=null)_canvasTools.Enabled=DisplayedPackage!=null;
        UpdatePackagePreviewControls();
        _undoItem.Enabled=h?.CanUndo==true;_redoItem.Enabled=h?.CanRedo==true;
        _undoItem.Text=EditorStrings.T("撤销","Undo")+(h?.CanUndo==true?" · "+EditorStrings.Translate(h.UndoLabel):"");
        _redoItem.Text=EditorStrings.T("重做","Redo")+(h?.CanRedo==true?" · "+EditorStrings.Translate(h.RedoLabel):"");
    }
    private void SwitchTree(bool simple)
    {
        if(_restoringTree || _simpleTree==simple)return;
        var batch = _boundDocument?.BatchSelectionGuids;
        var lead = treeView1.SelectedNode?.Name;
        RememberTreeView();_simpleTree=simple;
        if(_currentPackage!=null)
        {
            PopulateTreeView(_currentPackage,_currentRenderTree);
            RestoreTreeView();
            RestoreBatchSelection(batch, lead);
        }
        SaveLayoutState();
    }
    private void RememberTreeView()
    {
        var document=_boundDocument;
        if(document==null || treeView1.Nodes.Count==0)return;
        _treeViews[(document,_simpleTree)]=(FlattenTree(treeView1).Where(n=>n.IsExpanded).Select(n=>n.Name).ToArray(),treeView1.TopNode?.Name,treeView1.SelectedNode?.Name);
    }
    private void RestoreTreeView()
    {
        if(ActiveDocument==null)return;
        var wanted=ActiveDocument.SelectedGuid;
        if(_treeViews.TryGetValue((ActiveDocument,_simpleTree),out var state))
        {
            _restoringTree=true;
            foreach(var n in FlattenTree(treeView1))if(state.Expanded.Contains(n.Name))n.Expand();
            var previous=string.IsNullOrEmpty(state.Selected)?null:treeView1.Nodes.Find(state.Selected,true).FirstOrDefault();
            if(previous!=null && FindTreeOwner(previous)?.GetObject().Guid==wanted) RestoreTreeSelection(state.Selected);
            if(!string.IsNullOrEmpty(state.Top))
            {var top=treeView1.Nodes.Find(state.Top,true).FirstOrDefault();if(top!=null)treeView1.TopNode=top;}
            _restoringTree=false;
        }
        var obj=_currentPackage.Objects.FirstOrDefault(o=>o.Guid==wanted);
        if(obj!=null && FindTreeOwner(treeView1.SelectedNode)?.GetObject().Guid!=wanted)
            RestoreTreeSelection(PackageViewExtensions.GetObjectTreeKey(obj));
    }
    private static RenderTreeNode FindTreeOwner(TreeNode node)
    {for(var n=node;n!=null;n=n.Parent)if(n.Tag is RenderTreeNode owner)return owner;return null;}
    private void ApplyEditorTheme()
    {
        EditorTheme.Apply(this);EditorTheme.Apply(objectContextMenu);EditorTheme.Apply(scriptContextMenu);EditorTheme.Apply(viewerContextMenu);
        ApplyStartPageTheme();
        if(_workspaceMenu!=null)EditorTheme.Apply(_workspaceMenu);
        _tabBar?.Invalidate();
        SetLeftMode(_leftMode);
    }
    private void EditAdvanced(Action mutation)
    {
        var document=_boundDocument??ActiveDocument;if(document?.History==null)return;
        viewOutput.ResetPreview();
        try
        {
            mutation();
            document.History.Commit(EditorStrings.T("编辑高级属性","Edit advanced properties"));
            document.SyncHistoryState();
            _workspace.MarkDirty(document);
            RefreshAfterInPlaceEdit(document);
        }
        catch
        {
            document.History.CancelPending();
            throw;
        }
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        var focused=FindFocused(this);
        var typing=focused is TextBoxBase or NumericUpDown or ComboBox || focused?.Parent is NumericUpDown;
        var batchField = viewOutput.SelectedObjects.Count > 1 &&
            (focused as InspectorNumericUpDown ?? focused?.Parent as InspectorNumericUpDown) is { HasPendingEdit: false };
        if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
        {
            var pages = _workspace.DocumentCount + 1;
            var current = _workspace.IndexOfDocument(ActiveDocument) + 1;
            var next = (current + ((keyData & Keys.Shift) != 0 ? pages - 1 : 1)) % pages;
            if (next == 0) _workspace.ShowWorkspace();
            else _workspace.Activate(_workspace.Documents[next - 1]);
            return true;
        }
        if((!typing || batchField) && keyData==(Keys.Control|Keys.Z)){HistoryStep(false);return true;}
        if((!typing || batchField) && (keyData==(Keys.Control|Keys.Y) || keyData==(Keys.Control|Keys.Shift|Keys.Z))){HistoryStep(true);return true;}
        if (focused is ListBox { Name: "inspectorAnimationScript" } &&
            keyData is Keys.Up or Keys.Down or Keys.Back or Keys.Delete or
                (Keys.Control | Keys.X) or (Keys.Control | Keys.C) or (Keys.Control | Keys.V))
            return false;
        if(!typing && keyData==Keys.Escape){viewOutput.CancelEditorInput();return true;}
        if (_currentPackage != null && treeView1.ContainsFocus &&
            (keyData == (Keys.Shift | Keys.Up) || keyData == (Keys.Shift | Keys.Down)))
        {
            ExtendTreeSelection(keyData & Keys.KeyCode);
            return true;
        }
        if (keyData is Keys.Up or Keys.Down && _currentPackage != null &&
            (!typing || (focused == TxtSearch && TxtSearch.TextLength == 0)) &&
            TryNavigateHoveredObjectTree(keyData, Cursor.Position))
            return true;
        if(!typing && _currentPackage!=null)
        {
            if(keyData==(Keys.Control|Keys.V) && _packageViewExtensions.ObjectSelected!=null && viewOutput.SelectedObjects.Count < 2)
            {
                pasteToolStripMenuItem_Click(this,EventArgs.Empty);return true;
            }
            if(SelectedObjectNode()!=null)
            {
                if(keyData==(Keys.Control|Keys.C)){copyToolStripMenuItem_Click(this,EventArgs.Empty);return true;}
                if(keyData==(Keys.Control|Keys.X)){cutToolStripMenuItem_Click(this,EventArgs.Empty);return true;}
                if(keyData==Keys.Back){deleteToolStripMenuItem_Click(this,EventArgs.Empty);return true;}
            }
            if (keyData is Keys.V or Keys.B or Keys.W or Keys.R or Keys.E or Keys.H)
            {
                SetCanvasTool(keyData switch
                {
                    Keys.V => CanvasTool.Select,
                    Keys.B => CanvasTool.BoxSelect,
                    Keys.W => CanvasTool.Move,
                    Keys.R => CanvasTool.Scale,
                    Keys.E => CanvasTool.Rotate,
                    _ => CanvasTool.Pan
                });
                return true;
            }
            var code=keyData&Keys.KeyCode;
            if(viewOutput.ContainsFocus && code is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
            {
                var step=(keyData&Keys.Shift)!=0?10:1;
                NudgeObjectSelection(new Vector3(code==Keys.Left?-step:code==Keys.Right?step:0,
                    code==Keys.Up?-step:code==Keys.Down?step:0,0));
                return true;
            }
        }
        // Menu shortcuts for copy/cut/delete must not steal native text editing.
        if(typing && keyData is (Keys.Control|Keys.C) or (Keys.Control|Keys.V) or (Keys.Control|Keys.X) or Keys.Delete or Keys.Back)
            return false;
        return base.ProcessCmdKey(ref msg,keyData);
    }

    private bool TryNavigateHoveredObjectTree(Keys keyData, Point screenPosition)
    {
        if (!treeView1.Visible || !treeView1.Enabled ||
            treeView1.ContainsFocus || Control.MouseButtons != MouseButtons.None ||
            !treeView1.ClientRectangle.Contains(treeView1.PointToClient(screenPosition)))
            return false;

        var selected = treeView1.SelectedNode;
        var next = selected == null ? treeView1.TopNode :
            keyData == Keys.Up ? selected.PrevVisibleNode : selected.NextVisibleNode;
        if (next != null) treeView1.SelectedNode = next;
        return true;
    }

    private static Control FindFocused(Control root)
    {foreach(Control c in root.Controls){if(c.Focused)return c;if(c.ContainsFocus)return FindFocused(c);}return null;}
    private void MarkCutObject(IObject<ObjectData> obj)
    {
        ClearCutMarker();
        if (obj == null) return;
        _cutTreeKey = PackageViewExtensions.GetObjectTreeKey(obj);
        var node = treeView1.Nodes.Find(_cutTreeKey, true).FirstOrDefault();
        if (node == null) return;
        node.Text = "✂ " + node.Text;
        node.ForeColor = Color.Gray;
        treeView1.Invalidate();
    }

    private void ClearCutMarker()
    {
        if (_cutTreeKey == null) return;
        var node = treeView1.Nodes.Find(_cutTreeKey, true).FirstOrDefault();
        if (node != null && node.Text.StartsWith("✂ ", StringComparison.Ordinal))
        {
            node.Text = node.Text[2..];
            node.ForeColor = treeView1.ForeColor;
            treeView1.Invalidate();
        }
        _cutTreeKey = null;
    }

    private RenderTreeNode SelectedObjectNode()
    {
        if (viewOutput.SelectedObjects.Count > 1) return null;
        var treeNode=treeView1.SelectedNode?.Tag as RenderTreeNode;
        return viewOutput.ContainsFocus
            ? (viewOutput.SelectedNode ?? treeNode)
            : (treeNode ?? viewOutput.SelectedNode);
    }

    private void MoveSelectedObjectToGroup()
    {
        if (_currentPackage == null || _currentRenderTree == null) return;
        var node = SelectedObjectNode();
        if (node == null) return;
        if (node.PoseError != null)
        {
            MessageBox.Show(this, EditorStrings.T("对象当前布局无法求值，无法换算父级变换：\n","The current layout of this object cannot be evaluated, so the parent transform cannot be converted:\n") + node.PoseError,
                EditorStrings.T("移动到组","Move to group"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var obj = node.GetObject();
        using var dialog = new MoveToGroupDialog(_currentPackage, obj);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        MoveObjectToGroup(obj, dialog.SelectedParent, EditorStrings.T("移动到组","Move to group"));
    }

    private void MoveObjectToGroup(IObject<ObjectData> obj, IObject<ObjectData> target, string label)
    {
        if (_currentPackage == null || _currentRenderTree == null || obj == null) return;
        if (ReferenceEquals(obj.Parent, target)) return;
        if (target != null && target is not Group)
        {
            _statusLeft.Text = EditorStrings.T("只能移动到 Group 或根级。","Objects can only move into a Group or the root.");
            return;
        }

        var node = FindRenderNode(_currentRenderTree, obj.Guid);
        if (node?.PoseError != null)
        {
            MessageBox.Show(this, EditorStrings.T("对象当前布局无法求值，无法换算父级变换：\n","The current layout of this object cannot be evaluated, so the parent transform cannot be converted:\n") + node.PoseError,
                label, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var document = _boundDocument ?? ActiveDocument;
        if (document != null) document.SelectedGuid = obj.Guid;

        PerformEdit(label, () =>
        {
            RenderGeometry.Prepare(_currentRenderTree);
            var oldParentNode = obj.Parent == null ? null : FindRenderNode(_currentRenderTree, obj.Parent.Guid);
            var newParentNode = target == null ? null : FindRenderNode(_currentRenderTree, target.Guid);
            if (obj.Parent != null && oldParentNode == null)
                throw new InvalidOperationException(EditorStrings.T("找不到旧父级的渲染节点，无法计算父变换。","The previous parent has no render node, so the parent transform cannot be calculated."));
            if (target != null && newParentNode == null)
                throw new InvalidOperationException(EditorStrings.T("找不到目标组的渲染节点，无法计算父变换。","The target group has no render node, so the parent transform cannot be calculated."));
            var oldParentWorld = oldParentNode?.Transform ?? Matrix4x4.Identity;
            var newParentWorld = newParentNode?.Transform ?? Matrix4x4.Identity;
            ObjectHierarchyEditing.MoveToGroup(_currentPackage, obj, target, oldParentWorld, newParentWorld);
        });
    }

    private void TreeItemDrag(object sender, ItemDragEventArgs e)
    {
        if (viewOutput.SelectedObjects.Count < 2 && e.Item is TreeNode node && node.Tag is RenderTreeNode)
            treeView1.DoDragDrop(node, DragDropEffects.Move);
    }

    private bool TryGetDropTarget(DragEventArgs e, out RenderTreeNode target, out bool root)
    {
        target = null;
        root = false;
        var point = treeView1.PointToClient(new Point(e.X, e.Y));
        var node = treeView1.GetNodeAt(point);
        if (node == null) { root = true; return true; }
        if (node.Tag is not RenderTreeNode renderNode) return false;

        var obj = renderNode.GetObject();
        if (obj is Group)
        {
            target = renderNode;
            return true;
        }

        if (obj.Parent == null || _currentRenderTree == null) { root = true; return true; }
        target = FindRenderNode(_currentRenderTree, obj.Parent.Guid);
        root = target == null;
        return true;
    }

    private bool CanDropNode(RenderTreeNode source, RenderTreeNode target, bool root)
    {
        var obj = source?.GetObject();
        if (obj == null) return false;
        if (root) return obj.Parent != null;
        if (target == null || target.GetObject() is not Group) return false;
        if (ReferenceEquals(obj, target.GetObject())) return false;
        if (obj.Parent != null && ReferenceEquals(obj.Parent, target.GetObject())) return false;
        for (var parent = target.GetObject().Parent; parent != null; parent = parent.Parent)
            if (ReferenceEquals(parent, obj)) return false;
        return true;
    }

    private RenderTreeNode DragSourceNode(DragEventArgs e) =>
        e.Data?.GetData(typeof(TreeNode)) is TreeNode node ? node.Tag as RenderTreeNode : null;

    private void TreeDragEnter(object sender, DragEventArgs e)
    {
        e.Effect = e.Data?.GetDataPresent(typeof(TreeNode)) == true ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void TreeDragOver(object sender, DragEventArgs e)
    {
        var source = DragSourceNode(e);
        if (source == null || !TryGetDropTarget(e, out var target, out var root) || !CanDropNode(source, target, root))
        {
            e.Effect = DragDropEffects.None;
            return;
        }
        e.Effect = DragDropEffects.Move;
        var hover = treeView1.GetNodeAt(treeView1.PointToClient(new Point(e.X, e.Y)));
        hover?.Expand();
    }

    private void TreeDragDrop(object sender, DragEventArgs e)
    {
        var source = DragSourceNode(e);
        if (source == null || !TryGetDropTarget(e, out var target, out var root) || !CanDropNode(source, target, root))
            return;
        var targetObject = root ? null : target.GetObject();
        MoveObjectToGroup(source.GetObject(), targetObject, EditorStrings.T("拖放移动到组","Move to group by drag"));
    }

    private static RenderTreeNode FindRenderNode(IEnumerable<RenderTreeNode> nodes, uint guid)
    {
        foreach (var node in nodes)
        {
            if (node.GetObject().Guid == guid) return node;
            if (node is RenderTreeGroup group)
            {
                var found = FindRenderNode(group, guid);
                if (found != null) return found;
            }
        }
        return null;
    }

    private void ShowAbout()
    {
        using var dialog = new AboutDialog(Icon);
        dialog.ShowDialog(this);
    }
}
