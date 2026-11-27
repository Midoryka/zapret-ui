using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ZapretUI.Core.Services;
using ZapretUI.Server;

namespace ZapretUI.Tests;

public class ServerIntegrationTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private WebServerHost _server = null!;
    private HttpClient _http = null!;

    public ServerIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZapretUIServerTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "bin"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "lists"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "utils"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, ".service"));
        File.WriteAllText(Path.Combine(_tempRoot, ".service", "version.txt"), "1.10.4");
        File.WriteAllText(Path.Combine(_tempRoot, "general.bat"),
            "start \"zapret: general\" /min \"%BIN%winws.exe\" --wf-tcp=80,443 --filter-tcp=443 --dpi-desync=multisplit");
    }

    public async Task InitializeAsync()
    {
        var coordinator = new AppCoordinator(_tempRoot);
        _server = new WebServerHost(coordinator, requireAuth: true, allowHostExplorer: false);
        await _server.StartAsync(0);
        _http = new HttpClient { BaseAddress = new Uri(_server.BaseUrl) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public async Task Api_RequiresValidToken_AndServesStaticUi()
    {
        // Static UI serves 200
        var uiResp = await _http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, uiResp.StatusCode);
        var html = await uiResp.Content.ReadAsStringAsync();
        Assert.Contains("Zapret UI", html);

        // API without token -> 401
        var unauth = await _http.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // API with valid token -> 200
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/status");
        req.Headers.Add("X-Zapret-Token", _server.AuthToken);
        var authResp = await _http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, authResp.StatusCode);
        var json = await authResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("1.10.4", json.GetProperty("version").GetString());
    }

    [Fact]
    public async Task Api_ListsAndGameFilterAndCustomStrategy_WorkEndToEnd()
    {
        _http.DefaultRequestHeaders.Add("X-Zapret-Token", _server.AuthToken);

        // Strategies endpoint
        var strategies = await _http.GetFromJsonAsync<JsonElement[]>("/api/strategies");
        Assert.NotNull(strategies);
        Assert.Single(strategies!);

        // Create custom strategy
        var createResp = await _http.PostAsJsonAsync("/api/strategies/custom", new
        {
            name = "UnitCustom",
            baseStrategyId = "general",
            description = "From integration test"
        });
        Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);

        var strategiesAfter = await _http.GetFromJsonAsync<JsonElement[]>("/api/strategies");
        Assert.Equal(2, strategiesAfter!.Length);

        // Save invalid game filter port -> success:false
        var badGf = await _http.PostAsJsonAsync("/api/settings/game-filter", new
        {
            mode = "All",
            tcpRange = "99999",
            udpRange = "1024-65535"
        });
        var badGfJson = await badGf.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(badGfJson.GetProperty("success").GetBoolean());

        // Save valid game filter -> success:true
        var goodGf = await _http.PostAsJsonAsync("/api/settings/game-filter", new
        {
            mode = "All",
            tcpRange = "1024-65535",
            udpRange = "1024-65535"
        });
        var goodGfJson = await goodGf.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(goodGfJson.GetProperty("success").GetBoolean());

        // Lists endpoint + save
        var lists = await _http.GetFromJsonAsync<JsonElement[]>("/api/lists");
        Assert.True(lists!.Length >= 8);

        var saveListResp = await _http.PostAsJsonAsync("/api/lists/list-general-user.txt", new
        {
            content = "example.org\ndiscord.com\n"
        });
        Assert.Equal(HttpStatusCode.OK, saveListResp.StatusCode);
        Assert.Contains("example.org", File.ReadAllText(Path.Combine(_tempRoot, "lists", "list-general-user.txt")));

        // Open URL whitelist check
        var badUrlResp = await _http.PostAsJsonAsync("/api/host/open-url", new { url = "https://evil.example.com" });
        Assert.Equal(HttpStatusCode.BadRequest, badUrlResp.StatusCode);

        var okUrlResp = await _http.PostAsJsonAsync("/api/host/open-url", new { url = "https://dalink.to/midoryka" });
        Assert.Equal(HttpStatusCode.OK, okUrlResp.StatusCode);

        // TG Proxy API endpoints
        var tgStatus = await _http.GetFromJsonAsync<JsonElement>("/api/tgproxy/status");
        Assert.False(tgStatus.GetProperty("isRunning").GetBoolean());
        Assert.StartsWith("tg://proxy?", tgStatus.GetProperty("tgLink").GetString());

        var regenResp = await _http.PostAsync("/api/tgproxy/regenerate-secret", null);
        Assert.Equal(HttpStatusCode.OK, regenResp.StatusCode);
        var regenJson = await regenResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(regenJson.GetProperty("success").GetBoolean());
        var newSecret = regenJson.GetProperty("config").GetProperty("secret").GetString();
        Assert.Equal(32, newSecret!.Length);

        var saveTgResp = await _http.PostAsJsonAsync("/api/tgproxy/config", new
        {
            host = "127.0.0.1",
            port = 1445,
            secret = newSecret,
            dcIp = new[] { "2:149.154.167.220" },
            bufKb = 256,
            poolSize = 4,
            cfProxy = true,
            h2 = true
        });
        Assert.Equal(HttpStatusCode.OK, saveTgResp.StatusCode);

        var tgAfter = await _http.GetFromJsonAsync<JsonElement>("/api/tgproxy/status");
        Assert.Equal(1445, tgAfter.GetProperty("config").GetProperty("port").GetInt32());

        var openTgResp = await _http.PostAsync("/api/tgproxy/open-telegram", null);
        Assert.Equal(HttpStatusCode.OK, openTgResp.StatusCode);
        var openTgJson = await openTgResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(openTgJson.GetProperty("success").GetBoolean());
        Assert.Contains("port=1445", openTgJson.GetProperty("details").GetString());
    }
}
