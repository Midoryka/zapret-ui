using System.Text.Json.Serialization;

namespace ZapretUI.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GameFilterMode
{
    Disabled,
    All,
    Tcp,
    Udp
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IpsetMode
{
    Loaded,
    None,
    Any
}

public sealed class GameFilterSettings
{
    public GameFilterMode Mode { get; set; } = GameFilterMode.Disabled;
    public string TcpRange { get; set; } = "1024-65535";
    public string UdpRange { get; set; } = "1024-65535";

    public string EffectiveTcpArg => Mode is GameFilterMode.All or GameFilterMode.Tcp ? TcpRange : "12";
    public string EffectiveUdpArg => Mode is GameFilterMode.All or GameFilterMode.Udp ? UdpRange : "12";

    public string StatusLabel => Mode switch
    {
        GameFilterMode.All => "enabled (TCP and UDP)",
        GameFilterMode.Tcp => "enabled (TCP)",
        GameFilterMode.Udp => "enabled (UDP)",
        _ => "disabled"
    };
}

public sealed class StrategyRuleBlock
{
    public int Index { get; set; }
    public string? FilterTcp { get; set; }
    public string? FilterUdp { get; set; }
    public string? FilterL7 { get; set; }
    public string? FilterL3 { get; set; }
    public List<string> HostLists { get; set; } = new();
    public List<string> HostListDomains { get; set; } = new();
    public List<string> HostListExclude { get; set; } = new();
    public List<string> HostListExcludeDomains { get; set; } = new();
    public List<string> IpSets { get; set; } = new();
    public List<string> IpSetExclude { get; set; } = new();
    public string? DesyncMethod { get; set; }
    public List<string> RawTokens { get; set; } = new();
}

public sealed class StrategyInfo
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Category { get; set; } = "alt";
    public string DescriptionRu { get; set; } = "";
    public string DescriptionEn { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string? WfTcp { get; set; }
    public string? WfUdp { get; set; }
    public List<string> RawArgs { get; set; } = new();
    public List<StrategyRuleBlock> Rules { get; set; } = new();
    public bool IsCustom { get; set; }
    public int SortOrder { get; set; }
}

public sealed class FakeFileInfo
{
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
}

public sealed class ActiveFakesStatus
{
    public string? DiscordCurrentName { get; set; }
    public string? DiscordCurrentSha256 { get; set; }
    public string? GameCurrentName { get; set; }
    public string? GameCurrentSha256 { get; set; }
    public List<FakeFileInfo> AvailableFakes { get; set; } = new();
}

public sealed class EngineStatus
{
    public string Platform { get; set; } = "windows";
    public string PlatformDisplayName { get; set; } = "Windows";
    public string UiVersion { get; set; } = "0.4.0";
    public string Version { get; set; } = "1.10.4";
    public string RootDirectory { get; set; } = "";
    public bool IsAdmin { get; set; }
    public bool CanElevate { get; set; }
    public bool IsStandaloneRunning { get; set; }
    public int? StandalonePid { get; set; }
    public string? ActiveStandaloneStrategy { get; set; }
    public DateTimeOffset? StandaloneStartedAt { get; set; }
    public bool IsServiceInstalled { get; set; }
    public bool IsServiceRunning { get; set; }
    public string ServiceState { get; set; } = "NOT_INSTALLED";
    public string? ServiceStrategy { get; set; }
    public bool DriverPresent { get; set; }
    public bool DriverRunning { get; set; }
    public string EngineBinaryName { get; set; } = "winws.exe";
    public bool EngineBinaryPresent { get; set; }
    public bool TcpTimestampsEnabled { get; set; }
    public string? PlatformNotesRu { get; set; }
    public string? PlatformNotesEn { get; set; }
    public GameFilterSettings GameFilter { get; set; } = new();
    public IpsetMode IpsetMode { get; set; } = IpsetMode.Loaded;
    public bool AutoUpdateCheckEnabled { get; set; }
    public string? RecommendedStrategy { get; set; }
    public UiSettings UiSettings { get; set; } = new();
}

public sealed class UiSettings
{
    public string Language { get; set; } = "ru";
    public string Theme { get; set; } = "dark";
    public string? LastSelectedStrategy { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoStartLastStrategy { get; set; } = false;
    public bool AutoElevateOnWindows { get; set; } = false;
    public string? LinuxBackendMode { get; set; } = "nfqws"; // nfqws or tpws
    public string? MacBackendMode { get; set; } = "socks"; // socks or pf
    public int MacSocksPort { get; set; } = 1080;
    public string ActiveProgram { get; set; } = "zapret"; // zapret or tgproxy
}

public sealed class DiagnosticItem
{
    public string Id { get; set; } = "";
    public string TitleRu { get; set; } = "";
    public string TitleEn { get; set; } = "";
    public string Status { get; set; } = "ok"; // ok, warn, error, info
    public string MessageRu { get; set; } = "";
    public string MessageEn { get; set; } = "";
    public string? HelpRu { get; set; }
    public string? HelpEn { get; set; }
    public string? FixActionId { get; set; }
    public string? FixLabelRu { get; set; }
    public string? FixLabelEn { get; set; }
}

public sealed class ActionResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string? Details { get; set; }
    public bool RequiresElevation { get; set; }

    public static ActionResult Ok(string message, string? details = null) =>
        new() { Success = true, Message = message, Details = details };

    public static ActionResult Fail(string message, string? details = null, bool requiresElevation = false) =>
        new() { Success = false, Message = message, Details = details, RequiresElevation = requiresElevation };
}

public sealed class ListFileInfo
{
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public string DescriptionRu { get; set; } = "";
    public string DescriptionEn { get; set; } = "";
    public bool IsUserList { get; set; }
    public int EntryCount { get; set; }
    public string Content { get; set; } = "";
}

public sealed class HostsCheckResult
{
    public bool Success { get; set; }
    public bool NeedsUpdate { get; set; }
    public string SystemHostsPath { get; set; } = "";
    public string RecommendedContent { get; set; } = "";
    public List<string> MissingLines { get; set; } = new();
    public string Message { get; set; } = "";
}

public sealed class UpdateCheckResult
{
    public bool Success { get; set; }
    public string LocalVersion { get; set; } = "1.10.4";
    public string? LatestVersion { get; set; }
    public bool UpdateAvailable { get; set; }
    public string ReleaseUrl { get; set; } = "https://github.com/Flowseal/zapret-discord-youtube/releases/latest";
    public string? Error { get; set; }
}

public sealed class TestTarget
{
    public string Name { get; set; } = "";
    public string? Url { get; set; }
    public string? PingTarget { get; set; }
}

public sealed class StandardTargetResult
{
    public string Name { get; set; } = "";
    public bool IsUrl { get; set; }
    public string HttpStatus { get; set; } = "N/A";
    public string Tls12Status { get; set; } = "N/A";
    public string Tls13Status { get; set; } = "N/A";
    public string PingResult { get; set; } = "n/a";
    public int? PingMs { get; set; }
}

public sealed class DpiTargetLineResult
{
    public string TestLabel { get; set; } = "";
    public string Code { get; set; } = "NA";
    public long UpBytes { get; set; }
    public long DownBytes { get; set; }
    public double TimeSeconds { get; set; }
    public string Status { get; set; } = "OK";
}

public sealed class DpiTargetResult
{
    public string TargetId { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Country { get; set; } = "";
    public bool Warned { get; set; }
    public List<DpiTargetLineResult> Lines { get; set; } = new();
}

public sealed class StrategyTestAnalytics
{
    public string StrategyId { get; set; } = "";
    public string StrategyName { get; set; } = "";
    public int OkCount { get; set; }
    public int ErrorCount { get; set; }
    public int UnsupportedCount { get; set; }
    public int PingOkCount { get; set; }
    public int PingFailCount { get; set; }
    public int LikelyBlockedCount { get; set; }
    public double ScorePercent { get; set; }
    public List<StandardTargetResult> StandardResults { get; set; } = new();
    public List<DpiTargetResult> DpiResults { get; set; } = new();
}

public sealed class TestRunRequest
{
    public string TestType { get; set; } = "standard"; // "standard" or "dpi"
    public List<string> StrategyIds { get; set; } = new(); // empty = all
    public string? CustomDpiHost { get; set; }
}

public sealed class TestRunState
{
    public string RunId { get; set; } = "";
    public bool IsRunning { get; set; }
    public string TestType { get; set; } = "standard";
    public int CurrentStrategyIndex { get; set; }
    public int TotalStrategies { get; set; }
    public string? CurrentStrategyId { get; set; }
    public string? StatusMessage { get; set; }
    public string? BestStrategyId { get; set; }
    public string? SavedReportFile { get; set; }
    public string? Error { get; set; }
    public List<StrategyTestAnalytics> Results { get; set; } = new();
}

public sealed class LogEntry
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string Level { get; set; } = "info"; // info, success, warn, error, engine
    public string Source { get; set; } = "system";
    public string Message { get; set; } = "";
}

public sealed class TgProxyConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1443;
    public string Secret { get; set; } = "";
    public List<string> DcIp { get; set; } = new()
    {
        "2:149.154.167.220",
        "4:149.154.167.220"
    };
    public int BufKb { get; set; } = 256;
    public int PoolSize { get; set; } = 4;
    public bool CfProxy { get; set; } = true;
    public bool H2 { get; set; } = true;
    public bool NoSecure { get; set; } = false;
    public string FakeTlsDomain { get; set; } = "";
    public List<string> CfProxyUserDomains { get; set; } = new();
    public List<string> CfProxyWorkerDomains { get; set; } = new();
    public bool ForceTestDc { get; set; } = false;
    public bool Verbose { get; set; } = false;
    public bool AutoStartWithUi { get; set; } = false;
}

public sealed class TgProxyStatsSnapshot
{
    public long TotalConnections { get; set; }
    public long ActiveConnections { get; set; }
    public long WsConnections { get; set; }
    public long H2Connections { get; set; }
    public long TcpFallback { get; set; }
    public long CfProxy { get; set; }
    public long Bad { get; set; }
    public long Errors { get; set; }
    public string UpTraffic { get; set; } = "0.0B";
    public string DownTraffic { get; set; } = "0.0B";
    public string RawSummary { get; set; } = "";
}

public sealed class TgProxyStatus
{
    public bool IsRunning { get; set; }
    public int? Pid { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public string BackendMode { get; set; } = "missing"; // binary | python | missing
    public bool BinaryPresent { get; set; }
    public bool PythonAvailable { get; set; }
    public bool SourcePresent { get; set; }
    public string? BinaryPath { get; set; }
    public string TgLink { get; set; } = "";
    public string TgLinkMode { get; set; } = "dd"; // dd | ee
    public bool PortReachable { get; set; }
    public string? LastError { get; set; }
    public TgProxyConfig Config { get; set; } = new();
    public TgProxyStatsSnapshot Stats { get; set; } = new();
}
