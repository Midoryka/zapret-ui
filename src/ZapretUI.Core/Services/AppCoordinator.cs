using ZapretUI.Core.Models;
using ZapretUI.Core.Platform;

namespace ZapretUI.Core.Services;

public sealed class AppCoordinator
{
    public string RootDirectory { get; }
    public LogService Logs { get; }
    public SettingsService Settings { get; }
    public ListsService Lists { get; }
    public UpdateService Updates { get; }
    public IPlatformEngine Engine { get; }
    public TestingService Testing { get; }
    public TgProxyService TgProxy { get; }

    public AppCoordinator(string rootDirectory)
    {
        RootDirectory = rootDirectory;
        Logs = new LogService();
        Settings = new SettingsService(rootDirectory);
        Lists = new ListsService(rootDirectory);
        Updates = new UpdateService(Settings);
        Engine = PlatformEngineFactory.Create(rootDirectory, Logs);
        Testing = new TestingService(rootDirectory, Settings, Lists, Engine, Logs);
        TgProxy = new TgProxyService(rootDirectory, Logs);

        Lists.EnsureUserListsInitialized();
        Logs.Info("app", $"Zapret UI v0.4.0 (Core v{Settings.GetLocalVersion()}) инициализирован ({Engine.PlatformDisplayName}).");
    }

    public List<StrategyInfo> GetStrategies() => StrategyParser.LoadAll(RootDirectory);

    public StrategyInfo? GetStrategy(string id) =>
        GetStrategies().FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public async Task<EngineStatus> GetFullStatusAsync(CancellationToken ct = default)
    {
        var status = await Engine.GetStatusAsync(Settings, Lists, ct);
        status.RecommendedStrategy = Testing.GetState().BestStrategyId;
        return status;
    }

    public async Task<ActionResult> StartStandaloneAsync(string strategyId, CancellationToken ct = default)
    {
        var strategy = GetStrategy(strategyId);
        if (strategy == null)
            return ActionResult.Fail($"Стратегия «{strategyId}» не найдена.");

        var gf = Settings.LoadGameFilter();
        var ui = Settings.LoadUiSettings();
        ui.LastSelectedStrategy = strategy.Id;
        Settings.SaveUiSettings(ui);

        return await Engine.StartStandaloneAsync(strategy, gf, ui, ct);
    }

    public async Task<ActionResult> InstallServiceAsync(string strategyId, CancellationToken ct = default)
    {
        var strategy = GetStrategy(strategyId);
        if (strategy == null)
            return ActionResult.Fail($"Стратегия «{strategyId}» не найдена.");

        var gf = Settings.LoadGameFilter();
        var ui = Settings.LoadUiSettings();
        ui.LastSelectedStrategy = strategy.Id;
        Settings.SaveUiSettings(ui);

        return await Engine.InstallServiceAsync(strategy, gf, ui, ct);
    }

    public static string LocateRootDirectory(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot) && Directory.Exists(explicitRoot))
            return Path.GetFullPath(explicitRoot);

        var candidates = new[]
        {
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        };

        foreach (var start in candidates)
        {
            var dir = new DirectoryInfo(start);
            for (int depth = 0; depth < 6 && dir != null; depth++)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "lists")) &&
                    (Directory.Exists(Path.Combine(dir.FullName, "bin")) || Directory.GetFiles(dir.FullName, "general*.bat").Length > 0))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
        }

        return AppContext.BaseDirectory;
    }
}
