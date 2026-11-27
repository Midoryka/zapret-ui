using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ZapretUI.Core.Models;
using ZapretUI.Core.Services;

namespace ZapretUI.Core.Platform;

[SupportedOSPlatform("windows")]
public sealed class WindowsPlatformEngine : IPlatformEngine
{
    private readonly string _rootDir;
    private readonly LogService _log;
    private string? _trackedStrategyId;
    private DateTimeOffset? _trackedStartedAt;
    private Process? _trackedProcess;

    public string PlatformId => "windows";
    public string PlatformDisplayName => "Windows (WinDivert / winws.exe)";
    public string EngineBinaryName => "winws.exe";

    public WindowsPlatformEngine(string rootDir, LogService log)
    {
        _rootDir = rootDir;
        _log = log;
    }

    public bool IsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public bool CanElevate() => true;

    public ActionResult ElevateSelf(string? autoStrategyId = null)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
            return ActionResult.Fail("Не удалось определить путь к исполняемому файлу.");

        try
        {
            var argsList = new List<string> { "--elevated" };
            if (!string.IsNullOrWhiteSpace(autoStrategyId))
                argsList.Add($"--auto-strategy=\"{autoStrategyId}\"");

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = string.Join(' ', argsList),
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? _rootDir
            };
            Process.Start(psi);
            return ActionResult.Ok("Запрос прав администратора отправлен. Новое окно откроется автоматически.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return ActionResult.Fail("Запрос прав администратора (UAC) был отменён пользователем.");
        }
        catch (Exception ex)
        {
            return ActionResult.Fail($"Не удалось перезапустить с правами администратора: {ex.Message}");
        }
    }

    public async Task<EngineStatus> GetStatusAsync(
        SettingsService settingsService,
        ListsService listsService,
        CancellationToken ct = default)
    {
        var binDir = Path.Combine(_rootDir, "bin");
        var winwsPath = Path.Combine(binDir, "winws.exe");
        var driverPresent = Directory.Exists(binDir) && Directory.GetFiles(binDir, "*.sys").Length > 0;

        var winwsProcs = Process.GetProcessesByName("winws");
        var isWinwsRunning = winwsProcs.Length > 0;
        int? pid = isWinwsRunning ? winwsProcs[0].Id : null;
        foreach (var p in winwsProcs) p.Dispose();

        if (!isWinwsRunning && _trackedProcess != null)
        {
            _trackedStrategyId = null;
            _trackedStartedAt = null;
            _trackedProcess = null;
        }

        var (svcInstalled, svcState) = await QueryServiceStateAsync("zapret", ct);
        var (_, wdState) = await QueryServiceStateAsync("WinDivert", ct);
        var svcStrategy = svcInstalled ? ReadServiceStrategyRegistry() : null;
        var tcpTs = await CheckTcpTimestampsAsync(ct);

        var isServiceRunning = svcState.Equals("RUNNING", StringComparison.OrdinalIgnoreCase);

        return new EngineStatus
        {
            Platform = PlatformId,
            PlatformDisplayName = PlatformDisplayName,
            Version = settingsService.GetLocalVersion(),
            RootDirectory = _rootDir,
            IsAdmin = IsAdmin(),
            CanElevate = true,
            IsStandaloneRunning = isWinwsRunning && !isServiceRunning,
            StandalonePid = isWinwsRunning && !isServiceRunning ? pid : null,
            ActiveStandaloneStrategy = isWinwsRunning && !isServiceRunning ? _trackedStrategyId : null,
            StandaloneStartedAt = isWinwsRunning && !isServiceRunning ? _trackedStartedAt : null,
            IsServiceInstalled = svcInstalled,
            IsServiceRunning = isServiceRunning,
            ServiceState = svcState,
            ServiceStrategy = svcStrategy,
            DriverPresent = driverPresent,
            DriverRunning = wdState.Equals("RUNNING", StringComparison.OrdinalIgnoreCase),
            EngineBinaryName = EngineBinaryName,
            EngineBinaryPresent = File.Exists(winwsPath),
            TcpTimestampsEnabled = tcpTs,
            PlatformNotesRu = "Нативный режим Windows с использованием winws.exe и драйвера WinDivert64.sys.",
            PlatformNotesEn = "Native Windows mode using winws.exe and WinDivert64.sys driver.",
            GameFilter = settingsService.LoadGameFilter(),
            IpsetMode = listsService.GetIpsetMode(),
            AutoUpdateCheckEnabled = settingsService.IsAutoUpdateCheckEnabled(),
            UiSettings = settingsService.LoadUiSettings()
        };
    }

    public async Task<ActionResult> StartStandaloneAsync(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        UiSettings uiSettings,
        CancellationToken ct = default)
    {
        if (!IsAdmin())
            return ActionResult.Fail("Для запуска драйвера WinDivert требуются права администратора.", requiresElevation: true);

        var winwsPath = Path.Combine(_rootDir, "bin", "winws.exe");
        if (!File.Exists(winwsPath))
            return ActionResult.Fail($"Файл {winwsPath} не найден.");

        var (svcInstalled, svcState) = await QueryServiceStateAsync("zapret", ct);
        if (svcInstalled && svcState.Equals("RUNNING", StringComparison.OrdinalIgnoreCase))
        {
            return ActionResult.Fail(
                "Служба Windows «zapret» уже запущена. Сначала остановите/удалите службу или переключайте стратегию в режиме службы.");
        }

        await StopStandaloneAsync(ct);
        await EnsureTcpTimestampsAsync(ct);

        var lists = new ListsService(_rootDir);
        lists.EnsureUserListsInitialized();

        var args = StrategyParser.ResolveStandaloneArgs(strategy, gameFilter, _rootDir);
        var psi = new ProcessStartInfo
        {
            FileName = winwsPath,
            WorkingDirectory = Path.Combine(_rootDir, "bin"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        try
        {
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log.Engine("winws", e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log.Warn("winws", e.Data); };

            if (!proc.Start())
                return ActionResult.Fail("Не удалось запустить winws.exe.");

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            await Task.Delay(500, ct);
            if (proc.HasExited)
            {
                return ActionResult.Fail($"winws.exe завершился сразу с кодом {proc.ExitCode}. Проверьте антивирус (WinDivert) и логи.");
            }

            _trackedProcess = proc;
            _trackedStrategyId = strategy.Id;
            _trackedStartedAt = DateTimeOffset.Now;
            _log.Success("engine", $"Запущен обход (Standalone): {strategy.Id} (PID {proc.Id})");
            return ActionResult.Ok($"Обход запущен: {strategy.DisplayName}");
        }
        catch (Exception ex)
        {
            return ActionResult.Fail($"Ошибка запуска winws.exe: {ex.Message}");
        }
    }

    public async Task<ActionResult> StopStandaloneAsync(CancellationToken ct = default)
    {
        var procs = Process.GetProcessesByName("winws");
        var stopped = 0;

        foreach (var proc in procs)
        {
            try
            {
                proc.Kill(entireProcessTree: true);
                await proc.WaitForExitAsync(ct);
                stopped++;
            }
            catch { }
            finally { proc.Dispose(); }
        }

        _trackedProcess = null;
        _trackedStrategyId = null;
        _trackedStartedAt = null;

        if (stopped > 0)
            _log.Info("engine", $"Остановлено процессов winws.exe: {stopped}");

        return ActionResult.Ok(stopped > 0 ? "Обход остановлен." : "Процесс winws.exe не был запущен.");
    }

    public async Task<ActionResult> InstallServiceAsync(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        UiSettings uiSettings,
        CancellationToken ct = default)
    {
        if (!IsAdmin())
            return ActionResult.Fail("Для установки службы Windows требуются права администратора.", requiresElevation: true);

        var winwsPath = Path.Combine(_rootDir, "bin", "winws.exe");
        if (!File.Exists(winwsPath))
            return ActionResult.Fail($"Файл {winwsPath} не найден.");

        var lists = new ListsService(_rootDir);
        lists.EnsureUserListsInitialized();

        await StopStandaloneAsync(ct);
        await EnsureTcpTimestampsAsync(ct);

        await ProcessRunner.RunAsync("net", "stop zapret", ct: ct);
        await ProcessRunner.RunAsync("sc.exe", "delete zapret", ct: ct);
        await Task.Delay(400, ct);

        var imagePath = StrategyParser.BuildWindowsServiceImagePath(strategy, gameFilter, _rootDir);
        var escapedBinPath = StrategyParser.EscapeForScBinPath(imagePath);

        var createOut = await ProcessRunner.RunAsync(
            "sc.exe",
            $"create zapret binPath= \"{escapedBinPath}\" DisplayName= \"zapret\" start= auto",
            ct: ct);

        if (createOut.ExitCode != 0)
        {
            return ActionResult.Fail($"Не удалось создать службу zapret (код {createOut.ExitCode}).", createOut.StdOut + createOut.StdErr);
        }

        await ProcessRunner.RunAsync("sc.exe", "description zapret \"Zapret DPI bypass software\"", ct: ct);
        var startOut = await ProcessRunner.RunAsync("sc.exe", "start zapret", ct: ct);

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"System\CurrentControlSet\Services\zapret", writable: true);
            key?.SetValue("zapret-discord-youtube", strategy.Id, RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            _log.Warn("service", $"Не удалось записать имя стратегии в реестр: {ex.Message}");
        }

        if (startOut.ExitCode != 0)
        {
            return ActionResult.Fail($"Служба создана, но не запустилась (код {startOut.ExitCode}).", startOut.StdOut + startOut.StdErr);
        }

        _log.Success("service", $"Служба Windows «zapret» установлена и запущена со стратегией: {strategy.Id}");
        return ActionResult.Ok($"Служба Windows установлена и запущена ({strategy.DisplayName}).");
    }

    public async Task<ActionResult> RemoveServiceAsync(CancellationToken ct = default)
    {
        if (!IsAdmin())
            return ActionResult.Fail("Для удаления службы Windows требуются права администратора.", requiresElevation: true);

        await ProcessRunner.RunAsync("net", "stop zapret", ct: ct);
        await ProcessRunner.RunAsync("sc.exe", "delete zapret", ct: ct);
        await StopStandaloneAsync(ct);
        await ProcessRunner.RunAsync("net", "stop WinDivert", ct: ct);
        await ProcessRunner.RunAsync("sc.exe", "delete WinDivert", ct: ct);
        await ProcessRunner.RunAsync("net", "stop WinDivert14", ct: ct);
        await ProcessRunner.RunAsync("sc.exe", "delete WinDivert14", ct: ct);

        _log.Info("service", "Службы zapret и WinDivert остановлены и удалены.");
        return ActionResult.Ok("Службы zapret и WinDivert успешно удалены.");
    }

    public async Task<List<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var items = new List<DiagnosticItem>();

        // 1. Admin check
        var admin = IsAdmin();
        items.Add(new DiagnosticItem
        {
            Id = "admin",
            TitleRu = "Права администратора",
            TitleEn = "Administrator privileges",
            Status = admin ? "ok" : "warn",
            MessageRu = admin ? "Приложение запущено с правами администратора." : "Запущено без прав администратора.",
            MessageEn = admin ? "Running as Administrator." : "Running without Administrator privileges.",
            HelpRu = admin ? null : "WinDivert и управление службами Windows требуют прав администратора.",
            HelpEn = admin ? null : "WinDivert driver and Windows Services require elevation.",
            FixActionId = admin ? null : "elevate",
            FixLabelRu = admin ? null : "Перезапустить как Администратор",
            FixLabelEn = admin ? null : "Restart as Administrator"
        });

        // 2. WinDivert64.sys & winws.exe check
        var binDir = Path.Combine(_rootDir, "bin");
        var hasSys = Directory.Exists(binDir) && Directory.GetFiles(binDir, "*.sys").Length > 0;
        var hasWinws = File.Exists(Path.Combine(binDir, "winws.exe"));
        items.Add(new DiagnosticItem
        {
            Id = "binaries",
            TitleRu = "Файлы ядра (winws.exe / WinDivert64.sys)",
            TitleEn = "Core binaries (winws.exe / WinDivert64.sys)",
            Status = (hasSys && hasWinws) ? "ok" : "error",
            MessageRu = (hasSys && hasWinws) ? "Все системные файлы в папке bin присутствуют." : "Не найдены winws.exe или WinDivert64.sys (возможно, удалены антивирусом).",
            MessageEn = (hasSys && hasWinws) ? "Core binaries are present in bin folder." : "winws.exe or WinDivert64.sys missing (check antivirus quarantine).",
            HelpRu = (hasSys && hasWinws) ? null : "Добавьте папку с программой в исключения антивируса и восстановите папку bin.",
            HelpEn = (hasSys && hasWinws) ? null : "Add the folder to antivirus exclusions and restore bin/."
        });

        // 3. Cyrillic path check
        var hasCyrillic = Regex.IsMatch(_rootDir, @"[\u0400-\u04FF]");
        items.Add(new DiagnosticItem
        {
            Id = "cyrillic_path",
            TitleRu = "Проверка кириллицы в пути",
            TitleEn = "Path character check",
            Status = hasCyrillic ? "warn" : "ok",
            MessageRu = hasCyrillic ? $"Путь содержит кириллицу: {_rootDir}" : $"Путь корректен: {_rootDir}",
            MessageEn = hasCyrillic ? $"Path contains Cyrillic characters: {_rootDir}" : $"Path is ASCII-clean: {_rootDir}",
            HelpRu = hasCyrillic ? "Рекомендуется устанавливать Zapret в папку без кириллицы (например, C:\\ZapretUI)." : null,
            HelpEn = hasCyrillic ? "Installing to an ASCII path like C:\\ZapretUI is recommended." : null
        });

        // 4. OneDrive check
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        var inOneDrive = !string.IsNullOrEmpty(oneDrive) && _rootDir.StartsWith(oneDrive, StringComparison.OrdinalIgnoreCase);
        items.Add(new DiagnosticItem
        {
            Id = "onedrive",
            TitleRu = "Расположение вне OneDrive",
            TitleEn = "OneDrive folder check",
            Status = inOneDrive ? "error" : "ok",
            MessageRu = inOneDrive ? "Zapret расположен в папке OneDrive, что может нарушать работу драйвера." : "Папка находится вне OneDrive.",
            MessageEn = inOneDrive ? "Located inside OneDrive folder, which may break bypass." : "Not inside OneDrive folder."
        });

        // 5. Base Filtering Engine (BFE)
        var (_, bfeState) = await QueryServiceStateAsync("BFE", ct);
        var bfeOk = bfeState.Equals("RUNNING", StringComparison.OrdinalIgnoreCase);
        items.Add(new DiagnosticItem
        {
            Id = "bfe",
            TitleRu = "Служба Base Filtering Engine (BFE)",
            TitleEn = "Base Filtering Engine (BFE)",
            Status = bfeOk ? "ok" : "error",
            MessageRu = bfeOk ? "BFE запущена и работает штатно." : $"BFE не активна (состояние: {bfeState}).",
            MessageEn = bfeOk ? "BFE is running." : $"BFE is not running ({bfeState}).",
            HelpRu = bfeOk ? null : "Служба BFE обязательна для работы WinDivert и брандмауэра Windows.",
            HelpEn = bfeOk ? null : "BFE service is required for WinDivert to operate."
        });

        // 6. TCP Timestamps
        var tcpTs = await CheckTcpTimestampsAsync(ct);
        items.Add(new DiagnosticItem
        {
            Id = "tcp_timestamps",
            TitleRu = "TCP Timestamps",
            TitleEn = "TCP Timestamps",
            Status = tcpTs ? "ok" : "warn",
            MessageRu = tcpTs ? "TCP timestamps включены." : "TCP timestamps отключены (нужны для fooling=ts).",
            MessageEn = tcpTs ? "TCP timestamps enabled." : "TCP timestamps disabled (required by fooling=ts).",
            FixActionId = tcpTs ? null : "enable_tcp_timestamps",
            FixLabelRu = tcpTs ? null : "Включить TCP Timestamps",
            FixLabelEn = tcpTs ? null : "Enable TCP Timestamps"
        });

        // 7. System Proxy
        var (proxyOn, proxyServer) = ReadSystemProxy();
        items.Add(new DiagnosticItem
        {
            Id = "proxy",
            TitleRu = "Системный прокси Windows",
            TitleEn = "Windows System Proxy",
            Status = proxyOn ? "warn" : "ok",
            MessageRu = proxyOn ? $"Включён системный прокси: {proxyServer}" : "Системный прокси не активен.",
            MessageEn = proxyOn ? $"System proxy enabled: {proxyServer}" : "System proxy is disabled.",
            HelpRu = proxyOn ? "Убедитесь, что прокси рабочий, или отключите его в параметрах сети Windows." : null,
            HelpEn = proxyOn ? "Ensure the configured proxy is valid or disable it." : null
        });

        // 8. Secure DNS (DoH)
        var dohEnabled = CheckWindowsDoh();
        items.Add(new DiagnosticItem
        {
            Id = "doh",
            TitleRu = "Безопасный DNS (DoH)",
            TitleEn = "Encrypted DNS (DoH)",
            Status = dohEnabled ? "ok" : "info",
            MessageRu = dohEnabled ? "Настроен системный DNS-over-HTTPS в Windows." : "Системный DoH в Windows не обнаружен.",
            MessageEn = dohEnabled ? "Windows system DoH detected." : "Windows system DoH not configured.",
            HelpRu = dohEnabled ? null : "Убедитесь, что безопасный DNS (например, Google DNS) включён хотя бы в браузере.",
            HelpEn = dohEnabled ? null : "Make sure Secure DNS (e.g. Google DoH) is enabled in your browser or OS settings."
        });

        // 9. Conflicting software & services
        var adguardRunning = Process.GetProcessesByName("AdguardSvc").Length > 0;
        items.Add(new DiagnosticItem
        {
            Id = "adguard",
            TitleRu = "Конфликт с AdGuard",
            TitleEn = "AdGuard conflict check",
            Status = adguardRunning ? "warn" : "ok",
            MessageRu = adguardRunning ? "Обнаружен процесс AdguardSvc.exe — может мешать Discord." : "AdguardSvc.exe не обнаружен.",
            MessageEn = adguardRunning ? "AdguardSvc.exe detected — may interfere with Discord." : "No AdguardSvc.exe conflict."
        });

        var scAllOut = await ProcessRunner.RunAsync("sc.exe", "query state= all", ct: ct);
        var scText = scAllOut.StdOut;
        var killer = scText.Contains("Killer", StringComparison.OrdinalIgnoreCase);
        var intel = Regex.IsMatch(scText, @"Intel.*Connectivity.*Network", RegexOptions.IgnoreCase);
        var checkpoint = scText.Contains("TracSrvWrapper", StringComparison.OrdinalIgnoreCase) || scText.Contains("EPWD", StringComparison.OrdinalIgnoreCase);
        var smartbyte = scText.Contains("SmartByte", StringComparison.OrdinalIgnoreCase);

        var networkConflicts = new List<string>();
        if (killer) networkConflicts.Add("Killer");
        if (intel) networkConflicts.Add("Intel Connectivity Network");
        if (checkpoint) networkConflicts.Add("Check Point");
        if (smartbyte) networkConflicts.Add("SmartByte");

        items.Add(new DiagnosticItem
        {
            Id = "net_drivers",
            TitleRu = "Конфликтующие сетевые утилиты",
            TitleEn = "Conflicting network utilities",
            Status = networkConflicts.Count > 0 ? "error" : "ok",
            MessageRu = networkConflicts.Count > 0 ? $"Обнаружены конфликтующие службы: {string.Join(", ", networkConflicts)}" : "Killer, Intel Connectivity, Check Point, SmartByte не обнаружены.",
            MessageEn = networkConflicts.Count > 0 ? $"Found conflicting services: {string.Join(", ", networkConflicts)}" : "No Killer/Intel/CheckPoint/SmartByte conflicts found."
        });

        // 10. VPN services
        var vpnMatches = Regex.Matches(scText, @"SERVICE_NAME:\s*(.*(?:VPN|HappService).*)", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value.Trim())
            .Distinct()
            .ToList();
        items.Add(new DiagnosticItem
        {
            Id = "vpn",
            TitleRu = "Проверка VPN-служб",
            TitleEn = "VPN services check",
            Status = vpnMatches.Count > 0 ? "info" : "ok",
            MessageRu = vpnMatches.Count > 0 ? $"Найдены VPN-службы: {string.Join(", ", vpnMatches)}. Отключайте VPN при использовании Zapret." : "Активных конфликтующих VPN-служб не найдено.",
            MessageEn = vpnMatches.Count > 0 ? $"VPN services found: {string.Join(", ", vpnMatches)}. Disable VPNs while using Zapret." : "No conflicting VPN services found."
        });

        // 11. Conflicting bypasses & zombie WinDivert
        var conflictNames = new[] { "GoodbyeDPI", "discordfix_zapret", "winws1", "winws2" };
        var foundConflicts = new List<string>();
        foreach (var c in conflictNames)
        {
            var (exists, _) = await QueryServiceStateAsync(c, ct);
            if (exists) foundConflicts.Add(c);
        }
        var winwsRunning = Process.GetProcessesByName("winws").Length > 0;
        var (wdExists, wdState) = await QueryServiceStateAsync("WinDivert", ct);
        var zombieWinDivert = !winwsRunning && wdExists && (wdState is "RUNNING" or "STOP_PENDING");

        items.Add(new DiagnosticItem
        {
            Id = "bypass_conflicts",
            TitleRu = "Конфликты с GoodbyeDPI / WinDivert",
            TitleEn = "GoodbyeDPI / WinDivert conflict check",
            Status = (foundConflicts.Count > 0 || zombieWinDivert) ? "error" : "ok",
            MessageRu = (foundConflicts.Count > 0 || zombieWinDivert)
                ? $"Найдены конфликты: {string.Join(", ", foundConflicts)}{(zombieWinDivert ? " [зависший драйвер WinDivert]" : "")}"
                : "Конфликтующих обходов и зависшего WinDivert не обнаружено.",
            MessageEn = (foundConflicts.Count > 0 || zombieWinDivert)
                ? $"Conflicts found: {string.Join(", ", foundConflicts)}{(zombieWinDivert ? " [stale WinDivert]" : "")}"
                : "No conflicting bypass services or stale WinDivert driver.",
            FixActionId = (foundConflicts.Count > 0 || zombieWinDivert) ? "fix_conflicts" : null,
            FixLabelRu = (foundConflicts.Count > 0 || zombieWinDivert) ? "Очистить конфликты WinDivert" : null,
            FixLabelEn = (foundConflicts.Count > 0 || zombieWinDivert) ? "Remove conflicts" : null
        });

        // 12. Hosts youtube conflict
        var hostsPath = ListsService.GetSystemHostsPath();
        var ytHosts = false;
        if (File.Exists(hostsPath))
        {
            try
            {
                var hText = await File.ReadAllTextAsync(hostsPath, ct);
                ytHosts = hText.Contains("youtube.com", StringComparison.OrdinalIgnoreCase)
                       || hText.Contains("youtu.be", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
        }
        items.Add(new DiagnosticItem
        {
            Id = "hosts_youtube",
            TitleRu = "Записи YouTube в файле hosts",
            TitleEn = "Hosts YouTube check",
            Status = ytHosts ? "warn" : "ok",
            MessageRu = ytHosts ? "В системном файле hosts найдены записи youtube.com/youtu.be — они могут ломать доступ." : "Лишних записей для YouTube в hosts нет.",
            MessageEn = ytHosts ? "youtube.com or youtu.be entries found in hosts file — may cause issues." : "No conflicting YouTube entries in hosts."
        });

        return items;
    }

    public async Task<ActionResult> RunDiagnosticFixAsync(string fixActionId, CancellationToken ct = default)
    {
        switch (fixActionId)
        {
            case "elevate":
                return ElevateSelf();

            case "enable_tcp_timestamps":
                if (!IsAdmin())
                    return ActionResult.Fail("Требуются права администратора.", requiresElevation: true);
                var ok = await EnsureTcpTimestampsAsync(ct);
                return ok ? ActionResult.Ok("TCP timestamps включены.") : ActionResult.Fail("Не удалось включить TCP timestamps.");

            case "fix_conflicts":
                if (!IsAdmin())
                    return ActionResult.Fail("Требуются права администратора.", requiresElevation: true);
                foreach (var svc in new[] { "GoodbyeDPI", "discordfix_zapret", "winws1", "winws2", "WinDivert", "WinDivert14" })
                {
                    await ProcessRunner.RunAsync("net", $"stop {svc}", ct: ct);
                    await ProcessRunner.RunAsync("sc.exe", $"delete {svc}", ct: ct);
                }
                _log.Success("diagnostics", "Конфликтующие службы и WinDivert очищены.");
                return ActionResult.Ok("Конфликтующие службы и драйвер WinDivert очищены.");

            case "clear_discord_cache":
                return await ClearDiscordCacheAsync(ct);

            default:
                return ActionResult.Fail("Неизвестное действие исправления.");
        }
    }

    public async Task<ActionResult> ClearDiscordCacheAsync(CancellationToken ct = default)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var targets = new[]
        {
            ("Discord", "Discord.exe", Path.Combine(appData, "discord")),
            ("Discord PTB", "DiscordPTB.exe", Path.Combine(appData, "discordptb")),
            ("Discord Canary", "DiscordCanary.exe", Path.Combine(appData, "discordcanary")),
            ("Discord Development", "DiscordDevelopment.exe", Path.Combine(appData, "discorddevelopment"))
        };

        var cleared = new List<string>();
        foreach (var (name, exe, dir) in targets)
        {
            if (!Directory.Exists(dir)) continue;

            var procName = Path.GetFileNameWithoutExtension(exe);
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { p.Kill(); await p.WaitForExitAsync(ct); } catch { }
                finally { p.Dispose(); }
            }

            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                var subPath = Path.Combine(dir, sub);
                if (Directory.Exists(subPath))
                {
                    try
                    {
                        Directory.Delete(subPath, recursive: true);
                        cleared.Add($"{name}/{sub}");
                    }
                    catch { }
                }
            }
        }

        if (cleared.Count == 0)
            return ActionResult.Ok("Кэш Discord не найден или уже очищен.");

        _log.Success("discord", $"Очищен кэш Discord: {string.Join(", ", cleared)}");
        return ActionResult.Ok($"Очищен кэш: {string.Join(", ", cleared)}");
    }

    public string BuildPreviewCommand(StrategyInfo strategy, GameFilterSettings gameFilter, UiSettings uiSettings)
    {
        return StrategyParser.BuildWindowsServiceImagePath(strategy, gameFilter, _rootDir);
    }

    private static async Task<(bool Exists, string State)> QueryServiceStateAsync(string serviceName, CancellationToken ct)
    {
        var res = await ProcessRunner.RunAsync("sc.exe", $"query \"{serviceName}\"", ct: ct);
        if (res.ExitCode != 0)
            return (false, "NOT_INSTALLED");

        var m = Regex.Match(res.StdOut, @"STATE\s*:\s*\d+\s+([A-Z_]+)");
        return (true, m.Success ? m.Groups[1].Value : "UNKNOWN");
    }

    private static string? ReadServiceStrategyRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"System\CurrentControlSet\Services\zapret", false);
            return key?.GetValue("zapret-discord-youtube") as string;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> CheckTcpTimestampsAsync(CancellationToken ct)
    {
        var res = await ProcessRunner.RunAsync("netsh", "interface tcp show global", ct: ct);
        return Regex.IsMatch(res.StdOut, @"Timestamps\s*:\s*enabled", RegexOptions.IgnoreCase);
    }

    private static async Task<bool> EnsureTcpTimestampsAsync(CancellationToken ct)
    {
        if (await CheckTcpTimestampsAsync(ct)) return true;
        var res = await ProcessRunner.RunAsync("netsh", "interface tcp set global timestamps=enabled", ct: ct);
        return res.ExitCode == 0;
    }

    private static (bool Enabled, string Server) ReadSystemProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false);
            var enabled = Convert.ToInt32(key?.GetValue("ProxyEnable") ?? 0) == 1;
            var server = key?.GetValue("ProxyServer")?.ToString() ?? "";
            return (enabled, server);
        }
        catch
        {
            return (false, "");
        }
    }

    private static bool CheckWindowsDoh()
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"System\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters", false);
            if (root == null) return false;
            foreach (var subName in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(subName, false);
                if (sub == null) continue;
                var val = sub.GetValue("DohFlags");
                if (val != null && Convert.ToInt64(val) > 0) return true;
                foreach (var nestedName in sub.GetSubKeyNames())
                {
                    using var nested = sub.OpenSubKey(nestedName, false);
                    var nVal = nested?.GetValue("DohFlags");
                    if (nVal != null && Convert.ToInt64(nVal) > 0) return true;
                }
            }
        }
        catch { }
        return false;
    }
}
