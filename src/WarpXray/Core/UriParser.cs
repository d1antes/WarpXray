using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WarpXray.Core;

public sealed class NodeInfo : ObservableObject
{
    public string Protocol { get; set; } = "";
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Uuid { get; set; } = "";
    public string Password { get; set; } = "";
    public string Method { get; set; } = "";
    public string Security { get; set; } = "none";
    public string Network { get; set; } = "tcp";
    public string? Sni { get; set; }
    public string? Path { get; set; }
    public string? HostHeader { get; set; }
    public string? ServiceName { get; set; }
    public string? Flow { get; set; }
    public string? Fingerprint { get; set; }
    public string? PublicKey { get; set; }
    public string? ShortId { get; set; }
    public string? SpiderX { get; set; }
    public string? Alpn { get; set; }
    public string? Encryption { get; set; }
    public string Raw { get; set; } = "";

    /// <summary>Последний замер пинга в памяти (в файл подписки не пишется).</summary>
    private long? _pingMs;
    private string _pingText = "—";

    [JsonIgnore]
    public long? PingMs
    {
        get => _pingMs;
        set
        {
            if (Set(ref _pingMs, value)) OnPropertyChanged(nameof(PingOk));
        }
    }

    [JsonIgnore] public string PingText { get => _pingText; set => Set(ref _pingText, value); }

    [JsonIgnore] public bool PingOk => _pingMs.HasValue;

    /// <summary>ISO-код страны из имени узла (флажок в списке серверов).</summary>
    [JsonIgnore] public string CountryCode => CountryFlags.Detect(Name);

    [JsonIgnore] public System.Windows.Media.Imaging.BitmapSource? FlagImage => CountryFlags.Get(CountryCode);

    [JsonIgnore] public string CountryText => string.IsNullOrEmpty(CountryCode) ? "" : CountryCode;

    public string Summary => $"{Protocol.ToUpperInvariant()} {Host}:{Port}" +
                             (Security is "tls" or "reality" ? $" · {Security}" : "");

    public string Detail
    {
        get
        {
            var parts = new List<string> { $"{Protocol} → {Host}:{Port}" };
            if (!string.IsNullOrEmpty(Network)) parts.Add($"сеть: {Network}");
            if (Security != "none") parts.Add($"безопасность: {Security}");
            if (!string.IsNullOrEmpty(Sni)) parts.Add($"SNI: {Sni}");
            if (!string.IsNullOrEmpty(Path)) parts.Add($"path: {Path}");
            if (!string.IsNullOrEmpty(Flow)) parts.Add($"flow: {Flow}");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>Разбор ссылок Xray (vless/vmess/trojan/ss) без внешних библиотек.</summary>
public static class UriParser
{
    public static readonly string[] SupportedSchemes = { "vless", "vmess", "trojan", "ss" };

    public static bool TryParse(string? text, out NodeInfo node, out string error)
    {
        node = new NodeInfo();
        error = "";

        var raw = (text ?? "").Trim();
        if (raw.Length == 0)
        {
            error = "Пустая ссылка";
            return false;
        }

        var newline = raw.IndexOfAny(new[] { '\r', '\n' });
        if (newline > 0) raw = raw[..newline].Trim();

        if (!raw.Contains("://", StringComparison.Ordinal))
        {
            var decoded = TryBase64(raw);
            if (decoded != null && decoded.Contains("://", StringComparison.Ordinal))
                raw = decoded.Split('\n')[0].Trim();
            else
            {
                error = "Строка не похожа на ссылку Xray (нет схемы://)";
                return false;
            }
        }

        var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
        var scheme = raw[..schemeEnd].ToLowerInvariant();
        var body = raw[(schemeEnd + 3)..];

        bool ok = scheme switch
        {
            "vless" => ParseStandard(raw, body, "vless", out node, out error),
            "trojan" => ParseStandard(raw, body, "trojan", out node, out error),
            "ss" => ParseSs(raw, body, out node, out error),
            "vmess" => ParseVmess(raw, body, out node, out error),
            _ => Fail(out node, out error,
                $"Схема «{scheme}» не поддерживается. Доступны: vless, vmess, trojan, ss. " +
                "Для других протоколов используйте готовый YAML/JSON-профиль.")
        };

        if (!ok) return false;

        if (string.IsNullOrWhiteSpace(node.Host))
        {
            error = "Не указан адрес сервера";
            return false;
        }

        if (node.Port is < 1 or > 65535)
        {
            error = $"Некорректный порт: {node.Port}";
            return false;
        }

        node.Raw = raw;
        if (string.IsNullOrWhiteSpace(node.Name)) node.Name = $"{node.Host}:{node.Port}";
        return true;
    }

    public static List<NodeInfo> ParseMany(string? text, out List<string> errors)
    {
        errors = new List<string>();
        var nodes = new List<NodeInfo>();
        if (string.IsNullOrWhiteSpace(text)) return nodes;

        var content = text.Trim();
        if (!content.Contains("://", StringComparison.Ordinal))
        {
            var decoded = TryBase64(content);
            if (decoded != null) content = decoded;
        }

        foreach (var line in content.Replace("\r\n", "\n").Split('\n'))
        {
            var item = line.Trim();
            if (item.Length == 0 || item.StartsWith('#') || item.StartsWith("//")) continue;
            if (TryParse(item, out var node, out var error)) nodes.Add(node);
            else errors.Add($"{Trim(item, 60)}: {error}");
        }

        return nodes;
    }

    private static bool ParseStandard(string raw, string body, string protocol, out NodeInfo node, out string error)
    {
        node = new NodeInfo { Protocol = protocol, Raw = raw };
        error = "";

        var fragment = "";
        var hash = body.IndexOf('#');
        if (hash >= 0)
        {
            fragment = Unescape(body[(hash + 1)..]);
            body = body[..hash];
        }

        var query = "";
        var q = body.IndexOf('?');
        if (q >= 0)
        {
            query = body[(q + 1)..];
            body = body[..q];
        }

        var at = body.LastIndexOf('@');
        if (at < 0) return Fail(out node, out error, "В ссылке нет пользователя (uuid/пароль) перед @");

        var userInfo = Unescape(body[..at]);
        var hostPort = body[(at + 1)..];

        if (!SplitHostPort(hostPort, out var host, out var port, out var hostError))
            return Fail(out node, out error, hostError);

        var parameters = ParseQuery(query);

        node.Host = host;
        node.Port = port;
        node.Name = string.IsNullOrWhiteSpace(fragment) ? $"{host}:{port}" : fragment;

        if (protocol == "vless")
        {
            node.Uuid = userInfo;
            if (!Guid.TryParse(node.Uuid, out _))
                return Fail(out node, out error, "UUID в ссылке vless некорректен");

            node.Encryption = Get(parameters, "encryption") ?? "none";
            node.Flow = NullIfEmpty(Get(parameters, "flow"));
        }
        else
        {
            node.Password = userInfo;
            if (string.IsNullOrEmpty(node.Password))
                return Fail(out node, out error, "В ссылке trojan нет пароля");
        }

        node.Security = (Get(parameters, "security") ?? (protocol == "trojan" ? "tls" : "none")).ToLowerInvariant();
        node.Network = (Get(parameters, "type") ?? "tcp").ToLowerInvariant();
        node.Sni = NullIfEmpty(Get(parameters, "sni")) ?? NullIfEmpty(Get(parameters, "peer"));
        node.Path = NullIfEmpty(Get(parameters, "path"));
        node.HostHeader = NullIfEmpty(Get(parameters, "host"));
        node.ServiceName = NullIfEmpty(Get(parameters, "serviceName"));
        node.Fingerprint = NullIfEmpty(Get(parameters, "fp"));
        node.PublicKey = NullIfEmpty(Get(parameters, "pbk"));
        node.ShortId = NullIfEmpty(Get(parameters, "sid"));
        node.SpiderX = NullIfEmpty(Get(parameters, "spx"));
        node.Alpn = NullIfEmpty(Get(parameters, "alpn"));

        if (node.Security == "reality" && string.IsNullOrEmpty(node.PublicKey))
            return Fail(out node, out error, "Для reality нужен параметр pbk (публичный ключ)");

        return true;
    }

    private static bool ParseVmess(string raw, string body, out NodeInfo node, out string error)
    {
        node = new NodeInfo { Protocol = "vmess", Raw = raw };
        error = "";

        var hash = body.IndexOf('#');
        if (hash >= 0) body = body[..hash];

        var json = TryBase64(body);
        if (json == null) return Fail(out node, out error, "vmess: содержимое не является base64");

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string Str(string name) =>
                root.TryGetProperty(name, out var v)
                    ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString())
                    : "";

            node.Host = Str("add");
            node.Uuid = Str("id");
            node.Name = Str("ps");
            node.Network = string.IsNullOrWhiteSpace(Str("net")) ? "tcp" : Str("net");
            node.Path = NullIfEmpty(Str("path"));
            node.HostHeader = NullIfEmpty(Str("host"));
            node.Sni = NullIfEmpty(Str("sni"));
            node.Fingerprint = NullIfEmpty(Str("fp"));
            node.Alpn = NullIfEmpty(Str("alpn"));
            node.Security = Str("tls").Equals("tls", StringComparison.OrdinalIgnoreCase) ? "tls" : "none";

            var portText = Str("port");
            if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
                return Fail(out node, out error, "vmess: некорректный порт");

            node.Port = port;
            if (string.IsNullOrWhiteSpace(node.Uuid) || !Guid.TryParse(node.Uuid, out _))
                return Fail(out node, out error, "vmess: некорректный UUID");
        }
        catch (Exception ex)
        {
            return Fail(out node, out error, $"vmess: не удалось разобрать JSON ({ex.Message})");
        }

        if (string.IsNullOrWhiteSpace(node.Name)) node.Name = $"{node.Host}:{node.Port}";
        return true;
    }

    private static bool ParseSs(string raw, string body, out NodeInfo node, out string error)
    {
        node = new NodeInfo { Protocol = "ss", Raw = raw };
        error = "";

        var fragment = "";
        var hash = body.IndexOf('#');
        if (hash >= 0)
        {
            fragment = Unescape(body[(hash + 1)..]);
            body = body[..hash];
        }

        var query = "";
        var q = body.IndexOf('?');
        if (q >= 0)
        {
            query = body[(q + 1)..];
            body = body[..q];
        }

        // Устаревший формат: ss://base64(method:password@host:port)
        if (!body.Contains('@'))
        {
            var decoded = TryBase64(body);
            if (decoded == null) return Fail(out node, out error, "ss: не удалось декодировать ссылку");
            body = decoded.Trim();
        }

        var at = body.LastIndexOf('@');
        if (at < 0) return Fail(out node, out error, "ss: нет разделителя @");

        var userInfo = body[..at];
        var hostPort = body[(at + 1)..];

        var decodedUser = userInfo.Contains(':') ? Unescape(userInfo) : TryBase64(userInfo) ?? Unescape(userInfo);
        var colon = decodedUser.IndexOf(':');
        if (colon <= 0) return Fail(out node, out error, "ss: нет метода или пароля");

        node.Method = decodedUser[..colon];
        node.Password = decodedUser[(colon + 1)..];
        node.Security = "none";

        if (!SplitHostPort(hostPort, out var host, out var port, out var hostError))
            return Fail(out node, out error, hostError);

        node.Host = host;
        node.Port = port;
        node.Name = string.IsNullOrWhiteSpace(fragment) ? $"{host}:{port}" : fragment;

        var parameters = ParseQuery(query);
        node.Path = NullIfEmpty(Get(parameters, "plugin"));
        return true;
    }

    private static bool SplitHostPort(string hostPort, out string host, out int port, out string error)
    {
        host = "";
        port = 0;
        error = "";

        hostPort = hostPort.Trim().TrimEnd('/');
        if (hostPort.Length == 0)
        {
            error = "Пустой адрес сервера";
            return false;
        }

        string portText;
        if (hostPort.StartsWith('['))
        {
            var close = hostPort.IndexOf(']');
            if (close < 0)
            {
                error = "Некорректный IPv6-адрес";
                return false;
            }
            host = hostPort[1..close];
            portText = hostPort.Length > close + 1 && hostPort[close + 1] == ':'
                ? hostPort[(close + 2)..]
                : "";
        }
        else
        {
            var colon = hostPort.LastIndexOf(':');
            if (colon < 0)
            {
                error = "Не указан порт";
                return false;
            }
            host = hostPort[..colon];
            portText = hostPort[(colon + 1)..];
        }

        if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
        {
            error = "Порт не является числом";
            return false;
        }

        return true;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query)) return result;

        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq < 0)
            {
                result[Unescape(part)] = "";
                continue;
            }
            result[Unescape(part[..eq])] = Unescape(part[(eq + 1)..]);
        }
        return result;
    }

    private static string? Get(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Unescape(string value)
    {
        try { return Uri.UnescapeDataString(value); }
        catch { return value; }
    }

    public static string? TryBase64(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim().Replace('-', '+').Replace('_', '/');
        s = s.Replace("\r", "").Replace("\n", "");
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: return null;
        }

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(s));
        }
        catch
        {
            return null;
        }
    }

    private static bool Fail(out NodeInfo node, out string error, string message)
    {
        node = new NodeInfo();
        error = message;
        return false;
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}