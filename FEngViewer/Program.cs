using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace FEngViewer;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        if (FEngLib.Assets.BinaryRuntime.TryRunWorker(args, out var exitCode))
        { Environment.ExitCode = exitCode; return; }
        var assembly = typeof(Program).Assembly;
        var appHost = Path.Combine(AppContext.BaseDirectory, assembly.GetName().Name + ".exe");
        FEngLib.Assets.BinaryRuntime.WorkerHostPath = File.Exists(appHost) ? appHost : assembly.Location;
        // Pick the saved language before any window or menu text is created.
        EditorStrings.Language = EditorStrings.ParseLanguage(ViewerSettings.Load().Language);
        ApplicationConfiguration.Initialize();
        using var iconStream = typeof(Program).Assembly.GetManifestResourceStream("FEngViewer.Assets.FEngEditor.ico");
        using var icon = new Icon(iconStream);
        using var window = new PackageView { Icon = icon };
        Application.Run(window);
    }
}
