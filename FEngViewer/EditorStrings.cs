using System;
using System.Collections.Generic;

namespace FEngViewer;

/// <summary>
/// Two-way UI string table. Static designer text is English and is translated to Chinese on the
/// way to the screen; explicit <see cref="T"/> pairs cover dynamic strings and are registered in
/// both directions so switching language can translate the text already shown by a control.
/// A missing entry is returned unchanged: there is deliberately no warning or fallback chain.
/// </summary>
internal static class EditorStrings
{
    private static readonly Dictionary<string, string> EnglishToChinese = new()
    {
        ["File"]="文件",["Open FNG..."]="打开 FNG…",["Open container..."]="打开容器…",
        ["Open FNG folder..."]="加入 FNG 文件夹…",["Save"]="保存",["Save as..."]="另存为…",
        ["Save all modified FNG"]="保存全部修改",["Reload"]="重新加载",["Write back current container copy..."]="写回当前容器副本…",
        ["Close tab"]="关闭标签",["Close all tabs"]="关闭全部标签",["Cleanup and save"]="清理名称并另存为…",["Exit"]="退出",
        ["Rename"]="重命名…",["Move up"]="上移",["Move down"]="下移",["Duplicate"]="复制副本…",["Duplicate until..."]="批量复制…",
        ["Copy"]="复制",["Cut"]="剪切",["Paste"]="粘贴",["Delete"]="删除",["Order group"]="排序组",["Order group childs"]="递归排序组",
        ["Start"]="播放",["Stop"]="回到初始布局",["Background color"]="画布背景色…",
        ["Meta"]="标识",["Data"]="变换",["Flags"]="标志位",["Text"]="文本",["Image"]="图像",["Misc"]="其他",
        ["Name"]="名称",["Guid"]="GUID",["Resource"]="资源请求",["Color"]="颜色",["Pivot"]="旋转中心",["Position"]="位置",
        ["Rotation"]="旋转（四元数）",["Size"]="大小",["Invisible"]="不可见",["Type"]="类型",["Value"]="内容",
        ["Label"]="本地化标签",["Formatting"]="文本格式",["Leading"]="行距",["MaxWidth"]="最大宽度",["BufferLength"]="缓冲长度",
        ["Upper Left UV"]="左上 UV",["Lower Right UV"]="右下 UV",["FE Image Flags"]="图像标志",["Image (Colored)"]="四角颜色",
        ["Top Left Color"]="左上颜色",["Top Right Color"]="右上颜色",["Bottom Left Color"]="左下颜色",["Bottom Right Color"]="右下颜色",
        ["Hash (hex)"]="哈希（十六进制）",["Hash (dec)"]="哈希（十进制）",["BaseKey"]="基准键",["DeltaKeys"]="偏移键",
        ["InterpType"]="插值类型",["InterpAction"]="插值行为",["Length"]="时长",["Time"]="时间",["Val"]="键值",
        ["Id"]="ID",["ChainedId"]="后续脚本 ID",["ChainName"]="后续脚本名称",["Chain (hash)"]="后续脚本哈希",["Chain (dec)"]="后续脚本 ID",
        ["PlatformSpecific"]="平台限定",["MouseObject"]="鼠标对象",["SaveStaticTracks"]="保存静态轨道",["DontNavigate"]="不参与导航",
        ["UsesLibraryObject"]="使用库对象",["CodeSuppliedResource"]="由代码提供资源",["ObjectLocked"]="锁定对象",["HideInEdit"]="编辑器中隐藏",
        ["Resources"]="资源请求",["MessageResponse"]="消息响应",["MessageDefinitions"]="消息定义",["MessageTargets"]="消息目标",
        ["Browse..."]="浏览…",["Cancel"]="取消",["Extract Selected"]="提取选中项",["Extract All & Open Tabs"]="提取全部并打开标签",
        ["Container:"]="来源容器：",["Output folder:"]="输出文件夹：",["Filter:"]="筛选：",["Status"]="状态",
        ["Rename..."]="重命名…",["Background color..."]="画布背景色…",["Order group and children"]="递归排序组",
        ["Next"]="下一个",["Previous"]="上一个",["Start/Stop"]="播放/停止",
        ["OK"]="确定",["Input"]="输入",["Create children if any"]="同时创建子对象",
        ["Adjusting the color also adjusts the base color of existing color tracks, preserving fade animation and relative keyframes."]
            ="修改颜色时同步调整已有颜色轨道的基准颜色，保留透明动画和相对关键帧。",
        ["Moving the position also moves the base keyframes of existing position tracks, preserving relative animation and interpolation."]
            ="修改位置时，同步平移此对象已有脚本的位置基准关键帧，保留相对动画和插值设置。",
        ["The animation markers are outside the supported range."]="起点或终点的数值超出支持范围。",
        ["The script has animated RGB. Its color track must be edited separately."]="此脚本的 RGB 颜色随时间变化，请在高级属性中编辑颜色轨道。",
        ["Increase the duration or reduce the rotation between markers."]="请延长时长，或减小起点和终点之间的旋转角度。",
        ["The new duration would cut off an existing script event."]="新时长会截断已有的脚本事件。",
        ["The new duration would cut off a track that is not being edited."]="新时长会截断一条未编辑的轨道。",
        ["Enter a name of 1 to 48 ASCII characters without spaces or double quotes."]="脚本名须为 1 到 48 个 ASCII 字符，且不含空格和双引号。",
        ["The script does not belong to the selected object."]="脚本不属于当前对象。",
        ["Choose another existing script on this object as the next script."]="请选择当前对象上的另一个已有脚本作为后续脚本。",
        ["One of the selected interface events no longer exists."]="选中的界面事件已不存在。",
        ["The selected event already starts a different script on this object."]="所选事件已在此对象上绑定其他脚本。",
        ["The script still has incoming references."]="该脚本仍有事件或前序脚本引用。",
        ["A script with this name or hash already exists on the object."]="此对象上已有同名或同哈希的脚本。",
        ["INIT is reserved for initialization."]="INIT 是初始化脚本的保留名称。"
    };

    private static readonly Dictionary<string, string> ChineseToEnglish = BuildReverse();

    /// <summary>Current UI language; set before the main window is built and whenever the user switches.</summary>
    public static EditorLanguage Language { get; set; } = EditorLanguage.Chinese;

    public static bool IsEnglish => Language == EditorLanguage.English;

    /// <summary>
    /// Explicit pair for dynamic text. The pair is remembered so the opposite direction can be
    /// applied when the language changes later; formatting is done by the caller.
    /// </summary>
    public static string T(string chinese, string english)
    {
        if (!string.IsNullOrEmpty(chinese) && !string.IsNullOrEmpty(english) &&
            !string.Equals(chinese, english, StringComparison.Ordinal))
        {
            EnglishToChinese.TryAdd(english, chinese);
            // An explicit pair is authoritative for the Chinese shown by the UI, so text that was
            // already translated can be restored to the English wording the menu or button uses.
            ChineseToEnglish[chinese] = english;
        }

        return IsEnglish ? english : chinese;
    }

    /// <summary>Translates a static string in either direction; unknown text is returned as-is.</summary>
    public static string Translate(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var table = IsEnglish ? ChineseToEnglish : EnglishToChinese;
        return table.TryGetValue(text, out var result) ? result : text;
    }

    public static EditorLanguage ParseLanguage(string value) =>
        string.Equals(value, "en-US", StringComparison.OrdinalIgnoreCase) ? EditorLanguage.English : EditorLanguage.Chinese;

    public static string LanguageCode(EditorLanguage language) =>
        language == EditorLanguage.English ? "en-US" : "zh-CN";

    private static Dictionary<string, string> BuildReverse()
    {
        var reverse = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in EnglishToChinese) reverse.TryAdd(pair.Value, pair.Key);
        return reverse;
    }
}
