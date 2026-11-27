using ZapretUI.Core.Models;

namespace ZapretUI.Core.Services;

public sealed class UpdateService
{
    private const string VersionUrl = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/main/.service/version.txt";
    private const string ReleaseTagBase = "https://github.com/Flowseal/zapret-discord-youtube/releases/tag/";
    private const string LatestReleaseUrl = "https://github.com/Flowseal/zapret-discord-youtube/releases/latest";

    private readonly SettingsService _settings;
    private readonly HttpClient _http;

    public UpdateService(SettingsService settings, HttpClient? http = null)
    {
        _settings = settings;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var local = _settings.GetLocalVersion();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{VersionUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
            req.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            var latest = (await resp.Content.ReadAsStringAsync(ct)).Trim();

            var available = !string.IsNullOrEmpty(latest) && !string.Equals(local, latest, StringComparison.OrdinalIgnoreCase);
            return new UpdateCheckResult
            {
                Success = true,
                LocalVersion = local,
                LatestVersion = latest,
                UpdateAvailable = available,
                ReleaseUrl = available ? $"{ReleaseTagBase}{latest}" : LatestReleaseUrl
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Success = false,
                LocalVersion = local,
                ReleaseUrl = LatestReleaseUrl,
                Error = ex.Message
            };
        }
    }
}
