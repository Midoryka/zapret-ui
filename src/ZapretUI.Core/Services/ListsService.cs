using System.Runtime.InteropServices;
using System.Text;
using ZapretUI.Core.Models;

namespace ZapretUI.Core.Services;

public sealed class ListsService
{
    private const string IpsetRemoteUrl = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/ipset-service.txt";
    private const string HostsRemoteUrl = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/hosts";

    private readonly string _rootDir;
    private readonly string _listsDir;
    private readonly string _serviceMetaDir;
    private readonly HttpClient _http;

    private static readonly (string FileName, bool IsUser, string DescRu, string DescEn)[] KnownLists =
    {
        ("list-general-user.txt", true,
            "Ваши собственные домены для обхода (поддомены учитываются автоматически).",
            "Your custom domains for DPI bypass (subdomains are matched automatically)."),
        ("list-exclude-user.txt", true,
            "Ваши исключения доменов (не обрабатывать указанные сайты).",
            "Your custom domain exclusions (bypass disabled for these hosts)."),
        ("ipset-exclude-user.txt", true,
            "Ваши исключения IP и подсетей CIDR (например, локальные или игровые серверы с высоким пингом).",
            "Your custom IP/CIDR exclusions."),
        ("list-general.txt", false,
            "Основной встроенный список доменов (Discord, Cloudflare и др.).",
            "Built-in primary domain list (Discord, Cloudflare, etc.)."),
        ("list-google.txt", false,
            "Домены YouTube и сервисов Google.",
            "YouTube and Google service domains."),
        ("list-exclude.txt", false,
            "Встроенные исключения (российские сервисы, игры, магазины и др.).",
            "Built-in exclusions (local services, games, stores, etc.)."),
        ("ipset-all.txt", false,
            "Список IP-подсетей, обрабатываемых при активном ipset.",
            "IP/CIDR list processed when ipset filtering is enabled."),
        ("ipset-exclude.txt", false,
            "Системные приватные и локальные подсети (127.0.0.0/8, 192.168.0.0/16 и др.).",
            "Private/local network exclusions.")
    };

    public ListsService(string rootDir, HttpClient? http = null)
    {
        _rootDir = rootDir;
        _listsDir = Path.Combine(rootDir, "lists");
        _serviceMetaDir = Path.Combine(rootDir, ".service");
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public void EnsureUserListsInitialized()
    {
        Directory.CreateDirectory(_listsDir);

        var ipsetExcludeUser = Path.Combine(_listsDir, "ipset-exclude-user.txt");
        if (!File.Exists(ipsetExcludeUser))
            File.WriteAllText(ipsetExcludeUser, "203.0.113.113/32\r\n", new UTF8Encoding(false));

        var listGeneralUser = Path.Combine(_listsDir, "list-general-user.txt");
        if (!File.Exists(listGeneralUser))
            File.WriteAllText(listGeneralUser, "# Never leave this file empty\r\ndomain.example.abc\r\n", new UTF8Encoding(false));

        var listExcludeUser = Path.Combine(_listsDir, "list-exclude-user.txt");
        if (!File.Exists(listExcludeUser))
            File.WriteAllText(listExcludeUser, "domain.example.abc\r\n", new UTF8Encoding(false));
    }

    public List<ListFileInfo> GetAllLists()
    {
        EnsureUserListsInitialized();
        var items = new List<ListFileInfo>();

        foreach (var (fileName, isUser, descRu, descEn) in KnownLists)
        {
            var path = Path.Combine(_listsDir, fileName);
            var content = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
            var count = content
                .Replace("\r\n", "\n")
                .Split('\n')
                .Count(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'));

            items.Add(new ListFileInfo
            {
                Name = Path.GetFileNameWithoutExtension(fileName),
                FileName = fileName,
                DescriptionRu = descRu,
                DescriptionEn = descEn,
                IsUserList = isUser,
                EntryCount = count,
                Content = content
            });
        }
        return items;
    }

    public ActionResult SaveList(string fileName, string content)
    {
        var normalizedName = Path.GetFileName(fileName);
        if (!KnownLists.Any(k => k.FileName.Equals(normalizedName, StringComparison.OrdinalIgnoreCase)))
            return ActionResult.Fail("Недопустимое имя файла списка.");

        Directory.CreateDirectory(_listsDir);
        var path = Path.Combine(_listsDir, normalizedName);

        // Normalize newlines while avoiding leaving user-lists 0-byte empty if user saved whitespace only
        var clean = content.Replace("\r\n", "\n").TrimEnd('\n');
        var newline = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "\r\n" : "\n";
        var finalContent = string.IsNullOrEmpty(clean) ? "" : string.Join(newline, clean.Split('\n')) + newline;

        File.WriteAllText(path, finalContent, new UTF8Encoding(false));
        return ActionResult.Ok($"Список {normalizedName} сохранён.");
    }

    public IpsetMode GetIpsetMode()
    {
        var listFile = Path.Combine(_listsDir, "ipset-all.txt");
        if (!File.Exists(listFile)) return IpsetMode.Any;

        var raw = File.ReadAllText(listFile, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(raw)) return IpsetMode.Any;
        if (raw.Contains("203.0.113.113/32", StringComparison.Ordinal)) return IpsetMode.None;
        return IpsetMode.Loaded;
    }

    public ActionResult SetIpsetMode(IpsetMode targetMode)
    {
        Directory.CreateDirectory(_listsDir);
        var listFile = Path.Combine(_listsDir, "ipset-all.txt");
        var backupFile = Path.Combine(_listsDir, "ipset-all.txt.backup");
        var current = GetIpsetMode();

        if (current == targetMode)
            return ActionResult.Ok($"Режим IPSet уже установлен в {targetMode}.");

        // Preserve any real loaded list to backup before clearing or switching to none
        if (current == IpsetMode.Loaded && File.Exists(listFile))
        {
            File.Copy(listFile, backupFile, overwrite: true);
        }

        switch (targetMode)
        {
            case IpsetMode.None:
                File.WriteAllText(listFile, "203.0.113.113/32\r\n", new UTF8Encoding(false));
                return ActionResult.Ok("IPSet переключён в режим None (IP-список отключён).");

            case IpsetMode.Any:
                File.WriteAllText(listFile, "", new UTF8Encoding(false));
                return ActionResult.Ok("IPSet переключён в режим Any (обработка всех IP вне исключений).");

            case IpsetMode.Loaded:
                if (File.Exists(backupFile))
                {
                    File.Copy(backupFile, listFile, overwrite: true);
                    return ActionResult.Ok("IPSet переключён в режим Loaded (список восстановлен из резервной копии).");
                }
                var bundled = Path.Combine(_serviceMetaDir, "ipset-service.txt");
                if (File.Exists(bundled))
                {
                    File.Copy(bundled, listFile, overwrite: true);
                    return ActionResult.Ok("IPSet переключён в режим Loaded (загружен локальный ipset-service.txt).");
                }
                return ActionResult.Fail("Резервная копия ipset-all.txt.backup не найдена. Нажмите «Обновить IPSet».");

            default:
                return ActionResult.Fail("Неизвестный режим IPSet.");
        }
    }

    public async Task<ActionResult> UpdateIpsetFromGitHubAsync(CancellationToken ct = default)
    {
        try
        {
            var text = await _http.GetStringAsync(IpsetRemoteUrl, ct);
            if (string.IsNullOrWhiteSpace(text))
                return ActionResult.Fail("Получен пустой ответ от GitHub при обновлении IPSet.");

            Directory.CreateDirectory(_listsDir);
            var listFile = Path.Combine(_listsDir, "ipset-all.txt");
            var backupFile = Path.Combine(_listsDir, "ipset-all.txt.backup");

            var mergedLines = text.Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrEmpty(l))
                .ToList();
            var existing = new HashSet<string>(mergedLines, StringComparer.OrdinalIgnoreCase);

            var extraPath = Path.Combine(_serviceMetaDir, "ipset-extra.txt");
            if (File.Exists(extraPath))
            {
                foreach (var raw in File.ReadAllLines(extraPath, Encoding.UTF8))
                {
                    var trimmed = raw.Trim();
                    if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith('#') && existing.Add(trimmed))
                        mergedLines.Add(trimmed);
                }
            }

            var nl = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "\r\n" : "\n";
            var mergedContent = string.Join(nl, mergedLines) + nl;
            File.WriteAllText(listFile, mergedContent, new UTF8Encoding(false));
            File.WriteAllText(backupFile, mergedContent, new UTF8Encoding(false));
            return ActionResult.Ok($"IPSet успешно обновлён ({mergedLines.Count} записей).");
        }
        catch (Exception ex)
        {
            return ActionResult.Fail($"Не удалось обновить IPSet с GitHub: {ex.Message}");
        }
    }

    public static string GetSystemHostsPath()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var sysRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            return Path.Combine(sysRoot, "System32", "drivers", "etc", "hosts");
        }
        return "/etc/hosts";
    }

    public async Task<HostsCheckResult> CheckHostsAsync(CancellationToken ct = default)
    {
        var sysHostsPath = GetSystemHostsPath();
        string recommended;

        try
        {
            var url = $"{HostsRemoteUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            recommended = await _http.GetStringAsync(url, ct);
        }
        catch
        {
            var localFallback = Path.Combine(_serviceMetaDir, "hosts");
            if (!File.Exists(localFallback))
            {
                return new HostsCheckResult
                {
                    Success = false,
                    SystemHostsPath = sysHostsPath,
                    Message = "Не удалось скачать эталонный файл hosts с GitHub, а локальный .service/hosts не найден."
                };
            }
            recommended = await File.ReadAllTextAsync(localFallback, Encoding.UTF8, ct);
        }

        var existingLines = File.Exists(sysHostsPath)
            ? new HashSet<string>(
                (await File.ReadAllLinesAsync(sysHostsPath, Encoding.UTF8, ct))
                .Select(NormalizeHostLine)
                .Where(l => !string.IsNullOrEmpty(l)),
                StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var missing = new List<string>();
        foreach (var raw in recommended.Replace("\r\n", "\n").Split('\n'))
        {
            var norm = NormalizeHostLine(raw);
            if (string.IsNullOrEmpty(norm)) continue;
            if (!existingLines.Contains(norm))
                missing.Add(raw.Trim());
        }

        return new HostsCheckResult
        {
            Success = true,
            NeedsUpdate = missing.Count > 0,
            SystemHostsPath = sysHostsPath,
            RecommendedContent = recommended,
            MissingLines = missing,
            Message = missing.Count > 0
                ? $"Найдено {missing.Count} отсутствующих записей для файла hosts."
                : "Файл hosts актуален — все рекомендуемые записи присутствуют."
        };
    }

    public async Task<ActionResult> ApplyMissingHostsAsync(CancellationToken ct = default)
    {
        var check = await CheckHostsAsync(ct);
        if (!check.Success)
            return ActionResult.Fail(check.Message);

        if (!check.NeedsUpdate)
            return ActionResult.Ok("Все рекомендуемые записи уже присутствуют в hosts.");

        try
        {
            var existing = File.Exists(check.SystemHostsPath)
                ? await File.ReadAllTextAsync(check.SystemHostsPath, Encoding.UTF8, ct)
                : "";

            var nl = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "\r\n" : "\n";
            var sb = new StringBuilder(existing);
            if (sb.Length > 0 && !existing.EndsWith('\n'))
                sb.Append(nl);
            sb.Append(nl).Append("# Added by Zapret Studio").Append(nl);
            foreach (var line in check.MissingLines)
                sb.Append(line).Append(nl);

            await File.WriteAllTextAsync(check.SystemHostsPath, sb.ToString(), new UTF8Encoding(false), ct);
            return ActionResult.Ok($"Добавлено {check.MissingLines.Count} записей в {check.SystemHostsPath}.");
        }
        catch (UnauthorizedAccessException)
        {
            return ActionResult.Fail(
                $"Нет прав на запись в {check.SystemHostsPath}. Запустите приложение с правами администратора (или скопируйте записи вручную).",
                requiresElevation: true);
        }
        catch (Exception ex)
        {
            return ActionResult.Fail($"Ошибка обновления hosts: {ex.Message}");
        }
    }

    private static string NormalizeHostLine(string raw)
    {
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            return "";
        return string.Join(' ', trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
    }
}
