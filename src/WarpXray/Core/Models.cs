using System.Text.Json.Serialization;

namespace WarpXray.Core;

public enum ProfileKind
{
    MihomoYaml,
    XrayJson,
    XrayUri,
    AwgConf,
    Subscription
}

/// <summary>
/// Профиль — единица конфигурации. Для файловых профилей копия лежит в каталоге приложения,
/// исходный файл пользователя не изменяется.
/// </summary>
public sealed class Profile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";
    public ProfileKind Kind { get; set; }
    public string Source { get; set; } = "";
    public string? FileName { get; set; }
    public string? Group { get; set; }
    public string? Notes { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Protocol { get; set; } = "";
    public int NodeCount { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public string? LastCheckText { get; set; }
    public bool LastCheckOk { get; set; }

    [JsonIgnore]
    public string FullPath => string.IsNullOrEmpty(FileName) ? "" : Path.Combine(Paths.ConfigsDir, FileName);

    [JsonIgnore]
    public bool CanRun => Kind != ProfileKind.Subscription;

    [JsonIgnore]
    public string KindName => Kind switch
    {
        ProfileKind.MihomoYaml => "Mihomo YAML",
        ProfileKind.XrayJson => "Xray JSON",
        ProfileKind.XrayUri => "Ссылка Xray",
        ProfileKind.AwgConf => "AWG/WARP .conf",
        ProfileKind.Subscription => "Подписка",
        _ => "?"
    };

    [JsonIgnore]
    public string Subtitle
    {
        get
        {
            return Kind switch
            {
                ProfileKind.MihomoYaml or ProfileKind.XrayJson or ProfileKind.AwgConf =>
                    string.IsNullOrEmpty(FileName) ? "файл не задан" : FileName!,
                ProfileKind.XrayUri => $"{Protocol.ToUpperInvariant()} · {Host}:{Port}",
                ProfileKind.Subscription => $"{NodeCount} узлов",
                _ => ""
            };
        }
    }

    [JsonIgnore]
    public string AddedText => AddedAt.ToString("dd.MM.yyyy HH:mm");

    [JsonIgnore]
    public string UpdatedText => UpdatedAt.ToString("dd.MM HH:mm");

    [JsonIgnore]
    public string CheckText => LastCheckText ?? "не проверялся";

    /// <summary>Строка под именем подписки в списке слева: узлов и время последнего обновления.</summary>
    [JsonIgnore]
    public string SubMeta => NodeCount > 0 ? $"{NodeCount} узлов · {UpdatedText}" : "не обновлена";

    [JsonIgnore]
    public bool SubOk => LastCheckOk && NodeCount > 0;

    /// <summary>Обновление уже пытались сделать и оно не удалось (красная строка в списке).</summary>
    [JsonIgnore]
    public bool SubFailed => !LastCheckOk && !string.IsNullOrWhiteSpace(LastCheckText) &&
                             !LastCheckText.Equals("не обновлялась", StringComparison.Ordinal);
}

/// <summary>Элемент выпадающего списка профилей (резервный профиль, выбор конфигурации).</summary>
public sealed class ChainChoice
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

public sealed class AppSettings
{
    public string MihomoPath { get; set; } = "";
    public string XrayPath { get; set; } = "";
    public string AwgPath { get; set; } = "";
    public string WarpscoutPath { get; set; } = "";

    /// <summary>Транспорт WARP для генератора: awg (AmneziaWG), awg31 (AmneziaWG 3.1) или masque.</summary>
    public string WarpProto { get; set; } = "awg";

    /// <summary>Если дефолтные параметры обфускации не проходят — подобрать рабочие через find-junk.</summary>
    public bool WarpJunkAuto { get; set; } = true;

    /// <summary>Найденные warpscout параметры обфускации (0 — не подбирались, работают дефолты).</summary>
    public int WarpJunkJc { get; set; }
    public int WarpJunkMin { get; set; }
    public int WarpJunkMax { get; set; }
    public string WarpJunkI1 { get; set; } = "";

    public int XraySocksPort { get; set; } = 10808;
    public int XrayHttpPort { get; set; } = 10809;

    public string SubscriptionUserAgent { get; set; } = "WarpXray/0.9 (Windows)";

    /// <summary>StopChain — остановить цепочку; Fallback — перейти на резервный профиль.</summary>
    public string FailurePolicy { get; set; } = "StopChain";
    public string? FallbackProfileId { get; set; }
    public bool KillSwitch { get; set; }

    public bool AutoStart { get; set; }

    /// <summary>При закрытии/сворачивании прятать окно в трей, а не завершать приложение.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>При запуске спрашивать про права администратора — иначе TUN не работает.</summary>
    public bool AutoRequestAdmin { get; set; } = true;

    public string? LastProfileId { get; set; }
    public string? LastYamlProfileId { get; set; }

    public bool ChainEnabled { get; set; }
    public string? ChainProfileId { get; set; }

    public bool AutoCheckCoreUpdates { get; set; } = true;
    public bool AutoInstallCoreUpdates { get; set; }
    public DateTime? LastCoreUpdateCheck { get; set; }

    /// <summary>Автообновление подписок (как в обычных VPN-клиентах).</summary>
    public bool AutoUpdateSubscriptions { get; set; } = true;
    public int SubscriptionUpdateMinutes { get; set; } = 60;
    public DateTime? LastSubscriptionUpdate { get; set; }

    /// <summary>Узел, который подключает большая кнопка (хранится как исходная ссылка).</summary>
    public string? LastNodeRaw { get; set; }

    /// <summary>Режим «без WARP»: поднимается только узел на xray (socks), без TUN.</summary>
    public bool NodeOnlyMode { get; set; }

    public bool FirstRun { get; set; } = true;
}

public sealed class AppStateFile
{
    public AppSettings Settings { get; set; } = new();
    public List<Profile> Profiles { get; set; } = new();
}

public sealed class RuleEntry
{
    public int Index { get; set; }
    public string Type { get; set; } = "";
    public string Value { get; set; } = "";
    public string Target { get; set; } = "";
    public string Raw { get; set; } = "";

    [JsonIgnore] public string IndexText => Index.ToString();
    [JsonIgnore] public bool IsMatch => Type.Equals("MATCH", StringComparison.OrdinalIgnoreCase);
}

public sealed class OutboundInfo
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Server { get; set; } = "";
    public int Port { get; set; }
    public string? DialerProxy { get; set; }
    public bool HasAmnezia { get; set; }
    public bool HasUdp { get; set; }
    public int Order { get; set; }
    public string PingText { get; set; } = "—";

    [JsonIgnore] public string Endpoint => string.IsNullOrEmpty(Server) ? "—" : $"{Server}:{Port}";
    [JsonIgnore] public string DialerText => string.IsNullOrEmpty(DialerProxy) ? "—" : DialerProxy!;
    [JsonIgnore] public string Flags => HasAmnezia ? "AWG" : (Type.Contains("wireguard", StringComparison.OrdinalIgnoreCase) ? "WG" : "");
}

public sealed class ChainAnalysis
{
    public bool Parsed { get; set; }
    public bool HasChain { get; set; }
    public string? Mode { get; set; }
    public string? TransportName { get; set; }
    public string TransportType { get; set; } = "";
    public string? EndpointName { get; set; }
    public string EndpointType { get; set; } = "";
    public string RouteText { get; set; } = "Маршрут не определён";
    public List<OutboundInfo> Outbounds { get; } = new();
    public List<string> GroupNames { get; } = new();
    public List<RuleEntry> Rules { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> ChainPath { get; } = new();

    public bool TunEnabled { get; set; }
    public string TunStack { get; set; } = "";
    public string TunDevice { get; set; } = "";
    public bool DnsEnabled { get; set; }
    public List<string> Nameservers { get; } = new();
    public int? MixedPort { get; set; }
    public int? SocksPort { get; set; }
    public int? HttpPort { get; set; }
    public int? Port { get; set; }
    public string? ExternalController { get; set; }

    public int? PrimaryPort => MixedPort ?? SocksPort ?? Port;
    public string PortsText
    {
        get
        {
            var parts = new List<string>();
            if (MixedPort is > 0) parts.Add($"mixed {MixedPort}");
            if (SocksPort is > 0) parts.Add($"socks {SocksPort}");
            if (HttpPort is > 0) parts.Add($"http {HttpPort}");
            if (Port is > 0) parts.Add($"port {Port}");
            return parts.Count == 0 ? "не заданы" : string.Join(", ", parts);
        }
    }

    public string ChainPathText => ChainPath.Count == 0 ? "—" : string.Join(" → ", ChainPath);
}

public sealed class LogEntry
{
    public DateTime Time { get; init; }
    public string Level { get; init; } = "INFO";
    public string Source { get; init; } = "";
    public string Message { get; init; } = "";

    public string TimeText => Time.ToString("HH:mm:ss");
    public string Line => $"{TimeText}  {Message}";
    public string Full => $"{TimeText} [{Level}] {Source}: {Message}";
}

public sealed class DiagnosticsResult
{
    public string Title { get; set; } = "";
    public string Status { get; set; } = "INFO"; // OK | WARN | ERR | INFO
    public string Summary { get; set; } = "";
    public string Details { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;

    public string StatusText => Status switch
    {
        "OK" => "OK",
        "WARN" => "ВНИМАНИЕ",
        "ERR" => "ОШИБКА",
        _ => "ИНФО"
    };
}

public sealed class ListenerInfo
{
    public string LocalAddress { get; set; } = "";
    public int LocalPort { get; set; }
    public string State { get; set; } = "";
    public int OwningProcess { get; set; }
    public string ProcessName { get; set; } = "";
    public string ProcessPath { get; set; } = "";
}

public sealed class ConnectionInfo
{
    public string LocalAddress { get; set; } = "";
    public int LocalPort { get; set; }
    public string RemoteAddress { get; set; } = "";
    public int RemotePort { get; set; }
    public string State { get; set; } = "";
    public int OwningProcess { get; set; }
}

public sealed class AdapterInfo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Speed { get; set; } = "";
    public bool IsTunLike { get; set; }
}

public sealed class IpConfigInfo
{
    public string Alias { get; set; } = "";
    public string Addresses { get; set; } = "";
    public string Gateways { get; set; } = "";
    public string Dns { get; set; } = "";
}

public sealed class RouteInfo
{
    public string Destination { get; set; } = "";
    public string NextHop { get; set; } = "";
    public string Interface { get; set; } = "";
    public int Metric { get; set; }
}