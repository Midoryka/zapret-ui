using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ZapretUI.Core.Models;
using ZapretUI.Core.Services;

namespace ZapretUI.Server;

public sealed class WebServerHost : IAsyncDisposable
{
    private WebApplication? _app;
    private readonly bool _allowDangerousHostActions;

    public string BaseUrl { get; private set; } = "";
    public string AuthToken { get; }
    public AppCoordinator Coordinator { get; }
    public event Action? OnRequestElevateShutdown;

    public WebServerHost(AppCoordinator coordinator, bool requireAuth = true, bool allowHostExplorer = true)
    {
        Coordinator = coordinator;
        _allowDangerousHostActions = allowHostExplorer;
        AuthToken = requireAuth ? Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) : "";
    }

    public async Task StartAsync(int preferredPort = 0, CancellationToken ct = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{preferredPort}");

        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        });

        _app = builder.Build();

        // Enforce local auth token on /api/*
        if (!string.IsNullOrEmpty(AuthToken))
        {
            _app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api"))
                {
                    var headerTok = ctx.Request.Headers["X-Zapret-Token"].ToString();
                    var queryTok = ctx.Request.Query["token"].ToString();
                    if (!CryptographicOperations.FixedTimeEquals(
                            Encoding.UTF8.GetBytes(headerTok.Length > 0 ? headerTok : queryTok),
                            Encoding.UTF8.GetBytes(AuthToken)))
                    {
                        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        await ctx.Response.WriteAsJsonAsync(new { error = "Unauthorized local request" });
                        return;
                    }
                }
                await next();
            });
        }

        // Serve UI static files from embedded resources (or disk override if wwwroot exists alongside)
        IFileProvider fileProvider = new EmbeddedFileProvider(
            typeof(WebServerHost).Assembly,
            "ZapretUI.Server.wwwroot");

        var diskWwwRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(diskWwwRoot))
        {
            fileProvider = new PhysicalFileProvider(diskWwwRoot);
        }

        _app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
        _app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });

        MapApi(_app);

        await _app.StartAsync(ct);

        var server = _app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        BaseUrl = addresses?.FirstOrDefault() ?? $"http://127.0.0.1:{preferredPort}";
    }

    private void MapApi(WebApplication app)
    {
        app.MapGet("/api/status", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.GetFullStatusAsync(ct)));

        app.MapGet("/api/strategies", () =>
        {
            var gf = Coordinator.Settings.LoadGameFilter();
            var ui = Coordinator.Settings.LoadUiSettings();
            var list = Coordinator.GetStrategies().Select(s => new
            {
                s.Id,
                s.FileName,
                s.DisplayName,
                s.Category,
                s.DescriptionRu,
                s.DescriptionEn,
                s.Tags,
                s.WfTcp,
                s.WfUdp,
                s.IsCustom,
                s.SortOrder,
                s.Rules,
                PreviewCommand = Coordinator.Engine.BuildPreviewCommand(s, gf, ui)
            });
            return Results.Ok(list);
        });

        app.MapPost("/api/strategies/custom", (CreateCustomStrategyDto dto) =>
        {
            var baseStrat = Coordinator.GetStrategy(dto.BaseStrategyId);
            if (baseStrat == null)
                return Results.BadRequest(ActionResult.Fail("Базовая стратегия не найдена."));

            List<string>? customTokens = null;
            if (!string.IsNullOrWhiteSpace(dto.RawArgsText))
            {
                customTokens = StrategyParser.TokenizeCommandLine(dto.RawArgsText.Replace("\r", " ").Replace("\n", " "));
            }

            var createdId = StrategyParser.CreateCustomStrategyBat(
                Coordinator.RootDirectory,
                dto.Name,
                baseStrat,
                customTokens,
                dto.Description);

            Coordinator.Logs.Success("strategies", $"Создан пользовательский пресет: {createdId}");
            return Results.Ok(ActionResult.Ok($"Создан пресет: {createdId}", createdId));
        });

        app.MapDelete("/api/strategies/{id}", (string id) =>
        {
            var strat = Coordinator.GetStrategy(id);
            if (strat == null)
                return Results.NotFound(ActionResult.Fail("Стратегия не найдена."));
            if (!strat.IsCustom)
                return Results.BadRequest(ActionResult.Fail("Встроенные стратегии из оригинального репозитория удалять нельзя."));

            File.Delete(strat.FilePath);
            Coordinator.Logs.Info("strategies", $"Удалена пользовательская стратегия: {id}");
            return Results.Ok(ActionResult.Ok($"Стратегия {id} удалена."));
        });

        app.MapPost("/api/engine/start", async (StrategyActionDto dto, CancellationToken ct) =>
            Results.Ok(await Coordinator.StartStandaloneAsync(dto.StrategyId, ct)));

        app.MapPost("/api/engine/stop", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Engine.StopStandaloneAsync(ct)));

        app.MapPost("/api/service/install", async (StrategyActionDto dto, CancellationToken ct) =>
            Results.Ok(await Coordinator.InstallServiceAsync(dto.StrategyId, ct)));

        app.MapPost("/api/service/remove", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Engine.RemoveServiceAsync(ct)));

        app.MapPost("/api/elevate", (ElevateDto? dto) =>
        {
            var res = Coordinator.Engine.ElevateSelf(dto?.AutoStrategyId);
            if (res.Success)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(350);
                    OnRequestElevateShutdown?.Invoke();
                });
            }
            return Results.Ok(res);
        });

        app.MapPost("/api/settings/game-filter", (GameFilterSettings gf) =>
        {
            var res = Coordinator.Settings.SaveGameFilter(gf);
            if (res.Success) Coordinator.Logs.Info("settings", res.Message);
            return Results.Ok(res);
        });

        app.MapPost("/api/settings/ipset-mode", (IpsetModeDto dto) =>
        {
            var res = Coordinator.Lists.SetIpsetMode(dto.Mode);
            if (res.Success) Coordinator.Logs.Info("lists", res.Message);
            return Results.Ok(res);
        });

        app.MapPost("/api/settings/ipset-update", async (CancellationToken ct) =>
        {
            var res = await Coordinator.Lists.UpdateIpsetFromGitHubAsync(ct);
            if (res.Success) Coordinator.Logs.Success("lists", res.Message);
            else Coordinator.Logs.Error("lists", res.Message);
            return Results.Ok(res);
        });

        app.MapPost("/api/settings/auto-update", (ToggleDto dto) =>
        {
            Coordinator.Settings.SetAutoUpdateCheckEnabled(dto.Enabled);
            Coordinator.Logs.Info("settings", $"Проверка обновлений: {(dto.Enabled ? "включена" : "выключена")}");
            return Results.Ok(ActionResult.Ok("Настройка автопроверки обновлений сохранена."));
        });

        app.MapPost("/api/settings/ui", (UiSettings settings) =>
        {
            Coordinator.Settings.SaveUiSettings(settings);
            return Results.Ok(ActionResult.Ok("Настройки интерфейса сохранены."));
        });

        app.MapGet("/api/fakes", () =>
            Results.Ok(Coordinator.Settings.GetActiveFakesStatus()));

        app.MapPost("/api/fakes/replace", (ReplaceFakeDto dto) =>
        {
            var res = Coordinator.Settings.ReplaceActiveFake(dto.TargetType, dto.FakeName);
            if (res.Success) Coordinator.Logs.Success("fakes", res.Message);
            return Results.Ok(res);
        });

        app.MapGet("/api/lists", () =>
            Results.Ok(Coordinator.Lists.GetAllLists()));

        app.MapPost("/api/lists/{fileName}", (string fileName, SaveListDto dto) =>
        {
            var res = Coordinator.Lists.SaveList(fileName, dto.Content ?? "");
            if (res.Success) Coordinator.Logs.Info("lists", res.Message);
            return Results.Ok(res);
        });

        app.MapGet("/api/hosts/check", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Lists.CheckHostsAsync(ct)));

        app.MapPost("/api/hosts/apply", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Lists.ApplyMissingHostsAsync(ct)));

        app.MapGet("/api/diagnostics", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Engine.RunDiagnosticsAsync(ct)));

        app.MapPost("/api/diagnostics/fix", async (DiagnosticFixDto dto, CancellationToken ct) =>
        {
            var res = await Coordinator.Engine.RunDiagnosticFixAsync(dto.ActionId, ct);
            if (res.Success && dto.ActionId == "elevate")
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(350);
                    OnRequestElevateShutdown?.Invoke();
                });
            }
            return Results.Ok(res);
        });

        app.MapPost("/api/tools/clear-discord", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Engine.ClearDiscordCacheAsync(ct)));

        app.MapGet("/api/tools/quick-check", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Testing.RunQuickCheckAsync(ct)));

        app.MapGet("/api/updates/check", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.Updates.CheckForUpdatesAsync(ct)));

        app.MapGet("/api/tests/state", () =>
            Results.Ok(Coordinator.Testing.GetState()));

        app.MapPost("/api/tests/start", (TestRunRequest req) =>
            Results.Ok(Coordinator.Testing.StartTestRun(req, Coordinator.GetStrategies())));

        app.MapPost("/api/tests/cancel", () =>
            Results.Ok(Coordinator.Testing.CancelTestRun()));

        app.MapGet("/api/tests/reports", () =>
            Results.Ok(Coordinator.Testing.ListSavedReports()));

        app.MapGet("/api/tests/reports/{fileName}", (string fileName) =>
        {
            var content = Coordinator.Testing.ReadSavedReport(fileName);
            return content != null ? Results.Ok(new { fileName, content }) : Results.NotFound();
        });

        app.MapGet("/api/logs", () =>
            Results.Ok(Coordinator.Logs.GetRecent()));

        app.MapPost("/api/logs/clear", () =>
        {
            Coordinator.Logs.Clear();
            return Results.Ok(ActionResult.Ok("Журнал очищен."));
        });

        app.MapGet("/api/tgproxy/status", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.TgProxy.GetStatusAsync(ct)));

        app.MapPost("/api/tgproxy/start", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.TgProxy.StartAsync(ct)));

        app.MapPost("/api/tgproxy/stop", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.TgProxy.StopAsync(ct)));

        app.MapPost("/api/tgproxy/restart", async (CancellationToken ct) =>
            Results.Ok(await Coordinator.TgProxy.RestartAsync(ct)));

        app.MapPost("/api/tgproxy/config", (TgProxyConfig cfg) =>
            Results.Ok(Coordinator.TgProxy.SaveConfig(cfg)));

        app.MapPost("/api/tgproxy/regenerate-secret", () =>
        {
            var (res, cfg) = Coordinator.TgProxy.RegenerateSecret();
            return Results.Ok(new { res.Success, res.Message, Config = cfg, TgLink = TgProxyService.BuildTgLink(cfg) });
        });

        app.MapPost("/api/tgproxy/open-telegram", () =>
        {
            var tgUrl = Coordinator.TgProxy.GetValidatedTelegramLink();
            if (!_allowDangerousHostActions)
                return Results.Ok(ActionResult.Ok("Open Telegram skipped in test mode.", tgUrl));

            OpenExternalUrl(tgUrl);
            return Results.Ok(ActionResult.Ok("Открыта ссылка подключения в Telegram.", tgUrl));
        });

        app.MapPost("/api/host/open-folder", (OpenFolderDto dto) =>
        {
            if (!_allowDangerousHostActions)
                return Results.Ok(ActionResult.Ok("Open folder skipped in test mode."));

            var target = dto.Target switch
            {
                "lists" => Path.Combine(Coordinator.RootDirectory, "lists"),
                "bin" => Path.Combine(Coordinator.RootDirectory, "bin"),
                "results" => Path.Combine(Coordinator.RootDirectory, "utils", "test results"),
                "hosts" => Path.GetDirectoryName(ListsService.GetSystemHostsPath()) ?? Coordinator.RootDirectory,
                _ => Coordinator.RootDirectory
            };
            Directory.CreateDirectory(target);
            OpenPathInOsExplorer(target);
            return Results.Ok(ActionResult.Ok($"Открыта папка {target}"));
        });

        app.MapPost("/api/host/open-url", (OpenUrlDto dto) =>
        {
            var url = (dto.Url ?? "").Trim();
            var allowed = url.Equals("https://dalink.to/midoryka", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("https://github.com/Flowseal/zapret-discord-youtube", StringComparison.OrdinalIgnoreCase);

            if (!allowed)
                return Results.BadRequest(ActionResult.Fail("Недопустимый внешний URL."));

            if (!_allowDangerousHostActions)
                return Results.Ok(ActionResult.Ok("Open URL skipped in test mode.", url));

            OpenExternalUrl(url);
            return Results.Ok(ActionResult.Ok("Ссылка открыта в браузере.", url));
        });

        app.MapGet("/api/events", async (HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            var jsonOpts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            var writeLock = new SemaphoreSlim(1, 1);

            async Task SendEventAsync(string eventName, object data)
            {
                await writeLock.WaitAsync(ct);
                try
                {
                    var payload = JsonSerializer.Serialize(data, jsonOpts);
                    await ctx.Response.WriteAsync($"event: {eventName}\ndata: {payload}\n\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
                catch { }
                finally { writeLock.Release(); }
            }

            void OnLog(LogEntry entry) => _ = SendEventAsync("log", entry);
            void OnTest(TestRunState state) => _ = SendEventAsync("testState", state);
            void OnTgProxy(TgProxyStatus status) => _ = SendEventAsync("tgProxyState", status);

            Coordinator.Logs.OnLogAdded += OnLog;
            Coordinator.Testing.OnStateChanged += OnTest;
            Coordinator.TgProxy.OnStatusChanged += OnTgProxy;

            try
            {
                await SendEventAsync("connected", new { ok = true });
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(5000, ct);
                    await SendEventAsync("ping", new { ts = DateTimeOffset.UtcNow });
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                Coordinator.Logs.OnLogAdded -= OnLog;
                Coordinator.Testing.OnStateChanged -= OnTest;
                Coordinator.TgProxy.OnStatusChanged -= OnTgProxy;
            }
        });
    }

    private static void OpenPathInOsExplorer(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open", $"\"{path}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("xdg-open", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open", url) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = true });
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app != null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    public sealed record StrategyActionDto(string StrategyId);
    public sealed record ElevateDto(string? AutoStrategyId);
    public sealed record IpsetModeDto(IpsetMode Mode);
    public sealed record ToggleDto(bool Enabled);
    public sealed record ReplaceFakeDto(string TargetType, string FakeName);
    public sealed record SaveListDto(string? Content);
    public sealed record DiagnosticFixDto(string ActionId);
    public sealed record OpenFolderDto(string Target);
    public sealed record OpenUrlDto(string Url);
    public sealed record CreateCustomStrategyDto(string Name, string BaseStrategyId, string? RawArgsText, string? Description);
}
