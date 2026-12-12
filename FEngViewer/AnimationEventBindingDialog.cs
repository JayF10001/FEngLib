using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FEngLib.Objects;
using FEngLib.Packages;

namespace FEngViewer;

internal sealed class AnimationEventBindingDialog : Form
{
    private readonly AnimationEventSources.Entry[] entries;
    private readonly HashSet<uint> selected;
    private readonly CheckedListBox events = new() { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
    private readonly TextBox search = new() { Dock = DockStyle.Top };
    private bool refreshing;

    public IReadOnlySet<uint> SelectedEventIds => selected;

    public AnimationEventBindingDialog(Package package, IObject<ObjectData> target, IReadOnlySet<uint> current)
    {
        selected = current.ToHashSet();
        entries = AnimationEventSources.List(package, target);

        Text = EditorStrings.T("绑定已有界面事件", "Bind existing interface events");
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(660, 370);
        MinimumSize = new Size(340, 250);
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        Padding = new Padding(10);
        search.PlaceholderText = EditorStrings.T("搜索事件名、触发来源或哈希", "Search event name, trigger source, or hash");
        search.TextChanged += (_, _) => Populate();
        events.ItemCheck += (_, args) =>
        {
            if (refreshing) return;
            var id = ((AnimationEventSources.Entry)events.Items[args.Index]).Id;
            if (args.NewValue == CheckState.Checked) selected.Add(id);
            else selected.Remove(id);
        };

        var ok = new Button { AutoSize = true, Text = EditorStrings.T("确定", "OK"), DialogResult = DialogResult.OK };
        var cancel = new Button { AutoSize = true, Text = EditorStrings.T("取消", "Cancel"), DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange(new Control[] { cancel, ok });
        Controls.Add(events);
        Controls.Add(search);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        EditorTheme.Apply(this);
        Populate();
    }

    private void Populate()
    {
        var query = search.Text.Trim();
        refreshing = true;
        events.BeginUpdate();
        try
        {
            events.Items.Clear();
            foreach (var entry in entries.Where(entry => entry.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase)))
                events.Items.Add(entry, selected.Contains(entry.Id));
        }
        finally
        {
            events.EndUpdate();
            refreshing = false;
        }
    }
}
