using ZapretUI.Core.Models;
using ZapretUI.Core.Services;

namespace ZapretUI.Core.Platform;

public interface IPlatformEngine
{
    string PlatformId { get; }
    string PlatformDisplayName { get; }
    string EngineBinaryName { get; }

    bool IsAdmin();
    bool CanElevate();
    ActionResult ElevateSelf(string? autoStrategyId = null);

    Task<EngineStatus> GetStatusAsync(
        SettingsService settingsService,
        ListsService listsService,
        CancellationToken ct = default);

    Task<ActionResult> StartStandaloneAsync(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        UiSettings uiSettings,
        CancellationToken ct = default);

    Task<ActionResult> StopStandaloneAsync(CancellationToken ct = default);

    Task<ActionResult> InstallServiceAsync(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        UiSettings uiSettings,
        CancellationToken ct = default);

    Task<ActionResult> RemoveServiceAsync(CancellationToken ct = default);

    Task<List<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default);
    Task<ActionResult> RunDiagnosticFixAsync(string fixActionId, CancellationToken ct = default);
    Task<ActionResult> ClearDiscordCacheAsync(CancellationToken ct = default);

    string BuildPreviewCommand(StrategyInfo strategy, GameFilterSettings gameFilter, UiSettings uiSettings);
}
