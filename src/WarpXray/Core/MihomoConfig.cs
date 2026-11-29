using System.Text;
using System.Text.RegularExpressions;

namespace WarpXray.Core;

/// <summary>
/// Разбор готовой конфигурации Mihomo (Clash YAML). Полноценный YAML-парсер не требуется:
/// анализируются только секции, которые нужны приложению (proxies, proxy-groups, rules, tun, dns).
/// Синтаксическая проверка выполняется самим ядром mihomo (-t).
/// </summary>
public static class MihomoConfig
{
    private static readonly Regex TopLevelKey = new(@"^([A-Za-z0-9_\-\u0400-\u04FF]+)\s*:\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex KeyValue = new(@"^([^:#][^:]*?)\s*:\s*(.*)$", RegexOptions.Compiled);

    public static readonly string[] KnownTypes =
    {
        "vless", "vmess", "trojan", "ss", "ssr", "wireguard", "masque", "hysteria", "hysteria2",
        "tuic", "snell", "socks5", "http", "vmess", "anytls", "mux"
    };

    public static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static ChainAnalysis Analyze(string yamlText, string? sourceName = null)
    {
        var analysis = new ChainAnalysis();
        var text = Normalize(yamlText);
        var lines = text.Split('\n');

        if (text.Trim().Length == 0)
        {
            analysis.Errors.Add("Файл пуст");
            return analysis;
        }

        if (!text.Contains("proxies:", StringComparison.Ordinal) &&
            !text.Contains("proxy-groups:", StringComparison.Ordinal) &&
            !text.Contains("rules:", StringComparison.Ordinal))
        {
            analysis.Errors.Add("Не найдены секции proxies / proxy-groups / rules — это не похоже на конфигурацию Mihomo/Clash.");
            return analysis;
        }

        var top = ReadTopLevelScalars(lines);

        analysis.Parsed = true;
        analysis.Mode = top.GetValueOrDefault("mode", "rule");
        analysis.MixedPort = ParseInt(top.GetValueOrDefault("mixed-port"));
        analysis.SocksPort = ParseInt(top.GetValueOrDefault("socks-port"));
        analysis.HttpPort = ParseInt(top.GetValueOrDefault("http-port"));
        analysis.Port = ParseInt(top.GetValueOrDefault("port"));
        analysis.ExternalController = top.GetValueOrDefault("external-controller");

        var findProcessMode = top.GetValueOrDefault("find-process-mode", "strict");

        var proxiesBlock = GetSection(lines, "proxies");
        var groupsBlock = GetSection(lines, "proxy-groups");
        var rulesBlock = GetSection(lines, "rules");
        var tunBlock = GetSection(lines, "tun");
        var dnsBlock = GetSection(lines, "dns");

        var anchors = CollectAnchors(lines);
        var missingAnchors = new List<string>();

        if (proxiesBlock.HasValue)
        {
            foreach (var item in ParseItems(lines, proxiesBlock.Value.Start, proxiesBlock.Value.End))
            {
                ResolveMerge(item, anchors, missingAnchors);

                var name = item.Scalars.GetValueOrDefault("name", "");
                if (string.IsNullOrWhiteSpace(name)) continue;

                var outbound = new OutboundInfo
                {
                    Name = name,
                    Type = item.Scalars.GetValueOrDefault("type", "").ToLowerInvariant(),
                    Server = item.Scalars.GetValueOrDefault("server", ""),
                    Port = ParseInt(item.Scalars.GetValueOrDefault("port")) ?? 0,
                    DialerProxy = NullIfEmpty(item.Scalars.GetValueOrDefault("dialer-proxy")),
                    HasAmnezia = item.Nested.Contains("amnezia-wg-option"),
                    HasUdp = string.Equals(item.Scalars.GetValueOrDefault("udp"), "true", StringComparison.OrdinalIgnoreCase),
                    Order = analysis.Outbounds.Count
                };
                analysis.Outbounds.Add(outbound);
            }
        }

        if (groupsBlock.HasValue)
        {
            foreach (var item in ParseItems(lines, groupsBlock.Value.Start, groupsBlock.Value.End))
            {
                ResolveMerge(item, anchors, missingAnchors);

                var name = item.Scalars.GetValueOrDefault("name", "");
                if (string.IsNullOrWhiteSpace(name)) continue;
                analysis.GroupNames.Add(name);
            }
        }

        foreach (var missing in missingAnchors.Distinct())
            analysis.Warnings.Add($"Якорь «{missing}» не найден — часть параметров прокси может быть не разобрана.");

        if (rulesBlock.HasValue)
        {
            var index = 0;
            for (var i = rulesBlock.Value.Start; i < rulesBlock.Value.End; i++)
            {
                var line = lines[i];
                if (IsBlankOrComment(line)) continue;
                var trimmed = line.TrimStart();
                if (!trimmed.StartsWith("- ")) continue;

                var raw = StripComment(trimmed[2..]).Trim();
                if (raw.Length == 0) continue;
                var rule = ParseRule(raw, ++index);
                if (rule != null) analysis.Rules.Add(rule);
            }
        }

        if (tunBlock.HasValue)
        {
            var tun = ParseSimpleMap(lines, tunBlock.Value.Start, tunBlock.Value.End);
            analysis.TunEnabled = string.Equals(tun.GetValueOrDefault("enable"), "true", StringComparison.OrdinalIgnoreCase);
            analysis.TunStack = tun.GetValueOrDefault("stack", "");
            analysis.TunDevice = tun.GetValueOrDefault("device", "");
        }

        if (dnsBlock.HasValue)
        {
            var dns = ParseSimpleMap(lines, dnsBlock.Value.Start, dnsBlock.Value.End);
            analysis.DnsEnabled = string.Equals(dns.GetValueOrDefault("enable"), "true", StringComparison.OrdinalIgnoreCase);
            var ns = dns.GetValueOrDefault("nameserver", "");
            if (ns.StartsWith('['))
            {
                analysis.Nameservers.AddRange(SplitInlineList(ns));
            }
            else if (!string.IsNullOrWhiteSpace(ns))
            {
                analysis.Nameservers.Add(ns);
            }

            // блочный список nameserver:
            for (var i = dnsBlock.Value.Start; i < dnsBlock.Value.End; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("nameserver:", StringComparison.OrdinalIgnoreCase))
                {
                    var keyIndent = IndentOf(lines[i]);
                    for (var j = i + 1; j < dnsBlock.Value.End; j++)
                    {
                        if (IsBlankOrComment(lines[j])) continue;
                        if (IndentOf(lines[j]) <= keyIndent) break;
                        var entry = lines[j].TrimStart();
                        if (entry.StartsWith("- "))
                        {
                            var value = Unquote(StripComment(entry[2..]).Trim());
                            if (value.Length > 0 && !analysis.Nameservers.Contains(value)) analysis.Nameservers.Add(value);
                        }
                    }
                    break;
                }
            }
        }

        BuildChain(analysis);
        Validate(analysis, findProcessMode);
        return analysis;
    }

    private static void BuildChain(ChainAnalysis analysis)
    {
        var byName = analysis.Outbounds.ToDictionary(o => o.Name, StringComparer.OrdinalIgnoreCase);

        static bool IsTransport(OutboundInfo o) => o.Type is "wireguard" or "masque";

        var endpoints = analysis.Outbounds
            .Where(o => !string.IsNullOrWhiteSpace(o.DialerProxy))
            .ToList();

        if (endpoints.Count == 0)
        {
            analysis.HasChain = false;
            analysis.RouteText = analysis.Outbounds.Count == 0
                ? "Прокси не найдены"
                : "Прямое подключение: профиль без dialer-proxy";
            return;
        }

        OutboundInfo? best = null;
        List<string>? bestPath = null;
        var bestHasTransport = false;

        foreach (var endpoint in endpoints)
        {
            var path = new List<string> { endpoint.Name };
            var cursor = endpoint.DialerProxy;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { endpoint.Name };
            var ok = true;
            OutboundInfo? transport = null;

            while (!string.IsNullOrWhiteSpace(cursor))
            {
                if (!visited.Add(cursor!))
                {
                    analysis.Errors.Add($"Обнаружен цикл dialer-proxy: {string.Join(" → ", path)} → {cursor}");
                    ok = false;
                    break;
                }

                if (!byName.TryGetValue(cursor!, out var hop))
                {
                    analysis.Errors.Add($"dialer-proxy «{cursor}» у «{endpoint.Name}» не найден среди proxies");
                    ok = false;
                    break;
                }

                path.Add(hop.Name);
                if (IsTransport(hop)) transport = hop;
                cursor = hop.DialerProxy;
            }

            if (!ok) continue;

            var hasTransport = transport != null;
            if (best == null || (hasTransport && !bestHasTransport))
            {
                best = endpoint;
                bestPath = Enumerable.Reverse(path).ToList();
                bestHasTransport = hasTransport;
            }
        }

        if (best != null && bestPath != null)
        {
            analysis.HasChain = true;
            analysis.EndpointName = best.Name;
            analysis.EndpointType = best.Type;
            analysis.ChainPath.Clear();
            analysis.ChainPath.AddRange(bestPath);

            var transportName = bestPath.FirstOrDefault(p =>
                byName.TryGetValue(p, out var o) && IsTransport(o));
            if (transportName != null)
            {
                analysis.TransportName = transportName;
                analysis.TransportType = byName[transportName].Type;
            }

            analysis.RouteText = analysis.TransportName != null
                ? $"WARP/AWG ({analysis.TransportName}) → {analysis.EndpointName} ({analysis.EndpointType}) → интернет"
                : $"{analysis.EndpointName} через {string.Join(" → ", bestPath.Take(bestPath.Count - 1))} → интернет";
        }
    }

    private static void Validate(ChainAnalysis analysis, string findProcessMode)
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in analysis.GroupNames) targets.Add(g);
        foreach (var o in analysis.Outbounds) targets.Add(o.Name);
        foreach (var builtin in new[] { "DIRECT", "REJECT", "REJECT-DROP", "PASS", "COMPATIBLE" }) targets.Add(builtin);

        if (!analysis.HasChain)
        {
            analysis.Warnings.Add("Цепочка WARP/AWG → VLESS не обнаружена: в YAML нет proxy с параметром dialer-proxy.");
        }
        else
        {
            if (analysis.TransportType is not ("wireguard" or "masque"))
                analysis.Warnings.Add($"Транспорт «{analysis.TransportName}» имеет тип {analysis.TransportType} — это не WARP/AWG.");

            var transport = analysis.Outbounds.FirstOrDefault(o => o.Name == analysis.TransportName);
            if (transport != null && transport.Type == "wireguard" && !transport.HasAmnezia)
                analysis.Warnings.Add("Транспорт wireguard без amnezia-wg-option — это обычный WireGuard, не AmneziaWG.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchSeen = false;

        foreach (var rule in analysis.Rules)
        {
            if (matchSeen)
                analysis.Warnings.Add($"Правило #{rule.Index} «{Shorten(rule.Raw)}» недостижимо: стоит после MATCH.");

            if (rule.IsMatch) matchSeen = true;

            if (!string.IsNullOrEmpty(rule.Target) && !targets.Contains(rule.Target))
                analysis.Warnings.Add($"Правило #{rule.Index}: цель «{rule.Target}» отсутствует среди прокси и групп.");

            if (!seen.Add(rule.Type + "|" + rule.Value + "|" + rule.Target))
                analysis.Warnings.Add($"Правило #{rule.Index} дублирует предыдущее: {Shorten(rule.Raw)}");
        }

        var processRules = analysis.Rules
            .Where(r => r.Type.Equals("PROCESS-NAME", StringComparison.OrdinalIgnoreCase) ||
                        r.Type.Equals("PROCESS-PATH", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (processRules.Count > 0 && findProcessMode.Equals("off", StringComparison.OrdinalIgnoreCase))
            analysis.Warnings.Add("Есть правила PROCESS-NAME, но find-process-mode: off — правила по процессам не сработают.");

        foreach (var outbound in analysis.Outbounds)
        {
            if (!string.IsNullOrEmpty(outbound.Type) && !KnownTypes.Contains(outbound.Type))
                analysis.Warnings.Add($"Тип прокси «{outbound.Type}» (правило «{outbound.Name}») не из известного списка — проверьте версию ядра.");
        }

        if (analysis.Outbounds.Count == 0)
            analysis.Errors.Add("Секция proxies пуста — запускать нечего.");
    }

    public static List<RuleEntry> ParseRules(string yamlText)
    {
        var analysis = Analyze(yamlText);
        return analysis.Rules;
    }

    /// <summary>Заменяет секцию rules, не затрагивая остальной текст конфигурации.</summary>
    public static string ApplyRules(string yamlText, IEnumerable<string> ruleLines)
    {
        var text = Normalize(yamlText);
        var lines = text.Split('\n').ToList();
        var section = GetSection(lines.ToArray(), "rules");

        var block = new List<string> { "rules:" };
        foreach (var rule in ruleLines)
        {
            var value = rule.Trim();
            if (value.Length == 0) continue;
            block.Add("  - " + value);
        }

        if (section.HasValue)
        {
            lines.RemoveRange(section.Value.Start - 1, section.Value.End - (section.Value.Start - 1));
            lines.InsertRange(section.Value.Start - 1, block);
        }
        else
        {
            if (lines.Count > 0 && lines[^1].Trim().Length != 0) lines.Add("");
            lines.AddRange(block);
        }

        var result = string.Join("\n", lines);
        if (!result.EndsWith('\n')) result += "\n";
        return result;
    }

    public static bool HasSection(string yamlText, string name) => GetSection(Normalize(yamlText).Split('\n'), name).HasValue;

    /// <summary>
    /// Приводит find-process-mode к рабочему значению: при "off" правила PROCESS-NAME не срабатывают.
    /// Отсутствие ключа не трогаем — в mihomo по умолчанию strict.
    /// </summary>
    public static (string Text, bool Changed) EnsureProcessMatching(string yamlText)
    {
        var lines = Normalize(yamlText).Split('\n').ToList();

        for (var i = 0; i < lines.Count; i++)
        {
            if (IsBlankOrComment(lines[i]) || IndentOf(lines[i]) != 0) continue;

            var match = TopLevelKey.Match(lines[i]);
            if (!match.Success) continue;
            if (!match.Groups[1].Value.Equals("find-process-mode", StringComparison.OrdinalIgnoreCase)) continue;

            var value = match.Groups[2].Value.Trim().Trim('"', '\'');
            if (!value.Equals("off", StringComparison.OrdinalIgnoreCase)) return (yamlText, false);

            var prefix = lines[i][..(lines[i].Length - lines[i].TrimStart().Length)];
            lines[i] = prefix + "find-process-mode: strict";
            return (string.Join("\n", lines), true);
        }

        return (yamlText, false);
    }

    private static (int Start, int End)? GetSection(string[] lines, string name)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            if (IsBlankOrComment(lines[i])) continue;
            if (IndentOf(lines[i]) != 0) continue;

            var match = TopLevelKey.Match(lines[i]);
            if (!match.Success) continue;
            if (!match.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;

            var start = i + 1;
            var end = lines.Length;
            for (var j = start; j < lines.Length; j++)
            {
                if (IsBlankOrComment(lines[j])) continue;
                if (IndentOf(lines[j]) == 0)
                {
                    var next = TopLevelKey.Match(lines[j]);
                    if (next.Success)
                    {
                        end = j;
                        break;
                    }
                }
            }
            return (start, end);
        }
        return null;
    }

    private static Dictionary<string, string> ReadTopLevelScalars(string[] lines)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (IsBlankOrComment(line) || IndentOf(line) != 0) continue;

            var match = TopLevelKey.Match(line);
            if (!match.Success) continue;

            var key = match.Groups[1].Value;
            var value = Unquote(StripComment(match.Groups[2].Value).Trim());
            result[key] = value;
        }
        return result;
    }

    private static Dictionary<string, string> ParseSimpleMap(string[] lines, int start, int end)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (indent, content) in ScanBlock(lines, start, end, 0))
        {
            var match = KeyValue.Match(content);
            if (!match.Success) continue;
            var key = match.Groups[1].Value.Trim().Trim('"', '\'');
            var value = Unquote(StripComment(match.Groups[2].Value).Trim());
            if (!result.ContainsKey(key)) result[key] = value;
        }
        return result;
    }

    private sealed class Item
    {
        public Dictionary<string, string> Scalars { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Nested { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly Regex AnchorPattern = new(@"&([A-Za-z0-9_-]+)(?=\s|$)", RegexOptions.Compiled);

    /// <summary>Собирает блоки-якоря (`&amp;name`) для последующего слияния через `&lt;&lt;: *name`.</summary>
    private static Dictionary<string, Item> CollectAnchors(string[] lines)
    {
        var result = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < lines.Length; i++)
        {
            if (IsBlankOrComment(lines[i])) continue;

            var match = AnchorPattern.Match(lines[i]);
            if (!match.Success) continue;

            var anchorIndent = IndentOf(lines[i]);
            var block = new List<(int Indent, string Content)>();
            var j = i + 1;

            while (j < lines.Length)
            {
                if (IsBlankOrComment(lines[j]))
                {
                    j++;
                    continue;
                }

                var indent = IndentOf(lines[j]);
                if (indent <= anchorIndent) break;

                block.Add((indent, lines[j].TrimStart()));
                j++;
            }

            if (block.Count > 0)
                result[match.Groups[1].Value] = ParseItem(block);
        }

        return result;
    }

    private static void ResolveMerge(Item item, Dictionary<string, Item> anchors, List<string> missing,
        HashSet<string>? visited = null)
    {
        if (!item.Scalars.TryGetValue("<<", out var reference)) return;

        visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in reference.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = part.Trim().TrimStart('*', '[', ' ').TrimEnd(']', ' ');
            if (name.Length == 0) continue;

            if (!anchors.TryGetValue(name, out var anchor))
            {
                missing.Add(name);
                continue;
            }

            if (!visited.Add(name)) continue;

            ResolveMerge(anchor, anchors, missing, visited);

            foreach (var pair in anchor.Scalars)
                if (!item.Scalars.ContainsKey(pair.Key)) item.Scalars[pair.Key] = pair.Value;

            foreach (var nested in anchor.Nested) item.Nested.Add(nested);
        }
    }

    private static List<Item> ParseItems(string[] lines, int start, int end)
    {
        var items = new List<Item>();
        var i = start;
        var dashIndent = -1;

        while (i < end)
        {
            var line = lines[i];
            if (IsBlankOrComment(line))
            {
                i++;
                continue;
            }

            var indent = IndentOf(line);
            var trimmed = line.TrimStart();

            if (!trimmed.StartsWith("- ") && trimmed != "-")
            {
                i++;
                continue;
            }

            if (dashIndent < 0) dashIndent = indent;
            if (indent != dashIndent)
            {
                i++;
                continue;
            }

            var content = trimmed.Length > 2 ? trimmed[2..].Trim() : "";
            var pseudo = dashIndent + 2;
            var itemLines = new List<(int Indent, string Content)>();

            if (content.Length > 0) itemLines.Add((pseudo, content));
            i++;

            while (i < end)
            {
                if (IsBlankOrComment(lines[i]))
                {
                    i++;
                    continue;
                }
                var inner = IndentOf(lines[i]);
                if (inner <= dashIndent) break;
                itemLines.Add((inner, lines[i].TrimStart()));
                i++;
            }

            items.Add(ParseItem(itemLines));
        }

        return items;
    }

    private static Item ParseItem(List<(int Indent, string Content)> lines)
    {
        var item = new Item();
        if (lines.Count == 0) return item;

        var baseIndent = lines.Min(l => l.Indent);

        foreach (var (indent, content) in lines)
        {
            if (indent != baseIndent) continue;
            if (content.StartsWith("- ")) continue;

            var match = KeyValue.Match(content);
            if (!match.Success) continue;

            var key = match.Groups[1].Value.Trim().Trim('"', '\'');
            var rawValue = StripComment(match.Groups[2].Value).Trim();

            if (rawValue.Length == 0)
            {
                item.Nested.Add(key);
                continue;
            }

            item.Scalars[key] = Unquote(rawValue);
        }

        return item;
    }

    private static IEnumerable<(int Indent, string Content)> ScanBlock(string[] lines, int start, int end, int minIndent)
    {
        for (var i = start; i < end; i++)
        {
            if (IsBlankOrComment(lines[i])) continue;
            var indent = IndentOf(lines[i]);
            if (indent <= minIndent) continue;
            yield return (indent, lines[i].TrimStart());
        }
    }

    private static RuleEntry? ParseRule(string raw, int index)
    {
        var parts = SplitRule(raw);
        if (parts.Count == 0) return null;

        var type = parts[0].Trim();
        if (type.Length == 0) return null;

        if (type.Equals("MATCH", StringComparison.OrdinalIgnoreCase))
        {
            return new RuleEntry
            {
                Index = index,
                Type = "MATCH",
                Value = "",
                Target = parts.Count > 1 ? parts[1].Trim() : "",
                Raw = raw
            };
        }

        if (parts.Count < 3) return null;

        var value = string.Join(",", parts.Skip(1).Take(parts.Count - 2)).Trim();
        var target = parts[^1].Trim();

        // хвостовые модификаторы (no-resolve, src) не являются целью
        if (target.Equals("no-resolve", StringComparison.OrdinalIgnoreCase) && parts.Count >= 4)
        {
            target = parts[^2].Trim();
            value = string.Join(",", parts.Skip(1).Take(parts.Count - 3)).Trim();
        }

        return new RuleEntry { Index = index, Type = type, Value = value, Target = target, Raw = raw };
    }

    private static List<string> SplitRule(string raw)
    {
        var parts = new List<string>();
        var builder = new StringBuilder();
        var depth = 0;

        foreach (var c in raw)
        {
            switch (c)
            {
                case '(' or '[':
                    depth++;
                    builder.Append(c);
                    break;
                case ')' or ']':
                    depth = Math.Max(0, depth - 1);
                    builder.Append(c);
                    break;
                case ',' when depth == 0:
                    parts.Add(builder.ToString());
                    builder.Clear();
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        parts.Add(builder.ToString());
        return parts;
    }

    private static List<string> SplitInlineList(string value)
    {
        var result = new List<string>();
        var inner = value.Trim();
        if (inner.StartsWith('[')) inner = inner[1..];
        if (inner.EndsWith(']')) inner = inner[..^1];

        foreach (var part in inner.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var cleaned = Unquote(part.Trim());
            if (cleaned.Length > 0) result.Add(cleaned);
        }
        return result;
    }

    private static int IndentOf(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == ' ') count++;
            else if (c == '\t') count += 2;
            else break;
        }
        return count;
    }

    private static bool IsBlankOrComment(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("---") || trimmed.StartsWith("...");
    }

    private static string StripComment(string value)
    {
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '#' && !inSingle && !inDouble)
            {
                if (i == 0 || char.IsWhiteSpace(value[i - 1])) return value[..i];
            }
        }

        return value;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }
        return value;
    }

    private static int? ParseInt(string? value) =>
        int.TryParse(value, out var result) ? result : null;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Shorten(string value) => value.Length <= 54 ? value : value[..54] + "…";
}