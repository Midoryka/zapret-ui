using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZapretUI.Core.Models;
using ZapretUI.Core.Platform;

namespace ZapretUI.Core.Services;

public sealed partial class TestingService
{
    private const string DpiSuiteUrl = "https://hyperion-cs.github.io/dpi-checkers/ru/tcp-16-20/suite.v2.json";

    private readonly string _rootDir;
    private readonly SettingsService _settings;
    private readonly ListsService _lists;
    private readonly IPlatformEngine _engine;
    private readonly LogService _log;
    private readonly HttpClient _http;

    private CancellationTokenSource? _cts;
    private readonly object _sync = new();
    private TestRunState _state = new();

    public event Action<TestRunState>? OnStateChanged;

    [GeneratedRegex(@"^\s*(\w+)\s*=\s*""(.+)""\s*$")]
    private static partial Regex TargetLineRegex();

    [GeneratedRegex(@"^(?<code>\d{3})\s+(?<up>\d+)\s+(?<down>\d+)\s+(?<time>[\d\.]+)$")]
    private static partial Regex CurlMetricsRegex();

    public TestingService(
        string rootDir,
        SettingsService settings,
        ListsService lists,
        IPlatformEngine engine,
        LogService log,
        HttpClient? http = null)
    {
        _rootDir = rootDir;
        _settings = settings;
        _lists = lists;
        _engine = engine;
        _log = log;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public TestRunState GetState()
    {
        lock (_sync)
            return CloneState(_state);
    }

    public List<string> ListSavedReports()
    {
        var resultsDir = Path.Combine(_rootDir, "utils", "test results");
        if (!Directory.Exists(resultsDir)) return new List<string>();
        return Directory.GetFiles(resultsDir, "*.txt", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(Path.GetFileName)
            .Where(n => n != null)
            .Cast<string>()
            .ToList();
    }

    public string? ReadSavedReport(string fileName)
    {
        var safe = Path.GetFileName(fileName);
        var full = Path.Combine(_rootDir, "utils", "test results", safe);
        return File.Exists(full) ? File.ReadAllText(full, Encoding.UTF8) : null;
    }

    public async Task<List<StandardTargetResult>> RunQuickCheckAsync(CancellationToken ct = default)
    {
        var targets = new List<TestTarget>
        {
            new() { Name = "Discord", Url = "https://discord.com", PingTarget = "discord.com" },
            new() { Name = "Discord Gateway", Url = "https://gateway.discord.gg", PingTarget = "gateway.discord.gg" },
            new() { Name = "YouTube", Url = "https://www.youtube.com", PingTarget = "www.youtube.com" },
            new() { Name = "Google", Url = "https://www.google.com", PingTarget = "www.google.com" },
            new() { Name = "Cloudflare 1.1.1.1", PingTarget = "1.1.1.1" }
        };
        return await ProbeStandardTargetsAsync(targets, ct);
    }

    public ActionResult StartTestRun(TestRunRequest request, List<StrategyInfo> allStrategies)
    {
        lock (_sync)
        {
            if (_state.IsRunning)
                return ActionResult.Fail("Тестирование уже выполняется.");

            var selected = request.StrategyIds.Count == 0
                ? allStrategies
                : allStrategies.Where(s => request.StrategyIds.Contains(s.Id, StringComparer.OrdinalIgnoreCase)).ToList();

            if (selected.Count == 0)
                return ActionResult.Fail("Не выбрано ни одной стратегии для проверки.");

            _cts = new CancellationTokenSource();
            _state = new TestRunState
            {
                RunId = Guid.NewGuid().ToString("N")[..8],
                IsRunning = true,
                TestType = request.TestType == "dpi" ? "dpi" : "standard",
                CurrentStrategyIndex = 0,
                TotalStrategies = selected.Count,
                StatusMessage = "Подготовка к тестированию..."
            };

            var token = _cts.Token;
            _ = Task.Run(() => ExecuteTestSuiteAsync(selected, request, token), token);
        }

        NotifyChanged();
        return ActionResult.Ok("Тестирование стратегий запущено.");
    }

    public ActionResult CancelTestRun()
    {
        lock (_sync)
        {
            if (!_state.IsRunning || _cts == null)
                return ActionResult.Ok("Нет активного тестирования.");
            _cts.Cancel();
            _state.StatusMessage = "Остановка тестирования...";
        }
        NotifyChanged();
        return ActionResult.Ok("Запрос на остановку тестирования отправлен.");
    }

    private async Task ExecuteTestSuiteAsync(List<StrategyInfo> strategies, TestRunRequest request, CancellationToken ct)
    {
        var previousStatus = await _engine.GetStatusAsync(_settings, _lists, ct);
        var originalIpsetMode = _lists.GetIpsetMode();
        var switchedIpset = false;
        var gameFilter = _settings.LoadGameFilter();
        var uiSettings = _settings.LoadUiSettings();

        if (previousStatus.IsServiceRunning)
        {
            UpdateState(s =>
            {
                s.IsRunning = false;
                s.Error = "Служба Windows «zapret» запущена. Остановите/удалите службу перед запуском автоподбора стратегий.";
                s.StatusMessage = "Ошибка: служба активна.";
            });
            return;
        }

        if (OperatingSystem.IsWindows() && !_engine.IsAdmin())
        {
            UpdateState(s =>
            {
                s.IsRunning = false;
                s.Error = "Для автоматического тестирования стратегий требуются права администратора.";
                s.StatusMessage = "Ошибка: нужны права администратора.";
            });
            return;
        }

        try
        {
            if (request.TestType == "dpi" && originalIpsetMode != IpsetMode.Any)
            {
                _log.Warn("tests", $"Временное переключение IPSet ({originalIpsetMode} -> Any) для точного DPI TCP 16-20 теста...");
                _lists.SetIpsetMode(IpsetMode.Any);
                switchedIpset = true;
            }

            var standardTargets = request.TestType == "dpi" ? new List<TestTarget>() : LoadTargets();
            var dpiTargets = request.TestType == "dpi" ? await LoadDpiTargetsAsync(request.CustomDpiHost, ct) : new List<(string Id, string Provider, string Country, string Host)>();

            if (request.TestType == "dpi" && dpiTargets.Count == 0)
                throw new InvalidOperationException("Не удалось загрузить цели для DPI TCP 16-20 теста.");

            for (int i = 0; i < strategies.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var strat = strategies[i];
                UpdateState(s =>
                {
                    s.CurrentStrategyIndex = i + 1;
                    s.CurrentStrategyId = strat.Id;
                    s.StatusMessage = $"[{i + 1}/{strategies.Count}] Проверка {strat.DisplayName}...";
                });

                await _engine.StopStandaloneAsync(ct);
                var startRes = await _engine.StartStandaloneAsync(strat, gameFilter, uiSettings, ct);
                if (!startRes.Success)
                {
                    _log.Warn("tests", $"Стратегия {strat.Id} не запустилась: {startRes.Message}");
                    UpdateState(s => s.Results.Add(new StrategyTestAnalytics
                    {
                        StrategyId = strat.Id,
                        StrategyName = strat.DisplayName,
                        ErrorCount = 1,
                        ScorePercent = 0
                    }));
                    continue;
                }

                await Task.Delay(350, ct);

                StrategyTestAnalytics analytics;
                if (request.TestType == "dpi")
                {
                    var dpiRes = await ProbeDpiTargetsAsync(dpiTargets, ct);
                    analytics = ScoreDpi(strat, dpiRes);
                }
                else
                {
                    var stdRes = await ProbeStandardTargetsAsync(standardTargets, ct);
                    analytics = ScoreStandard(strat, stdRes);
                }

                UpdateState(s => s.Results.Add(analytics));
            }

            await _engine.StopStandaloneAsync(ct);

            var best = _state.Results
                .OrderByDescending(r => r.OkCount)
                .ThenByDescending(r => r.PingOkCount)
                .ThenBy(r => r.ErrorCount + r.LikelyBlockedCount)
                .FirstOrDefault();

            var reportFile = SaveReportToDisk(request.TestType, _state.Results, best?.StrategyId);

            if (best != null)
            {
                uiSettings.LastSelectedStrategy ??= best.StrategyId;
                _settings.SaveUiSettings(uiSettings);
            }

            UpdateState(s =>
            {
                s.IsRunning = false;
                s.BestStrategyId = best?.StrategyId;
                s.SavedReportFile = reportFile;
                s.StatusMessage = best != null
                    ? $"Тестирование завершено! Лучшая стратегия: {best.StrategyName}"
                    : "Тестирование завершено.";
            });
            _log.Success("tests", $"Автоподбор завершён. Лучшая стратегия: {best?.StrategyId ?? "none"}");
        }
        catch (OperationCanceledException)
        {
            UpdateState(s =>
            {
                s.IsRunning = false;
                s.StatusMessage = "Тестирование остановлено пользователем.";
            });
            _log.Warn("tests", "Тестирование отменено пользователем.");
        }
        catch (Exception ex)
        {
            UpdateState(s =>
            {
                s.IsRunning = false;
                s.Error = ex.Message;
                s.StatusMessage = $"Ошибка тестирования: {ex.Message}";
            });
            _log.Error("tests", $"Ошибка тестирования: {ex.Message}");
        }
        finally
        {
            await _engine.StopStandaloneAsync(CancellationToken.None);
            if (switchedIpset)
                _lists.SetIpsetMode(originalIpsetMode);

            if (previousStatus.IsStandaloneRunning && !string.IsNullOrEmpty(previousStatus.ActiveStandaloneStrategy))
            {
                var prevStrat = strategies.FirstOrDefault(s => s.Id == previousStatus.ActiveStandaloneStrategy)
                    ?? StrategyParser.LoadAll(_rootDir).FirstOrDefault(s => s.Id == previousStatus.ActiveStandaloneStrategy);
                if (prevStrat != null)
                    await _engine.StartStandaloneAsync(prevStrat, gameFilter, uiSettings, CancellationToken.None);
            }
        }
    }

    public List<TestTarget> LoadTargets()
    {
        var targetsFile = Path.Combine(_rootDir, "utils", "targets.txt");
        var list = new List<TestTarget>();

        if (File.Exists(targetsFile))
        {
            foreach (var line in File.ReadAllLines(targetsFile, Encoding.UTF8))
            {
                var m = TargetLineRegex().Match(line);
                if (!m.Success) continue;
                var name = m.Groups[1].Value;
                var val = m.Groups[2].Value.Trim();
                if (val.StartsWith("PING:", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new TestTarget { Name = name, PingTarget = val[5..].Trim() });
                }
                else
                {
                    var host = Regex.Replace(val, @"^https?://", "").Split('/')[0];
                    list.Add(new TestTarget { Name = name, Url = val, PingTarget = host });
                }
            }
        }

        if (list.Count == 0)
        {
            list.Add(new TestTarget { Name = "DiscordMain", Url = "https://discord.com", PingTarget = "discord.com" });
            list.Add(new TestTarget { Name = "YouTubeWeb", Url = "https://www.youtube.com", PingTarget = "www.youtube.com" });
            list.Add(new TestTarget { Name = "GoogleMain", Url = "https://www.google.com", PingTarget = "www.google.com" });
            list.Add(new TestTarget { Name = "CloudflareDNS1111", PingTarget = "1.1.1.1" });
        }

        return list;
    }

    private async Task<List<StandardTargetResult>> ProbeStandardTargetsAsync(List<TestTarget> targets, CancellationToken ct)
    {
        var results = new StandardTargetResult[targets.Count];
        var sem = new SemaphoreSlim(8);
        var curlPath = FindCurl();

        var tasks = targets.Select(async (target, idx) =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var item = new StandardTargetResult
                {
                    Name = target.Name,
                    IsUrl = !string.IsNullOrEmpty(target.Url)
                };

                if (!string.IsNullOrEmpty(target.Url))
                {
                    if (curlPath != null)
                    {
                        item.HttpStatus = await RunCurlProbeAsync(curlPath, target.Url, "--http1.1", ct);
                        item.Tls12Status = await RunCurlProbeAsync(curlPath, target.Url, "--tlsv1.2 --tls-max 1.2", ct);
                        item.Tls13Status = await RunCurlProbeAsync(curlPath, target.Url, "--tlsv1.3 --tls-max 1.3", ct);
                    }
                    else
                    {
                        item.HttpStatus = await RunHttpClientProbeAsync(target.Url, ct);
                        item.Tls12Status = "UNSUP";
                        item.Tls13Status = "UNSUP";
                    }
                }

                if (!string.IsNullOrEmpty(target.PingTarget))
                {
                    try
                    {
                        using var ping = new Ping();
                        var reply = await ping.SendPingAsync(target.PingTarget, 1000);
                        if (reply.Status == IPStatus.Success)
                        {
                            item.PingMs = (int)reply.RoundtripTime;
                            item.PingResult = $"{reply.RoundtripTime} ms";
                        }
                        else
                        {
                            item.PingResult = "Timeout";
                        }
                    }
                    catch
                    {
                        item.PingResult = "Timeout";
                    }
                }

                results[idx] = item;
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);
        return results.ToList();
    }

    private async Task<string> RunCurlProbeAsync(string curlPath, string url, string protoArgs, CancellationToken ct)
    {
        var nullSink = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        var res = await ProcessRunner.RunAsync(
            curlPath,
            $"-I -s -m 4 --connect-timeout 2 -o {nullSink} -w \"%{{http_code}}\" --show-error {protoArgs} \"{url}\"",
            timeoutMs: 6000,
            ct: ct);

        var err = res.StdErr;
        if (Regex.IsMatch(err, "Could not resolve host|certificate|SSL certificate problem|self[- ]?signed|certificate verify failed|unable to get local issuer certificate", RegexOptions.IgnoreCase))
            return "SSL";

        if (res.ExitCode == 35 || Regex.IsMatch(err, "not supported|unsupported protocol|Unrecognized option|Unknown option|schannel", RegexOptions.IgnoreCase))
            return "UNSUP";

        return res.ExitCode == 0 ? "OK" : "ERROR";
    }

    private async Task<string> RunHttpClientProbeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(4000);
            using var resp = await _http.SendAsync(req, cts.Token);
            return "OK";
        }
        catch
        {
            return "ERROR";
        }
    }

    private async Task<List<(string Id, string Provider, string Country, string Host)>> LoadDpiTargetsAsync(string? customHost, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(customHost))
            return new() { ("CUSTOM", "Custom", "🌐", customHost.Trim()) };

        try
        {
            var json = await _http.GetStringAsync(DpiSuiteUrl, ct);
            using var doc = JsonDocument.Parse(json);
            var list = new List<(string, string, string, string)>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var id = el.TryGetProperty("id", out var pId) ? pId.GetString() ?? "TARGET" : "TARGET";
                var provider = el.TryGetProperty("provider", out var pProv) ? pProv.GetString() ?? "" : "";
                var country = el.TryGetProperty("country", out var pC) ? pC.GetString() ?? "" : "";
                var host = el.TryGetProperty("host", out var pH) ? pH.GetString() ?? "" : "";
                if (!string.IsNullOrEmpty(host))
                    list.Add((id, provider, country, host));
            }
            return list;
        }
        catch
        {
            return new List<(string, string, string, string)>();
        }
    }

    private async Task<List<DpiTargetResult>> ProbeDpiTargetsAsync(
        List<(string Id, string Provider, string Country, string Host)> targets,
        CancellationToken ct)
    {
        var curlPath = FindCurl() ?? throw new InvalidOperationException("curl не найден для DPI TCP 16-20 теста.");
        const int rangeBytes = 65536;
        const int timeoutSec = 5;
        var payload = new byte[rangeBytes];
        RandomNumberGenerator.Fill(payload);

        var payloadFile = Path.GetTempFileName();
        await File.WriteAllBytesAsync(payloadFile, payload, ct);

        try
        {
            var results = new DpiTargetResult[targets.Count];
            var sem = new SemaphoreSlim(6);
            var nullSink = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            var suites = new[]
            {
                ("HTTP", "--http1.1"),
                ("TLS1.2", "--tlsv1.2 --tls-max 1.2"),
                ("TLS1.3", "--tlsv1.3 --tls-max 1.3")
            };

            var tasks = targets.Select(async (t, idx) =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    var resObj = new DpiTargetResult
                    {
                        TargetId = t.Id,
                        Provider = t.Provider,
                        Country = t.Country
                    };

                    foreach (var (label, extra) in suites)
                    {
                        var cmdOut = await ProcessRunner.RunAsync(
                            curlPath,
                            $"--range 0-{rangeBytes - 1} -m {timeoutSec} --connect-timeout 3 -w \"%{{http_code}} %{{size_upload}} %{{size_download}} %{{time_total}}\" -o {nullSink} -X POST --data-binary \"@{payloadFile}\" -s {extra} \"https://{t.Host}\"",
                            timeoutMs: 8000,
                            ct: ct);

                        var text = (cmdOut.StdOut + " " + cmdOut.StdErr).Trim();
                        string code = "NA";
                        long up = 0, down = 0;
                        double time = -1;

                        var m = CurlMetricsRegex().Match(cmdOut.StdOut.Trim());
                        if (m.Success)
                        {
                            code = m.Groups["code"].Value;
                            long.TryParse(m.Groups["up"].Value, out up);
                            long.TryParse(m.Groups["down"].Value, out down);
                            double.TryParse(m.Groups["time"].Value, System.Globalization.CultureInfo.InvariantCulture, out time);
                        }
                        else if (cmdOut.ExitCode == 35 || Regex.IsMatch(text, "not supported|unsupported|schannel", RegexOptions.IgnoreCase))
                        {
                            code = "UNSUP";
                        }

                        var status = "OK";
                        if (code == "UNSUP") status = "UNSUPPORTED";
                        else if (cmdOut.ExitCode != 0 || code == "NA") status = "FAIL";

                        if (up > 0 && down == 0 && time >= timeoutSec && cmdOut.ExitCode != 0)
                        {
                            status = "LIKELY_BLOCKED";
                            resObj.Warned = true;
                        }

                        resObj.Lines.Add(new DpiTargetLineResult
                        {
                            TestLabel = label,
                            Code = code,
                            UpBytes = up,
                            DownBytes = down,
                            TimeSeconds = time,
                            Status = status
                        });
                    }
                    results[idx] = resObj;
                }
                finally
                {
                    sem.Release();
                }
            });

            await Task.WhenAll(tasks);
            return results.ToList();
        }
        finally
        {
            try { File.Delete(payloadFile); } catch { }
        }
    }

    private static StrategyTestAnalytics ScoreStandard(StrategyInfo strat, List<StandardTargetResult> results)
    {
        int ok = 0, err = 0, unsup = 0, pingOk = 0, pingFail = 0;
        foreach (var r in results)
        {
            if (r.IsUrl)
            {
                foreach (var s in new[] { r.HttpStatus, r.Tls12Status, r.Tls13Status })
                {
                    if (s == "OK") ok++;
                    else if (s == "UNSUP") unsup++;
                    else if (s is "ERROR" or "SSL") err++;
                }
            }
            if (r.PingResult != "Timeout" && r.PingResult != "n/a") pingOk++;
            else if (r.PingResult == "Timeout") pingFail++;
        }

        var totalChecks = Math.Max(1, ok + err);
        var score = Math.Round((double)ok / totalChecks * 100.0, 1);

        return new StrategyTestAnalytics
        {
            StrategyId = strat.Id,
            StrategyName = strat.DisplayName,
            OkCount = ok,
            ErrorCount = err,
            UnsupportedCount = unsup,
            PingOkCount = pingOk,
            PingFailCount = pingFail,
            ScorePercent = score,
            StandardResults = results
        };
    }

    private static StrategyTestAnalytics ScoreDpi(StrategyInfo strat, List<DpiTargetResult> results)
    {
        int ok = 0, err = 0, unsup = 0, blocked = 0;
        foreach (var t in results)
        {
            foreach (var l in t.Lines)
            {
                if (l.Status == "OK") ok++;
                else if (l.Status == "UNSUPPORTED") unsup++;
                else if (l.Status == "LIKELY_BLOCKED") blocked++;
                else err++;
            }
        }
        var total = Math.Max(1, ok + err + blocked);
        return new StrategyTestAnalytics
        {
            StrategyId = strat.Id,
            StrategyName = strat.DisplayName,
            OkCount = ok,
            ErrorCount = err,
            UnsupportedCount = unsup,
            LikelyBlockedCount = blocked,
            ScorePercent = Math.Round((double)ok / total * 100.0, 1),
            DpiResults = results
        };
    }

    private string SaveReportToDisk(string testType, List<StrategyTestAnalytics> results, string? bestId)
    {
        var dir = Path.Combine(_rootDir, "utils", "test results");
        Directory.CreateDirectory(dir);
        var fileName = $"test_results_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt";
        var full = Path.Combine(dir, fileName);

        var sb = new StringBuilder();
        foreach (var r in results)
        {
            sb.AppendLine($"Config: {r.StrategyId}.bat (Type: {testType})");
            if (testType == "standard")
            {
                foreach (var t in r.StandardResults)
                    sb.AppendLine($"  {t.Name} : HTTP:{t.HttpStatus} TLS1.2:{t.Tls12Status} TLS1.3:{t.Tls13Status} | Ping: {t.PingResult}");
            }
            else
            {
                foreach (var d in r.DpiResults)
                {
                    sb.AppendLine($"  Target: [{d.Country}] {d.TargetId} ({d.Provider})");
                    foreach (var l in d.Lines)
                        sb.AppendLine($"    {l.TestLabel}: code={l.Code} up={Math.Round(l.UpBytes / 1024.0, 1)} KB down={Math.Round(l.DownBytes / 1024.0, 1)} KB time={l.TimeSeconds}s status={l.Status}");
                }
            }
            sb.AppendLine();
        }
        sb.AppendLine("=== ANALYTICS ===");
        foreach (var r in results)
            sb.AppendLine($"{r.StrategyId,-32} : OK={r.OkCount} ERR={r.ErrorCount} UNSUP={r.UnsupportedCount} BLOCKED={r.LikelyBlockedCount} SCORE={r.ScorePercent}%");
        sb.AppendLine($"Best strategy: {bestId ?? "none"}");

        File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
        return fileName;
    }

    private static string? FindCurl()
    {
        if (OperatingSystem.IsWindows())
        {
            var sysCurl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            if (File.Exists(sysCurl)) return sysCurl;
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var name = OperatingSystem.IsWindows() ? "curl.exe" : "curl";
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private void UpdateState(Action<TestRunState> mutator)
    {
        lock (_sync)
            mutator(_state);
        NotifyChanged();
    }

    private void NotifyChanged() => OnStateChanged?.Invoke(GetState());

    private static TestRunState CloneState(TestRunState s) => new()
    {
        RunId = s.RunId,
        IsRunning = s.IsRunning,
        TestType = s.TestType,
        CurrentStrategyIndex = s.CurrentStrategyIndex,
        TotalStrategies = s.TotalStrategies,
        CurrentStrategyId = s.CurrentStrategyId,
        StatusMessage = s.StatusMessage,
        BestStrategyId = s.BestStrategyId,
        SavedReportFile = s.SavedReportFile,
        Error = s.Error,
        Results = s.Results.ToList()
    };
}
