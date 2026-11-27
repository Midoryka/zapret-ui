using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZapretUI.Core.Models;

namespace ZapretUI.Core.Services;

public sealed partial class TgProxyService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Regex Hex32Regex = new("^[0-9a-f]{32}$", RegexOptions.Compiled);
    private static readonly Regex HostTokenRegex = new("^[A-Za-z0-9.:\\-_]+$", RegexOptions.Compiled);
    private static readonly Regex DomainTokenRegex = new("^[A-Za-z0-9._-]+$", RegexOptions.Compiled);
    private static readonly Regex StatsRegex = new(
        @"total=(\d+)\s+active=(\d+)\s+ws=(\d+)\s+h2=(\d+).*?\btcp_fb=(\d+)\s+cf=(\d+).*?\bbad=(\d+).*?\berr=(\d+).*?\bup=([^\s]+)\s+down=([^\s]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _rootDirectory;
    private readonly LogService _logs;
    private readonly string _configPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();

    private Process? _process;
    private int? _pid;
    private DateTimeOffset? _startedAt;
    private string? _lastError;
    private TgProxyStatsSnapshot _stats = new();
    private bool _disposed;

    public event Action<TgProxyStatus>? OnStatusChanged;

    public TgProxyService(string rootDirectory, LogService logs)
    {
        _rootDirectory = rootDirectory;
        _logs = logs;
        _configPath = Path.Combine(rootDirectory, "tg-ws-proxy.config.json");
        EnsureConfigInitialized();
    }

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
                return _process is { HasExited: false };
        }
    }

    public TgProxyConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<TgProxyConfig>(json, JsonOpts);
                if (cfg != null)
                {
                    if (!NormalizeLoadedConfig(cfg))
                        SaveConfigInternal(cfg);
                    return cfg;
                }
            }
        }
        catch { }

        var def = CreateDefaultConfig();
        SaveConfigInternal(def);
        return def;
    }

    public ActionResult SaveConfig(TgProxyConfig input)
    {
        var (ok, error, normalized) = ValidateAndNormalize(input);
        if (!ok || normalized == null)
            return ActionResult.Fail(error ?? "Некорректные параметры TG Proxy.");

        SaveConfigInternal(normalized);
        _logs.Info("tg-proxy", $"Настройки TG Proxy сохранены ({normalized.Host}:{normalized.Port}).");
        NotifyStatusChanged();
        return ActionResult.Ok("Настройки TG Proxy сохранены.");
    }

    public (ActionResult Result, TgProxyConfig Config) RegenerateSecret()
    {
        var cfg = LoadConfig();
        cfg.Secret = GenerateHexSecret();
        SaveConfigInternal(cfg);
        _logs.Info("tg-proxy", "Сгенерирован новый secret для TG Proxy.");
        NotifyStatusChanged();
        return (ActionResult.Ok("Новый secret сгенерирован."), cfg);
    }

    public async Task<TgProxyStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var status = BuildStatusSnapshot();
        if (status.IsRunning)
        {
            var probeHost = status.Config.Host == "0.0.0.0" || status.Config.Host == "::"
                ? "127.0.0.1"
                : status.Config.Host;
            status.PortReachable = await CheckTcpPortAsync(probeHost, status.Config.Port, ct);
        }
        return status;
    }

    public TgProxyStatus BuildStatusSnapshot()
    {
        var cfg = LoadConfig();
        var (mode, binPath, binPresent, pyAvail, srcPresent) = InspectBackend();

        bool running;
        int? pid;
        DateTimeOffset? startedAt;
        string? lastError;
        TgProxyStatsSnapshot statsCopy;

        lock (_stateLock)
        {
            running = _process is { HasExited: false };
            if (!running)
            {
                _pid = null;
                _startedAt = null;
            }
            pid = _pid;
            startedAt = _startedAt;
            lastError = _lastError;
            statsCopy = new TgProxyStatsSnapshot
            {
                TotalConnections = _stats.TotalConnections,
                ActiveConnections = _stats.ActiveConnections,
                WsConnections = _stats.WsConnections,
                H2Connections = _stats.H2Connections,
                TcpFallback = _stats.TcpFallback,
                CfProxy = _stats.CfProxy,
                Bad = _stats.Bad,
                Errors = _stats.Errors,
                UpTraffic = _stats.UpTraffic,
                DownTraffic = _stats.DownTraffic,
                RawSummary = _stats.RawSummary
            };
        }

        return new TgProxyStatus
        {
            IsRunning = running,
            Pid = pid,
            StartedAt = startedAt,
            BackendMode = mode,
            BinaryPresent = binPresent,
            PythonAvailable = pyAvail,
            SourcePresent = srcPresent,
            BinaryPath = binPath,
            TgLink = BuildTgLink(cfg),
            TgLinkMode = string.IsNullOrWhiteSpace(cfg.FakeTlsDomain) ? "dd" : "ee",
            PortReachable = running,
            LastError = lastError,
            Config = cfg,
            Stats = statsCopy
        };
    }

    public async Task<ActionResult> StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (IsRunning)
                return ActionResult.Ok("TG Proxy уже запущен.");

            var cfg = LoadConfig();
            var (valid, err, normalized) = ValidateAndNormalize(cfg);
            if (!valid || normalized == null)
                return ActionResult.Fail(err ?? "Некорректная конфигурация TG Proxy.");

            var (mode, launchExe, binPresent, pyAvail, srcPresent) = InspectBackend();
            if (mode == "missing" || string.IsNullOrEmpty(launchExe))
            {
                return ActionResult.Fail(
                    "Движок tg-ws-proxy не найден.",
                    $"Ожидался бинарник {GetExpectedBinaryName()} в bin/ или Python + tg-ws-proxy/run_proxy.py.");
            }

            var psi = new ProcessStartInfo
            {
                FileName = launchExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true,
                WorkingDirectory = mode == "python"
                    ? Path.Combine(_rootDirectory, "tg-ws-proxy")
                    : _rootDirectory
            };

            if (mode == "python")
            {
                if (Path.GetFileName(launchExe).Equals("py", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(launchExe).Equals("py.exe", StringComparison.OrdinalIgnoreCase))
                {
                    psi.ArgumentList.Add("-3");
                }
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add(GetEntryScriptPath());
            }

            foreach (var arg in BuildArguments(normalized))
                psi.ArgumentList.Add(arg);

            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PYTHONUNBUFFERED"] = "1";

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            lock (_stateLock)
            {
                _lastError = null;
                _stats = new TgProxyStatsSnapshot();
            }

            proc.OutputDataReceived += (_, e) => HandleOutputLine(e.Data, isErr: false);
            proc.ErrorDataReceived += (_, e) => HandleOutputLine(e.Data, isErr: true);
            proc.Exited += (_, _) =>
            {
                int exitCode = 0;
                try { exitCode = proc.ExitCode; } catch { }
                lock (_stateLock)
                {
                    if (_process == proc)
                    {
                        _process = null;
                        _pid = null;
                        _startedAt = null;
                        if (exitCode != 0 && string.IsNullOrEmpty(_lastError))
                            _lastError = $"TG Proxy завершился с кодом {exitCode}.";
                    }
                }
                _logs.Info("tg-proxy", $"Процесс TG Proxy остановлен (код {exitCode}).");
                NotifyStatusChanged();
            };

            if (!proc.Start())
                return ActionResult.Fail("Не удалось запустить процесс TG Proxy.");

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            lock (_stateLock)
            {
                _process = proc;
                _pid = proc.Id;
                _startedAt = DateTimeOffset.Now;
            }

            // Give tg-ws-proxy a moment to bind socket or fail early (e.g. port in use)
            await Task.Delay(450, ct);

            if (proc.HasExited)
            {
                string errMsg;
                lock (_stateLock)
                {
                    errMsg = _lastError ?? $"Процесс завершился с кодом {proc.ExitCode}.";
                }
                NotifyStatusChanged();
                return ActionResult.Fail($"Не удалось запустить TG Proxy: {errMsg}");
            }

            _logs.Success("tg-proxy", $"TG Proxy запущен ({normalized.Host}:{normalized.Port}, PID {proc.Id}, режим: {mode}).");
            NotifyStatusChanged();
            return ActionResult.Ok($"TG Proxy запущен на {normalized.Host}:{normalized.Port}");
        }
        catch (Exception ex)
        {
            _logs.Error("tg-proxy", $"Ошибка запуска TG Proxy: {ex.Message}");
            return ActionResult.Fail($"Ошибка запуска TG Proxy: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionResult> StopAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Process? proc;
            lock (_stateLock)
                proc = _process;

            if (proc == null || proc.HasExited)
            {
                lock (_stateLock)
                {
                    _process = null;
                    _pid = null;
                    _startedAt = null;
                }
                NotifyStatusChanged();
                return ActionResult.Ok("TG Proxy уже остановлен.");
            }

            try
            {
                proc.Kill(entireProcessTree: true);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch { }
            finally
            {
                lock (_stateLock)
                {
                    _process = null;
                    _pid = null;
                    _startedAt = null;
                }
            }

            _logs.Info("tg-proxy", "TG Proxy остановлен.");
            NotifyStatusChanged();
            return ActionResult.Ok("TG Proxy остановлен.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionResult> RestartAsync(CancellationToken ct = default)
    {
        if (IsRunning)
        {
            var stopRes = await StopAsync(ct);
            if (!stopRes.Success)
                return stopRes;
            await Task.Delay(250, ct);
        }
        return await StartAsync(ct);
    }

    public string GetValidatedTelegramLink()
    {
        var cfg = LoadConfig();
        return BuildTgLink(cfg);
    }

    public static List<string> BuildArguments(TgProxyConfig cfg)
    {
        var args = new List<string>
        {
            "--host", cfg.Host,
            "--port", cfg.Port.ToString(CultureInfo.InvariantCulture),
            "--secret", cfg.Secret
        };

        if (cfg.DcIp.Count == 0)
        {
            args.Add("--dc-ip");
        }
        else
        {
            foreach (var entry in cfg.DcIp)
            {
                args.Add("--dc-ip");
                args.Add(entry);
            }
        }

        args.Add("--buf-kb");
        args.Add(Math.Clamp(cfg.BufKb, 4, 4096).ToString(CultureInfo.InvariantCulture));

        args.Add("--pool-size");
        args.Add(Math.Clamp(cfg.PoolSize, 0, 64).ToString(CultureInfo.InvariantCulture));

        if (!cfg.CfProxy)
            args.Add("--no-cfproxy");
        if (!cfg.H2)
            args.Add("--no-h2");
        if (cfg.NoSecure)
            args.Add("--no-secure");

        if (!string.IsNullOrWhiteSpace(cfg.FakeTlsDomain))
        {
            args.Add("--fake-tls-domain");
            args.Add(cfg.FakeTlsDomain.Trim());
        }

        foreach (var domain in cfg.CfProxyUserDomains)
        {
            args.Add("--cfproxy-domain");
            args.Add(domain);
        }

        foreach (var domain in cfg.CfProxyWorkerDomains)
        {
            args.Add("--cfproxy-worker-domain");
            args.Add(domain);
        }

        if (cfg.ForceTestDc)
            args.Add("--force-test-dc");
        if (cfg.Verbose)
            args.Add("-v");

        return args;
    }

    public static string BuildTgLink(TgProxyConfig cfg)
    {
        var linkHost = string.IsNullOrWhiteSpace(cfg.Host) || cfg.Host == "0.0.0.0" || cfg.Host == "::"
            ? "127.0.0.1"
            : cfg.Host.Trim();

        var secret = Hex32Regex.IsMatch(cfg.Secret) ? cfg.Secret : GenerateHexSecret();
        var port = Math.Clamp(cfg.Port, 1, 65535);
        var fakeTls = (cfg.FakeTlsDomain ?? "").Trim();

        if (!string.IsNullOrEmpty(fakeTls) && DomainTokenRegex.IsMatch(fakeTls))
        {
            var domainHex = Convert.ToHexString(Encoding.ASCII.GetBytes(fakeTls)).ToLowerInvariant();
            return $"tg://proxy?server={Uri.EscapeDataString(linkHost)}&port={port}&secret=ee{secret}{domainHex}";
        }

        return $"tg://proxy?server={Uri.EscapeDataString(linkHost)}&port={port}&secret=dd{secret}";
    }

    public static (bool Ok, string? Error, TgProxyConfig? Normalized) ValidateAndNormalize(TgProxyConfig input)
    {
        var host = (input.Host ?? "127.0.0.1").Trim();
        if (string.IsNullOrEmpty(host) || !HostTokenRegex.IsMatch(host))
            return (false, "Некорректный адрес хоста (пример: 127.0.0.1 или 0.0.0.0).", null);

        if (input.Port is < 1 or > 65535)
            return (false, "Порт должен быть в диапазоне 1–65535.", null);

        var secret = (input.Secret ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(secret))
            secret = GenerateHexSecret();
        else if (!Hex32Regex.IsMatch(secret))
            return (false, "Secret должен состоять ровно из 32 hex-символов (0-9, a-f).", null);

        var dcIps = new List<string>();
        foreach (var raw in input.DcIp ?? new List<string>())
        {
            var item = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(item)) continue;
            var parts = item.Split(':', 2);
            if (parts.Length != 2 || !int.TryParse(parts[0], out var dc) || dc < 1 || dc > 999 ||
                !IPAddress.TryParse(parts[1].Trim(), out var parsedIp))
            {
                return (false, $"Некорректная запись DC:IP — «{item}» (ожидается, например: 2:149.154.167.220).", null);
            }
            dcIps.Add($"{dc}:{parsedIp}");
        }

        var fakeTls = (input.FakeTlsDomain ?? "").Trim();
        if (!string.IsNullOrEmpty(fakeTls) && (!DomainTokenRegex.IsMatch(fakeTls) || !fakeTls.Contains('.')))
            return (false, "Fake TLS домен должен быть корректным именем домена (например: google.com).", null);

        var userDomains = NormalizeDomainList(input.CfProxyUserDomains, out var badUserDomain);
        if (badUserDomain != null)
            return (false, $"Некорректный CF-прокси домен: «{badUserDomain}».", null);

        var workerDomains = NormalizeDomainList(input.CfProxyWorkerDomains, out var badWorkerDomain);
        if (badWorkerDomain != null)
            return (false, $"Некорректный CF-Worker домен: «{badWorkerDomain}».", null);

        var normalized = new TgProxyConfig
        {
            Host = host,
            Port = input.Port,
            Secret = secret,
            DcIp = dcIps,
            BufKb = Math.Clamp(input.BufKb, 4, 4096),
            PoolSize = Math.Clamp(input.PoolSize, 0, 64),
            CfProxy = input.CfProxy,
            H2 = input.H2,
            NoSecure = input.NoSecure,
            FakeTlsDomain = fakeTls,
            CfProxyUserDomains = userDomains,
            CfProxyWorkerDomains = workerDomains,
            ForceTestDc = input.ForceTestDc,
            Verbose = input.Verbose,
            AutoStartWithUi = input.AutoStartWithUi
        };

        return (true, null, normalized);
    }

    public static string GenerateHexSecret() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private void EnsureConfigInitialized()
    {
        if (!File.Exists(_configPath))
        {
            SaveConfigInternal(CreateDefaultConfig());
            return;
        }
        _ = LoadConfig();
    }

    private static TgProxyConfig CreateDefaultConfig() => new()
    {
        Host = "127.0.0.1",
        Port = 1443,
        Secret = GenerateHexSecret(),
        DcIp = new List<string> { "2:149.154.167.220", "4:149.154.167.220" },
        BufKb = 256,
        PoolSize = 4,
        CfProxy = true,
        H2 = true,
        NoSecure = false,
        FakeTlsDomain = "",
        ForceTestDc = false,
        Verbose = false,
        AutoStartWithUi = false
    };

    private static bool NormalizeLoadedConfig(TgProxyConfig cfg)
    {
        var changed = false;
        cfg.Host = string.IsNullOrWhiteSpace(cfg.Host) ? "127.0.0.1" : cfg.Host.Trim();
        if (cfg.Port is < 1 or > 65535)
        {
            cfg.Port = 1443;
            changed = true;
        }
        var secret = (cfg.Secret ?? "").Trim().ToLowerInvariant();
        if (!Hex32Regex.IsMatch(secret))
        {
            cfg.Secret = GenerateHexSecret();
            changed = true;
        }
        else if (cfg.Secret != secret)
        {
            cfg.Secret = secret;
        }
        cfg.DcIp ??= new List<string> { "2:149.154.167.220", "4:149.154.167.220" };
        cfg.CfProxyUserDomains ??= new();
        cfg.CfProxyWorkerDomains ??= new();
        cfg.FakeTlsDomain ??= "";
        return !changed;
    }

    private void SaveConfigInternal(TgProxyConfig cfg)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
        File.WriteAllText(_configPath, JsonSerializer.Serialize(cfg, JsonOpts));
    }

    private static List<string> NormalizeDomainList(List<string>? items, out string? invalidItem)
    {
        invalidItem = null;
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (items == null) return result;

        foreach (var raw in items)
        {
            foreach (var part in (raw ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var d = part.Trim().ToLowerInvariant();
                if (d.StartsWith("https://")) d = d[8..];
                else if (d.StartsWith("http://")) d = d[7..];
                d = d.TrimEnd('/');
                if (!DomainTokenRegex.IsMatch(d) || !d.Contains('.'))
                {
                    invalidItem = part;
                    return result;
                }
                if (seen.Add(d))
                    result.Add(d);
            }
        }
        return result;
    }

    private (string Mode, string? LaunchExe, bool BinaryPresent, bool PythonAvailable, bool SourcePresent) InspectBackend()
    {
        var binPath = LocateBundledBinary();
        var binPresent = !string.IsNullOrEmpty(binPath);
        var entryScript = GetEntryScriptPath();
        var srcPresent = File.Exists(entryScript) && File.Exists(Path.Combine(_rootDirectory, "tg-ws-proxy", "proxy", "tg_ws_proxy.py"));
        var pyExe = srcPresent ? LocatePythonExecutable() : null;
        var pyAvail = !string.IsNullOrEmpty(pyExe);

        if (binPresent)
            return ("binary", binPath, true, pyAvail, srcPresent);
        if (srcPresent && pyAvail)
            return ("python", pyExe, false, true, true);
        return ("missing", null, false, pyAvail, srcPresent);
    }

    private string? LocateBundledBinary()
    {
        var exeName = GetExpectedBinaryName();
        var candidates = new[]
        {
            Path.Combine(_rootDirectory, "bin", exeName),
            Path.Combine(AppContext.BaseDirectory, "bin", exeName),
            Path.Combine(AppContext.BaseDirectory, exeName)
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string GetExpectedBinaryName() =>
        OperatingSystem.IsWindows() ? "tg-ws-proxy.exe" : "tg-ws-proxy";

    private string GetEntryScriptPath() =>
        Path.Combine(_rootDirectory, "tg-ws-proxy", "run_proxy.py");

    private static string? LocatePythonExecutable()
    {
        var names = OperatingSystem.IsWindows()
            ? new[] { "python.exe", "python3.exe", "py.exe" }
            : new[] { "python3", "python" };

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var sep = OperatingSystem.IsWindows() ? ';' : ':';
        foreach (var dir in pathEnv.Split(sep, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var full = Path.Combine(dir.Trim(), name);
                    if (File.Exists(full))
                        return full;
                }
                catch { }
            }
        }
        return null;
    }

    private void HandleOutputLine(string? line, bool isErr)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        var trimmed = line.Trim();

        var match = StatsRegex.Match(trimmed);
        if (match.Success)
        {
            lock (_stateLock)
            {
                _stats = new TgProxyStatsSnapshot
                {
                    TotalConnections = ParseLong(match.Groups[1].Value),
                    ActiveConnections = ParseLong(match.Groups[2].Value),
                    WsConnections = ParseLong(match.Groups[3].Value),
                    H2Connections = ParseLong(match.Groups[4].Value),
                    TcpFallback = ParseLong(match.Groups[5].Value),
                    CfProxy = ParseLong(match.Groups[6].Value),
                    Bad = ParseLong(match.Groups[7].Value),
                    Errors = ParseLong(match.Groups[8].Value),
                    UpTraffic = match.Groups[9].Value,
                    DownTraffic = match.Groups[10].Value,
                    RawSummary = trimmed
                };
            }
            NotifyStatusChanged();
            return;
        }

        if (trimmed.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Address already in use", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Failed to bind", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Traceback", StringComparison.OrdinalIgnoreCase))
        {
            lock (_stateLock)
                _lastError = trimmed;
            _logs.Error("tg-proxy", trimmed);
        }
        else if (trimmed.Contains("WARNING", StringComparison.OrdinalIgnoreCase))
        {
            _logs.Warn("tg-proxy", trimmed);
        }
        else if (!trimmed.StartsWith("======="))
        {
            _logs.Info("tg-proxy", trimmed);
        }
    }

    private static long ParseLong(string s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) ? val : 0;

    private static async Task<bool> CheckTcpPortAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(250);
            await client.ConnectAsync(host, port, timeoutCts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private void NotifyStatusChanged()
    {
        try { OnStatusChanged?.Invoke(BuildStatusSnapshot()); }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            lock (_stateLock)
            {
                if (_process is { HasExited: false })
                    _process.Kill(entireProcessTree: true);
            }
        }
        catch { }
        _gate.Dispose();
    }
}
