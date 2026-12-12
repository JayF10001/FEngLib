using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using FEngLib.Assets;
using FEngLib.Editing;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;
using FEngLib.Structures;
using FEngRender.Data;
using FEngViewer.Wrappers;

namespace FEngViewer;

/// <summary>Common controls edit the same model and history as the advanced property grid.</summary>
internal sealed class ObjectInspector:UserControl
{
    private const int WsExComposited = 0x02000000;

    // Buffer the native input controls as well as the inspector's own background.
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExComposited;
            return parameters;
        }
    }

    private readonly Label caption=new(){Dock=DockStyle.Top,AutoSize=false,Height=66,Padding=new Padding(10,8,6,4)};
    private readonly TabControl tabs=new(){Dock=DockStyle.Fill};
    private readonly CommonInspectorPage common=new(EditorStrings.T("常用","Common"));
    private readonly TabPage advanced=new(EditorStrings.T("高级","Advanced"));
    private int batchCount;
    private bool restoreAdvancedPage;
    private SelectionTransformValues batchValues;
    private CheckState batchGameVisibility, batchPreviewVisibility;
    private InspectorRows table;
    private sealed record CommonView(InspectorRows Rows, List<Action> Bindings);
    private sealed class CommonInspectorPage : TabPage
    {
        public CommonInspectorPage(string text) : base(text) { }

        protected override Point ScrollToControl(Control activeControl)
        {
            // Let the user click the visible rows without moving another row beneath the pointer.
            if (MouseButtons != MouseButtons.None && activeControl is ListBox { Name: "inspectorAnimationScript" })
                return DisplayRectangle.Location;
            return base.ScrollToControl(activeControl);
        }
    }
    private sealed record ScriptOption(Script Script)
    {
        public string Name => Script.Name ?? $"0x{Script.Id:X8}";
        public string Duration => $"{Script.Length} ms";
        public override string ToString() => $"{Name} · {Duration}";
    }
    private readonly Dictionary<(Type Object, Type Data, bool PoseError, bool Batch), CommonView> commonViews = new();
    private List<Action> bindings;
    private bool showsTextureActions;
    private readonly PropertyGrid grid;
    private bool building;
    private IObject<ObjectData> current;
    private RenderTreeNode node;
    private Package package;
    private string textureDirectory;
    public TextureResolver TextureResolver { get; set; }

    /// <summary>Container project edit tabs only; the read-only texture browser is not shown elsewhere.</summary>
    public bool CanViewTextureSource { get; set; }
    public bool WheelAdjustsValues { get; set; }
    private readonly Font sectionFont;
    private bool wide;
    private bool structure;
    private bool commonNeedsRefresh = true;
    private object target;
    public event Action<string,Action> EditRequested;
    public event Action<ObjectFlags, bool> BatchVisibilityRequested;
    public event Action<SelectionTransformField, int, float> BatchTransformRequested;
    public event Action<IObject<ObjectData>,uint> PlayRequested;
    public event Action PauseRequested;
    public event Action ResetRequested;
    public event Action<IObject<ObjectData>, Script> AnimationEditorRequested;
    public event Action<IObject<ObjectData>, Script> AnimationDeleteRequested;
    public event Func<IObject<ObjectData>, Script, Script> AnimationCopyRequested;
    public event Action<IObject<ObjectData>, Script> AnimationRenameRequested;
    public event Action<IObject<ObjectData>,ResourceRequest> TextureSourceRequested;
    public event Action<IObject<ObjectData>,ResourceRequest> TextureReplaceRequested;
    public ObjectInspector(PropertyGrid advancedGrid)
    {
        Dock=DockStyle.Fill; grid=advancedGrid;
        sectionFont=new Font(Font,FontStyle.Bold);
        common.AutoScroll=true; advanced.AutoScroll=true;
        advanced.Controls.Add(grid);grid.Dock=DockStyle.Fill;
        tabs.TabPages.Add(common);tabs.TabPages.Add(advanced);
        Controls.Add(tabs);
        Controls.Add(caption);
        common.Resize+=(_,_)=>
        {if(!building && !ContainsFocus && wide!=(common.ClientSize.Width>=460))Rebuild();};
        tabs.SelectedIndexChanged+=(_,_)=>RefreshSelectedPage();
    }

    private void RefreshSelectedPage()
    {
        if (tabs.SelectedTab == advanced)
        {
            if (!ReferenceEquals(grid.SelectedObject, target)) grid.SelectedObject = target;
        }
        else if (commonNeedsRefresh) Rebuild();
    }

    public void ShowTarget(object target,RenderTreeNode selected,Package document,string textures,bool structure=false)
    {
        commonNeedsRefresh=true;
        this.target=target;this.structure=structure;
        node=selected;current=selected?.GetObject();package=document;textureDirectory=textures;
        if (batchCount > 1)
        {
            batchCount = 0;
            tabs.TabPages.Add(advanced);
            if (restoreAdvancedPage) tabs.SelectedTab = advanced;
        }
        caption.Text=current==null?target==null?EditorStrings.T("未选中对象\n从对象树或画布选择对象","No object selected\nSelect an object in the tree or on the canvas"):EditorStrings.T("结构属性\n可检查原始字段","Structure properties\nRaw fields can be inspected"):
            $"{current.Name??EditorStrings.T("未命名对象","Unnamed object")}\n{TypeName(current.Type)}   0x{current.NameHash:X8}   GUID {current.Guid:X8}";
        if(target!=null && (selected==null || structure)) tabs.SelectedTab=advanced;
        RefreshSelectedPage();
    }

    internal void ShowBatchSelection(int count, SelectionTransformValues values,
        CheckState gameVisibility, CheckState previewVisibility)
    {
        var wasBatch = batchCount > 1;
        batchCount = count;
        node = null;
        current = null;
        target = null;
        caption.Text = string.Format(EditorStrings.T("已选中 {0} 个对象", "{0} objects selected"), batchCount);
        batchValues = values;
        batchGameVisibility = gameVisibility;
        batchPreviewVisibility = previewVisibility;
        commonNeedsRefresh = true;
        if (!wasBatch)
        {
            restoreAdvancedPage = tabs.SelectedTab == advanced;
            tabs.TabPages.Remove(advanced);
            tabs.SelectedTab = common;
            common.AutoScrollPosition = Point.Empty;
        }
        RefreshSelectedPage();
    }

    /// <summary>Refreshes captions and visible labels after the UI language changes; no file access.</summary>
    public void RefreshLanguage()
    {
        commonNeedsRefresh = true;
        DiscardCommonViews();
        common.Text=EditorStrings.T("常用","Common");
        advanced.Text=EditorStrings.T("高级","Advanced");
        if (batchCount > 1) ShowBatchSelection(batchCount, batchValues, batchGameVisibility, batchPreviewVisibility);
        else ShowTarget(target,node,package,textureDirectory,structure);
    }
    public void RefreshGeometry()
    {
        if(ContainsFocus) return;
        if(node==null)return;
        if (tabs.SelectedTab == advanced)
        {
            grid.Refresh();
            return;
        }
        if (commonNeedsRefresh || table == null) return;
        var pose=node.EvaluatedData;
        void Update(string name,float value)
        {
            if(!float.IsFinite(value))return;
            if(table.Controls.Find("edit_"+name,true).FirstOrDefault() is NumericUpDown n)
            {var v=Math.Clamp((decimal)value,n.Minimum,n.Maximum);n.Tag=v;n.Value=v;}
        }
        for(var i=0;i<3;i++) {Update("位置 "+"XYZ"[i],Component(pose.Position,i));Update("大小 "+"XYZ"[i],Component(pose.Size,i));}
        Update("旋转 Z（度）",Angle(pose.Rotation));
    }

    public void RefreshAll()
    {
        commonNeedsRefresh = true;
        if (!building) RefreshSelectedPage();
    }
    private void Rebuild()
    {
        if (building || tabs.SelectedTab != common) return;
        building = true;
        try
        {
            var nextWide = common.ClientSize.Width >= 460;
            if (nextWide != wide || showsTextureActions != CanViewTextureSource)
            {
                DiscardCommonViews();
                wide = nextWide;
                showsTextureActions = CanViewTextureSource;
            }

            var previous = table;
            var key = (current?.GetType(), current?.Data.GetType(), node?.PoseError != null, batchCount > 1);
            if (!commonViews.TryGetValue(key, out var view))
            {
                table = new InspectorRows();
                table.SuspendLayout();
                bindings = new List<Action>();
                try
                {
                    BuildCommonRows();
                    EditorTheme.Apply(table);
                    ApplyTaggedLabelColors(table);
                    table.ResumeLayout(false);
                    view = new CommonView(table, bindings);
                    commonViews.Add(key, view);
                }
                catch
                {
                    table.Dispose();
                    table = previous;
                    throw;
                }
                finally { bindings = null; }
            }
            table = view.Rows;
            table.SuspendLayout();
            try
            {
                foreach (var bind in view.Bindings) bind();
            }
            finally { table.ResumeLayout(false); }

            common.SuspendLayout();
            try
            {
                if (!ReferenceEquals(previous, table))
                {
                    // Keep native controls mounted so switching back to this type can rebind them.
                    if (table.Parent == null)
                    {
                        table.Width = common.ClientSize.Width;
                        table.Relayout();
                        common.Controls.Add(table);
                    }
                    table.Show();
                    table.BringToFront();
                    if (previous != null) previous.Hide();
                }
                table.Relayout();
            }
            finally { common.ResumeLayout(); }
            commonNeedsRefresh = false;
        }
        finally { building = false; }
    }

    private void DiscardCommonViews()
    {
        common.SuspendLayout();
        try
        {
            foreach (Control control in common.Controls.Cast<Control>().ToArray()) control.Dispose();
            commonViews.Clear();
            table = null;
        }
        finally { common.ResumeLayout(); }
    }

    private Text CurrentText => (Text)current;
    private ImageData CurrentImage => (ImageData)current.Data;
    private ColoredImage CurrentColoredImage => (ColoredImage)current;
    private MultiImage CurrentMultiImage => (MultiImage)current;

    private void BuildCommonRows()
    {
        if (batchCount > 1) BuildTransformRows(batch: true);
        else if(current==null) Row("",new Label{Text=EditorStrings.T("选择对象后可编辑常用属性。","Select an object to edit common properties."),AutoSize=true});
        else
        {
            BuildTransformRows(batch: false);
            BuildAnimationRows();
            Header(EditorStrings.T("基础颜色与透明度","Base color and opacity"));
            foreach(var channel in new[]{"R","G","B","A"})
            {
                var ch=channel;
                Number(ch,()=>ch switch{"R"=>current.Data.Color.Red,"G"=>current.Data.Color.Green,
                    "B"=>current.Data.Color.Blue,_=>current.Data.Color.Alpha},v=>
                {
                    var c=current.Data.Color;
                    if(ch=="R") c.Red=(int)v; else if(ch=="G") c.Green=(int)v;else if(ch=="B") c.Blue=(int)v;else c.Alpha=(int)v;
                    ObjectPropertyEditing.SetColor(current,c);
                },0,255,0);
            }
            var picker=new Button{Text=EditorStrings.T("拾取颜色…","Pick color…"),AutoSize=true};
            picker.Click+=(_,_)=>
            {
                var c=current.Data.Color;
                using var dlg=new ColorDialog{Color=Color.FromArgb(Clamp(c.Red),Clamp(c.Green),Clamp(c.Blue))};
                if(dlg.ShowDialog(FindForm())==DialogResult.OK) Apply(EditorStrings.T("修改颜色","Change color"),()=>ObjectPropertyEditing.SetColor(current,
                    new Color4(dlg.Color.B,dlg.Color.G,dlg.Color.R,c.Alpha)));
            };Row("",picker);
            if(current is Text)
            {
                Header(EditorStrings.T("文本","Text"));
                TextField("内容",()=>CurrentText.Value,v=>CurrentText.Value=v,true,EditorStrings.T("内容","Content"));
                TextField("本地化标签",()=>CurrentText.Label,v=>
                {CurrentText.Label=v;CurrentText.Hash=FEngLib.Utils.Hashing.BinHash(v);},text:EditorStrings.T("本地化标签","Localized label"));
                Number("标签哈希",()=>CurrentText.Hash,v=>CurrentText.Hash=(uint)v,0,uint.MaxValue,0,EditorStrings.T("标签哈希","Label hash"));
                Number("最大宽度",()=>CurrentText.MaxWidth,v=>CurrentText.MaxWidth=(uint)v,0,uint.MaxValue,0,EditorStrings.T("最大宽度","Maximum width"));
                Number("行距",()=>CurrentText.Leading,v=>CurrentText.Leading=(int)v,int.MinValue,int.MaxValue,0,EditorStrings.T("行距","Leading"));
                Number("缓冲长度",()=>CurrentText.BufferLength,v=>CurrentText.BufferLength=(uint)v,0,uint.MaxValue,0,EditorStrings.T("缓冲长度","Buffer length"));
                // The format is a bit field; preserve unrelated bits when changing alignment.
                Options(EditorStrings.T("水平对齐","Horizontal alignment"),new[]{EditorStrings.T("左对齐","Left"),EditorStrings.T("居中","Center"),EditorStrings.T("右对齐","Right")},()=>(int)((uint)CurrentText.Formatting&3),v=>
                    CurrentText.Formatting=(TextFormat)(((uint)CurrentText.Formatting&~3u)|(uint)v));
                Options(EditorStrings.T("垂直对齐","Vertical alignment"),new[]{EditorStrings.T("顶部","Top"),EditorStrings.T("居中","Center"),EditorStrings.T("底部","Bottom")},()=>(int)(((uint)CurrentText.Formatting>>2)&3),v=>
                    CurrentText.Formatting=(TextFormat)(((uint)CurrentText.Formatting&~12u)|((uint)v<<2)));
                ResourcePicker(ResourceType.Font);
            }
            else if(current.Type is ObjectType.Image or ObjectType.ColoredImage or ObjectType.MultiImage)
            {
                Header(EditorStrings.T("图像资源与 UV","Image resource and UV")); ResourcePicker(ResourceType.Image);
                if(current.Data is ImageData)
                {
                    Uv("左上 UV",()=>CurrentImage.UpperLeft,v=>CurrentImage.UpperLeft=v,EditorStrings.T("左上 UV","Upper Left UV"));
                    Uv("右下 UV",()=>CurrentImage.LowerRight,v=>CurrentImage.LowerRight=v,EditorStrings.T("右下 UV","Lower Right UV"));
                }
                if(current is ColoredImage)
                {
                    CornerColor(EditorStrings.T("左上颜色","Top left color"),()=>CurrentColoredImage.Data.TopLeft,v=>CurrentColoredImage.Data.TopLeft=v);
                    CornerColor(EditorStrings.T("右上颜色","Top right color"),()=>CurrentColoredImage.Data.TopRight,v=>CurrentColoredImage.Data.TopRight=v);
                    CornerColor(EditorStrings.T("左下颜色","Bottom left color"),()=>CurrentColoredImage.Data.BottomLeft,v=>CurrentColoredImage.Data.BottomLeft=v);
                    CornerColor(EditorStrings.T("右下颜色","Bottom right color"),()=>CurrentColoredImage.Data.BottomRight,v=>CurrentColoredImage.Data.BottomRight=v);
                }
                if(current is MultiImage)
                {
                    Header(EditorStrings.T("多图层（资源 ID）","Multiple layers (resource IDs)"));
                    Number("贴图 1",()=>CurrentMultiImage.Texture1,v=>CurrentMultiImage.Texture1=(uint)v,0,uint.MaxValue,0,EditorStrings.T("贴图 1","Texture 1"));
                    Number("贴图 2",()=>CurrentMultiImage.Texture2,v=>CurrentMultiImage.Texture2=(uint)v,0,uint.MaxValue,0,EditorStrings.T("贴图 2","Texture 2"));
                    Number("贴图 3",()=>CurrentMultiImage.Texture3,v=>CurrentMultiImage.Texture3=(uint)v,0,uint.MaxValue,0,EditorStrings.T("贴图 3","Texture 3"));
                    Uv("图层 1 左上",()=>CurrentMultiImage.Data.TopLeft1,v=>CurrentMultiImage.Data.TopLeft1=v,EditorStrings.T("图层 1 左上","Layer 1 upper left"));
                    Uv("图层 1 右下",()=>CurrentMultiImage.Data.BottomRight1,v=>CurrentMultiImage.Data.BottomRight1=v,EditorStrings.T("图层 1 右下","Layer 1 lower right"));
                    Uv("图层 2 左上",()=>CurrentMultiImage.Data.TopLeft2,v=>CurrentMultiImage.Data.TopLeft2=v,EditorStrings.T("图层 2 左上","Layer 2 upper left"));
                    Uv("图层 2 右下",()=>CurrentMultiImage.Data.BottomRight2,v=>CurrentMultiImage.Data.BottomRight2=v,EditorStrings.T("图层 2 右下","Layer 2 lower right"));
                    Uv("图层 3 左上",()=>CurrentMultiImage.Data.TopLeft3,v=>CurrentMultiImage.Data.TopLeft3=v,EditorStrings.T("图层 3 左上","Layer 3 upper left"));
                    Uv("图层 3 右下",()=>CurrentMultiImage.Data.BottomRight3,v=>CurrentMultiImage.Data.BottomRight3=v,EditorStrings.T("图层 3 右下","Layer 3 lower right"));
                }
            }
        }
    }

    private void BuildAnimationRows()
    {
        const int visibleScriptRows = 6;
        Header(EditorStrings.T("动画脚本", "Animation scripts"));
        var list = new ListBox
        {
            Name = "inspectorAnimationScript",
            AccessibleName = EditorStrings.T("动画脚本列表", "Animation script list"),
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill
        };
        var columnHeader = new Panel { Dock = DockStyle.Top, Name = "animationScriptColumns" };
        var resourceTable = new Panel { BorderStyle = BorderStyle.FixedSingle };
        resourceTable.Controls.Add(list);
        resourceTable.Controls.Add(columnHeader);
        var previewHeader = new Label
        {
            Name = "animationPreviewHeading",
            AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft
        };
        var previewDuration = new Label
        {
            Name = "animationPreviewDuration",
            AutoSize = true, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleRight
        };
        var previewCaption = new Panel();
        previewCaption.Controls.Add(previewHeader);
        previewCaption.Controls.Add(previewDuration);
        previewCaption.Paint += (_, e) =>
        {
            using var pen = new Pen(EditorTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, previewCaption.ClientSize.Width, 0);
        };
        var scriptNameColumn = EditorStrings.T("脚本名称", "Script name");
        var durationColumn = EditorStrings.T("时长", "Duration");
        var durationWidth = 0;
        int Scale(int logical) => (logical * list.DeviceDpi + 48) / 96;
        void MeasureScriptList()
        {
            list.ItemHeight = Scale(26);
            columnHeader.Height = Scale(24);
            resourceTable.Height = columnHeader.Height + list.ItemHeight * Math.Clamp(list.Items.Count, 1, visibleScriptRows) + 2;
            previewCaption.Height = Scale(24);
            previewCaption.Padding = new Padding(Scale(6), Scale(3), Scale(6), 0);
            const TextFormatFlags measure = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            var longest = $"{list.Items.OfType<ScriptOption>().Select(option => option.Script.Length).DefaultIfEmpty().Max()} ms";
            durationWidth = Math.Max(TextRenderer.MeasureText(longest, list.Font, Size.Empty, measure).Width,
                TextRenderer.MeasureText(durationColumn, list.Font, Size.Empty, measure).Width);
            columnHeader.Invalidate();
        }
        columnHeader.Paint += (_, e) =>
        {
            e.Graphics.Clear(EditorTheme.Dark ? Color.FromArgb(48, 54, 62) : Color.FromArgb(236, 240, 245));
            var bounds = new Rectangle(0, 0, list.ClientSize.Width, columnHeader.ClientSize.Height);
            DrawScriptColumns(e.Graphics, list.Font, bounds, scriptNameColumn, durationColumn,
                EditorTheme.Text, EditorTheme.Text, durationWidth, Scale(7));
        };
        list.ClientSizeChanged += (_, _) => columnHeader.Invalidate();
        list.DpiChangedAfterParent += (_, _) =>
        {
            MeasureScriptList();
            (resourceTable.Parent as InspectorRows)?.Relayout();
        };
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            var item = list.Items[e.Index];
            var selected = (e.State & DrawItemState.Selected) != 0;
            var color = selected
                ? EditorTheme.Dark ? Color.FromArgb(52, 72, 94) : Color.FromArgb(220, 236, 251)
                : EditorTheme.Input;
            using var brush = new SolidBrush(color);
            e.Graphics.FillRectangle(brush, e.Bounds);
            var script = item as ScriptOption;
            DrawScriptColumns(e.Graphics, e.Font, e.Bounds, script?.Name ?? item.ToString(), script?.Duration ?? "",
                script == null ? EditorTheme.Muted : EditorTheme.Text, EditorTheme.Muted, durationWidth, Scale(7));
            e.DrawFocusRectangle();
        };
        var play = new Button { Name = "animationPlay", Text = EditorStrings.T("播放", "Play"), AutoSize = true };
        var pause = new Button { Text = EditorStrings.T("暂停", "Pause"), AutoSize = true };
        var reset = new Button { Text = EditorStrings.T("重置预览", "Reset preview"), AutoSize = true };
        var edit = new Button { Name = "animationEdit", Text = EditorStrings.T("编辑脚本…", "Edit script…"),
            AccessibleName = EditorStrings.T("编辑动画脚本", "Edit animation script"), AutoSize = true };
        var create = new Button { Name = "animationNew", Text = EditorStrings.T("新建…", "New…"),
            AccessibleName = EditorStrings.T("新建动画脚本", "New animation script"), AutoSize = true };
        var copy = new Button { Name = "animationCopy", Text = EditorStrings.T("复制脚本", "Duplicate script"),
            AccessibleName = EditorStrings.T("复制动画脚本", "Duplicate animation script"), AutoSize = true };
        var rename = new Button { Name = "animationRename", Text = EditorStrings.T("重命名…", "Rename…"),
            AccessibleName = EditorStrings.T("重命名动画脚本", "Rename animation script"), AutoSize = true };
        var delete = new Button { Name = "animationDelete", Text = EditorStrings.T("删除", "Delete"),
            AccessibleName = EditorStrings.T("删除动画脚本", "Delete animation script"), AutoSize = true };

        Script SelectedScript() => (list.SelectedItem as ScriptOption)?.Script;
        void RefreshScriptActions()
        {
            var item = list.SelectedItem as ScriptOption;
            var script = item?.Script;
            play.Enabled = edit.Enabled = copy.Enabled = delete.Enabled = script != null;
            rename.Enabled = script != null && script.Id != TwoPointAnimation.InitId;
            var caption = EditorStrings.T("动画预览", "Animation preview");
            previewHeader.Text = item == null ? caption : $"{caption} · {item.Name}";
            previewDuration.Text = item?.Duration ?? "";
        }
        list.SelectedIndexChanged += (_, _) => RefreshScriptActions();
        IObject<ObjectData> lastObject = null;
        bindings.Add(() =>
        {
            var sameObject = ReferenceEquals(current, lastObject);
            var previousScript = sameObject ? SelectedScript() : null;
            var previousIndex = sameObject ? list.SelectedIndex : 0;
            var previousTop = sameObject ? list.TopIndex : 0;
            lastObject = current;
            var choices = current.GetScripts().Select(script => new ScriptOption(script)).ToArray();
            list.BeginUpdate();
            try
            {
                list.BackColor = EditorTheme.Input;
                list.Items.Clear();
                list.Items.AddRange(choices);
                if (choices.Length == 0)
                    list.Items.Add(EditorStrings.T("无脚本", "No scripts"));
                MeasureScriptList();
                if (choices.Length > 0)
                {
                    var index = Array.FindIndex(choices, option => ReferenceEquals(option.Script, previousScript));
                    list.SelectedIndex = index >= 0 ? index : Math.Clamp(previousIndex, 0, choices.Length - 1);
                    if (index >= 0) list.TopIndex = Math.Min(previousTop, choices.Length - 1);
                }
                list.Enabled = choices.Length > 0;
                RefreshScriptActions();
            }
            finally { list.EndUpdate(); }
        });

        play.Click += (_, _) =>
        {
            if (SelectedScript() is { } script) PlayRequested?.Invoke(current, script.Id);
        };
        edit.Click += (_, _) =>
        {
            if (SelectedScript() is { } script) AnimationEditorRequested?.Invoke(current, script);
        };
        create.Click += (_, _) => AnimationEditorRequested?.Invoke(current, null);
        copy.Click += (_, _) =>
        {
            if (SelectedScript() is { } script && AnimationCopyRequested?.Invoke(current, script) is { } duplicate)
            {
                var choice = list.Items.OfType<ScriptOption>().FirstOrDefault(item => ReferenceEquals(item.Script, duplicate));
                if (choice != null) list.SelectedItem = choice;
            }
        };
        rename.Click += (_, _) =>
        {
            if (SelectedScript() is { } script) AnimationRenameRequested?.Invoke(current, script);
        };
        delete.Click += (_, _) =>
        {
            if (SelectedScript() is { } script) AnimationDeleteRequested?.Invoke(current, script);
        };
        pause.Click += (_, _) => PauseRequested?.Invoke();
        reset.Click += (_, _) => ResetRequested?.Invoke();

        bool SelectScriptAt(Point position)
        {
            var index = list.IndexFromPoint(position);
            if (index < 0 || index >= list.Items.Count || !list.GetItemRectangle(index).Contains(position) ||
                list.Items[index] is not ScriptOption) return false;
            list.SelectedIndex = index;
            return true;
        }

        list.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && SelectScriptAt(e.Location)) edit.PerformClick();
        };
        var scriptMenu = new ContextMenuStrip();
        var menuActions = new[] { edit, copy, rename, delete };
        foreach (var action in menuActions)
            scriptMenu.Items.Add(new ToolStripMenuItem(action.Text, null, (_, _) => action.PerformClick()));
        var clickedEmptyArea = false;
        list.MouseDown += (_, e) =>
            clickedEmptyArea = e.Button == MouseButtons.Right && !SelectScriptAt(e.Location);
        scriptMenu.Opening += (_, e) =>
        {
            e.Cancel = clickedEmptyArea || SelectedScript() == null;
            clickedEmptyArea = false;
            if (e.Cancel) return;
            for (var i = 0; i < menuActions.Length; i++) scriptMenu.Items[i].Enabled = menuActions[i].Enabled;
            EditorTheme.Apply(scriptMenu);
        };
        list.ContextMenuStrip = scriptMenu;
        list.Disposed += (_, _) => scriptMenu.Dispose();

        static FlowLayoutPanel ActionRow(params Button[] buttons)
        {
            var row = new FlowLayoutPanel { AutoSize = true };
            foreach (var button in buttons) button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row.Controls.AddRange(buttons);
            return row;
        }
        FullRow(resourceTable);
        FullRow(ActionRow(create, copy, rename, delete));
        FullRow(previewCaption);
        FullRow(ActionRow(play, pause, reset, edit));
    }

    private static void DrawScriptColumns(Graphics graphics, Font font, Rectangle bounds, string name, string duration,
        Color nameColor, Color durationColor, int durationWidth, int padding)
    {
        const TextFormatFlags format = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        var innerWidth = Math.Max(0, bounds.Width - padding * 2);
        var timeWidth = Math.Min(durationWidth, innerWidth);
        var nameWidth = Math.Max(0, innerWidth - timeWidth - padding);
        var nameBounds = new Rectangle(bounds.Left + padding, bounds.Top, nameWidth, bounds.Height);
        var durationBounds = new Rectangle(bounds.Right - padding - timeWidth, bounds.Top, timeWidth, bounds.Height);
        TextRenderer.DrawText(graphics, name, font, nameBounds, nameColor, format);
        TextRenderer.DrawText(graphics, duration, font, durationBounds, durationColor, format | TextFormatFlags.Right);
    }

    private void BuildTransformRows(bool batch)
    {
        Header(EditorStrings.T("布局变换 · 全部已有脚本", "Layout transform · all existing scripts"));
        if (!batch && node.PoseError != null)
        {
            var error = new Label { AutoSize = true, MaximumSize = new Size(250, 0) };
            bindings.Add(() => error.Text = node.PoseError);
            Row(EditorStrings.T("轨道状态", "Track status"), error);
        }
        var source = new Label { AutoSize = true };
        bindings.Add(() => source.Text = batch ? EditorStrings.T("二维选区 · 画布坐标", "2D selection · canvas coordinates") :
            node.PoseError != null ? EditorStrings.T("静态回退（轨道无法求值）", "Static fallback (tracks cannot be evaluated)") :
            current.FindScript(0x1744B3) == null ? EditorStrings.T("静态属性", "Static properties") :
            EditorStrings.T("INIT · 第 0 帧", "INIT · frame 0"));
        Row(EditorStrings.T("数值来源", "Value source"), source);

        var axes = batch ? 2 : 3;
        Vector("位置", () => batch ? new Vector3(batchValues.Position, 0) : node.EvaluatedData.Position, (axis, value) =>
        {
            if (batch) BatchTransformRequested?.Invoke(SelectionTransformField.Position, axis, value);
            else
            {
                var p = node.EvaluatedData.Position;
                ObjectPropertyEditing.SetPosition(current, current.Data.Position + With(p, axis, value) - p);
            }
        }, EditorStrings.T("位置", "Position"), axes);
        Vector("大小", () => batch ? new Vector3(batchValues.Size, 0) : node.EvaluatedData.Size, (axis, value) =>
        {
            if (batch) BatchTransformRequested?.Invoke(SelectionTransformField.Size, axis, value);
            else
            {
                var old = Component(node.EvaluatedData.Size, axis);
                if (Math.Abs(old) < 0.000001f)
                    throw new InvalidOperationException(EditorStrings.T("零尺寸轴无法按比例缩放。", "An axis with zero size cannot be scaled proportionally."));
                ObjectPropertyEditing.Scale(current, With(Vector3.One, axis, value / old));
            }
        }, batch ? EditorStrings.T("大小（等比）", "Size (proportional)") : EditorStrings.T("大小", "Size"), axes);
        Number("旋转 Z（度）", () => batch ? batchValues.Angle : Angle(node.EvaluatedData.Rotation), value =>
        {
            if (batch) BatchTransformRequested?.Invoke(SelectionTransformField.Rotation, 0, (float)value);
            else ObjectPropertyEditing.Rotate(current, Quaternion.CreateFromAxisAngle(Vector3.UnitZ,
                ((float)value - Angle(node.EvaluatedData.Rotation)) * MathF.PI / 180));
        }, text: EditorStrings.T("旋转 Z（度）", "Rotation Z (degrees)"));
        Vector("旋转中心", () => batch ? new Vector3(batchValues.Pivot, 0) : node.EvaluatedData.Pivot, (axis, value) =>
        {
            if (batch) BatchTransformRequested?.Invoke(SelectionTransformField.Pivot, axis, value);
            else
            {
                var pivot = node.EvaluatedData.Pivot;
                ObjectPropertyEditing.SetPivot(current, current.Data.Pivot + With(pivot, axis, value) - pivot);
            }
        }, EditorStrings.T("旋转中心", "Pivot"), axes);

        VisibilityRow(batch, ObjectFlags.Invisible, EditorStrings.T("可见性", "Visibility"),
            EditorStrings.T("游戏可见", "Visible in game"), EditorStrings.T("切换可见性", "Toggle in-game visibility"));
        VisibilityRow(batch, ObjectFlags.HideInEdit, EditorStrings.T("编辑器", "Editor"),
            EditorStrings.T("预览显示", "Visible in preview"), EditorStrings.T("切换预览显示", "Toggle preview visibility"));
    }

    private void VisibilityRow(bool batch, ObjectFlags flag, string label, string text, string editLabel)
    {
        var check = new CheckBox { Text = text, AutoSize = true, AutoCheck = !batch, ThreeState = batch,
            Name = flag == ObjectFlags.Invisible ? "gameVisibility" : "previewVisibility" };
        if (batch)
        {
            bindings.Add(() => check.CheckState = flag == ObjectFlags.Invisible ? batchGameVisibility : batchPreviewVisibility);
            check.Click += (_, _) => Apply(editLabel, () => BatchVisibilityRequested?.Invoke(flag, check.CheckState != CheckState.Checked));
        }
        else
        {
            bindings.Add(() => check.Checked = !current.Flags.HasFlag(flag));
            check.CheckedChanged += (_, _) => Apply(editLabel, () => current.SetFlag(flag, !check.Checked));
        }
        Row(label, check);
    }
    private static int Clamp(int n)=>Math.Clamp(n,0,255);
    private void CornerColor(string label,Func<Color4> get,Action<Color4> set)
    {
        var b=new Button{Text=EditorStrings.T("选择…","Select…"),AutoSize=true};
        b.Click+=(_,_)=>{var c=get();using var dlg=new ColorDialog{Color=Color.FromArgb(Clamp(c.Red),Clamp(c.Green),Clamp(c.Blue))};
            if(dlg.ShowDialog(FindForm())==DialogResult.OK)Apply(label,()=>set(new Color4(dlg.Color.B,dlg.Color.G,dlg.Color.R,c.Alpha)));};Row(label,b);
    }
    private void Header(string text)
    {
        var l=new Label{Text=text,AutoSize=true,Font=sectionFont,Margin=new Padding(0,14,0,8)};
        table.AddRow(null,l);
    }
    private void Row(string label,Control value,string text=null)
    {
        value.Margin=new Padding(0,3,0,4);
        table.AddRow(new Label{Text=text??label,AutoSize=true,Margin=new Padding(0,6,6,5)},value);
    }
    private void FullRow(Control value)
    {
        value.Margin=new Padding(0,4,0,4);
        table.AddRow(null,value);
    }
    private void Apply(string label,Action change) {if(!building && !commonNeedsRefresh) EditRequested?.Invoke(label,change);}
    private NumericUpDown MakeNumber(string label,Func<double> get,Action<decimal> set,decimal min=-10000000,decimal max=10000000,int digits=3,string text=null)
    {
        var n=new InspectorNumericUpDown(()=>WheelAdjustsValues){DecimalPlaces=digits,Minimum=min,Maximum=max,ThousandsSeparator=false,Name="edit_"+label};
        n.Tag=n.Value;
        bindings.Add(() =>
        {
            var value = get();
            var safe = double.IsFinite(value) ? Math.Clamp((decimal)Math.Clamp(value, (double)min, (double)max), min, max)
                : Math.Clamp(0m, min, max);
            n.Tag = safe;
            n.BindValue(safe);
        });
        var changeLabel=EditorStrings.T("修改","Change ")+(text??label);
        void Commit()
        {
            var value = n.Value;
            if (value == (decimal)n.Tag) return;
            Apply(changeLabel, () =>
            {
                set(value);
                n.Tag = value;
            });
            if (!n.IsDisposed && value != (decimal)n.Tag) n.Value = (decimal)n.Tag;
        }
        n.WheelValueChanged+=(_,_)=>Commit();
        n.Validated+=(_,_)=>Commit();
        n.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){Commit();e.SuppressKeyPress=true;}else if(e.KeyCode==Keys.Escape){n.BindValue((decimal)n.Tag);e.SuppressKeyPress=true;}};
        return n;
    }
    private void Number(string label,Func<double> get,Action<decimal> set,decimal min=-10000000,decimal max=10000000,int digits=3,string text=null)
        =>Row(label,MakeNumber(label,get,set,min,max,digits,text),text);
    private void Vector(string label,Func<Vector3> get,Action<int,float> set,string text=null,int axes=3)
    {
        if(!wide){for(var i=0;i<axes;i++){var axis=i;Number(label+" "+"XYZ"[i],()=>Component(get(),axis),v=>set(axis,(float)v),text:(text??label)+" "+"XYZ"[i]);}return;}
        var fields=new TableLayoutPanel{ColumnCount=axes,RowCount=2,AutoSize=true,Dock=DockStyle.Fill,Margin=Padding.Empty};
        for(var i=0;i<axes;i++)
        {
            var axis=i;fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/axes));
            fields.Controls.Add(new Label{Text="XYZ"[i].ToString(),AutoSize=true,Margin=new Padding(2,0,0,2)},i,0);
            var input=MakeNumber(label+" "+"XYZ"[i],()=>Component(get(),axis),v=>set(axis,(float)v),text:(text??label)+" "+"XYZ"[i]);
            input.Dock=DockStyle.Fill;input.Margin=new Padding(1,0,3,0);fields.Controls.Add(input,i,1);
        }
        Row(label,fields,text);
    }
    private void Uv(string label,Func<Vector2> get,Action<Vector2> set,string text=null)
    {
        Number(label+" U",()=>get().X,v=>set(new Vector2((float)v,get().Y)),text:(text??label)+" U");
        Number(label+" V",()=>get().Y,v=>set(new Vector2(get().X,(float)v)),text:(text??label)+" V");
    }
    private void TextField(string label,Func<string> get,Action<string> set,bool multiline=false,string text=null)
    {
        var t=new TextBox{Multiline=multiline,Height=multiline?68:24,Name="edit_"+label};var committed="";
        bindings.Add(() => t.Text = committed = get() ?? "");
        var changeLabel=EditorStrings.T("修改","Change ")+(text??label);
        void Commit(){if(t.Text==committed)return;var v=t.Text;Apply(changeLabel,()=>set(v));committed=v;}
        t.Validated+=(_,_)=>Commit();t.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){t.Text=committed;e.SuppressKeyPress=true;}
            else if(e.KeyCode==Keys.Enter && !multiline){Commit();e.SuppressKeyPress=true;}};Row(label,t,text);
    }
    private void Options(string label,string[] values,Func<int> get,Action<int> set)
    {
        var combo=new NoWheelComboBox{DropDownStyle=ComboBoxStyle.DropDownList};combo.Items.AddRange(values);
        bindings.Add(() => combo.SelectedIndex = Math.Clamp(get(), 0, values.Length - 1));
        combo.SelectedIndexChanged+=(_,_)=>{var index=combo.SelectedIndex;if(index>=0)Apply(label,()=>set(index));};Row(label,combo);
    }
    private void ResourcePicker(ResourceType kind)
    {
        var resources = new List<ResourceRequest>();
        var displayed = Array.Empty<string>();
        var combo=new NoWheelComboBox{DropDownStyle=ComboBoxStyle.DropDownList};
        bindings.Add(() =>
        {
            resources = package.ResourceRequests.Where(r => r.Type == kind ||
                current.Type == ObjectType.MultiImage && r.Type == ResourceType.MultiImage).ToList();
            var names = resources.Select(r => $"{r.Name ?? EditorStrings.T("未命名","Unnamed")} · 0x{r.ID:X8}")
                .Prepend(EditorStrings.T("（无）","(None)")).ToArray();
            if (!names.SequenceEqual(displayed))
            {
                combo.BeginUpdate();
                try
                {
                    combo.Items.Clear();
                    combo.Items.AddRange(names);
                }
                finally { combo.EndUpdate(); }
                displayed = names;
            }
            combo.SelectedIndex = resources.IndexOf(current.ResourceRequest) + 1;
        });
        combo.SelectedIndexChanged+=(_,_)=>{var r=combo.SelectedIndex>0?resources[combo.SelectedIndex-1]:null;Apply(EditorStrings.T("更换资源","Change resource"),()=>current.ResourceRequest=r);};
        var resourceLabel=kind==ResourceType.Font?EditorStrings.T("字体资源","Font resource"):EditorStrings.T("贴图资源","Texture resource");
        Row(resourceLabel,combo);
        if(kind==ResourceType.Image) AddTextureSection();
    }

    private TableLayoutPanel BuildTextureStatusPanel(TextureLookupResult resolution)
    {
        var panel=NewStatusPanel();
        AddStatusRow(panel,EditorStrings.T("状态","Status"),TextureStatusText(resolution),TextureStatusColor(resolution));
        if(resolution.Entry is { } entry)
        {
            AddStatusRow(panel,EditorStrings.T("来源","Source"),EditorStrings.T("TPK 档案","TPK archive"));
            AddStatusRow(panel,EditorStrings.T("档案","Archive"),entry.ArchivePath);
            AddStatusRow(panel,"TPK",entry.TpkName);
            AddStatusRow(panel,EditorStrings.T("贴图","Texture"),entry.Name);
            AddStatusRow(panel,"BinKey",$"0x{entry.BinKey:X8}");
            AddStatusRow(panel,EditorStrings.T("尺寸","Size"),$"{entry.Width} × {entry.Height}");
            AddStatusRow(panel,EditorStrings.T("格式","Format"),entry.Compression);
            AddStatusRow(panel,"Mip",string.Format(EditorStrings.T("{0} 级","{0} levels"),Math.Max(1,entry.MipCount)));
        }
        else if(resolution.IsProjectOverride)
        {
            AddStatusRow(panel,EditorStrings.T("来源","Source"),EditorStrings.T("工程贴图覆盖","Project texture override"));
            AddStatusRow(panel,EditorStrings.T("覆盖","Override"),resolution.Source);
            AddStatusRow(panel,EditorStrings.T("贴图","Texture"),resolution.SourceTexture ?? resolution.RequestedName);
            AddStatusRow(panel,EditorStrings.T("尺寸","Size"),$"{resolution.Width} × {resolution.Height}");
            AddStatusRow(panel,EditorStrings.T("格式","Format"),resolution.InputKind==TextureInputKind.Dds
                ? "DDS " + resolution.Format : resolution.Compression ?? "PNG");
            if(resolution.InputKind==TextureInputKind.Dds)
                AddStatusRow(panel,"Mip",string.Format(EditorStrings.T("{0} 级","{0} levels"),resolution.MipCount));
        }
        else if(resolution.IsFound)
        {
            AddStatusRow(panel,EditorStrings.T("来源","Source"),EditorStrings.T("松散 PNG","Loose PNG"));
            AddStatusRow(panel,EditorStrings.T("文件","File"),resolution.Source);
            AddStatusRow(panel,EditorStrings.T("贴图","Texture"),resolution.SourceTexture);
        }
        if(resolution.RequestedId!=0 || !string.IsNullOrWhiteSpace(resolution.RequestedName))
            AddStatusRow(panel,EditorStrings.T("请求","Request"),$"{resolution.RequestedName ?? EditorStrings.T("（未命名）","(unnamed)")} · 0x{resolution.RequestedId:X8}");
        if(resolution.MatchingEntryCount>1)
            AddStatusRow(panel,EditorStrings.T("同名","Same name"),string.Format(EditorStrings.T("{0} 个，按档案顺序命中第 1 个","{0} matches; the first in archive order is used"),resolution.MatchingEntryCount));
        if(resolution.Status==TextureLookupStatus.Ambiguous && resolution.Candidates.Count>0)
        {
            var names=string.Join(EditorStrings.T("、",", "),resolution.Candidates.Select(c=>c.TextureName).Distinct().Take(6));
            AddStatusRow(panel,EditorStrings.T("候选","Candidates"),string.Format(EditorStrings.T("{0} 个：{1}","{0} candidates: {1}"),resolution.Candidates.Count,names));
        }
        if(!string.IsNullOrWhiteSpace(resolution.Message) &&
            resolution.Status is TextureLookupStatus.NotFound or TextureLookupStatus.Ambiguous or TextureLookupStatus.Error)
            AddStatusRow(panel,EditorStrings.T("说明","Details"),resolution.Message);
        var request=current?.ResourceRequest;
        if(request!=null && package!=null)
        {
            var others=package.Objects.Count(o=>!ReferenceEquals(o,current) &&
                o.ResourceRequest!=null && o.ResourceRequest.ID==request.ID);
            AddStatusRow(panel,EditorStrings.T("共用","Shared"),others==0
                ? EditorStrings.T("仅此对象使用该贴图","Only this object uses this texture")
                : string.Format(EditorStrings.T("与 {0} 个对象共用","Shared with {0} objects"),others),others==0?Color.DimGray:Color.SteelBlue);
        }
        return panel;
    }

    private TableLayoutPanel BuildSimpleTextureStatus(string status,string detail,string path,Color color)
    {
        var panel=NewStatusPanel();
        AddStatusRow(panel,EditorStrings.T("状态","Status"),status,color);
        if(!string.IsNullOrWhiteSpace(detail))AddStatusRow(panel,EditorStrings.T("说明","Details"),detail);
        if(!string.IsNullOrWhiteSpace(path))AddStatusRow(panel,EditorStrings.T("文件","File"),path);
        return panel;
    }

    private TableLayoutPanel NewStatusPanel()
    {
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=0,Margin=Padding.Empty};
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        return panel;
    }

    private void AddStatusRow(TableLayoutPanel panel,string key,string value,Color? color=null)
    {
        var row=panel.RowCount++;
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label{Text=key,AutoSize=true,Font=sectionFont,Margin=new Padding(0,2,8,2)},0,row);
        var valueLabel=new Label{Text=value??"",AutoSize=true,MaximumSize=new Size(StatusValueWidth(),0),
            ForeColor=color??ForeColor,Margin=new Padding(0,2,0,2)};
        if(color.HasValue)valueLabel.Tag=color.Value;
        panel.Controls.Add(valueLabel,1,row);
    }

    private int StatusValueWidth()
    {
        var width=common.ClientSize.Width;
        if(width<=0)return 260;
        return Math.Max(180,(int)(width*0.62)-90);
    }

    private static string TextureStatusText(TextureLookupResult resolution)=>resolution.Status switch
    {
        TextureLookupStatus.Found=>EditorStrings.T("已找到","Found"),
        TextureLookupStatus.NoRequest=>EditorStrings.T("未设置贴图资源","No texture resource is set"),
        TextureLookupStatus.WrongType=>EditorStrings.T("资源类型不是图片","The resource type is not an image"),
        TextureLookupStatus.NotFound=>EditorStrings.T("未找到","Not found"),
        TextureLookupStatus.Ambiguous=>string.Format(EditorStrings.T("歧义（{0} 个候选）","Ambiguous ({0} candidates)"),resolution.Candidates.Count),
        TextureLookupStatus.Error=>EditorStrings.T("来源或解码错误","Source or decoding error"),
        _=>resolution.Status.ToString()
    };

    private static Color TextureStatusColor(TextureLookupResult resolution)=>resolution.Status switch
    {
        TextureLookupStatus.Found=>Color.ForestGreen,
        TextureLookupStatus.Ambiguous=>Color.FromArgb(190,100,20),
        TextureLookupStatus.NotFound or TextureLookupStatus.Error=>Color.Firebrick,
        _=>Color.DimGray
    };

    private void AddTextureSection()
    {
        var source = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var sourceLabel = new Label { AutoSize = true, Margin = new Padding(0, 3, 8, 0) };
        source.Controls.Add(sourceLabel);
        Row(EditorStrings.T("来源","Source"), source);

        var card = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(170)));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var header = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false,
            Margin = new Padding(0, 0, 0, 4) };
        header.Controls.Add(new Label { Text = EditorStrings.T("当前贴图","Current texture"), AutoSize = true,
            Font = sectionFont, Margin = new Padding(0, 2, 8, 0) });
        var badge = new Label { AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
        header.Controls.Add(badge);
        card.Controls.Add(header, 0, 0);
        card.SetColumnSpan(header, 2);

        var picture = new PictureBox { Dock = DockStyle.Fill, Height = LogicalToDeviceUnits(112),
            SizeMode = PictureBoxSizeMode.Zoom, BackgroundImage = PreviewBackground.Checkerboard,
            BackgroundImageLayout = ImageLayout.Tile, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 8, 0) };
        picture.Disposed += (_, _) => picture.Image?.Dispose();
        card.Controls.Add(picture, 0, 1);
        var side = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Margin = Padding.Empty };
        Button viewButton = null;
        Button replaceButton = null;
        if (CanViewTextureSource)
        {
            viewButton = new Button { Text = EditorStrings.T("查看来源…","View source…"), AutoSize = true };
            viewButton.Click += (_, _) =>
            {
                if (current?.ResourceRequest is { } request) TextureSourceRequested?.Invoke(current, request);
            };
            source.Controls.Add(viewButton);
            replaceButton = new Button { Text = EditorStrings.T("替换贴图…","Replace texture…"), AutoSize = true };
            replaceButton.Click += (_, _) =>
            {
                if (current?.ResourceRequest is { } request) TextureReplaceRequested?.Invoke(current, request);
            };
            side.Controls.Add(replaceButton);
        }
        var description = new Label { AutoSize = true, Tag = EditorTheme.Muted, MaximumSize = new Size(240, 0) };
        side.Controls.Add(description);
        card.Controls.Add(side, 1, 1);
        FullRow(card);

        var collapsed = EditorStrings.T("▸ 贴图详细信息","▸ Texture details");
        var expanded = EditorStrings.T("▾ 贴图详细信息","▾ Texture details");
        var link = new LinkLabel { Text = collapsed, AutoSize = true, LinkBehavior = LinkBehavior.NeverUnderline,
            LinkColor = EditorTheme.Accent, ActiveLinkColor = EditorTheme.Accent };
        var panel = new Panel { AutoSize = true, Visible = false };
        (TextureLookupResult Result, string Path, string Status, string Detail) texture = default;
        link.LinkClicked += (_, _) =>
        {
            if (!panel.Visible && panel.Controls.Count == 0)
            {
                var details = BuildTextureDetails(current?.ResourceRequest, texture.Result, texture.Path, texture.Status, texture.Detail);
                EditorTheme.Apply(details);
                ApplyTaggedLabelColors(details);
                panel.Controls.Add(details);
            }
            panel.Visible = !panel.Visible;
            link.Text = panel.Visible ? expanded : collapsed;
            table.Relayout();
        };
        FullRow(link);
        FullRow(panel);

        bindings.Add(() =>
        {
            var request = current?.ResourceRequest;
            texture = ResolvePreviewTexture(request);
            var (resolution, path, status, _) = texture;
            sourceLabel.Text = TextureSourceLabel(resolution, path, status);
            (badge.Text, badge.ForeColor) = TextureBadge(resolution, path);
            if (viewButton != null) viewButton.Enabled = request != null;
            if (replaceButton != null) replaceButton.Enabled = request != null;

            var image = LoadTextureImage(resolution, path);
            var previous = picture.Image;
            picture.Image = image;
            previous?.Dispose();
            var size = TextureSize(resolution, image);
            var compression = resolution?.Entry?.Compression ??
                (resolution?.IsProjectOverride == true
                    ? resolution.InputKind == TextureInputKind.Dds
                        ? $"DDS {resolution.Format} · {resolution.MipCount} mip"
                        : EditorStrings.T("PNG（工程覆盖）","PNG (project override)")
                    : resolution?.IsFound == true || path != null ? "PNG" : null);
            description.Text = string.Join(Environment.NewLine, new[]
            {
                size.HasValue ? $"{size.Value.Width} × {size.Value.Height}" : null,
                resolution?.Entry?.Name ?? resolution?.SourceTexture ?? request?.Name,
                compression,
                resolution?.IsFound == true ? null : status
            }.Where(line => !string.IsNullOrWhiteSpace(line)));
            description.ForeColor = EditorTheme.Muted;
            panel.Visible = false;
            if (panel.Controls.Count > 0) panel.Controls[0].Dispose();
            link.Text = collapsed;
        });
    }

    private (TextureLookupResult Result, string Path, string Status, string Detail) ResolvePreviewTexture(ResourceRequest request)
    {
        try
        {
            var resolution = TextureResolver?.Resolve(request);
            if (resolution != null) return (resolution, null, null, null);
            var path = FindLooseTexturePath(request);
            return path != null ? (null, path, EditorStrings.T("松散 PNG","Loose PNG"), path) :
                (null, null, EditorStrings.T("未找到","Not found"), EditorStrings.T("未找到贴图","Texture not found"));
        }
        catch (Exception error)
        {
            return (null, null, EditorStrings.T("贴图读取失败","Failed to read the texture"), error.Message);
        }
    }

    private string FindLooseTexturePath(ResourceRequest request)
    {
        if(request==null || !Directory.Exists(textureDirectory))return null;
        var name=Path.GetFileNameWithoutExtension((request.Name??"").Replace('\\','/'));
        return Directory.EnumerateFiles(textureDirectory,"*.png").FirstOrDefault(f=>
            string.Equals(Path.GetFileNameWithoutExtension(f),name,StringComparison.OrdinalIgnoreCase) ||
            f.Contains($"(0x{request.ID:X8})",StringComparison.OrdinalIgnoreCase));
    }

    private Control BuildTextureDetails(ResourceRequest request, TextureLookupResult resolution,
        string fallbackPath, string simpleStatus, string simpleDetail)
    {
        var details = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var title = new Label { Text = EditorStrings.T("技术信息","Technical information"), AutoSize = true,
            Font = sectionFont, Margin = new Padding(0, 2, 0, 6) };
        details.Controls.Add(title, 0, 0);
        var summary = string.Format(EditorStrings.T("FNG：{0}\r\n请求：{1} · 0x{2:X8}","FNG: {0}\r\nRequest: {1} · 0x{2:X8}"),
            package?.Name ?? EditorStrings.T("（未知）","(unknown)"),
            request?.Name ?? EditorStrings.T("（未设置）","(not set)"), request?.ID ?? 0);
        details.Controls.Add(new Label { Text = summary, AutoSize = true,
            MaximumSize = new Size(Math.Max(240, common.ClientSize.Width - 40), 0), Margin = new Padding(0, 0, 0, 6) }, 0, 1);
        var status = resolution != null ? BuildTextureStatusPanel(resolution) :
            BuildSimpleTextureStatus(simpleStatus ?? EditorStrings.T("未找到","Not found"), simpleDetail, fallbackPath,
                fallbackPath != null ? Color.ForestGreen : Color.Firebrick);
        status.Dock = DockStyle.Top;
        details.Controls.Add(status, 0, 2);
        return details;
    }
    private static string TextureSourceLabel(TextureLookupResult resolution,string fallbackPath,string simpleStatus)
    {
        if(resolution?.Entry!=null)return EditorStrings.T("TPK 档案","TPK archive");
        if(resolution?.IsProjectOverride==true)return EditorStrings.T("工程贴图覆盖","Project texture override");
        if(resolution?.IsFound==true || fallbackPath!=null)return EditorStrings.T("松散 PNG","Loose PNG");
        if(!string.IsNullOrWhiteSpace(simpleStatus))return simpleStatus;
        return resolution?.Status switch
        {
            TextureLookupStatus.NotFound=>EditorStrings.T("未找到","Not found"),
            TextureLookupStatus.Ambiguous=>EditorStrings.T("存在多个同名候选","Multiple candidates share this name"),
            TextureLookupStatus.Error=>EditorStrings.T("来源或解码错误","Source or decoding error"),
            TextureLookupStatus.NoRequest=>EditorStrings.T("未设置贴图资源","No texture resource is set"),
            _=>EditorStrings.T("未知来源","Unknown source")
        };
    }

    private static (string Text,Color Color) TextureBadge(TextureLookupResult resolution,string fallbackPath)
    {
        if(resolution?.IsProjectOverride==true)return (EditorStrings.T("已替换","Replaced"),Color.SteelBlue);
        if(resolution?.Entry!=null)return (EditorStrings.T("原始贴图","Original texture"),Color.ForestGreen);
        if(resolution?.IsFound==true || fallbackPath!=null)return (EditorStrings.T("松散 PNG","Loose PNG"),Color.FromArgb(190,100,20));
        return (EditorStrings.T("缺失","Missing"),Color.Firebrick);
    }

    private static (int Width, int Height)? TextureSize(TextureLookupResult resolution, System.Drawing.Image image)
    {
        if (resolution?.Entry is { } entry) return (entry.Width, entry.Height);
        if (resolution != null && resolution.Width > 0 && resolution.Height > 0)
            return (resolution.Width, resolution.Height);
        return image == null ? null : (image.Width, image.Height);
    }
    private static System.Drawing.Image LoadTextureImage(TextureLookupResult resolution,string fallbackPath)
    {
        try
        {
            if(resolution?.PngData is {Length:>0} bytes)
            {
                using var stream=new MemoryStream(bytes,writable:false);
                using var image=System.Drawing.Image.FromStream(stream);
                return new Bitmap(image);
            }
            if(!string.IsNullOrWhiteSpace(fallbackPath) && File.Exists(fallbackPath))
            {
                using var image=System.Drawing.Image.FromFile(fallbackPath);
                return new Bitmap(image);
            }
        }
        catch(Exception){}
        return null;
    }

    private static void ApplyTaggedLabelColors(Control parent)
    {
        foreach(Control child in parent.Controls)
        {
            if(child is Label label && label.Tag is Color color)label.ForeColor=color;
            if(child.HasChildren)ApplyTaggedLabelColors(child);
        }
    }

    public static string TypeName(ObjectType type)=>type switch
    {ObjectType.String=>EditorStrings.T("文本","Text"),ObjectType.Group=>EditorStrings.T("组","Group"),ObjectType.Image=>EditorStrings.T("图像","Image"),ObjectType.SimpleImage=>EditorStrings.T("简单图像","Simple image"),ObjectType.ColoredImage=>EditorStrings.T("彩色图像","Colored image"),ObjectType.MultiImage=>EditorStrings.T("多图图像","Multi-image"),_=>type.ToString()};
    public static float Angle(Quaternion q)=>MathF.Atan2(2*(q.W*q.Z+q.X*q.Y),1-2*(q.Y*q.Y+q.Z*q.Z))*180/MathF.PI;
    private static float Component(Vector3 v,int axis)=>axis==0?v.X:axis==1?v.Y:v.Z;
    private static Vector3 With(Vector3 v,int axis,float value)=>axis==0?new(value,v.Y,v.Z):axis==1?new(v.X,value,v.Z):new(v.X,v.Y,value);
    protected override void Dispose(bool disposing)
    {if(disposing)sectionFont.Dispose();base.Dispose(disposing);}
}
