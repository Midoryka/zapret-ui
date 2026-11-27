using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ZapretUI.Core.Models;
using ZapretUI.Core.Services;

namespace ZapretUI.Core.Platform;

public sealed class MacOsPlatformEngine : IPlatformEngine
{
    private const string LaunchLabel = "com.zapret.ui";
    private readonly string _rootDir;
    private readonly LogService _log;
    private string? _trackedStrategyId;
    private DateTimeOffset? _trackedStartedAt;

    public string PlatformId => "macos";
    public string PlatformDisplayName => "macOS (tpws)";
    public string EngineBinaryName => "tpws";

    public MacOsPlatformEngine(string rootDir, LogService log)
    {
        _rootDir = rootDir;
        _log = log;
    }

    public bool IsAdmin() => GetEffectiveUid() == 0;
    public bool CanElevate() => true;

    public ActionResult ElevateSelf(string? autoStrategyId = null)
    {
        return ActionResult.Fail("На macOS в режиме SOCKS5 права root не требуются; для pf-перенаправления используется системный запрос пароля.");
    }

    public async Task<EngineStatus> GetStatusAsync(
        SettingsService settingsService,
        ListsService listsService,
        CancellationToken ct = default)
    {
        var ui = settingsService.LoadUiSettings();
        var tpwsPath = FindTpws();
        var pgrep = await ProcessRunner.RunAsync("pgrep", "-x tpws", ct: ct);
        var isRunning = pgrep.ExitCode == 0 && int.TryParse(pgrep.StdOut.Trim().Split('\n').FirstOrDefault(), out var pid);
        int? runningPid = isRunning ? int.Parse(pgrep.StdOut.Trim().Split('\n').First()) : null;

        var plistPath = GetLaunchAgentPath();
        var svcInstalled = File.Exists(plistPath);

        return new EngineStatus
        {
            Platform = PlatformId,
            PlatformDisplayName = PlatformDisplayName,
            Version = settingsService.GetLocalVersion(),
            RootDirectory = _rootDir,
            IsAdmin = IsAdmin(),
            CanElevate = true,
            IsStandaloneRunning = isRunning && !svcInstalled,
            StandalonePid = isRunning && !svcInstalled ? runningPid : null,
            ActiveStandaloneStrategy = isRunning ? _trackedStrategyId : null,
            StandaloneStartedAt = isRunning ? _trackedStartedAt : null,
            IsServiceInstalled = svcInstalled,
            IsServiceRunning = isRunning && svcInstalled,
            ServiceState = svcInstalled ? (isRunning ? "RUNNING" : "STOPPED") : "NOT_INSTALLED",
            ServiceStrategy = svcInstalled ? _trackedStrategyId : null,
            DriverPresent = tpwsPath != null,
            DriverRunning = isRunning,
            EngineBinaryName = EngineBinaryName,
            EngineBinaryPresent = tpwsPath != null,
            TcpTimestampsEnabled = true,
            PlatformNotesRu = "На macOS используется tpws (TCP HTTP/TLS desync через локальный SOCKS5 прокси или pf). Нативный UDP-обход WinDivert на macOS аппаратно отсутствует.",
            PlatformNotesEn = "macOS runs tpws (TCP HTTP/TLS desync via local SOCKS5 proxy or pf). Raw UDP fake injection (WinDivert/nfqws) is not supported natively on macOS.",
            GameFilter = settingsService.LoadGameFilter(),
            IpsetMode = listsService.GetIpsetMode(),
            AutoUpdateCheckEnabled = settingsService.IsAutoUpdateCheckEnabled(),
            UiSettings = ui
        };
    }

    public async Task<ActionResult> StartStandaloneAsync(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        UiSettings uiSettings,
        CancellationToken ct = default)
    {
        var lists = new ListsService(_rootDir);
        lists.EnsureUserListsInitialized();

        var tpwsPath = FindTpws();
        if (tpwsPath == null)
            return ActionResult.Fail("Бинарник tpws для macOS не найден. Запустите scripts/install-zapret-bins.sh для сборки/установки tpws.");

        await StopStandaloneAsync(ct);

        var port = uiSettings.MacSocksPort > 0 ? uiSettings.MacSocksPort : 1080;
        var args = UnixStrategyTranslator.BuildTpwsArgs(strategy, _rootDir, socksMode: true, port: port);

        var psi = new ProcessStartInfo
        {
            FileName = tpwsPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var proc = Process.Start(psi);
        if (proc == null)
            return ActionResult.Fail("Не удалось запустить tpws.");

        await Task.Delay(400, ct);
        if (proc.HasExited)
            return ActionResult.Fail($"tpws завершился с кодом {proc.ExitCode}.");

        _trackedStrategyId = strategy.Id;
        _trackedStartedAt = DateTimeOffset.Now;
        _log.Success("macos", $"tpws SOCKS5 запущен на 127.0.0.1:{port} ({strategy.Id})");
        return ActionResult.Ok($"tpws SOCKS5 запущен на 127.0.0.1:{port} ({strategy.DisplayName}). Укажите этот SOCKS5 в настройках сети или Discord.");
    }

    public async Task<ActionResult> StopStandaloneAsync(CancellationToken ct = default)
    {
        await ProcessRunner.RunAsync("pkill", "-x tpws", ct: ct);
        _trackedStrategyId = null;
        _trackedStartedAt = null;
        return ActionResult.Ok("tpws остановлен.");
    }

    public async Task<ActionResult> InstallServiceAsync(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        UiSettings uiSettings,
        CancellationToken ct = default)
    {
        var tpwsPath = FindTpws();
        if (tpwsPath == null)
            return ActionResult.Fail("Бинарник tpws не найден. Запустите scripts/install-zapret-bins.sh.");

        var port = uiSettings.MacSocksPort > 0 ? uiSettings.MacSocksPort : 1080;
        var args = UnixStrategyTranslator.BuildTpwsArgs(strategy, _rootDir, socksMode: true, port: port);
        var argXml = string.Join("\n", args.Select(a => $"        <string>{System.Security.SecurityElement.Escape(a)}</string>"));

        var plist = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>{LaunchLabel}</string>
              <key>ProgramArguments</key>
              <array>
                <string>{System.Security.SecurityElement.Escape(tpwsPath)}</string>
            {argXml}
              </array>
              <key>RunAtLoad</key>
              <true/>
              <key>KeepAlive</key>
              <true/>
            </dict>
            </plist>
            """;

        var plistPath = GetLaunchAgentPath();
        Directory.CreateDirectory(Path.GetDirectoryName(plistPath)!);
        await File.WriteAllTextAsync(plistPath, plist, new UTF8Encoding(false), ct);
        await ProcessRunner.RunAsync("launchctl", $"unload \"{plistPath}\"", ct: ct);
        var res = await ProcessRunner.RunAsync("launchctl", $"load \"{plistPath}\"", ct: ct);

        _trackedStrategyId = strategy.Id;
        return res.ExitCode == 0
            ? ActionResult.Ok($"LaunchAgent {LaunchLabel} установлен и запущен.")
            : ActionResult.Fail("Не удалось загрузить LaunchAgent.", res.StdErr);
    }

    public async Task<ActionResult> RemoveServiceAsync(CancellationToken ct = default)
    {
        var plistPath = GetLaunchAgentPath();
        if (File.Exists(plistPath))
        {
            await ProcessRunner.RunAsync("launchctl", $"unload \"{plistPath}\"", ct: ct);
            File.Delete(plistPath);
        }
        await StopStandaloneAsync(ct);
        return ActionResult.Ok("LaunchAgent удалён.");
    }

    public Task<List<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var tpws = FindTpws();
        var items = new List<DiagnosticItem>
        {
            new()
            {
                Id = "mac_tpws",
                TitleRu = "Бинарник tpws для macOS",
                TitleEn = "macOS tpws binary",
                Status = tpws != null ? "ok" : "error",
                MessageRu = tpws != null ? $"Найден tpws: {tpws}" : "tpws не найден.",
                MessageEn = tpws != null ? $"Found tpws: {tpws}" : "tpws not found.",
                HelpRu = tpws == null ? "Запустите scripts/install-zapret-bins.sh на macOS для сборки tpws из bol-van/zapret." : null
            },
            new()
            {
                Id = "mac_scope",
                TitleRu = "Совместимость режима macOS",
                TitleEn = "macOS engine scope",
                Status = "info",
                MessageRu = "tpws работает как локальный SOCKS5-прокси (TCP: YouTube, веб-версия Discord). Для голоса Discord UDP на Mac используйте системный/роутерный zapret.",
                MessageEn = "tpws operates as a local SOCKS5 proxy (TCP: YouTube, Discord Web)."
            }
        };
        return Task.FromResult(items);
    }

    public Task<ActionResult> RunDiagnosticFixAsync(string fixActionId, CancellationToken ct = default)
    {
        if (fixActionId == "clear_discord_cache")
            return ClearDiscordCacheAsync(ct);
        return Task.FromResult(ActionResult.Fail("Действие не поддерживается на macOS."));
    }

    public async Task<ActionResult> ClearDiscordCacheAsync(CancellationToken ct = default)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var baseDir = Path.Combine(home, "Library", "Application Support");
        var cleared = new List<string>();
        await ProcessRunner.RunAsync("pkill", "-x Discord", ct: ct);

        foreach (var d in new[] { "discord", "discordptb", "discordcanary" })
        {
            var full = Path.Combine(baseDir, d);
            if (!Directory.Exists(full)) continue;
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                var p = Path.Combine(full, sub);
                if (Directory.Exists(p))
                {
                    try { Directory.Delete(p, true); cleared.Add($"{d}/{sub}"); } catch { }
                }
            }
        }
        return ActionResult.Ok(cleared.Count > 0 ? $"Очищен кэш: {string.Join(", ", cleared)}" : "Кэш Discord не найден.");
    }

    public string BuildPreviewCommand(StrategyInfo strategy, GameFilterSettings gameFilter, UiSettings uiSettings)
    {
        var port = uiSettings.MacSocksPort > 0 ? uiSettings.MacSocksPort : 1080;
        var args = UnixStrategyTranslator.BuildTpwsArgs(strategy, _rootDir, true, port);
        return $"tpws {string.Join(' ', args)}";
    }

    private string? FindTpws()
    {
        var arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        var candidates = new[]
        {
            Path.Combine(_rootDir, "bin", "macos", arch, "tpws"),
            Path.Combine(_rootDir, "bin", "macos", "tpws"),
            Path.Combine(_rootDir, "bin", "tpws"),
            "/opt/zapret/tpws/tpws",
            "/opt/homebrew/bin/tpws",
            "/usr/local/bin/tpws"
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string GetLaunchAgentPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, "Library", "LaunchAgents", $"{LaunchLabel}.plist");
    }

    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();
    private static uint GetEffectiveUid()
    {
        try { return OperatingSystem.IsMacOS() ? geteuid() : 1000; }
        catch { return 1000; }
    }
}
