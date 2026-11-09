using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;
using FEngLib.Assets;
using FEngLib.Packages;

namespace FEngViewer;

public partial class PackageView
{
    private string _projectFilePath;
    private Dictionary<long, ContainerFngContent> _savedFngEdits = new();

    private static bool IsProjectPath(string path) =>
        string.Equals(Path.GetExtension(path), ContainerProjectFile.Extension, StringComparison.OrdinalIgnoreCase);

    private static string ProjectBaseName(string sourcePath)
    {
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(name)) name = "project";
        foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        return name;
    }

    /// <summary>
    /// Keeps the requested project name unless that file already exists. A collision gets a
    /// numeric suffix; Ctrl+S still overwrites the currently open project.
    /// </summary>
    private static string NextAvailableProjectPath(string path, string currentProjectPath)
    {
        if (!File.Exists(path) || ContainerSession.PathsEqual(path, currentProjectPath)) return path;
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) return path;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        if (string.IsNullOrWhiteSpace(extension)) extension = ContainerProjectFile.Extension;
        for (var index = 2; index < 1000; index++)
        {
            var candidate = Path.Combine(directory, $"{name}_{index}{extension}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(directory, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}{extension}");
    }

    private static Package ParseProjectFng(ContainerFngContent original,
        IReadOnlyDictionary<long, ContainerFngContent> edits)
    {
        var content = edits.GetValueOrDefault(original.Source.Block.Offset) ?? original;
        using var stream = content.OpenRead();
        return AppService.Instance.ReadFng(stream, content.Source.PackageName);
    }

    private bool SaveContainerProject(bool chooseTarget)
    {
        if (_containerProject == null || !ValidateChildren()) return false;
        var target = _projectFilePath;
        if (target == null || chooseTarget)
        {
            var baseName = ProjectBaseName(_containerProject.Index.SourcePath);
            using var dialog = new SaveFileDialog
            {
                Title = EditorStrings.T("保存容器工程","Save container project"),
                Filter = EditorStrings.T("FEng 工程 (*.fengproj)|*.fengproj","FEng project (*.fengproj)|*.fengproj"),
                DefaultExt = "fengproj",
                FileName = $"{baseName}_{DateTime.Now:yyyyMMdd_HHmm}",
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            target = NextAvailableProjectPath(dialog.FileName, _projectFilePath);
        }

        var documents = _workspace.Documents.Where(document => ReferenceEquals(document.Project, _containerProject)).ToArray();
        var modified = documents.Where(document => document.IsDirty).ToArray();
        var edits = new Dictionary<long, ContainerFngContent>(_savedFngEdits);
        var previousBaseline = _containerProject.BaselinePath;
        var provenance = _containerProject.Index.SourcePath;
        string baseline;
        try
        {
            UseWaitCursor = true;
            foreach (var document in modified)
            {
                var bytes = EncodePackageChunk(document.Package);
                var original = document.ContainerSource;
                if (Convert.ToHexString(SHA256.HashData(bytes)) == original.OriginalSha256)
                {
                    edits.Remove(document.Block.Offset);
                    continue;
                }
                var edit = ContainerProjectFile.CreateEdit(original, bytes);
                using var stream = edit.OpenRead();
                AppService.Instance.ReadFng(stream, original.PackageName);
                edits[document.Block.Offset] = edit;
            }
            baseline = ContainerProjectFile.Save(target, new ContainerProjectSnapshot(_containerProject, edits.Values.ToArray(),
                _textureOverrides.Values.ToArray(), documents.Select(document => document.Block.Offset).ToArray(),
                _workspace.Active?.Block?.Offset));
            RemapTextureOverrides(provenance, previousBaseline, baseline);
            RebindProjectBaseline(baseline);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, EditorStrings.T("工程保存失败","Project save failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally { UseWaitCursor = false; }

        _projectFilePath = Path.GetFullPath(target);
        _savedFngEdits.Clear();
        foreach (var edit in edits) _savedFngEdits.Add(edit.Key, edit.Value);
        foreach (var document in modified) document.MarkEditsSaved();
        _textureOverridesDirty = false;
        var baselineCreated = !ContainerSession.PathsEqual(previousBaseline, baseline) &&
                              !ContainerSession.PathsEqual(provenance, baseline);
        _workspace.StatusMessage = baselineCreated
            ? string.Format(EditorStrings.T("已创建工程基线 · {0}","Project baseline created · {0}"), Path.GetFileName(_projectFilePath))
            : $"{Path.GetFileName(_projectFilePath)} · {SavedProjectWriteBackState()}";
        _workspace.NotifyStateChanged();
        return true;
    }

    private void RemapTextureOverrides(string provenance, string previousBaseline, string baseline)
    {
        if (string.IsNullOrWhiteSpace(baseline)) return;
        foreach (var key in _textureOverrides.Keys.ToArray())
        {
            var texture = _textureOverrides[key];
            if (texture == null || !texture.HasTarget) continue;
            if (ContainerSession.PathsEqual(texture.TargetArchivePath, provenance) ||
                !string.IsNullOrWhiteSpace(previousBaseline) &&
                ContainerSession.PathsEqual(texture.TargetArchivePath, previousBaseline))
                _textureOverrides[key] = texture.WithTargetArchive(baseline);
        }
    }

    private void RebindProjectBaseline(string baseline)
    {
        if (_containerProject == null || string.IsNullOrWhiteSpace(baseline)) return;
        var changed = !ContainerSession.PathsEqual(_containerProject.BaselinePath, baseline);
        _containerProject.RebindBaseline(baseline);
        if (!changed || !ReferenceEquals(_textureProject, _containerProject)) return;
        BuildTextureResolver();
        if (_boundDocument != null) PrepareTextureSources(_boundDocument);
    }

    private bool CloseWorkspaceTabs()
    {
        if (_containerProject == null) return _workspace.CloseAll();
        if (!ValidateChildren()) return false;
        if (_workspace.DirtyCount > 0 || _textureOverridesDirty)
        {
            var answer = MessageBox.Show(this, EditorStrings.T("关闭前是否保存容器工程？","Save the container project before closing?"), EditorStrings.T("工程有未保存的修改","The project has unsaved changes"),
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel || answer == DialogResult.Yes && !SaveContainerProject(chooseTarget: false))
                return false;
        }
        return _workspace.CloseAll(discardChanges: true);
    }

    private string SavedProjectWriteBackState()
    {
        try
        {
            return LocalizeWriteBackState(ContainerProjectWriteBack.SavedState(_projectFilePath, _containerProject.Index,
                _savedFngEdits.Values, _containerProject.BaselinePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return EditorStrings.T("写回记录无法读取","The write-back record cannot be read");
        }
    }

    /// <summary>The write-back service returns short fixed status words; map them for the status bar.</summary>
    private static string LocalizeWriteBackState(string state) => state switch
    {
        "工程已保存" => EditorStrings.T("工程已保存", "Project saved"),
        "待写回" => EditorStrings.T("待写回", "Pending write-back"),
        "待写回（副本已变化）" => EditorStrings.T("待写回（副本已变化）", "Pending write-back (copy changed)"),
        "基线缺失" => EditorStrings.T("基线缺失", "Baseline missing"),
        "写回失败" => EditorStrings.T("写回失败", "Write-back failed"),
        "已写回" => EditorStrings.T("已写回", "Written back"),
        _ => state
    };

    private void GenerateContainerCopy()
    {
        if (_containerProject == null || !ValidateChildren()) return;
        if (_projectFilePath == null || _workspace.DirtyCount > 0 || _textureOverridesDirty)
        {
            if (MessageBox.Show(this, EditorStrings.T("导出容器使用已保存的工程。是否先保存当前工程？","Exporting the container uses the saved project. Save the current project first?"),
                    EditorStrings.T("导出容器","Export container"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes ||
                !SaveContainerProject(chooseTarget: false)) return;
        }
        if (_savedFngEdits.Count == 0 && _textureOverrides.Count == 0)
        {
            MessageBox.Show(this, EditorStrings.T("工程中没有可导出的 FNG 修改或贴图覆盖。","The project has no FNG changes or texture overrides to export."),
                EditorStrings.T("导出容器","Export container"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var source = _containerProject.BaselinePath;

        var extension = Path.GetExtension(source);
        var sourceName = Path.GetFileName(_containerProject.Index.SourcePath);
        if (string.IsNullOrWhiteSpace(sourceName)) sourceName = Path.GetFileName(source);
        var projectDirectory = Path.GetDirectoryName(_projectFilePath) ?? "";
        var initialDirectory = projectDirectory;
        var proposedPath = Path.Combine(projectDirectory, sourceName);
        if (ContainerSession.PathsEqual(proposedPath, _containerProject.Index.SourcePath) ||
            ContainerSession.PathsEqual(proposedPath, source) ||
            File.Exists(proposedPath))
        {
            // The default name preserves the original container name. If that would point at
            // the source/baseline or an existing file, stage exports in a sibling folder rather
            // than adding a suffix to the name.
            initialDirectory = Path.Combine(projectDirectory, "Exports");
            if (File.Exists(Path.Combine(initialDirectory, sourceName)))
                initialDirectory = Path.Combine(initialDirectory,
                    DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            try { Directory.CreateDirectory(initialDirectory); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                initialDirectory = projectDirectory;
            }
        }
        using var dialog = new SaveFileDialog
        {
            Title = EditorStrings.T("导出容器","Export container"),
            Filter = string.Format(EditorStrings.T("容器副本 (*{0})|*{0}","Container copy (*{0})|*{0}"), extension),
            DefaultExt = extension.TrimStart('.'),
            FileName = sourceName,
            InitialDirectory = initialDirectory,
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (File.Exists(dialog.FileName) || Directory.Exists(dialog.FileName))
        {
            MessageBox.Show(this, EditorStrings.T("输出位置已存在；导出不会覆盖现有文件，请选择新的文件名。","The output location already exists; export never overwrites existing files. Choose a new file name."),
                EditorStrings.T("导出容器","Export container"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (ContainerSession.PathsEqual(dialog.FileName, source) ||
            ContainerSession.PathsEqual(dialog.FileName, _containerProject.Index.SourcePath))
        {
            MessageBox.Show(this, EditorStrings.T("输出副本不能覆盖基线容器或工程记录的来源容器。","The output copy must not overwrite the baseline container or the container recorded as the project source."),
                EditorStrings.T("导出容器","Export container"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!string.Equals(Path.GetExtension(dialog.FileName), Path.GetExtension(source),
                StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, string.Format(EditorStrings.T("输出副本必须保留容器扩展名 {0}。","The output copy must keep the container extension {0}."), Path.GetExtension(source)),
                EditorStrings.T("导出容器","Export container"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ContainerProjectWriteBack operation = null;
        string ledger = null;
        try
        {
            UseWaitCursor = true;
            ContainerWritePlan fngPlan = null;
            if (_savedFngEdits.Count > 0)
            {
                operation = ContainerProjectWriteBack.Prepare(_projectFilePath, dialog.FileName);
                fngPlan = operation.Plan;
                if (!ContainerSession.PathsEqual(fngPlan.OriginalPath, source) ||
                    fngPlan.WorkingCopySha256 != _containerProject.Index.SourceSha256)
                    throw new InvalidDataException(EditorStrings.T("保存的工程来源与当前窗口不一致，请重新打开工程后再试。","The saved project source no longer matches this window. Reopen the project and try again."));
            }

            bool binaryReady;
            try
            {
                binaryReady = BinaryRuntime.DirectoryPath != null &&
                              !string.IsNullOrWhiteSpace(BinaryRuntime.WorkerHostPath);
            }
            catch (Exception)
            {
                binaryReady = false;
            }
            var exportPlan = ContainerExportPlan.Build(source, _containerProject.Index.SourceLength,
                _containerProject.Index.SourceSha256, dialog.FileName, fngPlan,
                _textureOverrides.Values, binaryReady);
            exportPlan.LedgerDirectory = operation?.LedgerDirectory;
            UseWaitCursor = false;
            using (var preview = new ContainerExportPreviewDialog(exportPlan))
            {
                if (preview.ShowDialog(this) != DialogResult.OK) return;
            }

            ContainerWriteBackReport fngReport = null;
            if (exportPlan.HasFng)
            {
                ledger = operation.LedgerDirectory;
                UseWaitCursor = true;
                fngReport = operation.Execute(message => _workspace.StatusMessage = message);
                UseWaitCursor = false;
            }

            ContainerTextureWriteBackReport textureReport = null;
            string textureFailure = null;
            var replacements = exportPlan.Textures.Select(ToTextureReplacement).ToArray();
            if (replacements.Length > 0)
            {
                if (fngReport == null)
                {
                    UseWaitCursor = true;
                    try
                    {
                        textureReport = ContainerTextureWriteBack.Write(source, dialog.FileName, replacements);
                    }
                    catch (Exception textureError)
                    {
                        textureFailure = textureError.Message;
                    }
                    finally { UseWaitCursor = false; }
                }
                else
                {
                    var texturedPath = dialog.FileName + ".texture-tmp";
                    try
                    {
                        UseWaitCursor = true;
                        textureReport = ContainerTextureWriteBack.Write(dialog.FileName, texturedPath, replacements);
                        File.Move(texturedPath, dialog.FileName, true);
                    }
                    catch (Exception textureError)
                    {
                        textureFailure = textureError.Message;
                    }
                    finally
                    {
                        UseWaitCursor = false;
                        if (File.Exists(texturedPath))
                        {
                            try { File.Delete(texturedPath); }
                            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { }
                        }
                    }
                }
            }

            if (fngReport == null && textureReport == null)
            {
                _workspace.StatusMessage = EditorStrings.T("贴图导出失败，未生成容器副本","Texture export failed; no container copy was created");
                MessageBox.Show(this,
                    EditorStrings.T("贴图导出失败，未生成容器副本。\n\n","Texture export failed; no container copy was created.\n\n") + (textureFailure ?? EditorStrings.T("没有可导出的内容。","There is nothing to export.")),
                    EditorStrings.T("导出容器失败","Container export failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var outputHash = textureReport?.OutputSha256 ?? fngReport?.Sha256After;
            var fngLine = fngReport == null
                ? EditorStrings.T("无 FNG 修改。","No FNG changes.")
                : string.Format(EditorStrings.T("替换 {0} 个 FNG，验证 {1} 个容器块。","Replaced {0} FNG files; verified {1} container chunks."), fngReport.Items.Count, fngReport.VerifiedBlockCount);
            var textureLine = replacements.Length == 0
                ? ""
                : textureReport != null
                    ? string.Format(EditorStrings.T("\n贴图替换 {0} 个（已验证）。","\nReplaced {0} textures (verified)."), textureReport.ReplacedCount) +
                      DescribeTextureWriteBack(textureReport)
                    : EditorStrings.T("\n贴图导出失败，当前副本仅包含 FNG 修改：\n","\nTexture export failed; this copy only contains the FNG changes:\n") + textureFailure;
            _workspace.StatusMessage = textureFailure == null
                ? EditorStrings.T("已导出 · ","Exported · ") + Path.GetFileName(exportPlan.OutputPath)
                : fngReport != null ? EditorStrings.T("FNG 已写入 · 贴图导出失败","FNG written · texture export failed") : EditorStrings.T("贴图导出失败","Texture export failed");
            var warnings = (fngReport?.Warnings ?? new List<string>())
                .Concat(textureReport?.Warnings ?? Array.Empty<string>()).ToArray();
            var summary = textureFailure == null
                ? EditorStrings.T("副本已生成并通过重读验证。","The copy was created and verified by re-reading it.")
                : EditorStrings.T("FNG 副本已生成并通过重读验证；贴图部分失败。","The FNG copy was created and verified by re-reading it; the texture part failed.");
            MessageBox.Show(this,
                $"{summary}\n\n{exportPlan.OutputPath}\n\n" +
                fngLine + textureLine + "\n\n" +
                EditorStrings.T("当前副本 SHA256\n","Current copy SHA256\n") + $"{outputHash}\n\n" +
                (ledger == null ? "" : EditorStrings.T("写回账本及备份\n","Write-back ledger and backup\n") + $"{ledger}\n\n") +
                (warnings.Length == 0 ? "" : string.Join("\n", warnings)),
                textureFailure == null ? EditorStrings.T("容器副本已导出","Container copy exported") : EditorStrings.T("容器副本已导出（贴图失败）","Container copy exported (texture failed)"),
                MessageBoxButtons.OK,
                textureFailure != null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (ProjectBaselineMissingException)
        {
            UseWaitCursor = false;
            _workspace.StatusMessage = EditorStrings.T("工程基线缺失","Project baseline missing");
            MessageBox.Show(this,
                EditorStrings.T("工程基线缺失，无法导出容器。\n\n","The project baseline is missing, so the container cannot be exported.\n\n") +
                EditorStrings.T("请关闭并重新打开该工程，在“恢复工程资源”对话框中选择基线容器后再试。\n\n",
                    "Close and reopen the project, choose a baseline container in the \"Recover project resources\" dialog, and try again.\n\n") +
                string.Format(EditorStrings.T("工程位置：{0}","Project location: {0}"), _projectFilePath),
                EditorStrings.T("工程基线缺失","Project baseline missing"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception error)
        {
            UseWaitCursor = false;
            var published = error is ContainerWriteBackException writeBack && writeBack.Report.Published;
            _workspace.StatusMessage = EditorStrings.T("导出失败","Export failed");
            MessageBox.Show(this,
                (published ? EditorStrings.T("副本已发布，发布后验证或登记失败。\n\n","The copy was published, but the post-publish verification or ledger update failed.\n\n") : "") + error.Message +
                (ledger == null ? "" : EditorStrings.T("\n\n写回账本\n","\n\nWrite-back ledger\n") + $"{ledger}"),
                EditorStrings.T("导出容器失败","Container export failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            operation?.Dispose();
            UseWaitCursor = false;
            SetFormDetails();
        }
    }

    private static string DescribeTextureWriteBack(ContainerTextureWriteBackReport report)
    {
        if (report?.Items == null || report.Items.Count == 0) return "";
        var lines = report.Items.Take(6).Select(item =>
        {
            var kind = item.InputKind == FEngLib.Assets.TextureInputKind.Dds
                ? $"DDS {item.Format} · {item.MipCount} mip"
                : "PNG";
            return string.Format(EditorStrings.T("\n  · {0}：{1} · {2} × {3}","\n  · {0}: {1} · {2} × {3}"), item.TextureName, kind, item.Width, item.Height);
        }).ToArray();
        return string.Join("", lines) + (report.Items.Count > 6 ? EditorStrings.T("\n  ……","\n  …") : "");
    }

    private static ContainerTextureReplacement ToTextureReplacement(ContainerTextureOverride texture) => new()
    {
        TpkName = texture.TargetTpkName,
        TpkOrdinal = texture.TargetTpkOrdinal,
        TextureOrdinal = texture.TargetTextureOrdinal,
        TextureName = texture.TargetTextureName,
        BinKey = texture.TargetBinKey,
        Compression = texture.TargetCompression,
        InputKind = texture.InputKind,
        Data = texture.Data,
        Format = texture.Format,
        Width = texture.Width,
        Height = texture.Height,
        MipCount = texture.MipCount,
    };
}
