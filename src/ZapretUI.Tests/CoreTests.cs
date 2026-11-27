using System.Text;
using ZapretUI.Core.Models;
using ZapretUI.Core.Platform;
using ZapretUI.Core.Services;

namespace ZapretUI.Tests;

public class CoreTests : IDisposable
{
    private readonly string _tempRoot;

    public CoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZapretUITests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "bin"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "lists"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "utils"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, ".service"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void StrategyParser_ParsesRealRepoScripts_WithoutErrors()
    {
        var repoRoot = AppCoordinator.LocateRootDirectory(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")));

        var strategies = StrategyParser.LoadAll(repoRoot);
        Assert.True(strategies.Count >= 22, $"Expected >= 22 strategies, got {strategies.Count}");
        Assert.Equal("general", strategies[0].Id);

        // Verify natural sort puts ALT2 before ALT10
        var alt2Idx = strategies.FindIndex(s => s.Id == "general (ALT2)");
        var alt10Idx = strategies.FindIndex(s => s.Id == "general (ALT10)");
        Assert.True(alt2Idx >= 0 && alt10Idx > alt2Idx);

        // Verify ^! unescaping in FAKE TLS AUTO
        var fakeTls = strategies.First(s => s.Id == "general (FAKE TLS AUTO)");
        Assert.Contains("--dpi-desync-fake-tls=!", fakeTls.RawArgs);
    }

    [Fact]
    public void StrategyParser_ResolvesVariablesAndServiceImagePath()
    {
        var bat = """
            @echo off
            start "zapret: test" /min "%BIN%winws.exe" --wf-tcp=80,443,%GameFilterTCP% --wf-udp=443,%GameFilterUDP% ^
            --filter-tcp=443 --hostlist="%LISTS%list-general.txt" --dpi-desync=fake,multidisorder --dpi-desync-fake-tls=^! --new ^
            --filter-udp=%GameFilterUDP% --ipset="%LISTS%ipset-all.txt" --dpi-desync=fake
            """;
        var path = Path.Combine(_tempRoot, "general (TEST).bat");
        File.WriteAllText(path, bat, Encoding.UTF8);

        var parsed = StrategyParser.ParseFile(path);
        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.Rules.Count);

        var gf = new GameFilterSettings
        {
            Mode = GameFilterMode.All,
            TcpRange = "1024-65535",
            UdpRange = "5000-6000"
        };

        var standaloneArgs = StrategyParser.ResolveStandaloneArgs(parsed, gf, _tempRoot);
        Assert.Contains("--wf-tcp=80,443,1024-65535", standaloneArgs);
        Assert.Contains("--wf-udp=443,5000-6000", standaloneArgs);
        Assert.Contains("--dpi-desync-fake-tls=!", standaloneArgs);
        Assert.Contains(standaloneArgs, a => a.StartsWith("--hostlist=") && !a.Contains('"') && a.EndsWith("list-general.txt"));

        var svcImage = StrategyParser.BuildWindowsServiceImagePath(parsed, gf, _tempRoot);
        Assert.Contains("winws.exe\"", svcImage);
        Assert.Contains("--hostlist=\"", svcImage);
    }

    [Fact]
    public void StrategyParser_CreateCustomStrategyBat_RoundTripsCleanly()
    {
        var baseBat = """
            start "zapret: base" /min "%BIN%winws.exe" --wf-tcp=80,443 --filter-tcp=443 --dpi-desync=multisplit --dpi-desync-fake-tls=^!
            """;
        var basePath = Path.Combine(_tempRoot, "general.bat");
        File.WriteAllText(basePath, baseBat, Encoding.UTF8);
        var baseStrat = StrategyParser.ParseFile(basePath)!;

        var createdId = StrategyParser.CreateCustomStrategyBat(_tempRoot, "My Turbo", baseStrat, null, "Test preset");
        var loaded = StrategyParser.LoadAll(_tempRoot).FirstOrDefault(s => s.Id == createdId);
        Assert.NotNull(loaded);
        Assert.True(loaded!.IsCustom);
        Assert.Contains("--dpi-desync-fake-tls=!", loaded.RawArgs);
    }

    [Theory]
    [InlineData("1024-65535", true)]
    [InlineData("80,443,1024-1934,1936-65535", true)]
    [InlineData("443", true)]
    [InlineData("0-65535", false)]
    [InlineData("65536", false)]
    [InlineData("500-100", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    public void GameFilter_PortValidation_MatchesUpstreamRules(string input, bool expected)
    {
        var ok = SettingsService.TryValidatePortRange(input, out _);
        Assert.Equal(expected, ok);
    }

    [Fact]
    public void GameFilter_SaveAndLoad_PreservesFileFormat()
    {
        var svc = new SettingsService(_tempRoot);
        var res = svc.SaveGameFilter(new GameFilterSettings
        {
            Mode = GameFilterMode.Udp,
            TcpRange = "1024-65535",
            UdpRange = "2000-5000"
        });
        Assert.True(res.Success);

        var loaded = svc.LoadGameFilter();
        Assert.Equal(GameFilterMode.Udp, loaded.Mode);
        Assert.Equal("12", loaded.EffectiveTcpArg);
        Assert.Equal("2000-5000", loaded.EffectiveUdpArg);
    }

    [Fact]
    public void ListsService_IpsetSwitch_PreservesBackupAcrossModes()
    {
        var ipsetFile = Path.Combine(_tempRoot, "lists", "ipset-all.txt");
        File.WriteAllText(ipsetFile, "1.2.3.0/24\n5.6.7.0/24\n");

        var lists = new ListsService(_tempRoot);
        Assert.Equal(IpsetMode.Loaded, lists.GetIpsetMode());

        Assert.True(lists.SetIpsetMode(IpsetMode.None).Success);
        Assert.Equal(IpsetMode.None, lists.GetIpsetMode());

        Assert.True(lists.SetIpsetMode(IpsetMode.Any).Success);
        Assert.Equal(IpsetMode.Any, lists.GetIpsetMode());

        Assert.True(lists.SetIpsetMode(IpsetMode.Loaded).Success);
        Assert.Equal(IpsetMode.Loaded, lists.GetIpsetMode());
        Assert.Contains("1.2.3.0/24", File.ReadAllText(ipsetFile));
    }

    [Fact]
    public void UnixTranslator_BuildsValidNfqwsAndTpwsArgs()
    {
        var bat = """
            start "zapret: alt" /min "%BIN%winws.exe" --wf-tcp=80,443,%GameFilterTCP% --wf-udp=443,%GameFilterUDP% ^
            --filter-udp=443 --hostlist="%LISTS%list-general.txt" --dpi-desync=fake --dpi-desync-fake-quic="%BIN%quic_initial_www_google_com.bin" --new ^
            --filter-tcp=443 --hostlist="%LISTS%list-google.txt" --dpi-desync=fake,multidisorder
            """;
        var path = Path.Combine(_tempRoot, "general (ALT).bat");
        File.WriteAllText(path, bat, Encoding.UTF8);
        var strat = StrategyParser.ParseFile(path)!;

        var gf = new GameFilterSettings { Mode = GameFilterMode.Disabled };
        var (nfqArgs, tcpPorts, udpPorts) = UnixStrategyTranslator.BuildNfqwsArgs(strat, gf, "/opt/zapret-ui");
        Assert.Contains("--qnum=200", nfqArgs);
        Assert.DoesNotContain(nfqArgs, a => a.StartsWith("--wf-"));
        Assert.Equal("80,443", tcpPorts);
        Assert.Equal("443", udpPorts);

        var tpwsArgs = UnixStrategyTranslator.BuildTpwsArgs(strat, "/opt/zapret-ui", socksMode: true, port: 1080);
        Assert.Contains("--socks", tpwsArgs);
        Assert.Contains("--port=1080", tpwsArgs);
        Assert.Contains("--disorder", tpwsArgs);
        Assert.Contains("--tlsrec=sni", tpwsArgs);
        Assert.DoesNotContain(tpwsArgs, a => a.Contains("quic"));
    }

    [Fact]
    public void BypassLists_IncludeTelegramSpotifyXAndInstagram()
    {
        var repoRoot = AppCoordinator.LocateRootDirectory(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")));

        var domainsText = File.ReadAllText(Path.Combine(repoRoot, "lists", "list-general.txt"));
        foreach (var d in new[] { "telegram.org", "t.me", "spotify.com", "scdn.co", "x.com", "twitter.com", "twimg.com", "instagram.com", "cdninstagram.com" })
        {
            Assert.Contains(d, domainsText, StringComparison.OrdinalIgnoreCase);
        }

        var ipsetText = File.ReadAllText(Path.Combine(repoRoot, "lists", "ipset-all.txt"));
        foreach (var cidr in new[] { "149.154.160.0/20", "104.244.40.0/21", "157.240.0.0/16", "193.182.8.0/21" })
        {
            Assert.Contains(cidr, ipsetText, StringComparison.Ordinal);
        }

        var listsSvc = new ListsService(repoRoot);
        Assert.Equal(IpsetMode.Loaded, listsSvc.GetIpsetMode());
    }

    [Fact]
    public void TgProxyService_ValidatesConfigBuildsArgsAndTgLinks()
    {
        var logs = new LogService();
        using var tg = new TgProxyService(_tempRoot, logs);

        var cfg = tg.LoadConfig();
        Assert.Equal("127.0.0.1", cfg.Host);
        Assert.Equal(1443, cfg.Port);
        Assert.Equal(32, cfg.Secret.Length);

        var ddLink = TgProxyService.BuildTgLink(cfg);
        Assert.StartsWith("tg://proxy?server=127.0.0.1&port=1443&secret=dd", ddLink);

        cfg.FakeTlsDomain = "google.com";
        var eeLink = TgProxyService.BuildTgLink(cfg);
        Assert.StartsWith($"tg://proxy?server=127.0.0.1&port=1443&secret=ee{cfg.Secret}676f6f676c652e636f6d", eeLink);

        var args = TgProxyService.BuildArguments(cfg);
        Assert.Contains("--fake-tls-domain", args);
        Assert.Contains("google.com", args);
        Assert.Contains("--dc-ip", args);
        Assert.Contains("2:149.154.167.220", args);

        var badSave = tg.SaveConfig(new TgProxyConfig { Host = "127.0.0.1", Port = 70000, Secret = cfg.Secret });
        Assert.False(badSave.Success);

        var badSecret = tg.SaveConfig(new TgProxyConfig { Host = "127.0.0.1", Port = 1443, Secret = "not-hex" });
        Assert.False(badSecret.Success);

        var badDc = tg.SaveConfig(new TgProxyConfig { Host = "127.0.0.1", Port = 1443, Secret = cfg.Secret, DcIp = new() { "2:not-an-ip" } });
        Assert.False(badDc.Success);

        var goodSave = tg.SaveConfig(new TgProxyConfig
        {
            Host = "127.0.0.1",
            Port = 2443,
            Secret = cfg.Secret,
            DcIp = new() { "2:149.154.167.220" },
            CfProxy = false,
            H2 = false
        });
        Assert.True(goodSave.Success);
        var reloaded = tg.LoadConfig();
        Assert.Equal(2443, reloaded.Port);
        Assert.False(reloaded.CfProxy);
        Assert.False(reloaded.H2);
    }
}
