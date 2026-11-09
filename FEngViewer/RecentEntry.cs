using System;
using System.IO;

namespace FEngViewer;

internal enum RecentEntryKind
{
    Project,
    Container,
    LooseFng
}

internal sealed record RecentEntry(RecentEntryKind Kind, string Path, DateTimeOffset LastUsedUtc)
{
    public string DisplayName
    {
        get
        {
            var name = System.IO.Path.GetFileName(Path);
            return string.IsNullOrWhiteSpace(name) ? Path : name;
        }
    }

    public string KindLabel => Kind switch
    {
        RecentEntryKind.Project => EditorStrings.T("工程","Project"),
        RecentEntryKind.Container => EditorStrings.T("容器","Container"),
        _ => "FNG",
    };

    public override string ToString() => $"{KindLabel} · {DisplayName}";
}
