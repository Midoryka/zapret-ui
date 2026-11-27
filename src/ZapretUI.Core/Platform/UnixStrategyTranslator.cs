using ZapretUI.Core.Models;

namespace ZapretUI.Core.Platform;

public static class UnixStrategyTranslator
{
    public static (List<string> Args, string TcpPorts, string UdpPorts) BuildNfqwsArgs(
        StrategyInfo strategy,
        GameFilterSettings gameFilter,
        string rootDir,
        int queueNum = 200)
    {
        var binDir = EnsureSlash(Path.Combine(rootDir, "bin"));
        var listsDir = EnsureSlash(Path.Combine(rootDir, "lists"));

        var tcpPorts = (strategy.WfTcp ?? "80,443,2053,2083,2087,2096,8443")
            .Replace("%GameFilterTCP%", gameFilter.EffectiveTcpArg, StringComparison.OrdinalIgnoreCase)
            .Replace("-", ":");
        var udpPorts = (strategy.WfUdp ?? "443,19294-19344,50000-50100")
            .Replace("%GameFilterUDP%", gameFilter.EffectiveUdpArg, StringComparison.OrdinalIgnoreCase)
            .Replace("-", ":");

        var args = new List<string> { $"--qnum={queueNum}" };

        foreach (var raw in strategy.RawArgs)
        {
            if (raw.StartsWith("--wf-", StringComparison.OrdinalIgnoreCase))
                continue;

            var arg = raw
                .Replace("%BIN%", binDir, StringComparison.OrdinalIgnoreCase)
                .Replace("%LISTS%", listsDir, StringComparison.OrdinalIgnoreCase)
                .Replace("%GameFilterTCP%", gameFilter.EffectiveTcpArg, StringComparison.OrdinalIgnoreCase)
                .Replace("%GameFilterUDP%", gameFilter.EffectiveUdpArg, StringComparison.OrdinalIgnoreCase)
                .Replace('\\', '/');

            var eq = arg.IndexOf('=');
            if (eq > 0 && eq + 2 < arg.Length && arg[eq + 1] == '"' && arg[^1] == '"')
            {
                arg = string.Concat(arg.AsSpan(0, eq + 1), arg.AsSpan(eq + 2, arg.Length - eq - 3));
            }
            else if (arg.Length >= 2 && arg[0] == '"' && arg[^1] == '"')
            {
                arg = arg[1..^1];
            }

            args.Add(arg);
        }

        return (args, NormalizePortsForFirewall(tcpPorts), NormalizePortsForFirewall(udpPorts));
    }

    public static List<string> BuildTpwsArgs(
        StrategyInfo strategy,
        string rootDir,
        bool socksMode,
        int port)
    {
        var listsDir = EnsureSlash(Path.Combine(rootDir, "lists"));
        var args = new List<string>();
        if (socksMode)
        {
            args.Add("--socks");
            args.Add("--bind-addr=127.0.0.1");
        }
        args.Add($"--port={port}");

        // Collect unique hostlists/exclusions from TCP rules (tpws only handles TCP HTTP/TLS streams)
        var hostlists = new HashSet<string>(StringComparer.Ordinal);
        var hostExcludes = new HashSet<string>(StringComparer.Ordinal);
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool useDisorder = false;
        bool useSplit = false;
        bool useTlsRec = false;

        foreach (var rule in strategy.Rules)
        {
            if (string.IsNullOrEmpty(rule.FilterTcp)) continue;

            foreach (var h in rule.HostLists)
                hostlists.Add(ResolveList(h, listsDir));
            foreach (var h in rule.HostListExclude)
                hostExcludes.Add(ResolveList(h, listsDir));
            foreach (var d in rule.HostListDomains)
                domains.Add(d);

            var desync = rule.DesyncMethod ?? "";
            if (desync.Contains("disorder", StringComparison.OrdinalIgnoreCase)) useDisorder = true;
            if (desync.Contains("split", StringComparison.OrdinalIgnoreCase) || desync.Contains("fake", StringComparison.OrdinalIgnoreCase)) useSplit = true;
            if (desync.Contains("tls", StringComparison.OrdinalIgnoreCase) || rule.FilterTcp.Contains("443")) useTlsRec = true;
        }

        foreach (var h in hostlists) args.Add($"--hostlist={h}");
        foreach (var h in hostExcludes) args.Add($"--hostlist-exclude={h}");
        if (domains.Count > 0) args.Add($"--hostlist-domains={string.Join(',', domains)}");

        if (useSplit || !useDisorder) args.Add("--split-pos=1,midsld");
        if (useDisorder) args.Add("--disorder");
        if (useTlsRec) args.Add("--tlsrec=sni");
        args.Add("--hostcase");

        return args;
    }

    private static string ResolveList(string raw, string listsDir)
    {
        return raw
            .Replace("%LISTS%", listsDir, StringComparison.OrdinalIgnoreCase)
            .Replace('\\', '/')
            .Trim('"');
    }

    private static string NormalizePortsForFirewall(string rawPorts)
    {
        // Filter out port 12 placeholder when GameFilter is disabled
        var parts = rawPorts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p != "12")
            .Distinct()
            .ToList();
        return parts.Count > 0 ? string.Join(',', parts) : "80,443";
    }

    private static string EnsureSlash(string p) => p.EndsWith('/') ? p : p + '/';
}
