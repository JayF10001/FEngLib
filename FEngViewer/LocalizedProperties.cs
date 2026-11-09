using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing.Design;
using System.Linq;
using System.Numerics;
using FEngLib.Structures;
using FEngViewer.TypeConverters;

namespace FEngViewer;

/// <summary>A property-grid adapter that localizes labels without changing model names or JSON.
/// Editor callbacks also capture mutations made inside modal collection editors.</summary>
internal sealed class LocalizedProperties:CustomTypeDescriptor
{
    private readonly object target;
    private readonly Action<Action> edit;
    public LocalizedProperties(object target,Action<Action> edit):base(TypeDescriptor.GetProvider(target).GetTypeDescriptor(target))
    {this.target=target;this.edit=edit;}
    public override object GetPropertyOwner(PropertyDescriptor pd)=>target;
    public override PropertyDescriptorCollection GetProperties()=>GetProperties(Array.Empty<Attribute>());
    public override PropertyDescriptorCollection GetProperties(Attribute[] attributes)=>new(
        base.GetProperties(attributes).Cast<PropertyDescriptor>().Select(p=>(PropertyDescriptor)new Property(p,target,edit)).ToArray());
    private sealed class Property:PropertyDescriptor
    {
        private readonly PropertyDescriptor inner;
        private readonly object target;
        private readonly Action<Action> edit;
        public Property(PropertyDescriptor inner,object target,Action<Action> edit):base(inner)
        {this.inner=inner;this.target=target;this.edit=edit;}
        public override string DisplayName=>EditorStrings.Translate(inner.DisplayName);
        public override string Category=>EditorStrings.Translate(inner.Category);
        public override string Description=>EditorStrings.Translate(inner.Description);
        public override Type ComponentType=>inner.ComponentType;
        public override Type PropertyType=>inner.PropertyType;
        public override bool IsReadOnly=>inner.IsReadOnly;
        public override bool CanResetValue(object component)=>inner.CanResetValue(target);
        public override object GetValue(object component)=>inner.GetValue(target);
        public override void SetValue(object component,object value)
        {
            var finite=value switch
            {
                float f=>float.IsFinite(f),double d=>double.IsFinite(d),
                Vector2 v=>float.IsFinite(v.X)&&float.IsFinite(v.Y),
                Vector3 v=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z),
                Quaternion q=>float.IsFinite(q.X)&&float.IsFinite(q.Y)&&float.IsFinite(q.Z)&&float.IsFinite(q.W),_=>true
            };
            if(!finite)throw new ArgumentException(EditorStrings.T("数值不能使用 NaN 或无穷值。","Numbers must be finite (NaN and infinity are not supported)."));
            edit(()=>inner.SetValue(target,value));
        }
        public override void ResetValue(object component)=>edit(()=>inner.ResetValue(target));
        public override bool ShouldSerializeValue(object component)=>inner.ShouldSerializeValue(target);
        public override TypeConverter Converter=>PropertyType==typeof(Vector3)?new Vector3TypeConverter():
            PropertyType==typeof(Vector2)?new Vector2TypeConverter():PropertyType==typeof(Quaternion)?new QuaternionTypeConverter():
            PropertyType==typeof(Color4)?new Color4TypeConverter():inner.Converter;
        public override object GetEditor(Type editorBaseType)
        {
            var editor=inner.GetEditor(editorBaseType);
            return editor is UITypeEditor ui?new Editor(ui,edit):editor;
        }
    }
    private sealed class Editor:UITypeEditor
    {
        private readonly UITypeEditor inner;private readonly Action<Action> edit;
        public Editor(UITypeEditor inner,Action<Action> edit){this.inner=inner;this.edit=edit;}
        public override UITypeEditorEditStyle GetEditStyle(ITypeDescriptorContext context)=>inner.GetEditStyle(context);
        public override object EditValue(ITypeDescriptorContext context,IServiceProvider provider,object value)
        {object result=value;edit(()=>result=inner.EditValue(context,provider,value));return result;}
        public override bool GetPaintValueSupported(ITypeDescriptorContext context)=>inner.GetPaintValueSupported(context);
        public override void PaintValue(PaintValueEventArgs e)=>inner.PaintValue(e);
    }
}
