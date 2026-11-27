using System.Text;
using System.Text.RegularExpressions;
using ZapretUI.Core.Models;

namespace ZapretUI.Core.Services;

public static partial class StrategyParser
{
    [GeneratedRegex(@"(\d+)")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"[^a-zA-Z0-9\s\(\)\-_]")]
    private static partial Regex SafeNameRegex();

    public static List<StrategyInfo> LoadAll(string rootDir)
    {
        if (!Directory.Exists(rootDir))
            return new List<StrategyInfo>();

        var batFiles = Directory.GetFiles(rootDir, "*.bat", SearchOption.TopDirectoryOnly)
            .Where(f => !Path.GetFileName(f).StartsWith("service", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => NaturalSortKey(Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new List<StrategyInfo>();
        for (int i = 0; i < batFiles.Count; i++)
        {
            var parsed = ParseFile(batFiles[i], i);
            if (parsed != null)
                result.Add(parsed);
        }
        return result;
    }

    public static StrategyInfo? ParseFile(string filePath, int sortOrder = 0)
    {
        if (!File.Exists(filePath)) return null;

        var rawText = File.ReadAllText(filePath, Encoding.UTF8);
        var tokens = ExtractWinwsTokens(rawText);
        if (tokens.Count == 0) return null;

        var fileName = Path.GetFileName(filePath);
        var id = Path.GetFileNameWithoutExtension(filePath);
        var isCustom = rawText.Contains(":: ZAPRET-UI-CUSTOM", StringComparison.OrdinalIgnoreCase)
                       || id.Contains("CUSTOM", StringComparison.OrdinalIgnoreCase);

        var (displayName, category) = Categorize(id, isCustom);
        var rules = ParseRuleBlocks(tokens);
        var wfTcp = tokens.FirstOrDefault(t => t.StartsWith("--wf-tcp=", StringComparison.OrdinalIgnoreCase))?.Substring(9);
        var wfUdp = tokens.FirstOrDefault(t => t.StartsWith("--wf-udp=", StringComparison.OrdinalIgnoreCase))?.Substring(9);
        var tags = ExtractTags(tokens, rules);
        var (descRu, descEn) = DescribeStrategy(id, tags, rules, isCustom);

        return new StrategyInfo
        {
            Id = id,
            FileName = fileName,
            FilePath = filePath,
            DisplayName = displayName,
            Category = category,
            DescriptionRu = descRu,
            DescriptionEn = descEn,
            Tags = tags,
            WfTcp = wfTcp,
            WfUdp = wfUdp,
            RawArgs = tokens,
            Rules = rules,
            IsCustom = isCustom,
            SortOrder = sortOrder
        };
    }

    public static List<string> ExtractWinwsTokens(string batContent)
    {
        // Join batch line continuations (trailing ^)
        var logicalLines = new List<string>();
        var current = new StringBuilder();

        foreach (var rawLine in batContent.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmedEnd = rawLine.TrimEnd();
            if (trimmedEnd.EndsWith('^') && !trimmedEnd.EndsWith("^^", StringComparison.Ordinal))
            {
                current.Append(trimmedEnd[..^1]).Append(' ');
            }
            else
            {
                current.Append(trimmedEnd);
                logicalLines.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0)
            logicalLines.Add(current.ToString());

        string? winwsLine = logicalLines.FirstOrDefault(l =>
            l.Contains("winws.exe", StringComparison.OrdinalIgnoreCase));
        if (winwsLine == null) return new List<string>();

        var idx = winwsLine.IndexOf("winws.exe", StringComparison.OrdinalIgnoreCase);
        var afterExe = winwsLine[(idx + "winws.exe".Length)..];
        // Skip closing quote if command started with "%BIN%winws.exe"
        afterExe = afterExe.TrimStart('"', ' ', '\t');

        return TokenizeCommandLine(afterExe)
            .Select(UnescapeCmdToken)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
    }

    public static List<string> TokenizeCommandLine(string commandLine)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                sb.Append(c);
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (sb.Length > 0)
                {
                    tokens.Add(sb.ToString());
                    sb.Clear();
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        if (sb.Length > 0)
            tokens.Add(sb.ToString());

        return tokens;
    }

    private static string UnescapeCmdToken(string token)
    {
        // In cmd batch scripts, ^! escapes ! and ^& etc. Strip enclosing quotes around the value if needed later.
        return token.Replace("^!", "!");
    }

    public static List<string> ResolveStandaloneArgs(StrategyInfo strategy, GameFilterSettings gameFilter, string rootDir)
    {
        var binDir = EnsureTrailingSlash(Path.Combine(rootDir, "bin"), Path.DirectorySeparatorChar);
        var listsDir = EnsureTrailingSlash(Path.Combine(rootDir, "lists"), Path.DirectorySeparatorChar);

        var resolved = new List<string>(strategy.RawArgs.Count);
        foreach (var raw in strategy.RawArgs)
        {
            var arg = SubstituteVars(raw, binDir, listsDir, gameFilter);
            // Strip quotes inside --flag="value" because ProcessStartInfo.ArgumentList handles quoting itself
            var eqIdx = arg.IndexOf('=');
            if (eqIdx > 0 && eqIdx + 2 < arg.Length && arg[eqIdx + 1] == '"' && arg[^1] == '"')
            {
                arg = string.Concat(arg.AsSpan(0, eqIdx + 1), arg.AsSpan(eqIdx + 2, arg.Length - eqIdx - 3));
            }
            else if (arg.Length >= 2 && arg[0] == '"' && arg[^1] == '"')
            {
                arg = arg[1..^1];
            }
            resolved.Add(arg);
        }
        return resolved;
    }

    public static string BuildWindowsServiceImagePath(StrategyInfo strategy, GameFilterSettings gameFilter, string rootDir)
    {
        var binDir = EnsureTrailingSlash(Path.Combine(rootDir, "bin"), '\\');
        var listsDir = EnsureTrailingSlash(Path.Combine(rootDir, "lists"), '\\');
        var exePath = Path.Combine(rootDir, "bin", "winws.exe");

        var parts = new List<string> { $"\"{exePath}\"" };
        foreach (var raw in strategy.RawArgs)
        {
            var arg = SubstituteVars(raw, binDir, listsDir, gameFilter);
            var eqIdx = arg.IndexOf('=');
            if (eqIdx > 0)
            {
                var key = arg[..eqIdx];
                var val = arg[(eqIdx + 1)..];
                if (val.StartsWith('"') && val.EndsWith('"'))
                {
                    parts.Add($"{key}={val}");
                }
                else if (val.Contains(' '))
                {
                    parts.Add($"{key}=\"{val}\"");
                }
                else
                {
                    parts.Add(arg);
                }
            }
            else
            {
                parts.Add(arg);
            }
        }
        return string.Join(' ', parts);
    }

    public static string EscapeForScBinPath(string imagePath)
    {
        // sc.exe expects embedded quotes inside binPath= "..." to be backslash-escaped as \"
        return imagePath.Replace("\"", "\\\"");
    }

    public static string CreateCustomStrategyBat(string rootDir, string name, StrategyInfo baseStrategy, IEnumerable<string>? customRawArgs = null, string? description = null)
    {
        var safeName = SafeNameRegex().Replace(name.Trim(), "");
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "CUSTOM";

        if (!safeName.StartsWith("general", StringComparison.OrdinalIgnoreCase))
            safeName = $"general ({safeName})";

        var fileName = safeName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ? safeName : $"{safeName}.bat";
        var filePath = Path.Combine(rootDir, fileName);

        var tokens = (customRawArgs ?? baseStrategy.RawArgs).ToList();
        var lines = new List<string>
        {
            "@echo off",
            "chcp 65001 > nul",
            ":: 65001 - UTF-8",
            ":: ZAPRET-UI-CUSTOM"
        };
        if (!string.IsNullOrWhiteSpace(description))
            lines.Add($":: DESC: {description.Replace("\r", "").Replace("\n", " ")}");

        lines.AddRange(new[]
        {
            "",
            "cd /d \"%~dp0\"",
            "call service.bat status_zapret",
            "call service.bat check_updates",
            "call service.bat load_game_filter",
            "call service.bat load_user_lists",
            "echo:",
            "",
            "set \"BIN=%~dp0bin\\\"",
            "set \"LISTS=%~dp0lists\\\"",
            "cd /d %BIN%",
            ""
        });

        // Format cleanly across --new blocks
        var blocks = new List<List<string>>();
        var currentBlock = new List<string>();
        foreach (var tok in tokens)
        {
            var escaped = tok.Replace("!", "^!");
            currentBlock.Add(escaped);
            if (tok.Equals("--new", StringComparison.OrdinalIgnoreCase))
            {
                blocks.Add(currentBlock);
                currentBlock = new List<string>();
            }
        }
        if (currentBlock.Count > 0)
            blocks.Add(currentBlock);

        if (blocks.Count == 0)
        {
            lines.Add("start \"zapret: %~n0\" /min \"%BIN%winws.exe\"");
        }
        else
        {
            var first = blocks[0];
            var sb = new StringBuilder();
            sb.Append("start \"zapret: %~n0\" /min \"%BIN%winws.exe\" ");
            // Put --wf-tcp / --wf-udp on first line if present
            var headerTokens = first.TakeWhile(t => t.StartsWith("--wf-", StringComparison.OrdinalIgnoreCase)).ToList();
            var restFirst = first.Skip(headerTokens.Count).ToList();
            if (headerTokens.Count > 0)
            {
                sb.Append(string.Join(' ', headerTokens));
                if (restFirst.Count > 0 || blocks.Count > 1)
                    sb.Append(" ^");
                lines.Add(sb.ToString());
                if (restFirst.Count > 0)
                {
                    var suffix = blocks.Count > 1 ? " ^" : "";
                    lines.Add(string.Join(' ', restFirst) + suffix);
                }
            }
            else
            {
                var suffix = blocks.Count > 1 ? " ^" : "";
                lines.Add(sb + string.Join(' ', first) + suffix);
            }

            for (int i = 1; i < blocks.Count; i++)
            {
                var suffix = i < blocks.Count - 1 ? " ^" : "";
                lines.Add(string.Join(' ', blocks[i]) + suffix);
            }
        }

        File.WriteAllText(filePath, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
        return Path.GetFileNameWithoutExtension(fileName);
    }

    private static string SubstituteVars(string raw, string binDir, string listsDir, GameFilterSettings gameFilter)
    {
        return raw
            .Replace("%BIN%", binDir, StringComparison.OrdinalIgnoreCase)
            .Replace("%LISTS%", listsDir, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterTCP%", gameFilter.EffectiveTcpArg, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterUDP%", gameFilter.EffectiveUdpArg, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingSlash(string path, char sep)
    {
        return path.EndsWith(sep) ? path : path + sep;
    }

    private static List<StrategyRuleBlock> ParseRuleBlocks(List<string> tokens)
    {
        var blocks = new List<StrategyRuleBlock>();
        var current = new StrategyRuleBlock { Index = 0 };

        foreach (var tok in tokens)
        {
            if (tok.StartsWith("--wf-", StringComparison.OrdinalIgnoreCase))
                continue;

            if (tok.Equals("--new", StringComparison.OrdinalIgnoreCase))
            {
                if (current.RawTokens.Count > 0)
                {
                    blocks.Add(current);
                    current = new StrategyRuleBlock { Index = blocks.Count };
                }
                continue;
            }

            current.RawTokens.Add(tok);

            var eq = tok.IndexOf('=');
            if (eq <= 0) continue;
            var key = tok[..eq].ToLowerInvariant();
            var val = tok[(eq + 1)..].Trim('"');

            switch (key)
            {
                case "--filter-tcp": current.FilterTcp = val; break;
                case "--filter-udp": current.FilterUdp = val; break;
                case "--filter-l7": current.FilterL7 = val; break;
                case "--filter-l3": current.FilterL3 = val; break;
                case "--hostlist": current.HostLists.Add(val); break;
                case "--hostlist-domains": current.HostListDomains.Add(val); break;
                case "--hostlist-exclude": current.HostListExclude.Add(val); break;
                case "--hostlist-exclude-domains": current.HostListExcludeDomains.Add(val); break;
                case "--ipset": current.IpSets.Add(val); break;
                case "--ipset-exclude": current.IpSetExclude.Add(val); break;
                case "--dpi-desync": current.DesyncMethod = val; break;
            }
        }

        if (current.RawTokens.Count > 0)
            blocks.Add(current);

        return blocks;
    }

    private static List<string> ExtractTags(List<string> tokens, List<StrategyRuleBlock> rules)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var joined = string.Join(' ', tokens);

        if (joined.Contains("multisplit", StringComparison.OrdinalIgnoreCase)) tags.Add("Multisplit");
        if (joined.Contains("multidisorder", StringComparison.OrdinalIgnoreCase)) tags.Add("Multidisorder");
        if (joined.Contains("fakedsplit", StringComparison.OrdinalIgnoreCase)) tags.Add("FakedSplit");
        if (joined.Contains("hostfakesplit", StringComparison.OrdinalIgnoreCase)) tags.Add("HostFakeSplit");
        if (joined.Contains("fake", StringComparison.OrdinalIgnoreCase)) tags.Add("Fake Packets");
        if (joined.Contains("badseq", StringComparison.OrdinalIgnoreCase)) tags.Add("BadSeq");
        if (joined.Contains("fooling=ts", StringComparison.OrdinalIgnoreCase)) tags.Add("TCP Timestamps");
        if (joined.Contains("fooling=md5sig", StringComparison.OrdinalIgnoreCase)) tags.Add("MD5Sig");
        if (joined.Contains("seqovl", StringComparison.OrdinalIgnoreCase)) tags.Add("SeqOvl");
        if (joined.Contains("fake-tls-mod", StringComparison.OrdinalIgnoreCase)) tags.Add("TLS Mod");
        if (joined.Contains("ip-id=zero", StringComparison.OrdinalIgnoreCase)) tags.Add("IP-ID Zero");
        if (rules.Any(r => r.FilterL7?.Contains("discord", StringComparison.OrdinalIgnoreCase) == true)) tags.Add("Discord UDP");

        return tags.Take(5).ToList();
    }

    private static (string DisplayName, string Category) Categorize(string id, bool isCustom)
    {
        if (isCustom)
            return (id.Replace("general ", "").Trim('(', ')', ' '), "custom");

        if (id.Equals("general", StringComparison.OrdinalIgnoreCase))
            return ("General (Базовая)", "recommended");

        var inner = id.StartsWith("general (", StringComparison.OrdinalIgnoreCase) && id.EndsWith(")")
            ? id["general (".Length..^1]
            : id;

        if (inner.StartsWith("ALT", StringComparison.OrdinalIgnoreCase))
            return ($"General {inner}", "alt");

        if (inner.Contains("FAKE TLS AUTO", StringComparison.OrdinalIgnoreCase))
            return (inner, "fake-tls");

        if (inner.Contains("SIMPLE FAKE", StringComparison.OrdinalIgnoreCase))
            return (inner, "simple-fake");

        if (inner.Equals("EXP", StringComparison.OrdinalIgnoreCase))
            return ("Experimental (EXP)", "experimental");

        return (inner, "alt");
    }

    private static (string Ru, string En) DescribeStrategy(string id, List<string> tags, List<StrategyRuleBlock> rules, bool isCustom)
    {
        if (isCustom)
            return ($"Пользовательская стратегия ({rules.Count} правил фильтрации).", $"Custom user strategy ({rules.Count} filter rules).");

        if (id.Equals("general", StringComparison.OrdinalIgnoreCase))
            return ("Базовая сбалансированная стратегия (multisplit + seqovl + QUIC fake). Хорошая отправная точка для большинства провайдеров.",
                    "Balanced default strategy (multisplit + seqovl + QUIC fake). Great starting point for most ISPs.");

        if (id.Contains("FAKE TLS AUTO", StringComparison.OrdinalIgnoreCase))
            return ("Автоматическая генерация фейкового TLS ClientHello с подменой SNI и badseq. Часто помогает при жесткой блокировке TLS.",
                    "Auto-generated fake TLS ClientHello with SNI spoofing and badseq. Often helps against strict TLS DPI.");

        if (id.Contains("SIMPLE FAKE", StringComparison.OrdinalIgnoreCase))
            return ("Облегчённая стратегия с простыми фейковыми пакетами без сложного разделения.",
                    "Lightweight fake-packet strategy without complex splitting.");

        if (id.Contains("EXP", StringComparison.OrdinalIgnoreCase))
            return ("Экспериментальная стратегия с L7 QUIC и hostfakesplit. Используйте, если классические ALT не сработали.",
                    "Experimental strategy with L7 QUIC and hostfakesplit. Try when standard ALT presets do not work.");

        var methodSummary = string.Join(", ", tags.Take(3));
        return ($"Альтернативный пресет ({rules.Count} правил: {methodSummary}). Перебирайте при проблемах с основным.",
                $"Alternative preset ({rules.Count} rules: {methodSummary}). Try if default presets fail.");
    }

    public static string NaturalSortKey(string value)
    {
        if (value.Equals("general.bat", StringComparison.OrdinalIgnoreCase))
            return "00000000_general";
        return DigitsRegex().Replace(value, m => m.Value.PadLeft(8, '0'));
    }
}
