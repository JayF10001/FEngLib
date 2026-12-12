using System;
using System.IO;
using System.Numerics;
using FEngLib.Packages;
using FEngLib.Editing;
using FEngLib.Assets;
using System.Drawing;

namespace FEngViewer;

internal readonly record struct SelectionPivot(uint AnchorGuid, Vector2 LocalPoint);

internal sealed class PreviewPlaybackState
{
    public uint? ObjectGuid { get; init; }
    public uint? ScriptId { get; init; }
    public bool WholePackage { get; init; }
    public int Elapsed { get; init; }
    public bool Playing { get; init; }
}

/// <summary>
/// One opened FNG document. It owns its model, unsaved state and editor state, so switching
/// tabs never shares or reloads another document's data.
/// </summary>
internal sealed class WorkspaceDocument
{
    private readonly Func<ContainerFngContent, Package> readContainerPackage;
    internal readonly record struct ModelState(Package Package, PackageEditHistory History, int Version,
        bool Dirty, string Error, string Caption, PreviewPlaybackState Preview);

    internal ModelState CaptureModelState() => new(Package, History, ModelVersion, IsDirty, LoadError, CaptionName, PreviewState);

    internal void RestoreModelState(ModelState state)
    {
        Package = state.Package;
        History = state.History;
        ModelVersion = state.Version;
        IsDirty = state.Dirty;
        LoadError = state.Error;
        CaptionName = state.Caption;
        PreviewState = state.Preview;
    }

    public WorkspaceDocument(string path, bool isJson)
    {
        SourcePath = System.IO.Path.GetFullPath(path);
        FilePath = SourcePath;
        IsJson = isJson;
        CaptionName = DeriveCaptionName(FilePath);
    }

    public WorkspaceDocument(ContainerProject project, ContainerBlock block, Func<ContainerFngContent, Package> reader)
    {
        Project = project;
        Block = block;
        readContainerPackage = reader;
        SourcePath = project.Index.SourcePath;
        CaptionName = block.PackageName ?? $"FNG 0x{block.Offset:X}";
    }

    public ContainerProject Project { get; }
    public ContainerBlock Block { get; }
    public ContainerFngSource ContainerSource { get; private set; }
    public string Location => Project == null ? FilePath : $"{SourcePath} @ 0x{Block.Offset:X}";

    /// <summary>Where the document came from; never changes, so preview textures stay where they were.</summary>
    public string SourcePath { get; }

    /// <summary>Current save target; Save As moves it. It is the identity used for tab de-duplication.</summary>
    public string FilePath { get; private set; }

    public bool IsJson { get; private set; }

    /// <summary>Loaded model, or <c>null</c> while the document is still lazy.</summary>
    public Package Package { get; private set; }

    /// <summary>Incremented whenever the model instance is replaced, so cached render trees can be dropped.</summary>
    public int ModelVersion { get; private set; }

    public bool IsDirty { get; private set; }

    public bool IsLoaded => Package != null;
    public PackageEditHistory History { get; private set; }
    public float CanvasZoom { get; set; }
    public PointF CanvasPan { get; set; }
    public bool CanvasFit { get; set; } = true;
    public PreviewPlaybackState PreviewState { get; set; }
    public uint? SelectedGuid { get; set; }
    public uint[] BatchSelectionGuids { get; set; } = Array.Empty<uint>();
    public SelectionPivot? BatchPivot { get; set; }
    public string[] ExpandedTreeKeys { get; set; } = Array.Empty<string>();
    public string TopTreeKey { get; set; }

    /// <summary>Last load failure for this document; cleared by a successful load.</summary>
    public string LoadError { get; private set; }

    /// <summary>File name shown on the tab; the FNG package name is preferred once the model is loaded.</summary>
    public string CaptionName { get; private set; }

    /// <summary>Tab caption: the file name plus the unsaved marker required by the design.</summary>
    public string Caption => IsDirty ? CaptionName + " *" : CaptionName;

    public string SelectedTreeKey { get; set; }

    public string SearchText { get; set; } = "";

    public int SearchIndex { get; set; } = -1;

    public string ToolTip
    {
        get
        {
            var text = Location + (IsDirty ? EditorStrings.T("（未保存）"," (unsaved)") : "");
            if (Project == null && !string.Equals(SourcePath, FilePath, StringComparison.OrdinalIgnoreCase))
                text += EditorStrings.T("\n来源: ","\nSource: ") + SourcePath;
            if (!string.IsNullOrEmpty(LoadError))
                text += EditorStrings.T("\n读取失败: ","\nLoad failed: ") + LoadError;
            return text;
        }
    }

    /// <summary>
    /// Preview textures belong to the imported location. Saving elsewhere must not make the
    /// preview silently point at an empty folder; the current folder is only a fallback.
    /// </summary>
    public string TextureDirectory
    {
        get
        {
            var fromSource = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(SourcePath) ?? "", "textures");
            if (Project != null) return fromSource;
            if (Directory.Exists(fromSource)) return fromSource;
            var fromCurrent = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(FilePath) ?? "", "textures");
            return Directory.Exists(fromCurrent) ? fromCurrent : fromSource;
        }
    }

    public bool MatchesPath(string path)
    {
        if (Project != null || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            return string.Equals(FilePath, System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Loads the model once; a failure keeps the document lazy and records the reason.</summary>
    public Package EnsureLoaded(Func<string, bool, Package> loader)
    {
        if (Package != null) return Package;
        // Container documents use readContainerPackage; only loose files need the external loader.
        if (loader == null && Project == null) throw new ArgumentNullException(nameof(loader));
        try
        {
            var package = ReadPackage(loader);
            Package = package;
            History = new PackageEditHistory(package);
            ModelVersion++;
            LoadError = null;
            ApplyPackageName(package);
            return package;
        }
        catch (Exception error)
        {
            LoadError = error.Message;
            throw;
        }
    }

    public Package ReadPackage(Func<string, bool, Package> loader)
    {
        if (Project == null)
        {
            if (loader == null) throw new ArgumentNullException(nameof(loader));
            return loader(FilePath, IsJson) ?? throw new InvalidDataException(EditorStrings.T("解析器没有返回包模型。","The parser did not return a package model."));
        }

        var content = Project.ReadFng(Block);
        var package = readContainerPackage(content) ?? throw new InvalidDataException(EditorStrings.T("解析器没有返回包模型。","The parser did not return a package model."));
        ContainerSource = content.Source;
        return package;
    }

    /// <summary>Swaps in a freshly parsed model, e.g. after Reload; the dirty flag is cleared by design.</summary>
    public void ReplacePackage(Package package)
    {
        Package = package ?? throw new ArgumentNullException(nameof(package));
        History = new PackageEditHistory(package);
        ModelVersion++;
        IsDirty = false;
        PreviewState = null;
        LoadError = null;
        ApplyPackageName(package);
    }

    public void MarkDirty()
    {
        History?.Commit(EditorStrings.T("编辑文档","Edit document"));
        IsDirty = History?.IsDirty ?? true;
    }

    public void SyncHistoryState() => IsDirty = History?.IsDirty ?? false;
    public void ReleaseEditorHistory() => History = null;

    public void MarkSaved(string path, bool isJson)
    {
        FilePath = System.IO.Path.GetFullPath(path);
        IsJson = isJson;
        MarkEditsSaved();
        CaptionName = DeriveCaptionName(FilePath);
    }

    public void MarkEditsSaved()
    {
        History?.MarkSaved();
        IsDirty = false;
    }

    /// <summary>Drops the model of a clean document so the next activation reads the new file.</summary>
    public bool InvalidateCleanModel()
    {
        if (IsDirty) return false;
        Package = null;
        History = null;
        LoadError = null;
        ModelVersion++;
        return true;
    }

    public void RecordLoadFailure(Exception error) => LoadError = error?.Message ?? EditorStrings.T("未知错误","Unknown error");

    private void ApplyPackageName(Package package)
    {
        if (!string.IsNullOrWhiteSpace(package?.Name))
            CaptionName = DeriveCaptionName(package.Name);
    }

    /// <summary>
    /// Extracted container blocks are written as <c>026502D0_RapSheetLogin.fng</c>; the tab should
    /// read like the FNG it contains, so the offset prefix is not part of the caption.
    /// </summary>
    public static string DeriveCaptionName(string path)
    {
        var name = System.IO.Path.GetFileName(path ?? "");
        if (string.IsNullOrEmpty(name)) return "(untitled)";
        return HasOffsetPrefix(name) ? name[9..] : name;
    }

    private static bool HasOffsetPrefix(string name)
    {
        if (name.Length < 10 || name[8] != '_') return false;
        for (var i = 0; i < 8; i++)
        {
            var c = name[i];
            if (!char.IsDigit(c) && (c < 'A' || c > 'F') && (c < 'a' || c > 'f')) return false;
        }
        return true;
    }

    /// <summary>Used by the workspace index and by tests to compare the displayed name.</summary>
    public override string ToString() => Caption;
}
