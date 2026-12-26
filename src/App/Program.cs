using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Web.WebView2.Core;

namespace SciRescue.App;

static class Program
{
    public static readonly bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static readonly string DataFolder = Environment.GetEnvironmentVariable("SCIRESCUE_DATA") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SciDev", "Sci Rescue");

    static FileStream? _loader;

    [STAThread]
    static void Main(string[] args)
    {
        Updater.FinishInstall(args);
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(DataFolder);
        PrepareLoader();
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            var page = new TaskDialogButton("Get WebView2");
            if (TaskDialog.ShowDialog(new TaskDialogPage
                {
                    Caption = "Sci Rescue", Heading = "One Windows component is missing", Icon = TaskDialogIcon.Information,
                    Text = "Sci Rescue draws its window with Microsoft Edge WebView2. Install it from Microsoft, then open Sci Rescue again.",
                    Buttons = { page, TaskDialogButton.Close }
                }) == page)
                Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
            return;
        }
        Application.Run(new MainWindow());
    }

    /// <summary>The file stays open without write sharing, so nothing can swap it before it is loaded into an elevated process.</summary>
    static void PrepareLoader()
    {
        var folder = Path.Combine(DataFolder, IsAdmin ? "bin-admin" : "bin");
        var path = Path.Combine(folder, "WebView2Loader.dll");
        Directory.CreateDirectory(folder);
        using var packed = typeof(Program).Assembly.GetManifestResourceStream("WebView2Loader.dll")!;
        var wanted = new byte[packed.Length];
        packed.ReadExactly(wanted);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(wanted)) File.WriteAllBytes(path, wanted);
        _loader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var current = new byte[wanted.Length];
        if (_loader.Length != wanted.Length || _loader.ReadAtLeast(current, wanted.Length, false) != wanted.Length || !current.AsSpan().SequenceEqual(wanted))
            throw new InvalidOperationException("WebView2Loader.dll was changed by another program.");
        CoreWebView2Environment.SetLoaderDllFolderPath(folder);
    }

    public static bool RestartAsAdmin()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
