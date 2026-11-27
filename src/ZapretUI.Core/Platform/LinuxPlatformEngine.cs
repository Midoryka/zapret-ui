using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ZapretUI.Core.Models;
using ZapretUI.Core.Services;

namespace ZapretUI.Core.Platform;

public sealed class LinuxPlatformEngine : IPlatformEngine
{
    private const int QueueNum = 200;
    private const string PidFile = "/tmp/zapret-ui.pid";
    private const string ServiceName = "zapret-ui.service";

    private readonly string _rootDir;
    private readonly LogService _log;
    private string? _trackedStrategyId;
    private DateTimeOffset? _trackedStartedAt;

    public string PlatformId => "linux";
    public string PlatformDisplayName => "Linux (nfqws / tpws)";
    public string EngineBinaryName => "nfqws";

    public LinuxPlatformEngine(string rootDir, LogService log)
    {
        _rootDir = rootDir;
        _log = log;
    }

    public bool IsAdmin() => Environment.UserName == "root" || GetEffectiveUid() == 0;
    public bool CanElevate() => FindCommand("pkexec") != null || FindCommand("sudo") != null;

    public ActionResult ElevateSelf(string? autoStrategyId = null)
    {
        return ActionResult.Fail("На Linux права root запрашиваются автоматически через pkexec/sudo при запуске обхода или службы.");
    }

    public async Task<EngineStatus> GetStatusAsync(
        SettingsService settingsService,
        ListsService listsService,
        CancellationToken ct = default)
    {
        var ui = settingsService.LoadUiSettings();
        var useTpws = string.Equals(ui.LinuxBackendMode, "tpws", StringComparison.OrdinalIgnoreCase);
        var binPath = useTpws ? FindBinary("tpws") : FindBinary("nfqws");
        var binName = useTpws ? "tpws" : "nfqws";

        var procName = binName;
        var pidRes = await ProcessRunner.RunAsync("pgrep", $"-x {procName}", ct: ct);
        var isProcRunning = pidRes.ExitCode == 0 && int.TryParse(pidRes.StdOut.Trim().Split('\n').FirstOrDefault(), out var pid);
        int? runningPid = isProcRunning ? int.Parse(pidRes.StdOut.Trim().Split('\n').First()) : null;

        var svcStateOut = await ProcessRunner.RunAsync("systemctl", $"is-active {ServiceName}", ct: ct);
        var svcState = svcStateOut.ExitCode == 0 ? "RUNNING" : "STOPPED";
        var svcExistsOut = await ProcessRunner.RunAsync("systemctl", $"cat {ServiceName}", ct: ct);
        var svcInstalled = svcExistsOut.ExitCode == 0;

        var hasNft = FindCommand("nft") != null;
        var hasIpt = FindCommand("iptables") != null;

        return new EngineStatus
        {
            Platform = PlatformId,
            PlatformDisplayName = PlatformDisplayName,
            Version = settingsService.GetLocalVersion(),
            RootDirectory = _rootDir,
            IsAdmin = IsAdmin(),
            CanElevate = CanElevate(),
            IsStandaloneRunning = isProcRunning && svcState != "RUNNING",
            StandalonePid = isProcRunning && svcState != "RUNNING" ? runningPid : null,
            ActiveStandaloneStrategy = isProcRunning ? _trackedStrategyId : null,
            StandaloneStartedAt = isProcRunning ? _trackedStartedAt : null,
            IsServiceInstalled = svcInstalled,
            IsServiceRunning = svcState == "RUNNING",
            ServiceState = svcInstalled ? svcState : "NOT_INSTALLED",
            ServiceStrategy = svcInstalled ? ReadServiceStrategyComment() : null,
            DriverPresent = hasNft || hasIpt,
            DriverRunning = isProcRunning && (hasNft || hasIpt),
            EngineBinaryName = binName,
            EngineBinaryPresent = binPath != null,
            TcpTimestampsEnabled = true,
            PlatformNotesRu = binPath != null
                ? $"Linux адаптер активен ({binName}: {binPath}). Стратегии автоматически транслируются для {binName} + {(hasNft ? "nftables" : "iptables")}."
                : $"Бинарник {binName} не найден. Запустите scripts/install-zapret-bins.sh (или установите zapret), чтобы скачать/собрать nfqws и tpws.",
            PlatformNotesEn = binPath != null
                ? $"Linux adapter active ({binName}: {binPath}). Batch strategies are translated to {binName} + {(hasNft ? "nftables" : "iptables")}."
                : $"{binName} binary not found. Run scripts/install-zapret-bins.sh to install official bol-van/zapret binaries.",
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

        var useTpws = string.Equals(uiSettings.LinuxBackendMode, "tpws", StringComparison.OrdinalIgnoreCase);
        var binPath = useTpws ? FindBinary("tpws") : FindBinary("nfqws");
        if (binPath == null)
        {
            return ActionResult.Fail(
                $"Не найден бинарник {(useTpws ? "tpws" : "nfqws")}. Выполните scripts/install-zapret-bins.sh для установки бинарников zapret под Linux.");
        }

        await StopStandaloneAsync(ct);

        if (useTpws)
        {
            var tpwsArgs = UnixStrategyTranslator.BuildTpwsArgs(strategy, _rootDir, socksMode: true, port: 1080);
            var psi = new ProcessStartInfo { FileName = binPath, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in tpwsArgs) psi.ArgumentList.Add(a);
            Process.Start(psi);
            _trackedStrategyId = strategy.Id;
            _trackedStartedAt = DateTimeOffset.Now;
            _log.Success("linux", $"Запущен tpws SOCKS5 на 127.0.0.1:1080 со стратегией {strategy.Id}");
            return ActionResult.Ok($"tpws SOCKS5 запущен на 127.0.0.1:1080 ({strategy.DisplayName}).");
        }

        var (nfqArgs, tcpPorts, udpPorts) = UnixStrategyTranslator.BuildNfqwsArgs(strategy, gameFilter, _rootDir, QueueNum);
        var scriptPath = Path.Combine(Path.GetTempPath(), "zapret-ui-linux-start.sh");
        var script = BuildLinuxStartScript(binPath, nfqArgs, tcpPorts, udpPorts);
        await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(false), ct);

        var runOut = await RunElevatedShellAsync(scriptPath, ct);
        if (runOut.ExitCode != 0)
            return ActionResult.Fail("Не удалось запустить nfqws и правила NFQUEUE.", runOut.StdOut + runOut.StdErr);

        _trackedStrategyId = strategy.Id;
        _trackedStartedAt = DateTimeOffset.Now;
        _log.Success("linux", $"Запущен nfqws + NFQUEUE для {strategy.Id}");
        return ActionResult.Ok($"nfqws запущен ({strategy.DisplayName}).");
    }

    public async Task<ActionResult> StopStandaloneAsync(CancellationToken ct = default)
    {
        var scriptPath = Path.Combine(Path.GetTempPath(), "zapret-ui-linux-stop.sh");
        var script = """
            #!/usr/bin/env bash
            set +e
            if [ -f /tmp/zapret-ui.pid ]; then
              kill "$(cat /tmp/zapret-ui.pid)" 2>/dev/null || true
              rm -f /tmp/zapret-ui.pid
            fi
            pkill -x nfqws 2>/dev/null || true
            pkill -x tpws 2>/dev/null || true
            if command -v nft >/dev/null 2>&1; then
              nft delete table inet zapret_ui 2>/dev/null || true
            fi
            if command -v iptables >/dev/null 2>&1; then
              iptables -D OUTPUT -j ZAPRET_UI 2>/dev/null || true
              iptables -F ZAPRET_UI 2>/dev/null || true
              iptables -X ZAPRET_UI 2>/dev/null || true
            fi
            """;
        await File.WriteAllTextAsync(scriptPath, script.Replace("\r\n", "\n"), new UTF8Encoding(false), ct);
        await RunElevatedShellAsync(scriptPath, ct);
        _trackedStrategyId = null;
        _trackedStartedAt = null;
        return ActionResult.Ok("Linux обход остановлен и правила брандмауэра очищены.");
    }

    public async Task<ActionResult> InstallServiceAsync(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        UiSettings uiSettings,
        CancellationToken ct = default)
    {
        var binPath = FindBinary("nfqws");
        if (binPath == null)
            return ActionResult.Fail("Бинарник nfqws не найден. Установите его через scripts/install-zapret-bins.sh.");

        var (nfqArgs, tcpPorts, udpPorts) = UnixStrategyTranslator.BuildNfqwsArgs(strategy, gameFilter, _rootDir, QueueNum);
        var startScript = Path.Combine(_rootDir, "scripts", "zapret-ui-systemd-start.sh");
        var stopScript = Path.Combine(_rootDir, "scripts", "zapret-ui-systemd-stop.sh");
        Directory.CreateDirectory(Path.GetDirectoryName(startScript)!);

        await File.WriteAllTextAsync(startScript, BuildLinuxStartScript(binPath, nfqArgs, tcpPorts, udpPorts, foreground: true), new UTF8Encoding(false), ct);
        await File.WriteAllTextAsync(stopScript, "#!/usr/bin/env bash\nnft delete table inet zapret_ui 2>/dev/null || true\n", new UTF8Encoding(false), ct);

        var unit = $"""
            # STRATEGY:{strategy.Id}
            [Unit]
            Description=Zapret Studio DPI Bypass ({strategy.Id})
            After=network-online.target
            Wants=network-online.target

            [Service]
            Type=simple
            ExecStart=/usr/bin/env bash "{startScript}"
            ExecStop=/usr/bin/env bash "{stopScript}"
            Restart=on-failure

            [Install]
            WantedBy=multi-user.target
            """;

        var unitTmp = Path.Combine(Path.GetTempPath(), ServiceName);
        await File.WriteAllTextAsync(unitTmp, unit.Replace("\r\n", "\n"), new UTF8Encoding(false), ct);

        var installScript = Path.Combine(Path.GetTempPath(), "zapret-ui-install-svc.sh");
        await File.WriteAllTextAsync(installScript,
            $"#!/usr/bin/env bash\nset -e\nchmod +x \"{startScript}\" \"{stopScript}\"\ncp \"{unitTmp}\" /etc/systemd/system/{ServiceName}\nsystemctl daemon-reload\nsystemctl enable --now {ServiceName}\n",
            new UTF8Encoding(false), ct);

        var res = await RunElevatedShellAsync(installScript, ct);
        return res.ExitCode == 0
            ? ActionResult.Ok($"Служба systemd {ServiceName} установлена и запущена.")
            : ActionResult.Fail("Ошибка установки службы systemd.", res.StdOut + res.StdErr);
    }

    public async Task<ActionResult> RemoveServiceAsync(CancellationToken ct = default)
    {
        var removeScript = Path.Combine(Path.GetTempPath(), "zapret-ui-remove-svc.sh");
        await File.WriteAllTextAsync(removeScript,
            $"#!/usr/bin/env bash\nset +e\nsystemctl disable --now {ServiceName}\nrm -f /etc/systemd/system/{ServiceName}\nsystemctl daemon-reload\n",
            new UTF8Encoding(false), ct);
        await RunElevatedShellAsync(removeScript, ct);
        await StopStandaloneAsync(ct);
        return ActionResult.Ok("Служба systemd удалена.");
    }

    public async Task<List<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var items = new List<DiagnosticItem>();
        var nfqws = FindBinary("nfqws");
        var tpws = FindBinary("tpws");

        items.Add(new DiagnosticItem
        {
            Id = "linux_bins",
            TitleRu = "Бинарники zapret для Linux (nfqws / tpws)",
            TitleEn = "Linux zapret binaries (nfqws / tpws)",
            Status = nfqws != null ? "ok" : (tpws != null ? "warn" : "error"),
            MessageRu = nfqws != null ? $"Найден nfqws: {nfqws}" : (tpws != null ? $"Найден только tpws: {tpws}" : "nfqws и tpws не найдены."),
            MessageEn = nfqws != null ? $"Found nfqws: {nfqws}" : (tpws != null ? $"Only tpws found: {tpws}" : "Neither nfqws nor tpws found."),
            HelpRu = nfqws == null ? "Запустите scripts/install-zapret-bins.sh для загрузки/сборки официального bol-van/zapret." : null
        });

        var hasNft = FindCommand("nft") != null;
        var hasIpt = FindCommand("iptables") != null;
        items.Add(new DiagnosticItem
        {
            Id = "linux_fw",
            TitleRu = "Подсистема фильтрации (nftables / iptables)",
            TitleEn = "Firewall subsystem (nftables / iptables)",
            Status = (hasNft || hasIpt) ? "ok" : "error",
            MessageRu = hasNft ? "nftables доступен." : (hasIpt ? "iptables доступен." : "Не найдены nft и iptables."),
            MessageEn = hasNft ? "nftables available." : (hasIpt ? "iptables available." : "Neither nft nor iptables found.")
        });

        var hostsPath = "/etc/hosts";
        var ytHosts = File.Exists(hostsPath) && (await File.ReadAllTextAsync(hostsPath, ct)).Contains("youtube.com", StringComparison.OrdinalIgnoreCase);
        items.Add(new DiagnosticItem
        {
            Id = "hosts_youtube",
            TitleRu = "Записи YouTube в /etc/hosts",
            TitleEn = "/etc/hosts YouTube check",
            Status = ytHosts ? "warn" : "ok",
            MessageRu = ytHosts ? "В /etc/hosts есть записи youtube.com." : "/etc/hosts чист.",
            MessageEn = ytHosts ? "youtube.com entries found in /etc/hosts." : "/etc/hosts is clean."
        });

        return items;
    }

    public Task<ActionResult> RunDiagnosticFixAsync(string fixActionId, CancellationToken ct = default)
    {
        if (fixActionId == "clear_discord_cache")
            return ClearDiscordCacheAsync(ct);
        return Task.FromResult(ActionResult.Fail("Действие не поддерживается на Linux."));
    }

    public async Task<ActionResult> ClearDiscordCacheAsync(CancellationToken ct = default)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = new[] { ".config/discord", ".config/discordptb", ".config/discordcanary" };
        var cleared = new List<string>();

        await ProcessRunner.RunAsync("pkill", "-f Discord", ct: ct);

        foreach (var d in dirs)
        {
            var full = Path.Combine(home, d);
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
        if (string.Equals(uiSettings.LinuxBackendMode, "tpws", StringComparison.OrdinalIgnoreCase))
        {
            var tpwsArgs = UnixStrategyTranslator.BuildTpwsArgs(strategy, _rootDir, true, 1080);
            return $"tpws {string.Join(' ', tpwsArgs)}";
        }
        var (nfqArgs, tcp, udp) = UnixStrategyTranslator.BuildNfqwsArgs(strategy, gameFilter, _rootDir, QueueNum);
        return $"[nft tcp:{tcp} udp:{udp} -> queue {QueueNum}] nfqws {string.Join(' ', nfqArgs)}";
    }

    private string? FindBinary(string name)
    {
        var arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        var candidates = new[]
        {
            Path.Combine(_rootDir, "bin", "linux", arch, name),
            Path.Combine(_rootDir, "bin", "linux", name),
            Path.Combine(_rootDir, "bin", name),
            $"/opt/zapret/nfq/{name}",
            $"/opt/zapret/tpws/{name}",
            $"/usr/local/bin/{name}",
            $"/usr/bin/{name}"
        };
        return candidates.FirstOrDefault(File.Exists) ?? FindCommand(name);
    }

    private static string? FindCommand(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var full = Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    private static string BuildLinuxStartScript(string binPath, List<string> nfqArgs, string tcpPorts, string udpPorts, bool foreground = false)
    {
        var quotedArgs = string.Join(' ', nfqArgs.Select(a => $"\"{a.Replace("\"", "\\\"")}\""));
        var nftTcp = tcpPorts.Replace(':', '-');
        var nftUdp = udpPorts.Replace(':', '-');
        var launch = foreground
            ? $"exec \"{binPath}\" {quotedArgs}"
            : $"nohup \"{binPath}\" {quotedArgs} >/tmp/zapret-ui.log 2>&1 &\necho $! > {PidFile}";

        return $$"""
            #!/usr/bin/env bash
            set -e
            if command -v nft >/dev/null 2>&1; then
              nft delete table inet zapret_ui 2>/dev/null || true
              nft add table inet zapret_ui
              nft add chain inet zapret_ui output '{ type filter hook output priority 0; policy accept; }'
              nft add rule inet zapret_ui output tcp dport { {{nftTcp}} } ct original packets 1-12 counter queue num {{QueueNum}} bypass
              nft add rule inet zapret_ui output udp dport { {{nftUdp}} } ct original packets 1-12 counter queue num {{QueueNum}} bypass
            elif command -v iptables >/dev/null 2>&1; then
              iptables -N ZAPRET_UI 2>/dev/null || iptables -F ZAPRET_UI
              iptables -C OUTPUT -j ZAPRET_UI 2>/dev/null || iptables -I OUTPUT -j ZAPRET_UI
              iptables -A ZAPRET_UI -p tcp -m multiport --dports {{tcpPorts}} -j NFQUEUE --queue-num {{QueueNum}} --queue-bypass
              iptables -A ZAPRET_UI -p udp -m multiport --dports {{udpPorts}} -j NFQUEUE --queue-num {{QueueNum}} --queue-bypass
            fi
            {{launch}}
            """.Replace("\r\n", "\n");
    }

    private static async Task<CommandOutput> RunElevatedShellAsync(string scriptPath, CancellationToken ct)
    {
        await ProcessRunner.RunAsync("chmod", $"+x \"{scriptPath}\"", ct: ct);
        if (GetEffectiveUid() == 0)
            return await ProcessRunner.RunAsync("bash", $"\"{scriptPath}\"", ct: ct);
        if (FindCommand("pkexec") != null)
            return await ProcessRunner.RunAsync("pkexec", $"bash \"{scriptPath}\"", ct: ct);
        return await ProcessRunner.RunAsync("sudo", $"-n bash \"{scriptPath}\"", ct: ct);
    }

    private static string? ReadServiceStrategyComment()
    {
        var unit = $"/etc/systemd/system/{ServiceName}";
        if (!File.Exists(unit)) return null;
        var first = File.ReadLines(unit).FirstOrDefault();
        return first != null && first.StartsWith("# STRATEGY:") ? first["# STRATEGY:".Length..].Trim() : null;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();
    private static uint GetEffectiveUid()
    {
        try { return OperatingSystem.IsLinux() ? geteuid() : 1000; }
        catch { return 1000; }
    }
}
