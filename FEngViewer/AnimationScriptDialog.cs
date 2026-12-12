using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using FEngLib.Editing;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Scripts;
using FEngLib.Utils;
using FEngRender.Scripts;

namespace FEngViewer;

internal sealed class AnimationScriptDialog : Form
{
    private sealed record ScriptChoice(string Label, Script Script, bool Init = false)
    {
        public override string ToString() => Label;
    }

    private sealed record EasingChoice(string Label, AnimationEasing? Value)
    {
        public override string ToString() => Label;
    }

    private sealed record NextScriptChoice(string Label, uint? Id)
    {
        public override string ToString() => Label;
    }

    private readonly Package package;
    private readonly IObject<ObjectData> target;
    private readonly Script initialScript;
    private readonly Action<ScriptTracks, uint, int> play;
    private readonly Action stop;
    private readonly MarkerFields startFields;
    private readonly MarkerFields endFields;
    private readonly ComboBox scriptChoice;
    private readonly ComboBox easingChoice = new NoWheelComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox nextScriptChoice = new NoWheelComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Name = "animationNextScript" };
    private readonly ToolTip nextScriptTooltip = new() { ShowAlways = true, InitialDelay = 400, AutoPopDelay = 12000 };
    private readonly Button eventsButton = new() { AutoSize = true, Dock = DockStyle.Fill, Name = "animationEvents" };
    private readonly TextBox scriptName = new() { Dock = DockStyle.Fill, CharacterCasing = CharacterCasing.Upper, MaxLength = 48 };
    private readonly NumericUpDown duration;
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(10, 4, 10, 3) };
    private readonly Button preview = new() { AutoSize = true };
    private readonly Button stopPreview = new() { AutoSize = true, Enabled = false };
    private readonly Button apply = new() { AutoSize = true };
    private ObjectData reference;
    private AnimationMarker loadedStart;
    private AnimationMarker loadedEnd;
    private bool loading;
    private bool trialPlaying;
    private bool markersAvailable;

    public Script SelectedScript => initialScript ?? (scriptChoice?.SelectedItem as ScriptChoice)?.Script;
    private bool IsInit => initialScript?.Id == TwoPointAnimation.InitId || (scriptChoice?.SelectedItem as ScriptChoice)?.Init == true;
    public string AppliedName { get; private set; }
    public ScriptTracks Replacements { get; private set; }
    public int Duration => (int)duration.Value;
    public bool ApplyTracks { get; private set; }
    public IReadOnlySet<uint> SelectedEventIds { get; private set; }
    public uint? NextScriptId => ((NextScriptChoice)nextScriptChoice.SelectedItem).Id;
    public bool ReplaceEventScripts { get; private set; }

    public AnimationScriptDialog(Package package, IObject<ObjectData> target, Script selected, bool wheelEnabled,
        Action<ScriptTracks, uint, int> play, Action stop)
    {
        this.package = package;
        this.target = target;
        initialScript = selected;
        this.play = play;
        this.stop = stop;
        startFields = new MarkerFields(wheelEnabled);
        endFields = new MarkerFields(wheelEnabled);
        duration = Field(0, TwoPointAnimation.MaximumDuration, 0, wheelEnabled);

        Text = EditorStrings.T("动画脚本编辑", "Edit animation script");
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(495, 445);
        MinimumSize = new Size(410, 375);
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(10), ColumnCount = 3 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        void Add(Control control, int column, int row, int span = 1)
        {
            content.Controls.Add(control, column, row);
            if (span > 1) content.SetColumnSpan(control, span);
        }

        var row = 0;
        Add(Label(target.Name ?? $"0x{target.NameHash:X8}"), 0, row++, 3);
        if (selected == null)
        {
            scriptChoice = new NoWheelComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            Add(Label(EditorStrings.T("脚本", "Script")), 0, row);
            Add(scriptChoice, 1, row++, 2);
        }
        Add(Label(EditorStrings.T("脚本名", "Script name")), 0, row);
        Add(scriptName, 1, row++, 2);
        Add(Label(EditorStrings.T("起点", "Start")), 1, row);
        Add(Label(EditorStrings.T("终点", "End")), 2, row++);
        var labels = new[]
        {
            EditorStrings.T("位置 X", "Position X"), EditorStrings.T("位置 Y", "Position Y"),
            EditorStrings.T("大小 X", "Size X"), EditorStrings.T("大小 Y", "Size Y"),
            EditorStrings.T("旋转 Z（度）", "Rotation Z (°)"), EditorStrings.T("透明度", "Opacity")
        };
        for (var i = 0; i < labels.Length; i++)
        {
            var from = startFields.Controls[i];
            var to = endFields.Controls[i];
            from.Name = $"markerStart{i}";
            to.Name = $"markerEnd{i}";
            from.AccessibleName = EditorStrings.T("起点 ", "Start ") + labels[i];
            to.AccessibleName = EditorStrings.T("终点 ", "End ") + labels[i];
            Add(Label(labels[i]), 0, row);
            Add(from, 1, row);
            Add(to, 2, row++);
            from.ValueChanged += (_, _) => StopTrialOnEdit();
            to.ValueChanged += (_, _) => StopTrialOnEdit();
        }
        duration.Name = "animationDuration";
        Add(Label(EditorStrings.T("时长（ms）", "Duration (ms)")), 0, row);
        Add(duration, 1, row++, 2);
        Add(Label(EditorStrings.T("缓动", "Easing")), 0, row);
        Add(easingChoice, 1, row++, 2);
        Add(Label(EditorStrings.T("触发条件", "Trigger")), 0, row);
        Add(eventsButton, 1, row++, 2);
        Add(CreateNextScriptLabel(), 0, row);
        Add(nextScriptChoice, 1, row, 2);

        preview.Text = EditorStrings.T("循环试播", "Preview loop");
        stopPreview.Text = EditorStrings.T("停止试播", "Stop preview");
        apply.Text = EditorStrings.T("应用到对象", "Apply to object");
        var cancel = new Button { Text = EditorStrings.T("取消", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(7, 0, 7, 6)
        };
        actions.Controls.AddRange(new Control[] { cancel, apply, stopPreview, preview });
        Controls.Add(content);
        Controls.Add(status);
        Controls.Add(actions);
        AcceptButton = apply;
        CancelButton = cancel;
        preview.Click += (_, _) => RunAction(false);
        stopPreview.Click += (_, _) => StopTrialOnEdit();
        apply.Click += (_, _) => RunAction(true);
        duration.ValueChanged += (_, _) => StopTrialOnEdit();
        easingChoice.SelectedIndexChanged += (_, _) => StopTrialOnEdit();
        eventsButton.Click += (_, _) => EditEvents();
        FormClosed += (_, _) => StopTrial();
        Disposed += (_, _) => nextScriptTooltip.Dispose();

        if (scriptChoice == null)
        {
            LoadScript();
        }
        else
        {
            scriptChoice.Items.Add(new ScriptChoice(EditorStrings.T("新建命名脚本", "New named script"), null));
            var init = target.FindScript(TwoPointAnimation.InitId);
            scriptChoice.Items.Add(new ScriptChoice(EditorStrings.T("INIT（加载脚本）", "INIT (initialization script)"), init, true));
            foreach (var script in target.GetScripts().Where(script => !ReferenceEquals(script, init)))
                scriptChoice.Items.Add(new ScriptChoice(script.Name ?? $"0x{script.Id:X8}", script));
            scriptChoice.SelectedIndexChanged += (_, _) => LoadScript();
            scriptChoice.SelectedIndex = 0;
        }
        EditorTheme.Apply(this);
        var preferredHeight = content.GetPreferredSize(new Size(ClientSize.Width, 0)).Height;
        ClientSize = new Size(ClientSize.Width, Math.Max(445, preferredHeight + status.Height + actions.PreferredSize.Height + 4));
    }

    private Control CreateNextScriptLabel()
    {
        var helpText = EditorStrings.T(
            "选同一个对象上已经存在的其他脚本作为后续脚本，\n设置后游戏中播放完当前脚本后，就会接着播放选择的后续脚本；\n若后续脚本也设置了对应的后续脚本，则可以实现动画脚本连播",
            "Choose another existing script on the same object.\nIn the game, it starts when the current script finishes.\nSet a next script on each step to play a chain of scripts.");
        var label = Label(EditorStrings.T("后续脚本", "Next script"));
        label.Margin = new Padding(3, 4, 5, 4);
        var help = new Label
        {
            Name = "animationNextScriptHelp", Text = "?", TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(18, 18), Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 3, 0),
            Cursor = Cursors.Help, AccessibleName = EditorStrings.T("后续脚本说明", "About next scripts"),
            AccessibleDescription = helpText
        };
        help.Paint += (_, e) =>
        {
            using var pen = new Pen(help.ForeColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawEllipse(pen, 1, 1, help.ClientSize.Width - 3, help.ClientSize.Height - 3);
        };
        nextScriptTooltip.SetToolTip(help, helpText);
        var caption = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Anchor = AnchorStyles.Left, Margin = Padding.Empty
        };
        caption.Controls.AddRange(new Control[] { label, help });
        return caption;
    }

    private void LoadScript()
    {
        StopTrial();
        loading = true;
        markersAvailable = false;
        try
        {
            var source = SelectedScript;
            scriptName.ReadOnly = source != null || IsInit;
            scriptName.Text = IsInit ? "INIT" : source == null ? NextScriptName() : source.Name ?? $"0x{source.Id:X8}";
            LoadTriggers(source);
            var length = source?.Length ?? 0;
            if (length > TwoPointAnimation.MaximumDuration)
                throw new InvalidOperationException(EditorStrings.T("此脚本的时长超过双点编辑器的范围。", "This script is too long for the two-marker editor."));
            duration.Minimum = source == null ? 1 : 0;
            duration.Value = source == null ? 600 : length;
            var referenceScript = source ?? target.FindScript(TwoPointAnimation.InitId);
            reference = SamplePose(target.Data, referenceScript?.GetTracks(), 0);
            var end = SamplePose(target.Data, referenceScript?.GetTracks(), (int)length);
            var startAngle = TwoPointAnimation.GetRotationZ(reference.Rotation);
            var endAngle = EndRotation(referenceScript?.GetTracks().Rotation, startAngle, (int)length);
            startFields.Set(new AnimationMarker(reference.Position, reference.Size, startAngle, reference.Color.Alpha));
            endFields.Set(new AnimationMarker(end.Position, end.Size, endAngle, end.Color.Alpha));
            loadedStart = startFields.Get(reference.Position.Z, reference.Size.Z);
            loadedEnd = endFields.Get(end.Position.Z, end.Size.Z);

            easingChoice.Items.Clear();
            if (source != null) easingChoice.Items.Add(new EasingChoice(EditorStrings.T("保留未改动的轨道", "Keep unedited tracks"), null));
            easingChoice.Items.Add(new EasingChoice(EditorStrings.T("线性", "Linear"), AnimationEasing.Linear));
            easingChoice.Items.Add(new EasingChoice(EditorStrings.T("先慢后快", "Ease in"), AnimationEasing.EaseIn));
            easingChoice.Items.Add(new EasingChoice(EditorStrings.T("先快后慢", "Ease out"), AnimationEasing.EaseOut));
            easingChoice.Items.Add(new EasingChoice(EditorStrings.T("两端慢", "Ease in and out"), AnimationEasing.EaseInOut));
            easingChoice.SelectedIndex = 0;
            markersAvailable = true;
            preview.Enabled = apply.Enabled = true;
            UpdateHint();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            preview.Enabled = false;
            apply.Enabled = SelectedScript != null;
            status.Text = EditorStrings.Translate(error.Message);
        }
        finally
        {
            foreach (var number in startFields.Controls.Concat(endFields.Controls)) number.Enabled = markersAvailable;
            duration.Enabled = easingChoice.Enabled = markersAvailable;
            loading = false;
        }
    }

    private void LoadTriggers(Script source)
    {
        SelectedEventIds = source == null ? new HashSet<uint>() : AnimationTriggers.BoundEvents(target, source.Id);
        eventsButton.Enabled = AnimationTriggers.AvailableEvents(package, target).Any();
        UpdateEventsButton();

        nextScriptChoice.Items.Clear();
        nextScriptChoice.Items.Add(new NextScriptChoice(EditorStrings.T("无", "None"), null));
        foreach (var candidate in target.GetScripts().Where(script => source == null || script.Id != source.Id))
            nextScriptChoice.Items.Add(new NextScriptChoice(ScriptDisplayName(candidate.Id), candidate.Id));
        var next = source?.ChainedId;
        var selection = nextScriptChoice.Items.Cast<NextScriptChoice>().FirstOrDefault(item => item.Id == next);
        if (selection == null)
        {
            selection = new NextScriptChoice(ScriptDisplayName(next.Value), next);
            nextScriptChoice.Items.Add(selection);
        }
        nextScriptChoice.SelectedItem = selection;
    }

    private void EditEvents()
    {
        using var dialog = new AnimationEventBindingDialog(package, target, SelectedEventIds);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        SelectedEventIds = dialog.SelectedEventIds;
        UpdateEventsButton();
    }

    private void UpdateEventsButton()
    {
        var caption = IsInit ? EditorStrings.T("INIT 自动启动 · 界面事件…", "INIT auto-start · Interface events…") :
            EditorStrings.T("绑定已有界面事件…", "Bind existing interface events…");
        eventsButton.Text = $"{caption} ({SelectedEventIds.Count})";
    }

    private string ScriptDisplayName(uint id) => target.FindScript(id)?.Name ?? $"0x{id:X8}";

    private string NextScriptName()
    {
        var ids = target.GetScripts().Select(script => script.Id).ToHashSet();
        var name = "MY_ANIM";
        for (var index = 2; ids.Contains(Hashing.BinHash(name)); index++) name = $"MY_ANIM_{index}";
        return name;
    }

    private static ObjectData SamplePose(ObjectData data, ScriptTracks tracks, int time) => new()
    {
        Position = Sample(tracks?.Position, data.Position, time),
        Size = Sample(tracks?.Size, data.Size, time),
        Color = Sample(tracks?.Color, data.Color, time),
        Pivot = Sample(tracks?.Pivot, data.Pivot, time),
        Rotation = Sample(tracks?.Rotation, data.Rotation, time)
    };

    private static T Sample<T>(Track<T> track, T fallback, int time) where T : struct =>
        track == null ? fallback : TrackInterpolation.Interpolate(track, time);

    private static float EndRotation(QuaternionTrack track, float start, int duration)
    {
        if (track == null || duration == 0) return start;
        var previous = start;
        var accumulated = start;
        foreach (var time in track.DeltaKeys.Select(key => key.Time).Where(time => time > 0 && time < duration).Append(duration))
        {
            var next = TwoPointAnimation.GetRotationZ(TrackInterpolation.Interpolate(track, time));
            accumulated += MathF.IEEERemainder(next - previous, 360f);
            previous = next;
        }
        return accumulated;
    }

    private void RunAction(bool commit)
    {
        try
        {
            var existing = SelectedScript;
            var (replacements, applyTracks) = BuildAnimation(existing);

            if (commit)
            {
                uint id;
                if (existing == null)
                {
                    AppliedName = TwoPointAnimation.NormalizeName(scriptName.Text);
                    id = Hashing.BinHash(AppliedName);
                    if (!IsInit && id == TwoPointAnimation.InitId)
                        throw new ArgumentException(EditorStrings.T("请在脚本列表中选择 INIT。", "Choose INIT from the script list."));
                    if (target.GetScripts().Any(script => script.Id == id ||
                        string.Equals(script.Name, AppliedName, StringComparison.OrdinalIgnoreCase)))
                        throw new ArgumentException(EditorStrings.T("脚本名或哈希已存在，请从列表中选中它。", "This name or hash already exists. Select the script from the list."));
                }
                else id = existing.Id;
                if (existing != null && !applyTracks && NextScriptId == existing.ChainedId &&
                    SelectedEventIds.SetEquals(AnimationTriggers.BoundEvents(target, id)))
                {
                    status.Text = EditorStrings.T("没有需要应用的修改。", "There are no changes to apply.");
                    return;
                }
                var competing = SelectedEventIds.SelectMany(eventId => AnimationTriggers.CompetingScripts(target, eventId, id))
                    .Distinct().Select(ScriptDisplayName).ToArray();
                if (competing.Length > 0 && MessageBox.Show(this,
                    string.Format(EditorStrings.T("所选事件当前会在此对象上启动 {0}。要把这些事件改绑到此脚本吗？",
                        "The selected events currently start {0} on this object. Rebind them to this script?"), string.Join(", ", competing)),
                    EditorStrings.T("改绑界面事件", "Rebind interface events"), MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                Replacements = replacements;
                ApplyTracks = applyTracks;
                ReplaceEventScripts = competing.Length > 0;
                DialogResult = DialogResult.OK;
                return;
            }

            var draft = (ScriptTracks)existing?.GetTracks().Clone() ?? new ScriptTracks();
            TwoPointAnimation.ReplaceTracks(draft, replacements);
            play(draft, existing?.Id ?? 0, Duration);
            trialPlaying = true;
            stopPreview.Enabled = true;
            status.Text = EditorStrings.T("正在循环试播。", "Loop preview is playing.");
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            StopTrial();
            status.Text = EditorStrings.Translate(error.Message);
        }
    }

    private (ScriptTracks Tracks, bool Apply) BuildAnimation(Script existing)
    {
        if (!markersAvailable) return (new ScriptTracks(), false);
        var start = startFields.Get(loadedStart.Position.Z, loadedStart.Size.Z);
        var end = endFields.Get(loadedEnd.Position.Z, loadedEnd.Size.Z);
        var easing = ((EasingChoice)easingChoice.SelectedItem).Value;
        var channels = ChangedChannels(start, end, existing, easing.HasValue);
        var changed = existing == null || existing.Length != Duration || channels != AnimationChannels.None;
        if (!changed) return (new ScriptTracks(), false);
        if (Duration == 0) throw new ArgumentException(EditorStrings.T("编辑关键帧时，时长须大于 0。", "The duration must be positive when editing keyframes."));
        var spec = new TwoPointAnimation(start, end, Duration, easing ?? AnimationEasing.Linear);
        var draft = spec.CreateTracks(channels, reference, existing);
        if (existing == null && reference.Pivot != target.Data.Pivot)
            draft.Pivot = new Vector3Track { BaseKey = reference.Pivot };
        return (draft, true);
    }

    private AnimationChannels ChangedChannels(AnimationMarker start, AnimationMarker end, Script existing, bool changeEasing)
    {
        if (existing == null) return AnimationChannels.All;
        var tracks = existing.GetTracks();
        var rebuildTiming = existing.Length != Duration || changeEasing;
        var result = AnimationChannels.None;
        if (start.Position != loadedStart.Position || end.Position != loadedEnd.Position || rebuildTiming && tracks.Position != null)
            result |= AnimationChannels.Position;
        if (start.Size != loadedStart.Size || end.Size != loadedEnd.Size || rebuildTiming && tracks.Size != null)
            result |= AnimationChannels.Size;
        if (start.RotationZ != loadedStart.RotationZ || end.RotationZ != loadedEnd.RotationZ || rebuildTiming && tracks.Rotation != null)
            result |= AnimationChannels.Rotation;
        if (start.Opacity != loadedStart.Opacity || end.Opacity != loadedEnd.Opacity ||
            rebuildTiming && tracks.Color != null && !TwoPointAnimation.HasAnimatedRgb(tracks)) result |= AnimationChannels.Opacity;
        return result;
    }

    private void StopTrialOnEdit()
    {
        if (loading || !trialPlaying) return;
        StopTrial();
        UpdateHint();
    }

    private void StopTrial()
    {
        if (!trialPlaying) return;
        stop();
        trialPlaying = false;
        stopPreview.Enabled = false;
    }

    private void UpdateHint() => status.Text = SelectedScript == null
        ? EditorStrings.T("位置和大小使用对象的局部坐标。", "Position and size use the object's local coordinates.")
        : EditorStrings.T("应用会重建改动过的轨道。更改时长或指定缓动也会重建已有的变换轨道。",
            "Applying rebuilds edited tracks. Changing the duration or choosing an easing also rebuilds existing transform tracks.");

    private static Label Label(string title) => new() { Text = title, Anchor = AnchorStyles.Left, AutoSize = true, Margin = new Padding(3, 4, 9, 4) };

    private static NumericUpDown Field(decimal min, decimal max, int precision, bool wheelEnabled) => new InspectorNumericUpDown(() => wheelEnabled)
    {
        Minimum = min, Maximum = max, DecimalPlaces = precision, Dock = DockStyle.Fill,
        Increment = precision == 0 ? 1 : 0.1m
    };

    private sealed class MarkerFields
    {
        public readonly NumericUpDown[] Controls;

        public MarkerFields(bool wheelEnabled)
        {
            Controls = Enumerable.Range(0, 4).Select(_ => Field(-1_000_000, 1_000_000, 3, wheelEnabled))
                .Append(Field(-3600, 3600, 2, wheelEnabled)).Append(Field(0, 255, 0, wheelEnabled)).ToArray();
        }

        public void Set(AnimationMarker marker)
        {
            var values = new[] { marker.Position.X, marker.Position.Y, marker.Size.X, marker.Size.Y,
                marker.RotationZ, marker.Opacity };
            for (var i = 0; i < values.Length; i++)
            {
                var field = Controls[i];
                if (!float.IsFinite(values[i]) || values[i] < (float)field.Minimum || values[i] > (float)field.Maximum)
                    throw new ArgumentException(EditorStrings.T("此脚本的标记值超出双点编辑器的范围。", "This script has a marker outside the two-marker editor's range."));
                field.Value = Math.Round((decimal)values[i], field.DecimalPlaces);
            }
        }

        public AnimationMarker Get(float positionZ, float sizeZ) => new(
            new Vector3((float)Controls[0].Value, (float)Controls[1].Value, positionZ),
            new Vector3((float)Controls[2].Value, (float)Controls[3].Value, sizeZ),
            (float)Controls[4].Value, (int)Controls[5].Value);
    }
}
