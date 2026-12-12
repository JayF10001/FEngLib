using System;
using System.Collections.Generic;

namespace FEngViewer;

internal static class AnimationEventLabels
{
    private static readonly Dictionary<string, string> ChineseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UP"] = "向上",
        ["DOWN"] = "向下",
        ["LEFT"] = "向左",
        ["RIGHT"] = "向右",
        ["PAD_UP"] = "上方向键",
        ["PAD_DOWN"] = "下方向键",
        ["PAD_LEFT"] = "左方向键",
        ["PAD_RIGHT"] = "右方向键",
        ["PAD_UPLEFT"] = "左上方向键",
        ["PAD_UPRIGHT"] = "右上方向键",
        ["PAD_DOWNLEFT"] = "左下方向键",
        ["PAD_DOWNRIGHT"] = "右下方向键",
        ["PAD_ACCEPT"] = "确认键",
        ["PAD_BACK"] = "返回键",
        ["PAD_START"] = "开始键",
        ["PAD_LTRIGGER"] = "左扳机",
        ["PAD_RTRIGGER"] = "右扳机",
        ["MOUSE_ENTER"] = "鼠标移入",
        ["MOUSE_OVER"] = "鼠标持续悬停",
        ["MOUSE_EXIT"] = "鼠标移出",
        ["MOUSE_LEFT_PRESSED"] = "鼠标左键按下",
        ["MOUSE_LEFT_HELD"] = "鼠标左键持续按住",
        ["MOUSE_LEFT_RELEASED"] = "鼠标左键松开",
        ["MOUSE_RIGHT_PRESSED"] = "鼠标右键按下",
        ["MOUSE_RIGHT_HELD"] = "鼠标右键持续按住",
        ["MOUSE_RIGHT_RELEASED"] = "鼠标右键松开",
        ["MOUSE_CLICK"] = "鼠标点击",
        ["LEAVE_ACCEPT"] = "确认离开",
        ["LEAVE_BACK"] = "离开对话框返回",
        ["BACK DELAY"] = "返回延迟",
        ["ONLINE_INIT"] = "联机初始化",
        ["ONLINE"] = "联机",
        ["QUICKRACE"] = "快速比赛",
        ["CARLOT"] = "车行",
        ["CAREER"] = "生涯",
        ["FIRST_TIME"] = "首次进入",
        ["SPLIT_SCREEN"] = "分屏",
        ["SHOWCASE"] = "展示",
        ["CUSTOMIZE"] = "改装",
        ["REVOLVE"] = "旋转",
        ["BLOOM"] = "泛光",
        ["FADE OUT"] = "淡出",
        ["FADE IN"] = "淡入",
        ["APPEAR"] = "出现",
        ["SHOW"] = "显示",
        ["HIDE"] = "隐藏",
        ["LEAVE"] = "离开",
        ["HOVER"] = "悬停",
        ["HIGHLIGHT"] = "高亮",
        ["UNHIGHLIGHT"] = "取消高亮",
        ["ANIMATE"] = "播放动画",
        ["ACTIVE"] = "激活",
        ["INACTIVE"] = "失活",
        ["OFF"] = "关闭",
        ["DIM"] = "变暗",
        ["PRESSED"] = "按下",
        ["IDLE"] = "待机",
        ["PULSE"] = "脉动"
    };

    public static string DisplayName(string name)
    {
        if (EditorStrings.IsEnglish) return name;
        if (ChineseNames.TryGetValue(name, out var label)) return $"{label}（{name}）";
        if (name.StartsWith("PAD_BUTTON", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name.AsSpan(10), out var button))
            return $"按键 {button}（{name}）";
        if (name.Length == 3 && name.StartsWith("ON", StringComparison.OrdinalIgnoreCase) && name[2] is >= '0' and <= '9')
            return $"开启 {name[2]}（{name}）";
        return name;
    }
}
