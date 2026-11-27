using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZapretUI.Core.Models;

namespace ZapretUI.Core.Services;

public sealed partial class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _rootDir;
    private readonly string _utilsDir;
    private readonly string _binDir;
    private readonly string _serviceMetaDir;
    private readonly string _uiConfigPath;

    [GeneratedRegex(@"^([1-9][0-9]*)(?:-([1-9][0-9]*))?$")]
    private static partial Regex PortItemRegex();

    public SettingsService(string rootDir)
    {
        _rootDir = rootDir;
        _utilsDir = Path.Combine(rootDir, "utils");
        _binDir = Path.Combine(rootDir, "bin");
        _serviceMetaDir = Path.Combine(rootDir, ".service");
        _uiConfigPath = Path.Combine(rootDir, "zapret-ui.config.json");
    }

    public string GetLocalVersion()
    {
        var versionFile = Path.Combine(_serviceMetaDir, "version.txt");
        if (File.Exists(versionFile))
        {
            var v = File.ReadAllText(versionFile).Trim();
            if (!string.IsNullOrEmpty(v)) return v;
        }
        return "1.10.4";
    }

    public GameFilterSettings LoadGameFilter()
    {
        var settings = new GameFilterSettings();
        var flagFile = Path.Combine(_utilsDir, "game_filter.enabled");
        if (!File.Exists(flagFile))
            return settings;

        string? tcpCandidate = null;
        string? udpCandidate = null;
        var mode = GameFilterMode.Disabled;

        foreach (var rawLine in File.ReadAllLines(flagFile))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            var eq = line.IndexOf('=');
            var key = eq >= 0 ? line[..eq].Trim() : line;
            var val = eq >= 0 ? line[(eq + 1)..].Trim() : "";

            if (key.Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                mode = val.ToLowerInvariant() switch
                {
                    "all" => GameFilterMode.All,
                    "tcp" => GameFilterMode.Tcp,
                    "udp" => GameFilterMode.Udp,
                    _ => GameFilterMode.Disabled
                };
            }
            else if (key.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                mode = GameFilterMode.All;
            }
            else if (key.Equals("udp", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(val)) mode = GameFilterMode.Udp;
                else udpCandidate = val;
            }
            else if (key.Equals("tcp", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(val)) mode = GameFilterMode.Tcp;
                else tcpCandidate = val;
            }
        }

        if (TryValidatePortRange(tcpCandidate, out var validTcp))
            settings.TcpRange = validTcp;
        if (TryValidatePortRange(udpCandidate, out var validUdp))
            settings.UdpRange = validUdp;
        settings.Mode = mode;

        return settings;
    }

    public ActionResult SaveGameFilter(GameFilterSettings settings)
    {
        if (!TryValidatePortRange(settings.TcpRange, out var validTcp))
            return ActionResult.Fail("Некорректный диапазон TCP портов (пример: 1024-65535 или 1024-1934,1936-65535).");
        if (!TryValidatePortRange(settings.UdpRange, out var validUdp))
            return ActionResult.Fail("Некорректный диапазон UDP портов (пример: 1024-65535).");

        Directory.CreateDirectory(_utilsDir);
        var flagFile = Path.Combine(_utilsDir, "game_filter.enabled");
        var modeStr = settings.Mode switch
        {
            GameFilterMode.All => "all",
            GameFilterMode.Tcp => "tcp",
            GameFilterMode.Udp => "udp",
            _ => "disabled"
        };

        var content = $"mode={modeStr}\r\ntcp={validTcp}\r\nudp={validUdp}\r\n";
        File.WriteAllText(flagFile, content, new UTF8Encoding(false));
        return ActionResult.Ok("Настройки Game Filter сохранены. Перезапустите обход для применения изменений.");
    }

    public static bool TryValidatePortRange(string? input, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(input)) return false;

        var compact = Regex.Replace(input, @"\s+", "");
        var parts = compact.Split(',', StringSplitOptions.None);
        if (parts.Length == 0) return false;

        foreach (var part in parts)
        {
            var m = PortItemRegex().Match(part);
            if (!m.Success) return false;

            if (!int.TryParse(m.Groups[1].Value, out var start) || start < 1 || start > 65535)
                return false;

            var end = start;
            if (m.Groups[2].Success)
            {
                if (!int.TryParse(m.Groups[2].Value, out end) || end < 1 || end > 65535)
                    return false;
            }

            if (start > end) return false;
        }

        normalized = compact;
        return true;
    }

    public bool IsAutoUpdateCheckEnabled() =>
        File.Exists(Path.Combine(_utilsDir, "check_updates.enabled"));

    public void SetAutoUpdateCheckEnabled(bool enabled)
    {
        Directory.CreateDirectory(_utilsDir);
        var flag = Path.Combine(_utilsDir, "check_updates.enabled");
        if (enabled)
            File.WriteAllText(flag, "ENABLED\r\n", new UTF8Encoding(false));
        else if (File.Exists(flag))
            File.Delete(flag);
    }

    public ActiveFakesStatus GetActiveFakesStatus()
    {
        var status = new ActiveFakesStatus();
        if (!Directory.Exists(_binDir)) return status;

        var activeDiscord = Path.Combine(_binDir, "ACTIVE_DISCORD_UDP.bin");
        var activeGame = Path.Combine(_binDir, "ACTIVE_GAME_UDP.bin");

        status.DiscordCurrentSha256 = File.Exists(activeDiscord) ? ComputeSha256(activeDiscord) : null;
        status.GameCurrentSha256 = File.Exists(activeGame) ? ComputeSha256(activeGame) : null;

        var bins = Directory.GetFiles(_binDir, "*.bin", SearchOption.TopDirectoryOnly)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

        foreach (var f in bins)
        {
            var baseName = Path.GetFileNameWithoutExtension(f);
            if (baseName.StartsWith("ACTIVE_", StringComparison.OrdinalIgnoreCase)) continue;

            var hash = ComputeSha256(f);
            var info = new FileInfo(f);
            status.AvailableFakes.Add(new FakeFileInfo
            {
                Name = baseName,
                FileName = Path.GetFileName(f),
                Sha256 = hash,
                SizeBytes = info.Length
            });

            if (status.DiscordCurrentSha256 != null &&
                hash.Equals(status.DiscordCurrentSha256, StringComparison.OrdinalIgnoreCase))
            {
                status.DiscordCurrentName = baseName;
            }
            if (status.GameCurrentSha256 != null &&
                hash.Equals(status.GameCurrentSha256, StringComparison.OrdinalIgnoreCase))
            {
                status.GameCurrentName = baseName;
            }
        }

        return status;
    }

    public ActionResult ReplaceActiveFake(string targetType, string fakeName)
    {
        var targetFileName = targetType.ToLowerInvariant() switch
        {
            "discord" => "ACTIVE_DISCORD_UDP.bin",
            "game" => "ACTIVE_GAME_UDP.bin",
            _ => null
        };
        if (targetFileName == null)
            return ActionResult.Fail("Неизвестный тип фейка.");

        var safeFakeName = Path.GetFileNameWithoutExtension(fakeName);
        if (safeFakeName.StartsWith("ACTIVE_", StringComparison.OrdinalIgnoreCase))
            return ActionResult.Fail("Нельзя выбрать ACTIVE_* как источник.");

        var sourcePath = Path.Combine(_binDir, safeFakeName + ".bin");
        if (!File.Exists(sourcePath))
            return ActionResult.Fail($"Файл {safeFakeName}.bin не найден в папке bin.");

        var destPath = Path.Combine(_binDir, targetFileName);
        File.Copy(sourcePath, destPath, overwrite: true);
        return ActionResult.Ok($"Активный фейк ({targetType}) обновлён на {safeFakeName}.");
    }

    public UiSettings LoadUiSettings()
    {
        try
        {
            if (File.Exists(_uiConfigPath))
            {
                var json = File.ReadAllText(_uiConfigPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<UiSettings>(json, JsonOptions) ?? new UiSettings();
            }
        }
        catch
        {
            // Fallback to defaults if corrupted
        }
        return new UiSettings();
    }

    public void SaveUiSettings(UiSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_uiConfigPath, json, new UTF8Encoding(false));
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        var bytes = SHA256.HashData(stream);
        return Convert.ToHexString(bytes);
    }
}
