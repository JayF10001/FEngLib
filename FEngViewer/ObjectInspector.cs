using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using FEngLib.Assets;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Structures;
using FEngRender.Data;
using FEngViewer.Wrappers;

namespace FEngViewer;

/// <summary>Common controls edit the same model and history as the advanced property grid.</summary>
internal sealed class ObjectInspector:UserControl
{
    private readonly Label caption=new(){Dock=DockStyle.Top,AutoSize=false,Height=66,Padding=new Padding(10,8,6,4)};
    private readonly TabControl tabs=new(){Dock=DockStyle.Fill};
    private readonly TabPage common=new(EditorStrings.T("常用","Common"));
    private readonly TabPage advanced=new(EditorStrings.T("高级","Advanced"));
    private readonly TableLayoutPanel table=new(){Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Padding=new Padding(8)};
    private readonly PropertyGrid grid;
    private bool building;
    private IObject<ObjectData> current;
    private RenderTreeNode node;
    private Package package;
    private string textureDirectory;
    public TextureResolver TextureResolver { get; set; }

    /// <summary>Container project edit tabs only; the read-only texture browser is not shown elsewhere.</summary>
    public bool CanViewTextureSource { get; set; }
    private readonly Font sectionFont;
    private bool wide;
    private bool structure;
    private object target;
    public event Action<string,Action> EditRequested;
    public event Action<IObject<ObjectData>,uint> PlayRequested;
    public event Action PauseRequested;
    public event Action ResetRequested;
    public event Action<IObject<ObjectData>,ResourceRequest> TextureSourceRequested;
    public event Action<IObject<ObjectData>,ResourceRequest> TextureReplaceRequested;
    public ObjectInspector(PropertyGrid advancedGrid)
    {
        Dock=DockStyle.Fill; grid=advancedGrid;
        sectionFont=new Font(Font,FontStyle.Bold);
        common.AutoScroll=true; advanced.AutoScroll=true;
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,38));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,62));
        common.Controls.Add(table);advanced.Controls.Add(grid);grid.Dock=DockStyle.Fill;
        tabs.TabPages.Add(common);tabs.TabPages.Add(advanced);
        Controls.Add(tabs);Controls.Add(caption);
        common.Resize+=(_,_)=>
        {if(!building && !ContainsFocus && wide!=(common.ClientSize.Width>=460))Rebuild();};
    }
    public void ShowTarget(object target,RenderTreeNode selected,Package document,string textures,bool structure=false)
    {
        this.target=target;this.structure=structure;
        grid.SelectedObject=target;
        node=selected;current=selected?.GetObject();package=document;textureDirectory=textures;
        caption.Text=current==null?target==null?EditorStrings.T("未选中对象\n从对象树或画布选择对象","No object selected\nSelect an object in the tree or on the canvas"):EditorStrings.T("结构属性\n可检查原始字段","Structure properties\nRaw fields can be inspected"):
            $"{current.Name??EditorStrings.T("未命名对象","Unnamed object")}\n{TypeName(current.Type)}   0x{current.NameHash:X8}   GUID {current.Guid:X8}";
        if(target!=null && (selected==null || structure)) tabs.SelectedTab=advanced;
        Rebuild();
    }
    /// <summary>Refreshes captions and visible labels after the UI language changes; no file access.</summary>
    public void RefreshLanguage()
    {
        common.Text=EditorStrings.T("常用","Common");
        advanced.Text=EditorStrings.T("高级","Advanced");
        ShowTarget(grid.SelectedObject ?? target,node,package,textureDirectory,structure);
    }
    public void RefreshGeometry()
    {
        if(ContainsFocus) return;
        if(node==null)return;
        var pose=node.EvaluatedData;
        void Update(string name,float value)
        {
            if(!float.IsFinite(value))return;
            if(table.Controls.Find("edit_"+name,true).FirstOrDefault() is NumericUpDown n)
            {var v=Math.Clamp((decimal)value,n.Minimum,n.Maximum);n.Tag=v;n.Value=v;}
        }
        for(var i=0;i<3;i++) {Update("位置 "+"XYZ"[i],Component(pose.Position,i));Update("大小 "+"XYZ"[i],Component(pose.Size,i));}
        Update("旋转 Z（度）",Angle(pose.Rotation));
        grid.Refresh();
    }

    public void RefreshAll()
    {
        if (!building) Rebuild();
    }
    private void Rebuild()
    {
        building=true;table.SuspendLayout();
        wide=common.ClientSize.Width>=460;
        foreach(Control c in table.Controls.Cast<Control>().ToArray()) { table.Controls.Remove(c);c.Dispose(); }
        table.RowCount=0;table.RowStyles.Clear();
        if(current==null) Row("",new Label{Text=EditorStrings.T("选择对象后可编辑常用属性。","Select an object to edit common properties."),AutoSize=true});
        else
        {
            Header(EditorStrings.T("布局变换 · 全部已有脚本","Layout transform · all existing scripts"));
            if(node.PoseError!=null) Row(EditorStrings.T("轨道状态","Track status"),new Label{Text=node.PoseError,AutoSize=true,MaximumSize=new Size(250,0)});
            var pose=node.EvaluatedData;
            var init=current.GetScripts().FirstOrDefault(s=>s.Id==0x1744B3);
            Row(EditorStrings.T("数值来源","Value source"),new Label{Text=node.PoseError!=null?EditorStrings.T("静态回退（轨道无法求值）","Static fallback (tracks cannot be evaluated)"):init==null?EditorStrings.T("静态属性","Static properties"):EditorStrings.T("INIT · 第 0 帧","INIT · frame 0"),AutoSize=true});
            Vector("位置",pose.Position,(axis,value)=>
            {
                var p=node.EvaluatedData.Position;var desired=With(p,axis,value);
                ObjectPropertyEditing.SetPosition(current,current.Data.Position+desired-p);
            },EditorStrings.T("位置","Position"));
            Vector("大小",pose.Size,(axis,value)=>
            {
                var old=Component(node.EvaluatedData.Size,axis);
                if(Math.Abs(old)<0.000001f) throw new InvalidOperationException(EditorStrings.T("零尺寸轴无法按比例缩放。","An axis with zero size cannot be scaled proportionally."));
                ObjectPropertyEditing.Scale(current,With(Vector3.One,axis,value/old));
            },EditorStrings.T("大小","Size"));
            var q=pose.Rotation;
            var angle=Angle(q);
            Number("旋转 Z（度）",angle,v=>ObjectPropertyEditing.Rotate(current,
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ,((float)v-angle)*MathF.PI/180)),text:EditorStrings.T("旋转 Z（度）","Rotation Z (degrees)"));
            Vector("旋转中心",pose.Pivot,(axis,value)=>ObjectPropertyEditing.SetPivot(current,
                current.Data.Pivot+With(node.EvaluatedData.Pivot,axis,value)-node.EvaluatedData.Pivot),EditorStrings.T("旋转中心","Pivot"));
            var visible=new CheckBox{Text=EditorStrings.T("游戏可见","Visible in game"),Checked=!current.Flags.HasFlag(ObjectFlags.Invisible),AutoSize=true};
            visible.CheckedChanged+=(_,_)=>Apply(EditorStrings.T("切换可见性","Toggle in-game visibility"),()=>current.SetFlag(ObjectFlags.Invisible,!visible.Checked));Row(EditorStrings.T("可见性","Visibility"),visible);
            var editorVisible=new CheckBox{Text=EditorStrings.T("预览显示","Visible in preview"),Checked=!current.Flags.HasFlag(ObjectFlags.HideInEdit),AutoSize=true};
            editorVisible.CheckedChanged+=(_,_)=>Apply(EditorStrings.T("切换预览显示","Toggle preview visibility"),()=>current.SetFlag(ObjectFlags.HideInEdit,!editorVisible.Checked));Row(EditorStrings.T("编辑器","Editor"),editorVisible);
            Header(EditorStrings.T("基础颜色与透明度","Base color and opacity"));
            var color=current.Data.Color;
            foreach(var channel in new[]{"R","G","B","A"})
            {
                var ch=channel;
                Number(ch,ch switch{"R"=>color.Red,"G"=>color.Green,"B"=>color.Blue,_=>color.Alpha},v=>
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
            if(current is Text text)
            {
                Header(EditorStrings.T("文本","Text"));
                TextField("内容",text.Value,v=>text.Value=v,true,EditorStrings.T("内容","Content"));
                TextField("本地化标签",text.Label,v=>
                {text.Label=v;text.Hash=FEngLib.Utils.Hashing.BinHash(v);},text:EditorStrings.T("本地化标签","Localized label"));
                Number("标签哈希",text.Hash,v=>text.Hash=(uint)v,0,uint.MaxValue,0,EditorStrings.T("标签哈希","Label hash"));
                Number("最大宽度",text.MaxWidth,v=>text.MaxWidth=(uint)v,0,uint.MaxValue,0,EditorStrings.T("最大宽度","Maximum width"));
                Number("行距",text.Leading,v=>text.Leading=(int)v,int.MinValue,int.MaxValue,0,EditorStrings.T("行距","Leading"));
                Number("缓冲长度",text.BufferLength,v=>text.BufferLength=(uint)v,0,uint.MaxValue,0,EditorStrings.T("缓冲长度","Buffer length"));
                // The format is a bit field; preserve unrelated bits when changing alignment.
                Options(EditorStrings.T("水平对齐","Horizontal alignment"),new[]{EditorStrings.T("左对齐","Left"),EditorStrings.T("居中","Center"),EditorStrings.T("右对齐","Right")},(int)((uint)text.Formatting&3),v=>
                    text.Formatting=(TextFormat)(((uint)text.Formatting&~3u)|(uint)v));
                Options(EditorStrings.T("垂直对齐","Vertical alignment"),new[]{EditorStrings.T("顶部","Top"),EditorStrings.T("居中","Center"),EditorStrings.T("底部","Bottom")},(int)(((uint)text.Formatting>>2)&3),v=>
                    text.Formatting=(TextFormat)(((uint)text.Formatting&~12u)|((uint)v<<2)));
                ResourcePicker(ResourceType.Font);
            }
            else if(current.Type is ObjectType.Image or ObjectType.ColoredImage or ObjectType.MultiImage)
            {
                Header(EditorStrings.T("图像资源与 UV","Image resource and UV")); ResourcePicker(ResourceType.Image);
                if(current.Data is ImageData image)
                {
                    Uv("左上 UV",image.UpperLeft,v=>image.UpperLeft=v,EditorStrings.T("左上 UV","Upper Left UV"));
                    Uv("右下 UV",image.LowerRight,v=>image.LowerRight=v,EditorStrings.T("右下 UV","Lower Right UV"));
                }
                if(current is ColoredImage ci)
                {
                    CornerColor(EditorStrings.T("左上颜色","Top left color"),()=>ci.Data.TopLeft,v=>ci.Data.TopLeft=v);
                    CornerColor(EditorStrings.T("右上颜色","Top right color"),()=>ci.Data.TopRight,v=>ci.Data.TopRight=v);
                    CornerColor(EditorStrings.T("左下颜色","Bottom left color"),()=>ci.Data.BottomLeft,v=>ci.Data.BottomLeft=v);
                    CornerColor(EditorStrings.T("右下颜色","Bottom right color"),()=>ci.Data.BottomRight,v=>ci.Data.BottomRight=v);
                }
                if(current is MultiImage mi)
                {
                    Header(EditorStrings.T("多图层（资源 ID）","Multiple layers (resource IDs)"));
                    Number("贴图 1",mi.Texture1,v=>mi.Texture1=(uint)v,0,uint.MaxValue,0,EditorStrings.T("贴图 1","Texture 1"));
                    Number("贴图 2",mi.Texture2,v=>mi.Texture2=(uint)v,0,uint.MaxValue,0,EditorStrings.T("贴图 2","Texture 2"));
                    Number("贴图 3",mi.Texture3,v=>mi.Texture3=(uint)v,0,uint.MaxValue,0,EditorStrings.T("贴图 3","Texture 3"));
                    Uv("图层 1 左上",mi.Data.TopLeft1,v=>mi.Data.TopLeft1=v,EditorStrings.T("图层 1 左上","Layer 1 upper left"));Uv("图层 1 右下",mi.Data.BottomRight1,v=>mi.Data.BottomRight1=v,EditorStrings.T("图层 1 右下","Layer 1 lower right"));
                    Uv("图层 2 左上",mi.Data.TopLeft2,v=>mi.Data.TopLeft2=v,EditorStrings.T("图层 2 左上","Layer 2 upper left"));Uv("图层 2 右下",mi.Data.BottomRight2,v=>mi.Data.BottomRight2=v,EditorStrings.T("图层 2 右下","Layer 2 lower right"));
                    Uv("图层 3 左上",mi.Data.TopLeft3,v=>mi.Data.TopLeft3=v,EditorStrings.T("图层 3 左上","Layer 3 upper left"));Uv("图层 3 右下",mi.Data.BottomRight3,v=>mi.Data.BottomRight3=v,EditorStrings.T("图层 3 右下","Layer 3 lower right"));
                }
            }
            Header(EditorStrings.T("已有脚本预览","Existing script preview"));
            var scripts=current.GetScripts().ToArray();
            var select=new NoWheelComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
            foreach(var s in scripts) select.Items.Add($"{s.Name??$"0x{s.Id:X8}"} · {s.Length} ms");
            if(scripts.Length>0) select.SelectedIndex=0;Row(EditorStrings.T("脚本","Script"),select);
            var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
            var play=EditorStrings.T("播放","Play");var pause=EditorStrings.T("暂停","Pause");var initialLayout=EditorStrings.T("初始布局","Initial layout");
            foreach(var title in new[]{play,pause,initialLayout})
            {
                var b=new Button{Text=title,AutoSize=true};
                b.Click+=(_,_)=>{if(title==play&&select.SelectedIndex>=0)PlayRequested?.Invoke(current,scripts[select.SelectedIndex].Id);
                    else if(title==pause)PauseRequested?.Invoke();else if(title==initialLayout)ResetRequested?.Invoke();};buttons.Controls.Add(b);
            }
            Row("",buttons);
        }
        EditorTheme.Apply(this);ApplyTaggedLabelColors(table);table.ResumeLayout();building=false;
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
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));var row=table.RowCount++;table.Controls.Add(l,0,row);table.SetColumnSpan(l,2);
    }
    private void Row(string label,Control value,string text=null)
    {
        var row=table.RowCount++;table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label{Text=text??label,AutoSize=true,Margin=new Padding(0,6,6,5)},0,row);
        value.Dock=DockStyle.Fill;value.Margin=new Padding(0,3,0,4);table.Controls.Add(value,1,row);
    }
    private void FullRow(Control value)
    {
        var row=table.RowCount++;table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        value.Dock=DockStyle.Fill;value.Margin=new Padding(0,4,0,4);
        table.Controls.Add(value,0,row);table.SetColumnSpan(value,2);
    }
    private void Apply(string label,Action change) {if(!building) EditRequested?.Invoke(label,change);}
    private NumericUpDown MakeNumber(string label,double initial,Action<decimal> set,decimal min=-10000000,decimal max=10000000,int digits=3,string text=null)
    {
        var safe=double.IsFinite(initial)?Math.Clamp((decimal)Math.Clamp(initial,(double)min,(double)max),min,max):0;
        var n=new NoWheelNumericUpDown{DecimalPlaces=digits,Minimum=min,Maximum=max,Value=safe,ThousandsSeparator=false,Name="edit_"+label};
        n.Tag=safe;
        var changeLabel=EditorStrings.T("修改","Change ")+(text??label);
        void Commit(){if(n.Value== (decimal)n.Tag)return;var v=n.Value;Apply(changeLabel,()=>set(v));n.Tag=v;}
        n.Validated+=(_,_)=>Commit();
        n.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){Commit();e.SuppressKeyPress=true;}else if(e.KeyCode==Keys.Escape){n.Value=(decimal)n.Tag;e.SuppressKeyPress=true;}};
        return n;
    }
    private void Number(string label,double initial,Action<decimal> set,decimal min=-10000000,decimal max=10000000,int digits=3,string text=null)
        =>Row(label,MakeNumber(label,initial,set,min,max,digits,text),text);
    private void Vector(string label,Vector3 initial,Action<int,float> set,string text=null)
    {
        if(!wide){for(var i=0;i<3;i++){var axis=i;Number(label+" "+"XYZ"[i],Component(initial,i),v=>set(axis,(float)v),text:(text??label)+" "+"XYZ"[i]);}return;}
        var fields=new TableLayoutPanel{ColumnCount=3,RowCount=2,AutoSize=true,Dock=DockStyle.Fill,Margin=Padding.Empty};
        for(var i=0;i<3;i++)
        {
            var axis=i;fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
            fields.Controls.Add(new Label{Text="XYZ"[i].ToString(),AutoSize=true,Margin=new Padding(2,0,0,2)},i,0);
            var input=MakeNumber(label+" "+"XYZ"[i],Component(initial,i),v=>set(axis,(float)v),text:(text??label)+" "+"XYZ"[i]);
            input.Dock=DockStyle.Fill;input.Margin=new Padding(1,0,3,0);fields.Controls.Add(input,i,1);
        }
        Row(label,fields,text);
    }
    private void Uv(string label,Vector2 initial,Action<Vector2> set,string text=null)
    {
        Number(label+" U",initial.X,v=>set(new Vector2((float)v,initial.Y)),text:(text??label)+" U");
        Number(label+" V",initial.Y,v=>set(new Vector2(initial.X,(float)v)),text:(text??label)+" V");
    }
    private void TextField(string label,string initial,Action<string> set,bool multiline=false,string text=null)
    {
        var t=new TextBox{Text=initial??"",Multiline=multiline,Height=multiline?68:24,Name="edit_"+label};var committed=t.Text;
        var changeLabel=EditorStrings.T("修改","Change ")+(text??label);
        void Commit(){if(t.Text==committed)return;var v=t.Text;Apply(changeLabel,()=>set(v));committed=v;}
        t.Validated+=(_,_)=>Commit();t.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){t.Text=committed;e.SuppressKeyPress=true;}
            else if(e.KeyCode==Keys.Enter && !multiline){Commit();e.SuppressKeyPress=true;}};Row(label,t,text);
    }
    private void Options(string label,string[] values,int selected,Action<int> set)
    {
        var combo=new NoWheelComboBox{DropDownStyle=ComboBoxStyle.DropDownList};combo.Items.AddRange(values);
        combo.SelectedIndex=Math.Clamp(selected,0,values.Length-1);combo.SelectedIndexChanged+=(_,_)=>{var index=combo.SelectedIndex;Apply(label,()=>set(index));};Row(label,combo);
    }
    private void ResourcePicker(ResourceType kind)
    {
        var resources=package.ResourceRequests.Where(r=>r.Type==kind || current.Type==ObjectType.MultiImage && r.Type==ResourceType.MultiImage).ToList();
        var combo=new NoWheelComboBox{DropDownStyle=ComboBoxStyle.DropDownList};combo.Items.Add(EditorStrings.T("（无）","(None)"));
        foreach(var r in resources)combo.Items.Add($"{r.Name??EditorStrings.T("未命名","Unnamed")} · 0x{r.ID:X8}");
        combo.SelectedIndex=resources.IndexOf(current.ResourceRequest)+1;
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
        var request=current?.ResourceRequest;
        TextureLookupResult resolution=null;
        string fallbackPath=null,simpleStatus=null,simpleDetail=null;
        try
        {
            resolution=TextureResolver?.Resolve(request);
            if(resolution==null)
            {
                fallbackPath=FindLooseTexturePath(request);
                if(fallbackPath!=null){simpleStatus=EditorStrings.T("松散 PNG","Loose PNG");simpleDetail=fallbackPath;}
                else {simpleStatus=EditorStrings.T("未找到","Not found");simpleDetail=EditorStrings.T("未找到贴图","Texture not found");}
            }
        }
        catch(IOException error){simpleStatus=EditorStrings.T("贴图读取失败","Failed to read the texture");simpleDetail=error.Message;}
        catch(ArgumentException error){simpleStatus=EditorStrings.T("贴图读取失败","Failed to read the texture");simpleDetail=error.Message;}
        catch(Exception error){simpleStatus=EditorStrings.T("贴图错误","Texture error");simpleDetail=error.Message;}

        AddTextureSourceRow(request,resolution,fallbackPath,simpleStatus);
        AddTexturePreviewRow(request,resolution,fallbackPath,simpleStatus);
        AddTextureDetailsRow(request,resolution,fallbackPath,simpleStatus,simpleDetail);
    }

    private string FindLooseTexturePath(ResourceRequest request)
    {
        if(request==null || !Directory.Exists(textureDirectory))return null;
        var name=Path.GetFileNameWithoutExtension((request.Name??"").Replace('\\','/'));
        return Directory.EnumerateFiles(textureDirectory,"*.png").FirstOrDefault(f=>
            string.Equals(Path.GetFileNameWithoutExtension(f),name,StringComparison.OrdinalIgnoreCase) ||
            f.Contains($"(0x{request.ID:X8})",StringComparison.OrdinalIgnoreCase));
    }

    private void AddTextureSourceRow(ResourceRequest request,TextureLookupResult resolution,
        string fallbackPath,string simpleStatus)
    {
        var value=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty};
        value.Controls.Add(new Label{Text=TextureSourceLabel(resolution,fallbackPath,simpleStatus),
            AutoSize=true,Margin=new Padding(0,3,8,0)});
        if(CanViewTextureSource)
        {
            var button=new Button{Text=EditorStrings.T("查看来源…","View source…"),AutoSize=true,Enabled=request!=null,Tag=request,
                Margin=new Padding(0,0,0,0)};
            button.Click+=(_,_)=>{if(button.Tag is ResourceRequest r)TextureSourceRequested?.Invoke(current,r);};
            value.Controls.Add(button);
        }
        Row(EditorStrings.T("来源","Source"),value);
    }

    private void AddTexturePreviewRow(ResourceRequest request,TextureLookupResult resolution,
        string fallbackPath,string simpleStatus)
    {
        var card=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=2,Margin=Padding.Empty};
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,LogicalToDeviceUnits(170)));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));

        var header=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=false,Margin=new Padding(0,0,0,4)};
        header.Controls.Add(new Label{Text=EditorStrings.T("当前贴图","Current texture"),AutoSize=true,Font=sectionFont,Margin=new Padding(0,2,8,0)});
        var (badge,badgeColor)=TextureBadge(resolution,fallbackPath);
        header.Controls.Add(new Label{Text=badge,AutoSize=true,ForeColor=badgeColor,Tag=badgeColor,
            Margin=new Padding(0,2,0,0)});
        card.Controls.Add(header,0,0);card.SetColumnSpan(header,2);

        var picture=new PictureBox{Dock=DockStyle.Fill,Height=LogicalToDeviceUnits(112),
            SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.FromArgb(210,210,210),
            BackgroundImage=PreviewBackground.Checkerboard,BackgroundImageLayout=ImageLayout.Tile,
            BorderStyle=BorderStyle.FixedSingle,Margin=new Padding(0,0,8,0)};
        var image=LoadTextureImage(resolution,fallbackPath);
        if(image!=null) picture.Image=image;
        picture.Disposed+=(_,_)=>picture.Image?.Dispose();

        var side=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,FlowDirection=FlowDirection.TopDown,
            WrapContents=false,Margin=Padding.Empty};
        if(CanViewTextureSource)
        {
            var replace=new Button{Text=EditorStrings.T("替换贴图…","Replace texture…"),AutoSize=true,Enabled=request!=null,Tag=request,
                Margin=new Padding(0,0,0,6)};
            replace.Click+=(_,_)=>{if(replace.Tag is ResourceRequest r)TextureReplaceRequested?.Invoke(current,r);};
            side.Controls.Add(replace);
        }
        var size=TextureSize(resolution,fallbackPath);
        if(size!=null)
            side.Controls.Add(new Label{Text=$"{size.Value.Width} × {size.Value.Height}",AutoSize=true,
                ForeColor=EditorTheme.Muted,Tag=EditorTheme.Muted,Margin=new Padding(0,0,0,4)});
        var textureName=resolution?.Entry?.Name ?? resolution?.SourceTexture ?? request?.Name;
        if(!string.IsNullOrWhiteSpace(textureName))
            side.Controls.Add(new Label{Text=textureName,AutoSize=true,MaximumSize=new Size(240,0),
                ForeColor=EditorTheme.Muted,Tag=EditorTheme.Muted,Margin=new Padding(0,0,0,2)});
        var compression=resolution?.Entry?.Compression ??
                        (resolution?.IsProjectOverride==true
                            ? resolution.InputKind==TextureInputKind.Dds
                                ? $"DDS {resolution.Format} · {resolution.MipCount} mip"
                                : EditorStrings.T("PNG（工程覆盖）","PNG (project override)")
                            : resolution?.IsFound==true || fallbackPath!=null ? "PNG" : null);
        if(!string.IsNullOrWhiteSpace(compression))
            side.Controls.Add(new Label{Text=compression,AutoSize=true,MaximumSize=new Size(240,0),
                ForeColor=EditorTheme.Muted,Tag=EditorTheme.Muted,Margin=new Padding(0,0,0,4)});
        if(!string.IsNullOrWhiteSpace(simpleStatus) && resolution?.IsFound != true)
            side.Controls.Add(new Label{Text=simpleStatus,AutoSize=true,MaximumSize=new Size(240,0),
                ForeColor=Color.Firebrick,Tag=Color.Firebrick,Margin=new Padding(0,0,0,2)});
        card.Controls.Add(picture,0,1);card.Controls.Add(side,1,1);
        FullRow(card);
    }

    private void AddTextureDetailsRow(ResourceRequest request,TextureLookupResult resolution,
        string fallbackPath,string simpleStatus,string simpleDetail)
    {
        var link=new LinkLabel{Text=EditorStrings.T("▸ 贴图详细信息","▸ Texture details"),AutoSize=true,LinkBehavior=LinkBehavior.NeverUnderline,
            LinkColor=EditorTheme.Accent,ActiveLinkColor=EditorTheme.Accent,Margin=new Padding(0,4,0,2)};
        var panel=new Panel{Dock=DockStyle.Fill,AutoSize=true,Visible=false,Margin=new Padding(0,0,0,4)};
        var details=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=1,Margin=Padding.Empty};
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));

        var title=new Label{Text=EditorStrings.T("技术信息","Technical information"),AutoSize=true,Font=sectionFont,Margin=new Padding(0,2,0,6)};
        details.Controls.Add(title,0,0);
        var summary=string.Format(EditorStrings.T("FNG：{0}\r\n请求：{1} · 0x{2:X8}","FNG: {0}\r\nRequest: {1} · 0x{2:X8}"),
            package?.Name ?? EditorStrings.T("（未知）","(unknown)"),
            request?.Name ?? EditorStrings.T("（未设置）","(not set)"),request?.ID ?? 0);
        details.Controls.Add(new Label{Text=summary,AutoSize=true,MaximumSize=new Size(Math.Max(240,common.ClientSize.Width-40),0),
            Margin=new Padding(0,0,0,6)},0,1);
        Control status;
        if(resolution!=null)
            status=BuildTextureStatusPanel(resolution);
        else
            status=BuildSimpleTextureStatus(simpleStatus??EditorStrings.T("未找到","Not found"),simpleDetail,fallbackPath,
                string.Equals(simpleStatus,EditorStrings.T("松散 PNG","Loose PNG"),StringComparison.Ordinal) ? Color.ForestGreen : Color.Firebrick);
        status.Dock=DockStyle.Top;
        details.Controls.Add(status,0,2);
        panel.Controls.Add(details);
        link.LinkClicked+=(_,_)=>
        {
            panel.Visible=!panel.Visible;
            link.Text=panel.Visible?EditorStrings.T("▾ 贴图详细信息","▾ Texture details"):EditorStrings.T("▸ 贴图详细信息","▸ Texture details");
            table.PerformLayout();
        };
        FullRow(link);
        FullRow(panel);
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

    private static (int Width,int Height)? TextureSize(TextureLookupResult resolution,string fallbackPath)
    {
        if(resolution?.Entry is { } entry)return (entry.Width,entry.Height);
        if(resolution!=null && resolution.Width>0 && resolution.Height>0)return (resolution.Width,resolution.Height);
        if(resolution?.PngData is {Length:>0} bytes)return TryGetImageSize(bytes);
        if(!string.IsNullOrWhiteSpace(fallbackPath))
        {
            try
            {
                using var image=System.Drawing.Image.FromFile(fallbackPath);
                return (image.Width,image.Height);
            }
            catch(Exception){}
        }
        return null;
    }

    private static (int Width,int Height)? TryGetImageSize(byte[] bytes)
    {
        try
        {
            using var stream=new MemoryStream(bytes,writable:false);
            using var image=System.Drawing.Image.FromStream(stream);
            return (image.Width,image.Height);
        }
        catch(Exception){return null;}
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
