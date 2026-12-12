using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;
using FEngRender.Data;

namespace FEngViewer;

public enum CanvasTool { Select, Move, Scale, Rotate, Pan, BoxSelect }

public partial class GLRenderControl
{
    private const int MoveAxisLength = 46;
    private const int BatchRotationRadius = 42;
    private float _zoom = 1;
    private PointF _pan;
    private bool _fit = true;
    private bool _panning, _dragging, _dragArmed;
    private Point _mouseStart;
    private PointF _panStart;
    private Vector3 _dragPosition;
    private Vector3 _dragPivot;
    private Quaternion _dragRotation;
    private Vector2 _startVector;
    private Matrix4x4 _dragInverse;
    private string _handle;
    private bool _transformingSelection;
    private RenderTreeNode _batchDragAnchor;
    private CanvasSelectionTransform _batchTransform;
    private PointF? _batchHandlePivot;
    private RectangleF _batchScaleBounds;
    private Vector2 _batchDragPivot;
    private readonly Stopwatch _previewClock = new();
    private int _pausedTime;
    private IObject<ObjectData> _previewObject;
    private uint? _previewScript;
    private PackageAnimationPreview _packagePreview;
    private DraftAnimationPreview _draftPreview;
    private sealed record DraftAnimationPreview(uint SourceId, int Duration, ScriptTracks Tracks)
    {
        public Dictionary<IObject<ObjectData>, ScriptPreviewFrame> Frames { get; } = new(ReferenceEqualityComparer.Instance);
    }
    private List<RenderTreeNode> _lastHits = new();
    private Point _lastHitPoint;
    private int _hitIndex;
    private CanvasTool _tool = CanvasTool.Move;
    public CanvasTool Tool
    {
        get => _tool;
        set
        {
            if (_tool == value) return;
            _tool = value;
            _batchHandlePivot = null;
            RequestFrame();
        }
    }
    public RenderTreeNode HoveredNode { get; private set; }
    private bool _showGrid, _showOutlines, _showNames, _showGroups;
    public bool ShowGrid { get => _showGrid; set { _showGrid = value; RequestFrame(); } }
    public bool ShowOutlines { get => _showOutlines; set { _showOutlines = value; RequestFrame(); } }
    public bool ShowNames { get => _showNames; set { _showNames = value; RequestFrame(); } }
    public bool ShowGroups { get => _showGroups; set { _showGroups = value; RequestFrame(); } }
    public bool IsDragging => _dragging;
    /// <summary>Workspace browsing allows navigation, but never object picking or model mutations.</summary>
    public bool ReadOnly { get; set; }
    public float Zoom => _fit ? Math.Max(0.001f, _previewViewport.Height / 480f) : _zoom;
    public PointF Pan => _pan;
    public bool Fit => _fit;
    public bool PreviewPlaying => _previewClock.IsRunning;
    public bool PackagePreviewActive => _packagePreview!=null;
    public int PackagePreviewObjectCount => _packagePreview?.ObjectCount??0;
    public bool IsPreviewOf(IObject<ObjectData> obj,uint id)=>ReferenceEquals(_previewObject,obj)&&_previewScript==id;
    internal IReadOnlyList<RenderTreeNode> SelectedObjects => _selectedObjects;
    internal event Action<IReadOnlyList<RenderTreeNode>> ObjectSelectionChanged;
    internal event Action<Point> CanvasContextRequested;
    public event Action<IObject<ObjectData>, bool> TransformFinished;
    public event Action TransformUpdated;
    public event Action<string> EditorStatus;
    public event Action PreviewStateChanged;

    public void SetView(float zoom, PointF pan, bool fit)
    { _fit = fit; _zoom = Math.Clamp(zoom, 0.1f, 8f); _pan = pan; PreviewViewportChanged?.Invoke(this, EventArgs.Empty); RequestFrame(); }
    public void FitToWindow() => SetView(1, PointF.Empty, true);
    public void SetZoom(float value, Point? focus = null)
    {
        var p = focus ?? new Point(_previewViewport.Left + _previewViewport.Width/2, _previewViewport.Top + _previewViewport.Height/2);
        var before = ScreenToLogical(p);
        _fit = false; _zoom = Math.Clamp(value,0.1f,8f);
        _pan = new PointF(p.X - (_previewViewport.Left + _previewViewport.Width/2f) - (before.X-320)*_zoom,
            p.Y - (_previewViewport.Top + _previewViewport.Height/2f) - (before.Y-240)*_zoom);
        PreviewViewportChanged?.Invoke(this,EventArgs.Empty);
        RequestFrame();
    }
    public PointF LogicalToScreen(PointF p) => new(
        _previewViewport.Left+_previewViewport.Width/2f+_pan.X+(p.X-320)*Zoom,
        _previewViewport.Top+_previewViewport.Height/2f+_pan.Y+(p.Y-240)*Zoom);
    public PointF FeToScreen(PointF p) => LogicalToScreen(new PointF(p.X+320,p.Y+240));
    public PointF ScreenToFe(Point p) => ScreenToFe((PointF)p);
    private PointF ScreenToFe(PointF p) { var v=ScreenToLogical(p); return new PointF(v.X-320,v.Y-240); }
    public void StartPreview(IObject<ObjectData> obj, uint id)
    { CancelInteraction(); _draftPreview=null; _packagePreview=null; _previewObject=obj; _previewScript=id; _pausedTime=0; _previewClock.Restart(); UpdatePreviewPlayback(); }
    internal void StartDraftPreview(IObject<ObjectData> obj, ScriptTracks tracks, uint sourceId, int duration)
    {
        CancelInteraction();
        _packagePreview = null;
        _previewObject = obj;
        _previewScript = null;
        _draftPreview = new DraftAnimationPreview(sourceId, duration, tracks);
        _pausedTime = 0;
        _previewClock.Restart();
        UpdatePreviewPlayback();
    }
    public void StartPackagePreview(Package package)
    {
        CancelInteraction();ResetPreview();
        if(package==null)return;
        var preview=new PackageAnimationPreview(package);
        if(preview.ObjectCount==0)
        {EditorStatus?.Invoke(EditorStrings.T("当前 FNG 没有可自动播放的展示动画，保持初始布局。","This FNG has no showcase animation to play automatically; keeping the initial layout."));return;}
        if (SelectedObjects.Count > 0) SetObjectSelection(Array.Empty<RenderTreeNode>(), notify: true);
        _packagePreview=preview;_previewClock.Restart();
        EditorStatus?.Invoke(string.Format(EditorStrings.T("全体动画预览：{0} 个对象，30 秒后回到初始布局。","Previewing all animations: {0} objects; returning to the initial layout after 30 seconds."),preview.ObjectCount));
        UpdatePreviewPlayback();
    }
    public void PausePreview()
    { if (_previewClock.IsRunning) { _pausedTime+=(int)_previewClock.ElapsedMilliseconds; _previewClock.Reset(); UpdatePreviewPlayback(); } }
    public void ResumePreview()
    { if ((_previewScript.HasValue || _packagePreview!=null || _draftPreview!=null) && !_previewClock.IsRunning) {_previewClock.Start();UpdatePreviewPlayback();} }
    public void ResetPreview()
    {
        ClearBoxGesture();
        var hadPreview=_packagePreview!=null || _previewScript.HasValue || _draftPreview!=null;
        _previewClock.Reset(); _pausedTime=0; _previewObject=null; _previewScript=null; _packagePreview=null; _draftPreview=null;
        if(_renderer!=null){_renderer.PreviewFrames=null;_renderer.PreviewObject=null;_renderer.PreviewScript=null;}
        PrepareLayout();
        if(hadPreview)UpdatePreviewPlayback();
    }
    internal PreviewPlaybackState CapturePreviewState() => _previewScript.HasValue || _packagePreview != null
        ? new PreviewPlaybackState
        {
            ObjectGuid = _previewObject?.Guid, ScriptId = _previewScript, WholePackage = _packagePreview != null,
            Elapsed = _pausedTime + (int)_previewClock.ElapsedMilliseconds, Playing = PreviewPlaying
        } : null;

    internal void RestorePreviewState(Package package, PreviewPlaybackState state)
    {
        if (state == null) return;
        if (state.WholePackage) StartPackagePreview(package);
        else
        {
            var obj = package.Objects.FirstOrDefault(o => o.Guid == state.ObjectGuid);
            if (obj == null || !state.ScriptId.HasValue || !obj.GetScripts().Any(s => s.Id == state.ScriptId)) return;
            StartPreview(obj, state.ScriptId.Value);
        }
        _pausedTime = state.Elapsed;
        _previewClock.Reset();
        if (state.Playing) _previewClock.Start();
        UpdatePreviewPlayback();
    }
    private void UpdatePreviewPlayback()
    {
        _previewFrameTimer.Enabled = PreviewPlaying;
        RequestFrame();
        PreviewStateChanged?.Invoke();
    }
    public void PrepareLayout() { RenderGeometry.Prepare(_renderTree); RequestFrame(); }

    private void InitializeEditorInput()
    {
        openglControl1.MouseDown += EditorMouseDown;
        openglControl1.MouseMove += EditorMouseMove;
        openglControl1.MouseUp += EditorMouseUp;
        openglControl1.MouseLeave += (_,_) => { HoveredNode=null; RequestFrame(); };
        openglControl1.MouseWheel += (_,e) => { if (!_dragging && !_boxStart.HasValue) SetZoom(Zoom * (e.Delta>0?1.15f:1/1.15f),e.Location); };
        openglControl1.MouseCaptureChanged += (_,_) => { if (!openglControl1.Capture) CancelPointerInteraction(); };
        openglControl1.KeyDown += EditorKeyDown;
        openglControl1.TabStop=true;
    }
    public void CancelInteraction()
    {
        ClearBoxGesture();
        CancelPointerInteraction();
    }

    internal void CancelEditorInput()
    {
        var clearSelection = !_dragArmed && !_boxStart.HasValue && !_panning;
        CancelInteraction();
        if (clearSelection) SetObjectSelection(Array.Empty<RenderTreeNode>(), notify: true);
    }

    private void CancelPointerInteraction()
    {
        if (_boxStart.HasValue) ClearBoxGesture();
        if (_dragging)
        {
            _dragging=false;
            TransformFinished?.Invoke(SelectedNode?.GetObject(),false);
        }
        _panning=false;
        _dragArmed=false;
        _transformingSelection = false;
        _batchDragAnchor = null;
        _batchTransform = null;
        openglControl1.Capture=false;
        PrepareLayout();
    }
    private bool CanTransform(RenderTreeNode node, string handle)
    {
        if (node == null) return false;
        if(node.GetObject().Type is not (ObjectType.Image or ObjectType.ColoredImage or ObjectType.MultiImage or ObjectType.SimpleImage or ObjectType.String or ObjectType.Group))
        {EditorStatus?.Invoke(EditorStrings.T("此类型暂不支持画布变换，请使用高级属性。","Canvas transforms are not supported for this object type; use the advanced properties."));return false;}
        if (node.GetObject().Flags.HasFlag(ObjectFlags.ObjectLocked)) { EditorStatus?.Invoke(EditorStrings.T("对象已锁定","Object is locked")); return false; }
        if (node.PoseError != null) { EditorStatus?.Invoke(EditorStrings.T("轨道无法求值：","Tracks cannot be evaluated: ")+node.PoseError); return false; }
        if (!RenderGeometry.TryParentPlaneInverse(node,out _))
        { EditorStatus?.Invoke(EditorStrings.T("父变换或尺寸不可逆，无法在画布变换","The parent transform or size is not invertible; the canvas cannot transform this object")); return false; }
        if(handle.StartsWith("scale") && (Math.Abs(node.EvaluatedData.Size.X)<0.000001f || Math.Abs(node.EvaluatedData.Size.Y)<0.000001f))
        {EditorStatus?.Invoke(EditorStrings.T("零尺寸轴无法按比例缩放，请检查高级属性。","An axis with zero size cannot be scaled proportionally; check the advanced properties."));return false;}
        var rot=node.EvaluatedData.Rotation;
        var parent=node.ParentTransform;
        if((handle.StartsWith("scale") || handle=="rotate") && (Math.Abs(rot.X)>0.0001f || Math.Abs(rot.Y)>0.0001f ||
            Math.Abs(parent.M13)>0.0001f || Math.Abs(parent.M23)>0.0001f || Math.Abs(parent.M31)>0.0001f || Math.Abs(parent.M32)>0.0001f))
        {EditorStatus?.Invoke(EditorStrings.T("三维倾斜姿态请使用高级属性；画布手柄仅编辑二维旋转与缩放。","Use the advanced properties for tilted 3D poses; canvas handles only edit 2D rotation and scale."));return false;}
        return true;
    }
    private PointF PivotPoint(RenderTreeNode node)
    {
        var d=node.EvaluatedData;
        var p=Vector3.Transform(d.Position+d.Pivot,node.ParentTransform);
        return new PointF(p.X,p.Y);
    }
    private PointF[] HandlePoints(RenderTreeNode node)
    {
        var p=RenderGeometry.Polygon(node).Select(FeToScreen).ToArray();
        if(p.Length!=4)return Array.Empty<PointF>();
        return p.Concat(Enumerable.Range(0,4).Select(i=>new PointF((p[i].X+p[(i+1)%4].X)/2,(p[i].Y+p[(i+1)%4].Y)/2))).ToArray();
    }
    private string HitHandle(Point p)
    {
        if (SelectedNode==null || Tool==CanvasTool.Pan) return null;
        var handles=HandlePoints(SelectedNode);
        if (Distance(RotationHandlePoint(SelectedNode),p)<9) return "rotate";
        var pivot=FeToScreen(PivotPoint(SelectedNode));
        if (Tool==CanvasTool.Rotate && Math.Abs(Distance(pivot,p)-40)<8) return "rotate";
        for(var i=0;i<handles.Length;i++) if (Distance(handles[i],p)<8) return "scale"+i;
        return Tool is CanvasTool.Move or CanvasTool.Select ? HitMoveHandle(pivot, p) : null;
    }

    private static string HitMoveHandle(PointF pivot, Point location)
    {
        var x = location.X - pivot.X;
        var y = location.Y - pivot.Y;
        if (Distance(pivot, location) < 9) return "move";
        if (Math.Abs(y) < 7 && x >= 9 && x <= MoveAxisLength + 3) return "x";
        if (Math.Abs(x) < 7 && y >= 9 && y <= MoveAxisLength + 3) return "y";
        return null;
    }

    private bool ShowsBatchHandles => !ReadOnly && SelectedObjects.Count > 1 && !_boxStart.HasValue &&
        Tool != CanvasTool.Pan;

    private string HitBatchHandle(Point location)
    {
        if (!ShowsBatchHandles || _batchHandlePivot is not { } pivot) return null;
        if (Tool == CanvasTool.Rotate)
            return Math.Abs(Distance(pivot, location) - BatchRotationRadius) < 8 ? "rotate" : null;
        if (Tool != CanvasTool.Scale) return HitMoveHandle(pivot, location);
        var corners = RenderGeometry.Corners(_batchScaleBounds);
        for (var i = 0; i < corners.Length; i++)
            if (Distance(corners[i], location) < 9) return "scale" + i;
        return null;
    }

    private static Cursor BatchHandleCursor(string handle) => handle switch
    {
        "x" => Cursors.SizeWE,
        "y" => Cursors.SizeNS,
        "scale0" or "scale2" => Cursors.SizeNWSE,
        "scale1" or "scale3" => Cursors.SizeNESW,
        "rotate" => Cursors.Cross,
        _ => Cursors.SizeAll
    };
    private PointF RotationHandlePoint(RenderTreeNode node)
    {
        var p=HandlePoints(node);
        if(p.Length<4) { var pivot=FeToScreen(PivotPoint(node)); return new PointF(pivot.X,pivot.Y-60); }
        var center=new PointF(p.Take(4).Average(v=>v.X),p.Take(4).Average(v=>v.Y));
        var top=new PointF((p[0].X+p[1].X)/2,(p[0].Y+p[1].Y)/2);
        var length=Distance(center,top);
        return length<0.001f?new PointF(top.X,top.Y-26):
            new PointF(top.X+(top.X-center.X)*26/length,top.Y+(top.Y-center.Y)*26/length);
    }
    private IEnumerable<RenderTreeNode> PickableNodes()
    {
        // Reverse the exact painter order, including equal-Z ordering. Children take priority
        // over group bounds.
        return RenderTree.GetAllTreeNodesForRendering(_renderTree).OrderByDescending(n=>n.GetZ())
            .Reverse().Where(n=>n.BlendedColor.Alpha>0).OrderBy(n=>n is RenderTreeGroup?1:0);
    }

    private List<RenderTreeNode> HitObjects(Point location)
    {
        if(_renderTree==null || !SurfaceBounds.Contains(location)) return new();
        var fe=ScreenToFe(location);
        return PickableNodes().Where(n=>RenderGeometry.Contains(n,fe)).ToList();
    }

    internal void SetObjectSelection(IEnumerable<RenderTreeNode> nodes, bool notify = false)
    {
        var selection = nodes.Where(node => node != null).Distinct().ToArray();
        if (!_selectedObjects.SequenceEqual(selection))
        {
            if (BatchPivot.HasValue && !_selectedObjects.Select(node => node.GetObject().Guid)
                .SequenceEqual(selection.Select(node => node.GetObject().Guid)))
                BatchPivot = null;
            _selectedObjects = selection;
            _batchHandlePivot = null;
            RequestFrame();
        }
        if (notify) ObjectSelectionChanged?.Invoke(_selectedObjects);
    }

    private void ToggleObjectAt(Point location)
    {
        var hit = HitObjects(location).FirstOrDefault();
        if (hit == null) return;
        SetObjectSelection(SelectedObjects.Contains(hit)
            ? SelectedObjects.Where(node => node != hit) : SelectedObjects.Append(hit), notify: true);
    }

    private RenderTreeNode PickPoint(Point location)
    {
        var hits = HitObjects(location);
        if ((ModifierKeys & Keys.Alt) != 0 && Distance(_lastHitPoint, location) < 5 &&
            hits.Select(n => n.GetObject()).SequenceEqual(_lastHits.Select(n => n.GetObject()))) _hitIndex++;
        else _hitIndex = 0;
        _lastHitPoint = location;
        _lastHits = hits;
        var hit = hits.Count == 0 ? null : hits[_hitIndex % hits.Count];
        SetObjectSelection(new[] { hit }, notify: true);
        return hit;
    }
    private static float Distance(PointF a,PointF b) => MathF.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    private void EditorMouseDown(object sender,MouseEventArgs e)
    {
        openglControl1.Focus();
        if (_boxStart.HasValue || _panning || _dragArmed) return;
        if (e.Button==MouseButtons.Middle || e.Button==MouseButtons.Left && (ReadOnly || Tool==CanvasTool.Pan))
        { _panning=true; _mouseStart=e.Location; _panStart=_pan; HoveredNode=null; openglControl1.Cursor=Cursors.Hand; openglControl1.Capture=true; return; }
        if(e.Button!=MouseButtons.Left || _renderTree==null) return;
        if (!SurfaceBounds.Contains(e.Location))
        {
            SetObjectSelection(Array.Empty<RenderTreeNode>(), notify: true);
            return;
        }
        HoveredNode=null;
        var shift = (ModifierKeys & Keys.Shift) != 0;
        if ((ModifierKeys & Keys.Alt) == 0 && HitBatchHandle(e.Location) is { } batchHandle &&
            (!shift || batchHandle == "rotate"))
        {
            var pivot = ScreenToFe(_batchHandlePivot.Value);
            ResetPreview();
            _batchDragPivot = new Vector2(pivot.X, pivot.Y);
            ArmBatchTransform(e.Location, batchHandle);
            return;
        }
        if (Tool == CanvasTool.BoxSelect)
        {
            BeginBoxSelection(e.Location, shift);
            return;
        }
        if (shift)
        {
            ToggleObjectAt(e.Location);
            ResetPreview();
            return;
        }
        if(PackagePreviewActive)
        {
            // Select the layer at its displayed animated location before returning to INIT.
            // The first click enters editing; a following drag starts from the stable layout.
            var animatedHit=HitObjects(e.Location).FirstOrDefault();
            ResetPreview();SetObjectSelection(new[] { animatedHit }, notify: true);return;
        }
        ResetPreview();
        if (SelectedObjects.Count > 1 && Tool is (CanvasTool.Select or CanvasTool.Move) &&
            (ModifierKeys & Keys.Alt) == 0)
        {
            var hit = HitObjects(e.Location).FirstOrDefault();
            if (hit != null && HitBelongsToSelection(hit))
            {
                ArmBatchTransform(e.Location, "move", hit);
                return;
            }
        }
        var handle=HitHandle(e.Location);
        var fe=ScreenToFe(e.Location);
        if (handle==null)
        {
            var hit=PickPoint(e.Location);
            if ((ModifierKeys & Keys.Alt)!=0 || hit==null) return;
            handle="move";
        }
        if(handle==null || !CanTransform(SelectedNode,handle)) return;
        var node=SelectedNode;
        _dragPosition=node.EvaluatedData.Position; _dragRotation=node.EvaluatedData.Rotation;
        _dragPivot=node.EvaluatedData.Pivot;
        _handle=handle; _mouseStart=e.Location;
        RenderGeometry.TryParentPlaneInverse(node,out _dragInverse);
        var local=Vector3.Transform(new Vector3(fe.X,fe.Y,0),_dragInverse);
        _startVector=new Vector2(local.X-_dragPosition.X-node.EvaluatedData.Pivot.X,
            local.Y-_dragPosition.Y-node.EvaluatedData.Pivot.Y);
        _dragArmed=true; openglControl1.Capture=true;
    }

    private void ArmBatchTransform(Point origin, string handle, RenderTreeNode hit = null)
    {
        _transformingSelection = true;
        _batchDragAnchor = hit;
        _handle = handle;
        _mouseStart = origin;
        _dragArmed = true;
        openglControl1.Cursor = BatchHandleCursor(handle);
        openglControl1.Capture = true;
    }

    private bool HitBelongsToSelection(RenderTreeNode hit)
    {
        for (var obj = hit.GetObject(); obj != null; obj = obj.Parent)
            if (SelectedObjects.Any(node => ReferenceEquals(node.GetObject(), obj))) return true;
        return false;
    }
    private void EditorMouseMove(object sender,MouseEventArgs e)
    {
        if(_panning)
        { _pan=new PointF(_panStart.X+e.X-_mouseStart.X,_panStart.Y+e.Y-_mouseStart.Y); PreviewViewportChanged?.Invoke(this,EventArgs.Empty); RequestFrame(); return; }
        if (ReadOnly) { HoveredNode=null; openglControl1.Cursor=Cursors.Hand; return; }
        if (Tool == CanvasTool.BoxSelect && !_transformingSelection)
        {
            if (_boxStart.HasValue) UpdateBoxSelection(e.Location);
            var batchHandle = HitBatchHandle(e.Location);
            openglControl1.Cursor = batchHandle == null ? Cursors.Cross : BatchHandleCursor(batchHandle);
            return;
        }
        // Mouse-down arms the gesture and mouse-up or capture loss disarms it.
        if (_dragArmed && !_dragging && openglControl1.Capture)
        {
            var threshold=SystemInformation.DragSize;
            _dragging=Math.Abs(e.X-_mouseStart.X)>=Math.Max(3,threshold.Width/2) ||
                Math.Abs(e.Y-_mouseStart.Y)>=Math.Max(3,threshold.Height/2);
        }
        if (_transformingSelection)
        {
            if (_dragging) TransformSelectionDrag(e.Location);
            return;
        }
        if(!_dragging || SelectedNode==null)
        {
            if(_dragArmed) return;
            if (HitBatchHandle(e.Location) is { } batchHandle)
            {
                if (HoveredNode != null) { HoveredNode = null; RequestFrame(); }
                openglControl1.Cursor = BatchHandleCursor(batchHandle);
                return;
            }
            var h=HitHandle(e.Location);
            var hover=Tool==CanvasTool.Pan?null:h!=null?SelectedNode:HitObjects(e.Location).FirstOrDefault();
            if(!ReferenceEquals(hover,HoveredNode)) { HoveredNode=hover; RequestFrame(); }
            openglControl1.Cursor=Tool==CanvasTool.Pan?Cursors.Hand:h=="rotate"?Cursors.Cross:
                h!=null?Cursors.SizeAll:hover!=null?Cursors.Hand:Cursors.Default;
            return;
        }
        // Recreate the pending frame from the transaction's original model, never accumulate rounding drift.
        TransformFinished?.Invoke(SelectedNode.GetObject(),false);
        var obj=SelectedNode.GetObject();
        try
        {
            var fe=ScreenToFe(e.Location);
            var local=Vector3.Transform(new Vector3(fe.X,fe.Y,0),_dragInverse);
            var pivot=_dragPivot;
            var v=new Vector2(local.X-_dragPosition.X-pivot.X,local.Y-_dragPosition.Y-pivot.Y);
            if(_handle is "move" or "x" or "y")
            {
                var start=ScreenToFe(_mouseStart);
                var delta=Vector3.TransformNormal(new Vector3(fe.X-start.X,fe.Y-start.Y,0),_dragInverse);
                if(_handle=="x") delta.Y=0; if(_handle=="y") delta.X=0;
                delta.Z=0; ObjectPropertyEditing.SetPosition(obj,obj.Data.Position+delta);
            }
            else if(_handle=="rotate")
            {
                var a=MathF.Atan2(v.Y,v.X)-MathF.Atan2(_startVector.Y,_startVector.X);
                if((ModifierKeys & Keys.Shift)!=0) a=MathF.Round(a/(MathF.PI/12))*(MathF.PI/12);
                ObjectPropertyEditing.Rotate(obj,Quaternion.CreateFromAxisAngle(Vector3.UnitZ,a));
            }
            else
            {
                var inverseRot=Quaternion.Inverse(_dragRotation);
                var a=Vector3.Transform(new Vector3(_startVector,0),inverseRot);
                var b=Vector3.Transform(new Vector3(v,0),inverseRot);
                var index=int.Parse(_handle[5..]);
                float x=Math.Abs(a.X)<0.0001f?1:b.X/a.X, y=Math.Abs(a.Y)<0.0001f?1:b.Y/a.Y;
                if(index<4) { var f=Math.Abs(x-1)>Math.Abs(y-1)?x:y; x=y=f; }
                else if(index is 4 or 6) x=1; else y=1;
                ObjectPropertyEditing.Scale(obj,new Vector3(Math.Clamp(x,0.001f,1000),Math.Clamp(y,0.001f,1000),1));
            }
            PrepareLayout(); TransformUpdated?.Invoke();
        }
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException)
        { EditorStatus?.Invoke(ex.Message); }
    }
    private void TransformSelectionDrag(Point location)
    {
        try
        {
            _batchTransform ??= new CanvasSelectionTransform(SelectedObjects, Tool);
            TransformFinished?.Invoke(null, false);
            var from = ScreenToFe(_mouseStart);
            var to = ScreenToFe(location);
            var start = new Vector2(from.X, from.Y) - _batchDragPivot;
            var end = new Vector2(to.X, to.Y) - _batchDragPivot;
            switch (Tool)
            {
                case CanvasTool.Scale:
                    var factor = Vector2.Dot(end, start) / start.LengthSquared();
                    _batchTransform.Scale(_batchEffectPivot, Math.Clamp(factor, 0.001f, 1000));
                    break;
                case CanvasTool.Rotate:
                    var cross = start.X * end.Y - start.Y * end.X;
                    var angle = MathF.Atan2(cross, Vector2.Dot(start, end));
                    if ((ModifierKeys & Keys.Shift) != 0)
                        angle = MathF.Round(angle / (MathF.PI / 12)) * (MathF.PI / 12);
                    _batchTransform.Rotate(_batchEffectPivot, angle);
                    break;
                default:
                    _batchTransform.Translate(new Vector2(_handle == "y" ? 0 : to.X - from.X,
                        _handle == "x" ? 0 : to.Y - from.Y));
                    break;
            }
            PrepareLayout();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            CancelPointerInteraction();
            EditorStatus?.Invoke(error.Message);
        }
    }

    private void EditorMouseUp(object sender,MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            if (!_boxStart.HasValue && !_dragArmed && !_panning)
                CanvasContextRequested?.Invoke(new Point(e.X + openglControl1.Left, e.Y + openglControl1.Top));
            return;
        }
        if (_boxStart.HasValue)
        {
            if (e.Button == MouseButtons.Left) EndBoxSelection(e.Location);
            return;
        }
        if (_dragArmed && e.Button != MouseButtons.Left) return;
        var batchClick = !_dragging ? _batchDragAnchor : null;
        if(_dragging)
        {
            var obj=SelectedNode?.GetObject(); _dragging=false;
            TransformFinished?.Invoke(obj,true);
        }
        _dragArmed=false; _panning=false; openglControl1.Capture=false;
        _transformingSelection = false;
        _batchDragAnchor = null;
        _batchTransform = null;
        if (batchClick != null) SetObjectSelection(new[] { batchClick }, notify: true);
        RequestFrame();
    }
    private void EditorKeyDown(object sender,KeyEventArgs e)
    {
        if(e.KeyCode==Keys.Escape) { CancelEditorInput(); e.Handled=true; }
    }
    private void DrawEditorOverlay(Graphics graphics)
    {
        if(graphics==null) return;
        _batchHandlePivot = null;
        // SharpGL draws the scene and this overlay into the same buffered paint.
        var state=graphics.Save();
        try
        {
            if(_renderTree!=null)
            {
            graphics.IntersectClip(SurfaceBounds);
            graphics.SmoothingMode=SmoothingMode.AntiAlias;
            PointF[] ScreenPolygon(RenderTreeNode node)=>RenderGeometry.Polygon(node).Select(FeToScreen).ToArray();
            bool Valid(PointF[] points)=>points.Length>=3 && points.All(p=>float.IsFinite(p.X)&&float.IsFinite(p.Y));
            void Polygon(PointF[] points,Color color,float width=1)
            {
                if(!Valid(points)) return;
                using var pen=new Pen(color,width);graphics.DrawPolygon(pen,points);
            }
            void Line(PointF a,PointF b,Color color,float width=1)
            { using var pen=new Pen(color,width);graphics.DrawLine(pen,a,b); }
            void Circle(PointF p,float radius,Color color,bool fill=false)
            {
                var rect=new RectangleF(p.X-radius,p.Y-radius,2*radius,2*radius);
                if(fill){using var brush=new SolidBrush(color);graphics.FillEllipse(brush,rect);}
                else {using var pen=new Pen(color,2);graphics.DrawEllipse(pen,rect);}
            }
            void DrawMoveHandle(PointF pivot, int centerRadius)
            {
                void Axis(PointF end, Color color)
                {
                    using var cap = new AdjustableArrowCap(4, 5);
                    using var pen = new Pen(color, 2.5f) { CustomEndCap = cap };
                    Line(pivot, end, Color.FromArgb(220, 10, 18, 24), 5);
                    graphics.DrawLine(pen, pivot, end);
                }
                Axis(new PointF(pivot.X + MoveAxisLength, pivot.Y), Color.OrangeRed);
                Axis(new PointF(pivot.X, pivot.Y + MoveAxisLength), Color.LimeGreen);
                Circle(pivot, centerRadius + 2, Color.FromArgb(220, 10, 18, 24), true);
                Circle(pivot, centerRadius, Color.White, true);
            }
            void Highlight(RenderTreeNode node)
            {
                var p=ScreenPolygon(node);
                if(!Valid(p)) return;
                using var tint=new SolidBrush(Color.FromArgb(35,255,207,64));
                graphics.FillPolygon(tint,p);
                Polygon(p,Color.FromArgb(200,20,20,20),4);Polygon(p,Color.Gold,2);
            }
            void DrawSelected(PointF[] points)
            {
                if (!Valid(points)) return;
                using var tint = new SolidBrush(Color.FromArgb(20, 0, 191, 255));
                graphics.FillPolygon(tint, points);
                Polygon(points, Color.FromArgb(220, 10, 18, 24), 5);
                Polygon(points, Color.DeepSkyBlue, 2);
            }
            if(ShowGrid)
            {
                var left=ScreenToFe(SurfaceBounds.Location);var right=ScreenToFe(new Point(SurfaceBounds.Right,SurfaceBounds.Bottom));
                var step=Zoom<0.5f?64:16;
                for(var x=MathF.Floor(left.X/step)*step;x<=right.X;x+=step)
                    Line(FeToScreen(new PointF(x,left.Y)),FeToScreen(new PointF(x,right.Y)),Color.FromArgb(55,60,66));
                for(var y=MathF.Floor(left.Y/step)*step;y<=right.Y;y+=step)
                    Line(FeToScreen(new PointF(left.X,y)),FeToScreen(new PointF(right.X,y)),Color.FromArgb(55,60,66));
            }
            var nodes = ShowOutlines || ShowGroups || ShowNames
                ? RenderTree.GetAllTreeNodesForRendering(_renderTree).ToArray()
                : Array.Empty<RenderTreeNode>();
            if(ShowOutlines || ShowGroups)
                foreach(var n in nodes.Where(n=>ShowOutlines || n is RenderTreeGroup)) Polygon(ScreenPolygon(n),Color.SlateGray);
            DrawBoxSelection(graphics);
            var showBatchHandle = ShowsBatchHandles;
            var batchBounds = RectangleF.Empty;
            var batchUnclippedBounds = RectangleF.Empty;
            foreach (var selected in SelectedObjects)
            {
                if (ReferenceEquals(selected, SelectedNode)) continue;
                var polygon = ScreenPolygon(selected);
                if (!Valid(polygon)) continue;
                DrawSelected(polygon);
                if (showBatchHandle)
                {
                    var bounds = RenderGeometry.Bounding(polygon);
                    batchUnclippedBounds = batchUnclippedBounds.IsEmpty ? bounds : RectangleF.Union(batchUnclippedBounds, bounds);
                    var visible = RectangleF.Intersect(bounds, SurfaceBounds);
                    if (!visible.IsEmpty)
                        batchBounds = batchBounds.IsEmpty ? visible : RectangleF.Union(batchBounds, visible);
                }
            }
            if(HoveredNode!=null && !SelectedObjects.Contains(HoveredNode))
                Highlight(HoveredNode);
            if(SelectedNode!=null)
            {
                var p=ScreenPolygon(SelectedNode);
                DrawSelected(p);
                if(Tool is not (CanvasTool.Pan or CanvasTool.BoxSelect))
                {
                    foreach(var h in HandlePoints(SelectedNode))
                    {
                        var box=new RectangleF(h.X-4,h.Y-4,8,8);
                        using var fill=new SolidBrush(Color.White);using var border=new Pen(Color.DeepSkyBlue,2);
                        graphics.FillRectangle(fill,box);graphics.DrawRectangle(border,box.X,box.Y,box.Width,box.Height);
                    }
                    var pivot=FeToScreen(PivotPoint(SelectedNode));
                    if(Tool is CanvasTool.Move or CanvasTool.Select) DrawMoveHandle(pivot, 4);
                    var rotate=RotationHandlePoint(SelectedNode);
                    var top=p.Length>=4?new PointF((p[0].X+p[1].X)/2,(p[0].Y+p[1].Y)/2):pivot;
                    Line(top,rotate,Color.Gold,2);Circle(rotate,6,Color.FromArgb(24,26,30),true);Circle(rotate,6,Color.Gold);
                    if(Tool==CanvasTool.Rotate) Circle(pivot,40,Color.Gold);
                }
            }
            if(ShowNames)
                foreach(var n in nodes)
                {
                    var bounds=RenderGeometry.Bounds(n);var p=FeToScreen(new PointF(bounds.Left,bounds.Top));
                    if(SurfaceBounds.Contains(Point.Round(p)))
                    {
                        using var brush=new SolidBrush(Color.LightSkyBlue);
                        graphics.DrawString(n.GetObject().Name??$"{n.GetObject().NameHash:X8}",Font,brush,p);
                    }
                }
            if (_boxPreviewNode != null) Highlight(_boxPreviewNode);
            if (showBatchHandle)
            {
                var surface = SurfaceBounds;
                var bounds = batchBounds.IsEmpty ? new RectangleF(surface.Left + surface.Width / 2f,
                    surface.Top + surface.Height / 2f, 0, 0) : batchBounds;
                var center = _transformingSelection && Tool is (CanvasTool.Scale or CanvasTool.Rotate)
                    ? FeToScreen(new PointF(_batchDragPivot.X, _batchDragPivot.Y))
                    : new PointF(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                if (!_transformingSelection && Tool is (CanvasTool.Scale or CanvasTool.Rotate))
                {
                    var pivot = batchUnclippedBounds.IsEmpty ? GetSelectionTransformValues().Pivot :
                        GetSelectionPivot(ToCanvasPoint(batchUnclippedBounds));
                    _batchEffectPivot = pivot;
                    center = FeToScreen(new PointF(pivot.X, pivot.Y));
                }
                const int inset = 8;
                if (Tool == CanvasTool.Scale && surface.Width > 48 + 2 * inset && surface.Height > 48 + 2 * inset)
                {
                    var pivot = new PointF(Math.Clamp(center.X, surface.Left + 24 + inset, surface.Right - 24 - inset),
                        Math.Clamp(center.Y, surface.Top + 24 + inset, surface.Bottom - 24 - inset));
                    var maxWidth = Math.Min(pivot.X - surface.Left, surface.Right - pivot.X) - inset;
                    var maxHeight = Math.Min(pivot.Y - surface.Top, surface.Bottom - pivot.Y) - inset;
                    var halfWidth = Math.Clamp(bounds.Width / 2, 24, maxWidth);
                    var halfHeight = Math.Clamp(bounds.Height / 2, 24, maxHeight);
                    _batchHandlePivot = pivot;
                    _batchScaleBounds = new RectangleF(pivot.X - halfWidth, pivot.Y - halfHeight, 2 * halfWidth, 2 * halfHeight);
                    var corners = RenderGeometry.Corners(_batchScaleBounds);
                    Polygon(corners, Color.FromArgb(220, 10, 18, 24), 4);
                    Polygon(corners, Color.Gold, 1.5f);
                    foreach (var corner in corners)
                    {
                        var box = new RectangleF(corner.X - 5, corner.Y - 5, 10, 10);
                        using var fill = new SolidBrush(Color.White);
                        using var border = new Pen(Color.Gold, 2);
                        graphics.FillRectangle(fill, box);
                        graphics.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
                    }
                    Circle(pivot, 4, Color.Gold, true);
                }
                else if (Tool == CanvasTool.Rotate && surface.Width > 2 * (BatchRotationRadius + inset) &&
                    surface.Height > 2 * (BatchRotationRadius + inset))
                {
                    var margin = BatchRotationRadius + inset;
                    var pivot = new PointF(Math.Clamp(center.X, surface.Left + margin, surface.Right - margin),
                        Math.Clamp(center.Y, surface.Top + margin, surface.Bottom - margin));
                    _batchHandlePivot = pivot;
                    using var border = new Pen(Color.FromArgb(220, 10, 18, 24), 5);
                    graphics.DrawEllipse(border, pivot.X - BatchRotationRadius, pivot.Y - BatchRotationRadius,
                        2 * BatchRotationRadius, 2 * BatchRotationRadius);
                    Circle(pivot, BatchRotationRadius, Color.Gold);
                    Circle(pivot, 4, Color.Gold, true);
                    Circle(new PointF(pivot.X, pivot.Y - BatchRotationRadius), 5, Color.White, true);
                }
                else if (Tool is (CanvasTool.Select or CanvasTool.Move or CanvasTool.BoxSelect) &&
                    surface.Width > MoveAxisLength + 20 && surface.Height > MoveAxisLength + 20)
                {
                    var pivot = new PointF(
                        Math.Clamp(center.X, surface.Left + 10, surface.Right - MoveAxisLength - 5),
                        Math.Clamp(center.Y, surface.Top + 10, surface.Bottom - MoveAxisLength - 5));
                    DrawMoveHandle(pivot, 6);
                    _batchHandlePivot = pivot;
                }
            }
            }
        }
        finally { graphics.Restore(state); }
        DrawCanvasBorder(graphics);
    }

    /// <summary>One device-independent pixel; maps to one physical pixel at 100% DPI.</summary>
    private int CanvasBorderWidth => Math.Max(1, (int)Math.Round(DeviceDpi / 96f));

    /// <summary>
    /// Screen rectangle occupied by the game preview border at the current zoom and pan.
    /// </summary>
    private Rectangle CanvasBounds
    {
        get
        {
            var viewport = PreviewViewport;
            if (_fit && _pan.X == 0 && _pan.Y == 0) return viewport;

            var canvas = PreviewLayout.CanvasSize(_previewAspect);
            var scale = Zoom;
            var width = Math.Max(1, (int)Math.Round(canvas.Width * scale));
            var height = Math.Max(1, (int)Math.Round(canvas.Height * scale));
            var centerX = viewport.Left + viewport.Width / 2f + _pan.X;
            var centerY = viewport.Top + viewport.Height / 2f + _pan.Y;
            return new Rectangle(
                (int)Math.Round(centerX - width / 2f),
                (int)Math.Round(centerY - height / 2f),
                width, height);
        }
    }

    private Rectangle CanvasClip => Rectangle.Intersect(CanvasBounds, SurfaceBounds);

    private void DrawCanvasBorder(Graphics graphics)
    {
        var viewport = CanvasBounds;
        if (viewport.Width < 2 || viewport.Height < 2 || !viewport.IntersectsWith(SurfaceBounds)) return;
        graphics.SmoothingMode = SmoothingMode.None;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        using var pen = new Pen(CanvasBackdrop.Border, CanvasBorderWidth)
        {
            Alignment = PenAlignment.Inset
        };
        graphics.DrawRectangle(pen, viewport.X, viewport.Y, viewport.Width - 1, viewport.Height - 1);
    }

    private void UpdatePreviewFrame()
    {
        if(_renderer==null) return;
        var elapsed=_pausedTime+(int)_previewClock.ElapsedMilliseconds;
        if (_draftPreview is { } draft)
        {
            var time = Math.Min(elapsed % (draft.Duration + 250), draft.Duration);
            draft.Frames[_previewObject] = new ScriptPreviewFrame(draft.SourceId, time) { DraftTracks = draft.Tracks };
            _renderer.PreviewObject = null;
            _renderer.PreviewScript = null;
            _renderer.PreviewFrames = draft.Frames;
            return;
        }
        if(_packagePreview!=null)
        {
            if(elapsed>=PackageAnimationPreview.DurationMilliseconds)
            {ResetPreview();EditorStatus?.Invoke(EditorStrings.T("全体动画预览结束，已回到初始布局。可点击“全体预览”再次播放。","Preview finished; returned to the initial layout. Click \"Preview all\" to play it again."));return;}
            _renderer.PreviewObject=null;_renderer.PreviewScript=null;
            _renderer.PreviewFrames=_packagePreview.Sample(elapsed);
            return;
        }
        _renderer.PreviewFrames=null;
        _renderer.PreviewObject=_previewObject; _renderer.PreviewScript=_previewScript;
        var t=elapsed;
        var script=_previewObject?.GetScripts().FirstOrDefault(s=>s.Id==_previewScript);
        var visited=new Dictionary<uint,int>();
        for(var hops=0;script!=null && hops<256;hops++)
        {
            var length=(int)Math.Min(script.Length,int.MaxValue);
            if(visited.TryGetValue(script.Id,out var earlier))
            {
                var cycle=earlier-t;
                t=cycle>0?t%cycle:0;
                visited.Clear();
            }
            visited[script.Id]=t;
            if((script.Flags&1)!=0){t=length>0?t%length:0;break;}
            if(t<=length)break;
            var next=script.ChainedId.HasValue?_previewObject.GetScripts().FirstOrDefault(s=>s.Id==script.ChainedId):null;
            if(next==null){t=length;break;}
            t-=length;script=next;
        }
        _renderer.PreviewScript=script?.Id;
        _renderer.PreviewTime=t;
    }
}
