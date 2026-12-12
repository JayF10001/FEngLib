using System;
using System.IO;
using System.Linq;
using FEngLib.Editing;
using FEngLib.Objects;
using FEngLib.Packages;
using FEngLib.Utils;

namespace FEngViewer;

internal static class AnimationEventSources
{
    private const uint SendMessageAction = 1;

    internal sealed record Entry(uint Id, string Label, string SearchText, bool PadInput, bool HasName, bool HasSource)
    {
        public override string ToString() => Label;
    }

    private sealed record Source(uint EventId, uint Target, string Text, bool PadInput = false);

    public static Entry[] List(Package package, IObject<ObjectData> target)
    {
        var definitions = package.MessageDefinitions.Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .ToLookup(item => Hashing.BinHash(item.Name), item => item.Name);
        string Name(uint id) => definitions[id].FirstOrDefault() ?? AppService.Instance.HashResolver.ResolveNameHash(null, id);
        bool carSelect = string.Equals(Path.GetFileNameWithoutExtension(package.Filename), "Car_Select", StringComparison.OrdinalIgnoreCase);

        var forwarders = package.MessageResponses.Concat(package.Objects.SelectMany(obj => obj.MessageResponses))
            .SelectMany(message => message.Responses
                .Where(action => action.Id == SendMessageAction && action.IntParam.HasValue && action.IntParam != message.Id)
                .Select(action => ForwardedEvent(action.IntParam.Value, action.Target, message.Id, Name(message.Id), carSelect)));
        var keyframes = package.Objects.SelectMany(obj => obj.GetScripts()).SelectMany(script => script.Events
            .Select(item => new Source(item.EventId, item.Target, KeyframeText(script.Name ?? Hash(script.Id), item.Time))));
        var sources = forwarders.Concat(keyframes).ToLookup(source => source.EventId);
        var objectIds = package.Objects.Select(obj => obj.Guid).ToHashSet();

        return AnimationTriggers.AvailableEvents(package, target).Select(id =>
        {
            var name = Name(id);
            var nameHint = carSelect && name == null ? CarSelectNameHint(id) : null;
            var gameSource = carSelect ? CarSelectSource(id) : null;
            var outgoing = sources[id].OrderByDescending(source => source.PadInput).ToArray();
            var details = outgoing.Select(source => source.Text).Distinct().ToArray();
            var summary = string.Join(EditorStrings.IsEnglish ? ", " : "、", details.Take(2));
            var trigger = gameSource ?? (summary.Length > 0 ? summary : EditorStrings.T("触发来源未查明", "Trigger source unknown"));
            var label = $"{(name != null ? AnimationEventLabels.DisplayName(name) : trigger)} · {Hash(id)}";
            if (nameHint != null) label += EditorStrings.T($" · 疑似 {nameHint}", $" · Likely {nameHint}");
            if (name != null && gameSource != null) label += $" · {gameSource}";
            if (summary.Length > 0 && (name != null || gameSource != null)) label += $" ← {summary}";
            if (gameSource == null && outgoing.Length > 0 && outgoing.All(source => objectIds.Contains(source.Target) && source.Target != 0))
                label += outgoing.Any(source => source.Target == target.Guid)
                    ? EditorStrings.T(" · 定向发送", " · Direct send")
                    : EditorStrings.T(" · 定向到其他对象", " · Addressed to other objects");
            return new Entry(id, label, label + " " + string.Join(" ", details),
                outgoing.Any(source => source.PadInput) || name?.StartsWith("PAD_", StringComparison.OrdinalIgnoreCase) == true,
                name != null, gameSource != null || details.Length > 0);
        }).OrderByDescending(entry => entry.PadInput).ThenByDescending(entry => entry.HasName)
            .ThenByDescending(entry => entry.HasSource).ThenBy(entry => entry.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static Source ForwardedEvent(uint id, uint target, uint senderId, string senderName, bool carSelect)
    {
        if (senderName != null)
            return new Source(id, target, AnimationEventLabels.DisplayName(senderName),
                senderName.StartsWith("PAD_", StringComparison.OrdinalIgnoreCase));
        var context = carSelect ? CarSelectSource(senderId) : null;
        var sender = context == null ? Hash(senderId) : $"{context} ({Hash(senderId)})";
        return new Source(id, target, EditorStrings.T($"由 {sender} 转发", $"Forwarded from {sender}"));
    }

    private static string KeyframeText(string script, uint time) => time == 0
        ? EditorStrings.T($"脚本 {script} 开始时发送", $"Sent when script {script} starts")
        : EditorStrings.T($"脚本 {script} 第 {time} ms 发送", $"Sent at {time} ms of script {script}");

    private static string Hash(uint id) => $"0x{id:X8}";

    // Recovered hash matches supported by the corresponding sender families, without literal strings.
    private static string CarSelectNameHint(uint id) => id switch
    {
        0x033C67A4 => "CALL ICON",
        0x033E3ECC => "CALL LOGO",
        0x06FE3A05 => "CALL ACCELERATION",
        0x0B9A1B40 => "CALL HANDLING",
        0x1505F544 => "TO_POS1",
        0x1505F545 => "TO_POS2",
        0x1E344C36 => "HIDE SHOWCASE",
        0x26C9925F => "CALL TOP SPEED",
        0x5A10557D => "SHOW SHOWCASE",
        0x7C4583DC => "SHOW_LOGO_GROUP",
        0x913FA282 => "LOADER_LEAVE",
        0x93448405 => "HIDE SHOWCASE BACKING",
        0x999CE44C => "SHOW SHOWCASE BACKING",
        0xA05A328E => "LOADER_APPEAR",
        0xD9420CD5 => "HIDE_LOGO_GROUP",
        _ => null
    };

    // Dispatch conditions confirmed in the stock NFSMW 2005 executable or UI traces.
    private static string CarSelectSource(uint id) => id switch
    {
        0x2CF6C390 => EditorStrings.T("快速比赛双人选车初始化", "Two-player Quick Race selection setup"), // 0x7C283D
        0x7C4583DC => EditorStrings.T("刷新车辆显示时已有选中车辆", "Refresh car display with a selected car"), // 0x7ADCCF
        0x906782D5 => EditorStrings.T("退出车辆展示时广播（实测选车页未收到）", "Broadcast on leaving Showcase (no delivery to car selection observed)"), // Showcase.fng
        0x913FA282 => EditorStrings.T("车辆资源加载完成或清除车辆选择", "Car assets ready or selection cleared"), // 0x7B9F21, 0x7B36EF
        0xA05A328E => EditorStrings.T("选中车辆并开始加载车辆资源", "Select a car and start loading its assets"), // 0x7AE3D1
        0xD7118934 => EditorStrings.T("刷新列表时选中的是首项", "Refresh list with the first item selected"), // IconScrollerMenu::RefreshHeader, IsHead
        0xD9420CD5 => EditorStrings.T("刷新车辆显示时没有选中车辆", "Refresh car display without a selected car"), // 0x7ADBC0
        _ => null
    };
}
