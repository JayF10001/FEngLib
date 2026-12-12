using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FEngLib.Assets;

public sealed record StandaloneFngTarget(string Path, string Sha256, int MatchCount, string Blocker)
{
    public bool CanWrite => Blocker == null;
}

/// <summary>Imports one loose FNG through Binary into a verified new container copy.</summary>
public sealed class StandaloneFngWriteBack : IDisposable
{
    private readonly ContainerSession session;
    private readonly string stagingFile;
    private bool started;
    private bool disposed;

    private StandaloneFngWriteBack(ContainerSession session, ContainerWritePlan plan, string stagingFile)
    {
        this.session = session;
        this.stagingFile = stagingFile;
        Plan = plan;
    }

    public ContainerWritePlan Plan { get; }

    public static StandaloneFngTarget InspectTarget(string path, string packageName)
    {
        var project = ContainerProject.Open(path);
        var index = project.Index;
        var blocks = index.Blocks.Where(block => block.Kind is ContainerBlockKind.Fng or ContainerBlockKind.CompressedFng).ToArray();
        var unresolved = blocks.Where(block => block.PackageName == null).ToArray();
        var decoded = unresolved.Length == 0 ? null : project.ReadFngNames(unresolved);
        var names = blocks.Select(block => block.PackageName ?? decoded?.GetValueOrDefault(block.Offset)).ToArray();
        var matches = names.Count(name => string.Equals(name, packageName, StringComparison.OrdinalIgnoreCase));
        var blocker = index.Blocks.Count == 0 ? "文件不包含有效容器块。" :
            names.Any(name => name == null) ? "容器存在未能解析包名的 FNG。" :
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ? "容器存在同名 FNG，Binary 无法无歧义写回。" :
            index.SourceLength > (1 << 26) ? "Binary 重建暂支持不超过 64 MiB 的容器。" : null;
        return new StandaloneFngTarget(index.SourcePath, index.SourceSha256, matches, blocker);
    }

    public static StandaloneFngWriteBack Prepare(StandaloneFngTarget target, string packageName,
        byte[] chunk, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(chunk);
        if (!target.CanWrite) throw new InvalidDataException(target.Blocker);
        var source = Path.GetFullPath(target.Path);
        var output = Path.GetFullPath(outputPath);
        if (ContainerSession.PathsEqual(source, output) ||
            !string.Equals(Path.GetExtension(source), Path.GetExtension(output), StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择独立的新副本路径并保留容器扩展名。");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("输出位置已存在，请选择新文件。");

        var container = FngContainer.Open(source);
        if (container.SourceSha256 != target.Sha256)
            throw new InvalidDataException("目标容器在选择后发生了变化，请重新选择。");
        var id = Guid.NewGuid().ToString("N");
        var ledger = Path.Combine(output + ".writeback", id);
        var session = ContainerSession.ForNewCopy(source, container.SourceLength, container.SourceSha256, ledger, output);
        var plan = new ContainerWritePlan
        {
            CreatedAt = DateTimeOffset.UtcNow,
            OriginalPath = source,
            WorkingCopyPath = output,
            WorkingCopyLength = container.SourceLength,
            WorkingCopySha256 = container.SourceSha256,
            BlockCount = container.BlockCount,
            BackupPath = Path.Combine(ledger, "source.bak"),
            PendingChangeCount = 1,
            RebuildWithBinary = true,
            PreserveUntouchedBlocks = true,
            PublishNewCopy = true
        };
        ContainerWritePlanner.ValidateBinaryBaseline(plan, container);
        if (plan.IsBlocked) return new StandaloneFngWriteBack(session, plan, null);

        var staged = Path.Combine(Path.GetTempPath(), "feng-fng-import-" + id + ".fng");
        try
        {
            using (var stream = File.Open(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(chunk);
            var fng = ContainerWritePlanner.InspectChunkFile(staged);
            if (!fng.CanExtract || !string.Equals(fng.Name, packageName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("当前文档无法生成包名一致的独立 FNG。");

            var current = container.Entries.SingleOrDefault(entry => string.Equals(entry.Name, fng.Name, StringComparison.OrdinalIgnoreCase));
            var item = new WriteBackPlanItem
            {
                PackageName = fng.Name,
                BlockOffset = current?.Offset ?? -1,
                ChunkId = current?.ChunkId ?? fng.ChunkId,
                StoredLength = current?.StoredLength ?? 0,
                CurrentBlockSha256 = current?.Sha256,
                ReplacementPath = staged,
                ReplacementStoredLength = fng.StoredLength,
                ReplacementSha256 = fng.Sha256,
                IsAddition = current == null
            };
            if (item.IsAddition != (target.MatchCount == 0))
                throw new InvalidDataException("目标包名的匹配结果已变化，请重新选择容器。");
            plan.Items.Add(item);
            ContainerWritePlanner.RecordBinaryBaseline(plan, container);
            if (item.IsAddition) plan.ExpectedFngs.Add(item.PackageName, item.ReplacementSha256);
            var binding = new ContainerFngBinding
            {
                PackageName = item.PackageName, BlockOffset = item.BlockOffset, ChunkId = item.ChunkId,
                StoredLength = item.StoredLength, ExtractedSha256 = item.CurrentBlockSha256
            };
            binding.RecordSaved(staged, fng.Sha256);
            session.Bindings.Add(binding);
            return new StandaloneFngWriteBack(session, plan, staged);
        }
        catch
        {
            DeleteStaged(staged);
            throw;
        }
    }

    public ContainerWriteBackReport Execute(Action<string> progress = null)
    {
        if (disposed) throw new ObjectDisposedException(nameof(StandaloneFngWriteBack));
        if (started || !Plan.IsExecutable) throw new InvalidOperationException("请生成可执行的写回清单。");
        started = true;
        Directory.CreateDirectory(session.SessionDirectory);
        session.Save();
        AtomicJsonFile.Write(Path.Combine(session.SessionDirectory, "plan.json"), Plan);
        return ContainerWriteBackExecutor.Execute(session, Plan, progress);
    }

    public void Dispose()
    {
        disposed = true;
        DeleteStaged(stagingFile);
    }

    private static void DeleteStaged(string path)
    {
        if (path == null) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
