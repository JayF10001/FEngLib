using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FEngLib.Assets;

namespace FEngViewer;

internal sealed class StandaloneFngTargetDialog : Form
{
    private readonly string packageName;
    private readonly Func<string, IReadOnlyList<string>> findPaths;
    private readonly Action<string> rememberFolder;
    private readonly ListView targets = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, ShowItemToolTips = true
    };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0), Height = 56 };
    private readonly Button next = new() { AutoSize = true, Enabled = false };
    private string folder;
    private CancellationTokenSource request;

    public StandaloneFngTargetDialog(string packageName, string folder, Func<string, IReadOnlyList<string>> findPaths,
        Action<string> rememberFolder)
    {
        this.packageName = packageName;
        this.folder = folder;
        this.findPaths = findPaths;
        this.rememberFolder = rememberFolder;
        Text = EditorStrings.T("写回容器", "Write back to container");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(810, 380);
        MinimumSize = new Size(610, 320);
        ShowInTaskbar = false;
        MinimizeBox = false;
        Padding = new Padding(12);
        var title = new Label { Dock = DockStyle.Top, Height = 32, Text = packageName, AutoEllipsis = true };
        targets.Columns.Add(EditorStrings.T("容器", "Container"), 126);
        targets.Columns.Add(EditorStrings.T("操作", "Operation"), 148);
        targets.Columns.Add(EditorStrings.T("所在文件夹", "Folder"), 480);
        targets.SizeChanged += (_, _) =>
            targets.Columns[2].Width = Math.Max(220, targets.ClientSize.Width - targets.Columns[0].Width - targets.Columns[1].Width - 6);
        targets.SelectedIndexChanged += (_, _) =>
        {
            var target = Selected;
            next.Enabled = target?.CanWrite == true;
            if (target != null) status.Text = target.Blocker ?? Operation(target);
        };
        targets.DoubleClick += (_, _) => ConfirmTarget();

        next.Text = EditorStrings.T("继续…", "Continue…");
        next.Click += (_, _) => ConfirmTarget();
        var cancel = new Button { AutoSize = true, Text = EditorStrings.T("取消", "Cancel"), DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0)
        };
        buttons.Controls.AddRange(new Control[]
        {
            cancel, next,
            ActionButton(EditorStrings.T("手选指定容器…", "Choose container…"), ChooseContainer),
            ActionButton(EditorStrings.T("扫描指定目录…", "Scan specified folder…"), ChooseFolder)
        });
        Controls.Add(targets);
        Controls.Add(status);
        Controls.Add(buttons);
        Controls.Add(title);
        AcceptButton = next;
        CancelButton = cancel;
        Shown += async (_, _) =>
        {
            EditorTheme.Apply(this);
            await Scan();
        };
    }

    public StandaloneFngTarget SelectedTarget { get; private set; }
    private StandaloneFngTarget Selected => targets.SelectedItems.Count == 0 ? null :
        targets.SelectedItems[0].Tag as StandaloneFngTarget;

    private static Button ActionButton(string text, Func<Task> action)
    {
        var button = new Button { AutoSize = true, Text = text };
        button.Click += async (_, _) => await action();
        return button;
    }

    private void ConfirmTarget()
    {
        if (Selected is not { CanWrite: true } target) return;
        SelectedTarget = target;
        DialogResult = DialogResult.OK;
    }

    private async Task ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = EditorStrings.T("选择游戏目录或存放容器的文件夹", "Choose the game folder or a folder with containers"),
            SelectedPath = folder ?? "", UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        folder = dialog.SelectedPath;
        rememberFolder(folder);
        await Scan();
    }

    private async Task ChooseContainer()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = EditorStrings.T("容器文件 (*.bun;*.lzc)|*.bun;*.lzc", "Containers (*.bun;*.lzc)|*.bun;*.lzc"),
            Title = EditorStrings.T("选择写回目标容器", "Choose the write-back target container"),
            InitialDirectory = Directory.Exists(folder) ? folder : null
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var path = dialog.FileName;
        await RunInspection(async token =>
        {
            var target = await Task.Run(() => StandaloneFngWriteBack.InspectTarget(path, packageName), token);
            if (!IsCurrent(token)) return;
            var item = Upsert(target);
            item.Selected = true;
            item.Focused = true;
            item.EnsureVisible();
            status.Text = target.Blocker ?? Operation(target);
        });
    }

    private async Task Scan()
    {
        var searchFolder = folder;
        targets.Items.Clear();
        await RunInspection(async token =>
        {
            var paths = await Task.Run(() => findPaths(searchFolder), token);
            var failed = 0;
            foreach (var path in paths)
            {
                if (!IsCurrent(token)) return;
                try
                {
                    var target = await Task.Run(() => StandaloneFngWriteBack.InspectTarget(path, packageName), token);
                    if (!IsCurrent(token)) return;
                    if (target.MatchCount > 0) Upsert(target);
                    else if (target.Blocker != null) failed++;
                }
                catch (Exception error) when (IsInspectionError(error)) { failed++; }
            }
            if (!IsCurrent(token)) return;
            status.Text = targets.Items.Count == 0
                ? EditorStrings.T("没有找到同名包。可扫描指定目录，或手选指定容器。", "No matching package found. Scan a folder or choose a container.")
                : EditorStrings.T("请选择匹配的容器，或手选指定容器。", "Select a matching container or choose a different container.");
            if (failed > 0)
                status.Text += " " + string.Format(EditorStrings.T("有 {0} 个容器未能辨认。", "{0} containers could not be identified."), failed);
            if (targets.Items.Count == 1 && ((StandaloneFngTarget)targets.Items[0].Tag).CanWrite)
                targets.Items[0].Selected = true;
        });
    }

    private async Task RunInspection(Func<CancellationToken, Task> inspect)
    {
        request?.Cancel();
        using var operation = new CancellationTokenSource();
        var token = operation.Token;
        request = operation;
        next.Enabled = false;
        status.Text = EditorStrings.T("正在按内部包名检查容器…", "Checking containers by internal package name…");
        try { await inspect(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsInspectionError(error))
        {
            if (IsCurrent(token)) status.Text = error.Message;
        }
        finally
        {
            if (ReferenceEquals(request, operation))
            {
                request = null;
                if (!IsDisposed) next.Enabled = Selected?.CanWrite == true;
            }
        }
    }

    private bool IsCurrent(CancellationToken token) => !IsDisposed && !token.IsCancellationRequested;

    private ListViewItem Upsert(StandaloneFngTarget target)
    {
        var item = targets.Items.Cast<ListViewItem>().FirstOrDefault(row =>
            row.Tag is StandaloneFngTarget entry && string.Equals(entry.Path, target.Path, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            item = new ListViewItem(new[] { Path.GetFileName(target.Path), "", Path.GetDirectoryName(target.Path) });
            targets.Items.Add(item);
        }
        item.Tag = target;
        item.ToolTipText = target.Path;
        item.SubItems[1].Text = Operation(target);
        return item;
    }

    private static string Operation(StandaloneFngTarget target) => !target.CanWrite
        ? EditorStrings.T("无法写回", "Write-back blocked")
        : target.MatchCount > 0 ? EditorStrings.T("替换同名 FNG", "Replace matching FNG")
        : EditorStrings.T("新增 FNG", "Add FNG");

    private static bool IsInspectionError(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or NotSupportedException or ArgumentException or BadImageFormatException or
        TypeInitializationException or DllNotFoundException or System.Text.Json.JsonException;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        request?.Cancel();
        base.OnFormClosed(e);
    }
}
