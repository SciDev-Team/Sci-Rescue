using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace SciRescue.App;

sealed partial class MainWindow : Form
{
    const string Home = "https://rescue.app/";
    const int WmNcCalcSize = 0x83, WmNcHitTest = 0x84, HtTop = 12, HtTopLeft = 13, HtTopRight = 14;
    const int TopEdge = 5;

    static readonly Color Night = Color.FromArgb(8, 13, 21), Day = Color.FromArgb(223, 233, 241);

    readonly Settings _settings = Settings.Load();
    CoreWebView2Controller? _controller;
    Bridge? _bridge;

    public MainWindow()
    {
        Text = "Sci Rescue";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        BackColor = _settings.Theme == "light" ? Day : Night;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = LogicalToDeviceUnits(new Size(1040, 680));
        Size = LogicalToDeviceUnits(new Size(1320, 860));
        StartPosition = FormStartPosition.CenterScreen;
    }

    public void ApplyTheme(string theme)
    {
        BackColor = theme == "light" ? Day : Night;
        if (_controller is not null) _controller.DefaultBackgroundColor = BackColor;
        PaintFrame();
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        PaintFrame();
        var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = false };
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.DataFolder, Program.IsAdmin ? "view-admin" : "view"), options);
        _controller = await environment.CreateCoreWebView2ControllerAsync(Handle);
        _controller.DefaultBackgroundColor = BackColor;
        Arrange();

        var view = _controller.CoreWebView2;
        var s = view.Settings;
        s.IsNonClientRegionSupportEnabled = true;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.AreHostObjectsAllowed = false;
        view.NavigationStarting += (_, a) => a.Cancel = !a.Uri.StartsWith(Home, StringComparison.Ordinal);
        view.NewWindowRequested += (_, a) => a.Handled = true;
        view.PermissionRequested += (_, a) => a.State = CoreWebView2PermissionState.Deny;
        view.DownloadStarting += (_, a) => a.Cancel = true;

        _bridge = new Bridge(this, view, _settings);
        var media = new Media(environment, _bridge);
        view.AddWebResourceRequestedFilter(Home + "*", CoreWebView2WebResourceContext.All);
        view.WebResourceRequested += media.Serve;
        view.WebMessageReceived += (_, a) => _bridge.Receive(a.WebMessageAsJson);
        view.Navigate(Home);
        _controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
    }

    void Arrange()
    {
        if (_controller is null || WindowState == FormWindowState.Minimized) return;
        var top = WindowState == FormWindowState.Maximized ? 0 : TopEdge;
        _controller.Bounds = new Rectangle(0, top, ClientSize.Width, ClientSize.Height - top);
        _bridge?.WindowChanged(WindowState == FormWindowState.Maximized);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        _controller?.NotifyParentWindowPositionChanged();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && _bridge is { Busy: true } bridge && !bridge.CloseConfirmed)
        {
            e.Cancel = true;
            bridge.AskToClose();
            return;
        }
        _bridge?.Shutdown();
        base.OnFormClosing(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Arrange();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    protected override unsafe void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WmNcCalcSize when m.WParam != 0:
                var rect = (Rect*)m.LParam;
                var top = rect->Top;
                base.WndProc(ref m);
                rect->Top = top + (WindowState == FormWindowState.Maximized || IsZoomed(Handle) ? GetSystemMetricsForDpi(33, (uint)DeviceDpi) + GetSystemMetricsForDpi(92, (uint)DeviceDpi) : 0);
                m.Result = 0;
                return;
            case WmNcHitTest:
                base.WndProc(ref m);
                if (m.Result == 1 && WindowState == FormWindowState.Normal)
                {
                    var p = PointToClient(new Point((short)(m.LParam & 0xFFFF), (short)(m.LParam >> 16 & 0xFFFF)));
                    if (p.Y < TopEdge) m.Result = p.X < 12 ? HtTopLeft : p.X > ClientSize.Width - 12 ? HtTopRight : HtTop;
                }
                return;
        }
        base.WndProc(ref m);
    }

    void PaintFrame()
    {
        if (!IsHandleCreated) return;
        var dark = BackColor == Day ? 0 : 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        var border = BackColor == Day ? 0x00CDBDAE : 0x003D2A1B;
        DwmSetWindowAttribute(Handle, 34, ref border, 4);
    }

    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsZoomed(nint window);
    [LibraryImport("user32")] private static partial int GetSystemMetricsForDpi(int index, uint dpi);
}
