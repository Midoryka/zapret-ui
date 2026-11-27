using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Photino.NET;
using ZapretUI.Core.Services;
using ZapretUI.Server;

namespace ZapretUI.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var headlessPort = ParseIntArg(args, "--headless-server=");
        var explicitRoot = ParseStringArg(args, "--root=");
        var autoStrategy = ParseStringArg(args, "--auto-strategy=");
        var noAuth = args.Contains("--no-auth", StringComparer.OrdinalIgnoreCase);

        var rootDir = AppCoordinator.LocateRootDirectory(explicitRoot);
        var coordinator = new AppCoordinator(rootDir);

        if (headlessPort.HasValue)
        {
            RunHeadlessAsync(coordinator, headlessPort.Value, !noAuth).GetAwaiter().GetResult();
            return 0;
        }

        using var singleInstance = new Mutex(true, "ZapretStudioUI_InstanceLock", out bool createdNew);
        if (!createdNew)
        {
            FocusExistingWindow();
            return 0;
        }

        var server = new WebServerHost(coordinator, requireAuth: true, allowHostExplorer: true);
        server.StartAsync(0).GetAwaiter().GetResult();

        if (!string.IsNullOrWhiteSpace(autoStrategy))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                await coordinator.StartStandaloneAsync(autoStrategy);
            });
        }
        else
        {
            var ui = coordinator.Settings.LoadUiSettings();
            if (ui.AutoStartLastStrategy && !string.IsNullOrWhiteSpace(ui.LastSelectedStrategy))
            {
                _ = Task.Run(async () =>
                {
                    var st = await coordinator.GetFullStatusAsync();
                    if (!st.IsServiceRunning && !st.IsStandaloneRunning && (!OperatingSystem.IsWindows() || st.IsAdmin))
                    {
                        await coordinator.StartStandaloneAsync(ui.LastSelectedStrategy);
                    }
                });
            }
        }

        var tgCfg = coordinator.TgProxy.LoadConfig();
        if (tgCfg.AutoStartWithUi)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(250);
                await coordinator.TgProxy.StartAsync();
            });
        }

        var iconPath = ExtractTempIcon(OperatingSystem.IsWindows() ? "zapret.ico" : "zapret.png");
        var url = $"{server.BaseUrl}/?token={Uri.EscapeDataString(server.AuthToken)}";
        var forceExit = false;

        var window = new PhotinoWindow()
            .SetTitle($"Zapret UI v0.4.0 (Core {coordinator.Settings.GetLocalVersion()})")
            .SetUseOsDefaultSize(false)
            .SetSize(1280, 840)
            .SetMinSize(900, 600)
            .Center()
            .SetResizable(true)
            .SetDevToolsEnabled(false)
            .SetContextMenuEnabled(true);

        if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            window.SetIconFile(iconPath);

#if WINDOWS_TRAY
        TrayController? tray = null;
        if (OperatingSystem.IsWindows())
        {
            tray = new TrayController(
                iconPath,
                onShow: () => ShowNativeWindow(window),
                onStopBypass: () => _ = coordinator.Engine.StopStandaloneAsync(),
                onStopTgProxy: () => _ = coordinator.TgProxy.StopAsync(),
                onExit: () =>
                {
                    forceExit = true;
                    window.Close();
                });

            window.RegisterWindowClosingHandler((_, _) =>
            {
                if (forceExit) return false;
                var ui = coordinator.Settings.LoadUiSettings();
                if (ui.MinimizeToTray && (coordinator.Engine.IsAdmin() || coordinator.TgProxy.IsRunning))
                {
                    HideNativeWindow(window);
                    tray.ShowMinimizedBalloon();
                    return true;
                }
                return false;
            });
        }
#endif

        server.OnRequestElevateShutdown += () =>
        {
            forceExit = true;
            try { window.Close(); } catch { Environment.Exit(0); }
        };

        window.Load(url);
        window.WaitForClose();

#if WINDOWS_TRAY
        tray?.Dispose();
#endif

        // Stop standalone process started by UI on clean exit (never touches Windows Service)
        try
        {
            var status = coordinator.GetFullStatusAsync().GetAwaiter().GetResult();
            if (status.IsStandaloneRunning && !string.IsNullOrEmpty(status.ActiveStandaloneStrategy))
            {
                coordinator.Engine.StopStandaloneAsync().GetAwaiter().GetResult();
            }
        }
        catch { }

        try
        {
            coordinator.TgProxy.StopAsync().GetAwaiter().GetResult();
        }
        catch { }

        coordinator.TgProxy.Dispose();
        server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return 0;
    }

    private static async Task RunHeadlessAsync(AppCoordinator coordinator, int port, bool requireAuth)
    {
        var server = new WebServerHost(coordinator, requireAuth: requireAuth, allowHostExplorer: false);
        await server.StartAsync(port);
        Console.WriteLine($"ZAPRET_SERVER_READY|{server.BaseUrl}|{server.AuthToken}");
        Console.Out.Flush();

        var tcs = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            tcs.TrySetResult();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => tcs.TrySetResult();
        await tcs.Task;
        await server.DisposeAsync();
    }

    private static string? ExtractTempIcon(string fileName)
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var resName = $"ZapretUI.Assets.{fileName}";
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream == null) return null;

            var dir = Path.Combine(Path.GetTempPath(), "ZapretStudioUI");
            Directory.CreateDirectory(dir);
            var outPath = Path.Combine(dir, fileName);
            using var fs = File.Create(outPath);
            stream.CopyTo(fs);
            return outPath;
        }
        catch
        {
            return null;
        }
    }

    private static string? ParseStringArg(string[] args, string prefix)
    {
        var hit = args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return hit == null ? null : hit[prefix.Length..].Trim('"');
    }

    private static int? ParseIntArg(string[] args, string prefix)
    {
        var val = ParseStringArg(args, prefix);
        return int.TryParse(val, out var n) ? n : null;
    }

    private static void FocusExistingWindow()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var current = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(current.ProcessName))
            {
                if (p.Id != current.Id && p.MainWindowHandle != IntPtr.Zero)
                {
                    ShowWindow(p.MainWindowHandle, 9);
                    SetForegroundWindow(p.MainWindowHandle);
                    break;
                }
            }
        }
        catch { }
    }

    private static void ShowNativeWindow(PhotinoWindow win)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var h = win.WindowHandle;
            if (h != IntPtr.Zero)
            {
                ShowWindow(h, 9);
                SetForegroundWindow(h);
            }
        }
        catch { }
    }

    private static void HideNativeWindow(PhotinoWindow win)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var h = win.WindowHandle;
            if (h != IntPtr.Zero)
                ShowWindow(h, 0);
        }
        catch { }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}

#if WINDOWS_TRAY
internal sealed class TrayController : IDisposable
{
    private readonly Thread _uiThread;
    private System.Windows.Forms.NotifyIcon? _notifyIcon;
    private System.Windows.Forms.ApplicationContext? _context;
    private bool _balloonShown;

    public TrayController(string? iconPath, Action onShow, Action onStopBypass, Action onStopTgProxy, Action onExit)
    {
        _uiThread = new Thread(() =>
        {
            System.Drawing.Icon? icon = null;
            if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            {
                try { icon = new System.Drawing.Icon(iconPath); } catch { }
            }
            icon ??= System.Drawing.SystemIcons.Shield;

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Открыть Zapret UI", null, (_, _) => onShow());
            menu.Items.Add("Остановить обход", null, (_, _) => onStopBypass());
            menu.Items.Add("Остановить TG Proxy", null, (_, _) => onStopTgProxy());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Выход", null, (_, _) => onExit());

            _notifyIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon = icon,
                Text = "Zapret UI",
                Visible = true,
                ContextMenuStrip = menu
            };
            _notifyIcon.DoubleClick += (_, _) => onShow();

            _context = new System.Windows.Forms.ApplicationContext();
            System.Windows.Forms.Application.Run(_context);
        });
        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.IsBackground = true;
        _uiThread.Start();
    }

    public void ShowMinimizedBalloon()
    {
        if (_balloonShown || _notifyIcon == null) return;
        _balloonShown = true;
        try
        {
            _notifyIcon.ShowBalloonTip(
                2500,
                "Zapret UI",
                "Приложение свернуто в системный трей и продолжает работать.",
                System.Windows.Forms.ToolTipIcon.Info);
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            if (_notifyIcon != null) _notifyIcon.Visible = false;
            _context?.ExitThread();
            _notifyIcon?.Dispose();
        }
        catch { }
    }
}
#endif
