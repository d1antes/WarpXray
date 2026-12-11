using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WarpXray.Core;

/// <summary>Строка таблицы сканирования warpscout.</summary>
public sealed class WarpscoutEndpoint
{
    public string Endpoint { get; set; } = "";
    public string Node { get; set; } = "";
    public string SeenAs { get; set; } = "";
    public string City { get; set; } = "";
    public long? PingMs { get; set; }
    public long? TunPingMs { get; set; }
    public double? LossPct { get; set; }

    public string PingText => TunPingMs is { } tun ? $"{tun} мс" : PingMs is { } p ? $"{p} мс" : "—";
    public string LossText => LossPct is { } loss ? $"{loss:0}%" : "—";
    public string NodeText => string.IsNullOrEmpty(Node) ? "—" : Node;
    public string LocationText => string.IsNullOrEmpty(City) ? SeenAs : $"{SeenAs} · {City}";
    public bool IsGood => (LossPct ?? 0) <= 0 && TunPingMs.HasValue && !Node.Equals("DME", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Обёртка над warpscout.exe: регистрация WARP-аккаунта, скан endpoint'ов (awg + TUN ping)
/// и готовый блок proxies для mihomo. Сама утилита лежит в cores\warpscout.exe.
/// </summary>
public static class WarpscoutService
{
    public static string? Locate(AppSettings settings)
    {
        var candidates = new List<string>();

        if (!string.IsNullOrWhiteSpace(settings.WarpscoutPath)) candidates.Add(settings.WarpscoutPath);
        candidates.Add(Path.Combine(Paths.CoresDir, "warpscout.exe"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "warpscout.exe"));

        return candidates.FirstOrDefault(File.Exists);
    }

    public static string AccountFile => Path.Combine(Paths.DataDir, "warpscout-account.json");

    public static bool HasAccount => File.Exists(AccountFile);

    /// <summary>Транспорт из настроек; всё неизвестное сводим к awg.</summary>
    public static string ProtoName(AppSettings settings) => settings.WarpProto switch
    {
        "awg31" => "awg31",
        "masque" => "masque",
        _ => "awg"
    };

    public static string ProtoDisplay(AppSettings settings) => ProtoName(settings) switch
    {
        "awg31" => "AWG 3.1",
        "masque" => "MASQUE",
        _ => "AWG"
    };

    /// <summary>Найденные параметры обфускации в виде аргументов warpscout ("" — дефолты).</summary>
    public static string ObfuscationArgs(AppSettings settings)
    {
        if (settings.WarpJunkJc <= 0) return "";

        var sb = new StringBuilder();
        sb.Append($" -jc {settings.WarpJunkJc} -jmin {Math.Max(1, settings.WarpJunkMin)}" +
                  $" -jmax {Math.Max(settings.WarpJunkMin, settings.WarpJunkMax)}");
        if (!string.IsNullOrWhiteSpace(settings.WarpJunkI1))
            sb.Append($" -i1 \"{settings.WarpJunkI1}\"");
        return sb.ToString();
    }

    /// <summary>Командная строка скана: протокол, обфускация, JSON.</summary>
    public static string ScanArguments(AppSettings settings, string excludeNodes = "DME,LED", int sample = 5)
    {
        var proto = ProtoName(settings);
        var args = $"scan -p {proto} -P";

        // У MASQUE нет пула endpoint'ов и colo, поэтому выборка и исключение узлов не применимы.
        if (proto != "masque")
            args += $" -exclude-node {excludeNodes} -n {Math.Max(1, sample)}";

        return args + ObfuscationArgs(settings) + $" -json -a \"{AccountFile}\" -no-report";
    }

    /// <summary>Параметры обфускации, найденные warpscout find-junk.</summary>
    public sealed record JunkParams(int Jc, int Jmin, int Jmax, string I1);

    /// <summary>
    /// warpscout сам перебирает наборы джанка и I1, пока сэмпл endpoint'ов не поднимется,
    /// и печатает готовую команду scan. Разбираем из неё параметры, чтобы подставить в скан.
    /// </summary>
    public static async Task<(bool ok, JunkParams? junk, string raw)> FindJunkAsync(
        AppSettings settings, CancellationToken ct = default)
    {
        var exe = Locate(settings);
        if (exe == null) return (false, null, "warpscout.exe не найден (cores\\warpscout.exe).");
        if (!HasAccount) return (false, null, "Сначала зарегистрируйте WARP-аккаунт.");

        var args = $"find-junk -n 2 -threshold 90 -gen-i1 quic -plain -a \"{AccountFile}\"";
        var result = await ProcessRunner.RunAsync(exe, args, 600000).ConfigureAwait(false);
        var text = (result.Combined + Environment.NewLine + result.Error).Trim();
        var junk = ParseJunkCommand(text);

        return (result.ExitCode == 0 && junk != null, junk, text);
    }

    /// <summary>Вытаскивает "-jc N -jmin N -jmax N -i1 "…"" из напечатанной warpscout команды.</summary>
    public static JunkParams? ParseJunkCommand(string text)
    {
        var line = text.Split('\n')
            .Select(l => l.Trim())
            .LastOrDefault(l => l.Contains("-jc ", StringComparison.Ordinal) &&
                                l.Contains("scan", StringComparison.OrdinalIgnoreCase));
        if (line == null) return null;

        var jc = Regex.Match(line, @"-jc\s+(\d+)");
        var jmin = Regex.Match(line, @"-jmin\s+(\d+)");
        var jmax = Regex.Match(line, @"-jmax\s+(\d+)");
        if (!jc.Success || !jmin.Success || !jmax.Success) return null;

        var i1 = Regex.Match(line, "-i1\\s+\"([^\"]*)\"");
        return new JunkParams(
            int.Parse(jc.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(jmin.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(jmax.Groups[1].Value, CultureInfo.InvariantCulture),
            i1.Success ? i1.Groups[1].Value : "");
    }

    public static void ApplyJunk(AppSettings settings, JunkParams junk)
    {
        settings.WarpJunkJc = junk.Jc;
        settings.WarpJunkMin = junk.Jmin;
        settings.WarpJunkMax = junk.Jmax;
        settings.WarpJunkI1 = junk.I1;
    }

    public static string JunkText(AppSettings settings) =>
        settings.WarpJunkJc <= 0
            ? "обход: дефолтные параметры warpscout"
            : $"обход: jc {settings.WarpJunkJc} · {settings.WarpJunkMin}–{settings.WarpJunkMax}" +
              (string.IsNullOrWhiteSpace(settings.WarpJunkI1) ? " · без своего I1" : " · подобранный I1");

    public static async Task<string> VersionAsync(AppSettings settings)
    {
        var exe = Locate(settings);
        if (exe == null) return "warpscout.exe не найден";

        var result = await ProcessRunner.RunAsync(exe, "version", 15000).ConfigureAwait(false);
        return result.Combined.Trim();
    }

    /// <summary>Регистрация WARP-аккаунта. Может уйти в релей, если API Cloudflare недоступен напрямую.</summary>
    public static async Task<(bool ok, string output)> RegisterAsync(AppSettings settings, CancellationToken ct = default)
    {
        var exe = Locate(settings);
        if (exe == null) return (false, "warpscout.exe не найден (cores\\warpscout.exe).");

        Directory.CreateDirectory(Paths.DataDir);
        var result = await ProcessRunner.RunAsync(exe, $"register -a \"{AccountFile}\"", 120000).ConfigureAwait(false);
        var text = (result.Combined + Environment.NewLine + result.Error).Trim();
        return (result.ExitCode == 0 && HasAccount, text);
    }

    /// <summary>Скан: AmneziaWG + замер внутри туннеля, без московского и питерского узлов.</summary>
    public static async Task<(bool ok, List<WarpscoutEndpoint> endpoints, string raw)> ScanAsync(
        AppSettings settings, string excludeNodes = "DME,LED", int sample = 5, CancellationToken ct = default)
    {
        var exe = Locate(settings);
        if (exe == null) return (false, new List<WarpscoutEndpoint>(), "warpscout.exe не найден.");
        if (!HasAccount) return (false, new List<WarpscoutEndpoint>(), "Сначала зарегистрируйте WARP-аккаунт.");

        var args = ScanArguments(settings, excludeNodes, sample);
        var result = await ProcessRunner.RunAsync(exe, args, 900000).ConfigureAwait(false);

        var json = ExtractJson(result.Combined);
        if (result.ExitCode != 0 || json == null)
        {
            var text = (result.Combined + Environment.NewLine + result.Error).Trim();
            return (false, new List<WarpscoutEndpoint>(), text.Length == 0 ? "warpscout не вернул данных." : text);
        }

        try
        {
            var list = ParseEndpoints(json);
            return (list.Count > 0, list, result.Combined.Trim());
        }
        catch (Exception ex)
        {
            return (false, new List<WarpscoutEndpoint>(), "Не удалось разобрать JSON: " + ex.Message);
        }
    }

    /// <summary>Результат скана с пометкой, пришлось ли подбирать обход.</summary>
    public sealed record ScanOutcome(bool Ok, List<WarpscoutEndpoint> Endpoints, string Raw, string Note);

    /// <summary>
    /// Скан с авто-восстановлением: если дефолтные параметры обфускации не проходят
    /// (warpscout: «no working endpoints»), один раз запускаем find-junk, сохраняем
    /// найденный набор в настройках и повторяем скан.
    /// </summary>
    public static async Task<ScanOutcome> ScanWithRecoveryAsync(AppSettings settings,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var first = await ScanAsync(settings, ct: ct).ConfigureAwait(false);
        if (first.ok && first.endpoints.Count > 0)
            return new ScanOutcome(true, first.endpoints, first.raw, "");

        if (!settings.WarpJunkAuto)
            return new ScanOutcome(false, first.endpoints, first.raw, "авто-подбор обхода выключен");

        if (ProtoName(settings) == "masque")
            return new ScanOutcome(false, first.endpoints, first.raw,
                "MASQUE заблокирован в этой сети — попробуйте awg или awg31");

        progress?.Report("дефолтные параметры не проходят — подбираю обход (find-junk)…");
        var junk = await FindJunkAsync(settings, ct).ConfigureAwait(false);

        if (!junk.ok || junk.junk == null)
            return new ScanOutcome(false, first.endpoints, first.raw + Environment.NewLine + junk.raw,
                "подбор обхода не удался");

        ApplyJunk(settings, junk.junk);
        var found = $"jc {junk.junk.Jc} · {junk.junk.Jmin}–{junk.junk.Jmax}";
        progress?.Report($"нашёл обход {found} — повторяю скан…");

        var second = await ScanAsync(settings, ct: ct).ConfigureAwait(false);
        var ok = second.ok && second.endpoints.Count > 0;

        return new ScanOutcome(ok, second.endpoints, second.raw,
            ok ? $"подобран обход {found}" : $"подобранный обход {found} тоже не дал endpoint'ов");
    }

    /// <summary>Готовый блок proxies для mihomo для конкретного endpoint'а.</summary>
    public static async Task<(bool ok, string yaml, string raw)> BuildProxyBlockAsync(
        AppSettings settings, string ip, int port, CancellationToken ct = default)
    {
        var exe = Locate(settings);
        if (exe == null) return (false, "", "warpscout.exe не найден.");
        if (!HasAccount) return (false, "", "Сначала зарегистрируйте WARP-аккаунт.");

        Directory.CreateDirectory(Paths.RuntimeDir);
        var temp = Path.Combine(Paths.RuntimeDir, $"warp-{Guid.NewGuid():n}.yaml");

        try
        {
            // Пишем конфиг в файл: в stdout warpscout подмешивает прогресс скана.
            var args = $"scan -p {ProtoName(settings)} -P -target {ip} -port {port} -conf \"{temp}\" " +
                       $"-conf-type mihomo{ObfuscationArgs(settings)} -a \"{AccountFile}\" -no-report";
            var result = await ProcessRunner.RunAsync(exe, args, 300000).ConfigureAwait(false);

            var text = File.Exists(temp) ? (await File.ReadAllTextAsync(temp).ConfigureAwait(false)).Trim() : "";
            if (text.Length == 0) text = result.Combined.Trim();

            if (result.ExitCode != 0 || text.Length == 0 ||
                (!text.Contains("proxies:", StringComparison.OrdinalIgnoreCase) &&
                 !text.Contains("- name:", StringComparison.Ordinal)))
            {
                var raw = (result.Combined + Environment.NewLine + result.Error).Trim();
                return (false, "", raw.Length == 0 ? "warpscout не вернул конфиг." : raw);
            }

            return (true, text, text);
        }
        finally
        {
            try { File.Delete(temp); } catch { /* временный файл */ }
        }
    }

    /// <summary>Собирает полный YAML: WARP-прокси + TUN + группа + правила под цепочку с xray.</summary>
    public static string BuildProfile(string proxyBlock, int mixedPort, string? proxyName = null,
        int xraySocksPort = 10808)
    {
        var original = proxyName ?? ExtractProxyName(proxyBlock) ?? "WARP-AWG";
        var block = proxyBlock.TrimEnd();
        if (!block.StartsWith("proxies:", StringComparison.OrdinalIgnoreCase))
            block = "proxies:" + Environment.NewLine + Indent(block);

        // ровно три цели в правилах: DIRECT, AWG (WARP) и AWG-PROXY (цепочка)
        block = block.Replace($"\"{original}\"", "\"AWG\"").Replace($"name: {original}", "name: \"AWG\"");


        var sb = new StringBuilder();
        sb.AppendLine($"mixed-port: {mixedPort}");
        sb.AppendLine("allow-lan: false");
        sb.AppendLine("mode: rule");
        sb.AppendLine("log-level: info");
        sb.AppendLine("find-process-mode: strict");
        sb.AppendLine();
        sb.AppendLine(block);
        sb.AppendLine();
        sb.AppendLine("  # связка AWG -> узел подписки (xray), IP меняется на IP сервера VPN");
        sb.AppendLine("  - name: \"AWG-PROXY\"");
        sb.AppendLine("    type: socks5");
        sb.AppendLine("    server: 127.0.0.1");
        sb.AppendLine($"    port: {xraySocksPort}");
        sb.AppendLine("    udp: true");
        sb.AppendLine();
        sb.AppendLine("tun:");
        sb.AppendLine("  enable: true");
        sb.AppendLine("  stack: mixed");
        sb.AppendLine("  auto-route: true");
        sb.AppendLine("  auto-detect-interface: true");
        sb.AppendLine();

        sb.AppendLine("rules:");
        sb.AppendLine("  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve");
        sb.AppendLine("  - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve");
        sb.AppendLine("  - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve");
        sb.AppendLine("  # egress xray идёт через WARP — иначе цепочка AWG-PROXY не сработает");
        sb.AppendLine("  - PROCESS-NAME,xray.exe,AWG");
        sb.AppendLine("  - PROCESS-NAME,vpnclient_x64.exe,AWG");
        sb.AppendLine("  - MATCH,AWG");
        sb.AppendLine();
        return RulePreset.ApplyToYaml(sb.ToString());
    }

    private static string? ExtractProxyName(string proxyBlock)
    {
        var match = Regex.Match(proxyBlock, @"-\s*name:\s*""?([^""\r\n]+)""?");
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static string Indent(string text) =>
        string.Join(Environment.NewLine, text.Split('\n').Select(l => l.Length == 0 ? l : "  " + l.TrimEnd('\r')));

    private static string? ExtractJson(string output)
    {
        var start = output.IndexOf('{');
        var end = output.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        return output[start..(end + 1)];
    }

    private static List<WarpscoutEndpoint> ParseEndpoints(string json)
    {
        var list = new List<WarpscoutEndpoint>();
        using var document = JsonDocument.Parse(json);

        if (!TryGetEndpointsArray(document.RootElement, out var array)) return list;

        foreach (var item in array.EnumerateArray())
        {
            var endpoint = new WarpscoutEndpoint
            {
                Endpoint = GetString(item, "endpoint") ?? ComposeEndpoint(item) ?? "",
                Node = GetString(item, "node") ?? "",
                SeenAs = GetString(item, "seen_as") ?? "",
                City = GetString(item, "node_city") ?? "",
                PingMs = GetLong(item, "ping_ms"),
                TunPingMs = GetLong(item, "tun_ping_ms"),
                LossPct = GetDouble(item, "loss_pct")
            };

            if (!string.IsNullOrEmpty(endpoint.Endpoint)) list.Add(endpoint);
        }

        return list
            .OrderBy(e => e.TunPingMs ?? long.MaxValue)
            .ThenBy(e => e.LossPct ?? 100)
            .ToList();
    }

    private static bool TryGetEndpointsArray(JsonElement root, out JsonElement array)
    {
        array = default;
        if (root.ValueKind != JsonValueKind.Object) return false;

        // В warpscout 0.17: "working" — все рабочие, "picks" — лучшие по узлам.
        foreach (var preferred in new[] { "working", "picks", "endpoints" })
        {
            foreach (var property in root.EnumerateObject())
            {
                if (!property.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase)) continue;
                if (property.Value.ValueKind != JsonValueKind.Array) continue;
                array = property.Value;
                return true;
            }
        }

        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Array &&
                property.Name.Contains("endpoint", StringComparison.OrdinalIgnoreCase))
            {
                array = property.Value;
                return true;
            }
        }

        return false;
    }

    private static string? ComposeEndpoint(JsonElement item)
    {
        var ip = GetString(item, "ip") ?? GetString(item, "address");
        var port = GetLong(item, "port");
        return ip == null ? null : port is { } p ? $"{ip}:{p}" : ip;
    }

    private static string? GetString(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in item.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            return property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.ToString(),
                _ => null
            };
        }

        return null;
    }

    private static long? GetLong(JsonElement item, string name)
    {
        var text = GetString(item, name);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (long)Math.Round(value)
            : null;
    }

    private static double? GetDouble(JsonElement item, string name)
    {
        var text = GetString(item, name);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static (string ip, int port)? SplitEndpoint(string endpoint)
    {
        var parts = endpoint.Split(':');
        if (parts.Length != 2) return null;
        return int.TryParse(parts[1], out var port) ? (parts[0], port) : null;
    }
}