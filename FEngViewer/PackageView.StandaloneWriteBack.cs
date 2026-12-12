using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using FEngLib.Assets;

namespace FEngViewer;

public partial class PackageView
{
    private string _standaloneContainerFolder;
    private bool _writingStandaloneFng;

    private async Task WriteBackActiveStandaloneFng()
    {
        var document = ActiveDocument;
        if (_writingStandaloneFng || _containerProject != null || document is not { Project: null, Package: not null }) return;
        var packageName = document.Package.Name;
        if (string.IsNullOrWhiteSpace(packageName))
        {
            MessageBox.Show(this, EditorStrings.T("当前 FNG 缺少内部包名。", "This FNG has no internal package name."));
            return;
        }

        _writingStandaloneFng = true;
        _standaloneWriteBackMenu.Enabled = false;
        try
        {
            var loosePaths = new[] { document.SourcePath, document.FilePath };
            var known = _recentEntries.Where(entry => entry.Kind == RecentEntryKind.Container).Select(entry => entry.Path)
                .Concat(_textureSourceSettings.Archives).ToArray();
            using var targetDialog = new StandaloneFngTargetDialog(packageName, _standaloneContainerFolder,
                folder => FindStandaloneContainers(folder, loosePaths, known), folder =>
                {
                    _standaloneContainerFolder = folder;
                    SaveLayoutState();
                });
            if (targetDialog.ShowDialog(this) != DialogResult.OK) return;
            var target = targetDialog.SelectedTarget;
            var extension = Path.GetExtension(target.Path);
            using var outputDialog = new SaveFileDialog
            {
                Title = EditorStrings.T("保存新容器副本", "Save new container copy"),
                Filter = $"*{extension}|*{extension}",
                DefaultExt = extension.TrimStart('.'),
                FileName = Path.GetFileNameWithoutExtension(target.Path) + ".edited" + extension,
                InitialDirectory = Path.GetDirectoryName(document.FilePath),
                OverwritePrompt = false
            };
            if (outputDialog.ShowDialog(this) != DialogResult.OK) return;

            ValidateChildren();
            viewOutput.CancelInteraction();
            var chunk = EncodePackageChunk(document.Package);
            var output = outputDialog.FileName;
            using var operation = await Task.Run(() => StandaloneFngWriteBack.Prepare(target, packageName, chunk, output));
            if (IsDisposed) return;
            using (var preview = new WriteBackPreviewDialog(operation.Plan))
                if (preview.ShowDialog(this) != DialogResult.OK) return;

            UseWaitCursor = true;
            IProgress<string> progress = new Progress<string>(message =>
            {
                if (IsDisposed) return;
                _workspace.StatusMessage = message;
                SetFormDetails();
            });
            var report = await Task.Run(() => operation.Execute(progress.Report));
            if (IsDisposed) return;
            UseWaitCursor = false;
            RememberRecentContainer(target.Path);
            var summary = report.Items[0].IsAddition
                ? EditorStrings.T("已新增 FNG", "FNG added")
                : EditorStrings.T("已替换同名 FNG", "Matching FNG replaced");
            _workspace.StatusMessage = summary + " · " + Path.GetFileName(output);
            SetFormDetails();
            MessageBox.Show(this, summary + Environment.NewLine + packageName + Environment.NewLine + output +
                Environment.NewLine + EditorStrings.T("已通过重读校验。", "Verified by reopening the copy.") +
                (report.Warnings.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, report.Warnings)),
                EditorStrings.T("容器副本已生成", "Container copy created"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error)
        {
            if (IsDisposed) return;
            UseWaitCursor = false;
            var message = error is ContainerWriteBackException { Report.Published: true } published
                ? EditorStrings.T("副本已生成，但写回后的检查或登记未完成。", "The copy exists, but final verification or recording did not finish.") +
                  Environment.NewLine + published.Report.WorkingCopyPath + Environment.NewLine + error.Message
                : error.Message;
            _workspace.StatusMessage = EditorStrings.T("写回容器未完成", "Container write-back did not finish");
            SetFormDetails();
            MessageBox.Show(this, message, EditorStrings.T("写回容器", "Write back to container"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _writingStandaloneFng = false;
            if (!IsDisposed)
            {
                UseWaitCursor = false;
                _standaloneWriteBackMenu.Enabled = _containerProject == null &&
                    ActiveDocument is { Project: null, Package: not null };
            }
        }
    }

    internal static IReadOnlyList<string> FindStandaloneContainers(string searchFolder,
        IReadOnlyList<string> loosePaths, IReadOnlyList<string> knownPaths)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string file)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file) || !IsContainerPath(file)) return;
            var full = Path.GetFullPath(file);
            if (seen.Add(full)) paths.Add(full);
        }

        void ScanDirectory(string directory)
        {
            if (!Directory.Exists(directory) || !scanned.Add(Path.GetFullPath(directory))) return;
            try
            {
                foreach (var file in Directory.GetFiles(directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    Add(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        void ScanGameFolders(string directory)
        {
            if (!Directory.Exists(directory)) return;
            ScanDirectory(Path.Combine(directory, "GLOBAL"));
            ScanDirectory(Path.Combine(directory, "FRONTEND"));
        }

        var provenance = loosePaths.Select(ReadStandaloneSourcePath).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        foreach (var path in provenance) Add(path);
        ScanGameFolders(searchFolder);
        ScanDirectory(searchFolder);
        if (Directory.Exists(searchFolder))
        {
            var folder = Path.TrimEndingDirectorySeparator(searchFolder);
            var name = Path.GetFileName(folder);
            if (name.Equals("GLOBAL", StringComparison.OrdinalIgnoreCase) || name.Equals("FRONTEND", StringComparison.OrdinalIgnoreCase))
                ScanGameFolders(Path.GetDirectoryName(folder));
        }
        foreach (var path in knownPaths) Add(path);
        foreach (var path in loosePaths.Concat(provenance).Concat(knownPaths).Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            var directory = Path.GetDirectoryName(path);
            ScanDirectory(directory);
            for (var parent = directory; !string.IsNullOrWhiteSpace(parent); parent = Path.GetDirectoryName(parent))
                ScanGameFolders(parent);
        }
        return paths;
    }

    private static string ReadStandaloneSourcePath(string fng)
    {
        if (string.IsNullOrWhiteSpace(fng)) return null;
        try
        {
            var path = fng + ".source.json";
            if (!File.Exists(path)) return null;
            using var manifest = JsonDocument.Parse(File.ReadAllText(path));
            return manifest.RootElement.ValueKind == JsonValueKind.Object &&
                manifest.RootElement.TryGetProperty("SourcePath", out var source) && source.ValueKind == JsonValueKind.String
                ? source.GetString() : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
