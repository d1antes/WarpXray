using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WarpXray.Core;

/// <summary>
/// Сборка runtime-конфига Xray из ссылки. Это не «генератор YAML»: готовые YAML-профили
/// используются как есть, а здесь создаётся минимальный JSON, необходимый ядру для запуска
/// одного узла. Файл создаётся во временном каталоге приложения.
/// </summary>
public static class XrayConfigBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Build(NodeInfo node, int socksPort, int httpPort, out List<string> warnings)
    {
        warnings = new List<string>();

        var stream = BuildStream(node, warnings);
        var outbound = BuildOutbound(node, stream);

        var config = new Dictionary<string, object?>
        {
            ["log"] = new Dictionary<string, object?> { ["loglevel"] = "warning", ["error"] = "" },
            ["inbounds"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["tag"] = "socks-in",
                    ["listen"] = "127.0.0.1",
                    ["port"] = socksPort,
                    ["protocol"] = "socks",
                    ["settings"] = new Dictionary<string, object?> { ["auth"] = "noauth", ["udp"] = true },
                    ["sniffing"] = new Dictionary<string, object?>
                    {
                        ["enabled"] = true,
                        ["destOverride"] = new[] { "http", "tls", "quic" }
                    }
                },
                new Dictionary<string, object?>
                {
                    ["tag"] = "http-in",
                    ["listen"] = "127.0.0.1",
                    ["port"] = httpPort,
                    ["protocol"] = "http",
                    ["settings"] = new Dictionary<string, object?> { ["allowTransparent"] = false }
                }
            },
            ["outbounds"] = new List<object?>
            {
                outbound,
                new Dictionary<string, object?> { ["tag"] = "direct", ["protocol"] = "freedom" },
                new Dictionary<string, object?> { ["tag"] = "block", ["protocol"] = "blackhole" }
            },
            ["routing"] = new Dictionary<string, object?>
            {
                ["domainStrategy"] = "IPIfNonMatch",
                ["rules"] = new List<object?>
                {
                    new Dictionary<string, object?>
                    {
                        ["type"] = "field",
                        // Локальные сети и loopback идут напрямую, без обращения к geodata.
                        ["ip"] = new[]
                        {
                            "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12",
                            "192.168.0.0/16", "169.254.0.0/16", "::1/128", "fc00::/7", "fe80::/10"
                        },
                        ["outboundTag"] = "direct"
                    }
                }
            }
        };

        return JsonSerializer.Serialize(config, JsonOptions);
    }

    public static string WriteRuntimeConfig(Profile profile, NodeInfo node, int socksPort, int httpPort, out List<string> warnings)
    {
        var json = Build(node, socksPort, httpPort, out warnings);
        Directory.CreateDirectory(Paths.RuntimeDir);
        var path = Path.Combine(Paths.RuntimeDir, $"uri-{Paths.SafeFileName(profile.Id, "profile")}.json");
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return path;
    }

    private static Dictionary<string, object?> BuildOutbound(NodeInfo node, Dictionary<string, object?> stream)
    {
        switch (node.Protocol)
        {
            case "vless":
            {
                var user = new Dictionary<string, object?>
                {
                    ["id"] = node.Uuid,
                    ["encryption"] = string.IsNullOrEmpty(node.Encryption) ? "none" : node.Encryption
                };
                if (!string.IsNullOrEmpty(node.Flow)) user["flow"] = node.Flow;

                return new Dictionary<string, object?>
                {
                    ["tag"] = "proxy",
                    ["protocol"] = "vless",
                    ["settings"] = new Dictionary<string, object?>
                    {
                        ["vnext"] = new List<object?>
                        {
                            new Dictionary<string, object?>
                            {
                                ["address"] = node.Host,
                                ["port"] = node.Port,
                                ["users"] = new List<object?> { user }
                            }
                        }
                    },
                    ["streamSettings"] = stream
                };
            }

            case "vmess":
                return new Dictionary<string, object?>
                {
                    ["tag"] = "proxy",
                    ["protocol"] = "vmess",
                    ["settings"] = new Dictionary<string, object?>
                    {
                        ["vnext"] = new List<object?>
                        {
                            new Dictionary<string, object?>
                            {
                                ["address"] = node.Host,
                                ["port"] = node.Port,
                                ["users"] = new List<object?>
                                {
                                    new Dictionary<string, object?>
                                    {
                                        ["id"] = node.Uuid,
                                        ["alterId"] = 0,
                                        ["security"] = "auto"
                                    }
                                }
                            }
                        }
                    },
                    ["streamSettings"] = stream
                };

            case "trojan":
                return new Dictionary<string, object?>
                {
                    ["tag"] = "proxy",
                    ["protocol"] = "trojan",
                    ["settings"] = new Dictionary<string, object?>
                    {
                        ["servers"] = new List<object?>
                        {
                            new Dictionary<string, object?>
                            {
                                ["address"] = node.Host,
                                ["port"] = node.Port,
                                ["password"] = node.Password
                            }
                        }
                    },
                    ["streamSettings"] = stream
                };

            case "ss":
                return new Dictionary<string, object?>
                {
                    ["tag"] = "proxy",
                    ["protocol"] = "shadowsocks",
                    ["settings"] = new Dictionary<string, object?>
                    {
                        ["servers"] = new List<object?>
                        {
                            new Dictionary<string, object?>
                            {
                                ["address"] = node.Host,
                                ["port"] = node.Port,
                                ["method"] = node.Method,
                                ["password"] = node.Password
                            }
                        }
                    },
                    ["streamSettings"] = stream
                };

            default:
                throw new NotSupportedException($"Протокол {node.Protocol} не поддерживается Xray-адаптером");
        }
    }

    private static Dictionary<string, object?> BuildStream(NodeInfo node, List<string> warnings)
    {
        var network = string.IsNullOrWhiteSpace(node.Network) ? "tcp" : node.Network;
        var security = string.IsNullOrWhiteSpace(node.Security) ? "none" : node.Security;

        var stream = new Dictionary<string, object?>
        {
            ["network"] = network,
            ["security"] = security
        };

        switch (network)
        {
            case "ws":
                stream["wsSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path,
                    ["headers"] = string.IsNullOrWhiteSpace(node.HostHeader)
                        ? null
                        : new Dictionary<string, object?> { ["Host"] = node.HostHeader }
                };
                break;

            case "grpc":
                stream["grpcSettings"] = new Dictionary<string, object?>
                {
                    ["serviceName"] = node.ServiceName ?? node.Path ?? "",
                    ["multiMode"] = false
                };
                break;

            case "httpupgrade":
                stream["httpupgradeSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path,
                    ["host"] = node.HostHeader ?? ""
                };
                break;

            case "xhttp":
                stream["xhttpSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path,
                    ["host"] = node.HostHeader ?? ""
                };
                break;

            case "kcp":
                stream["kcpSettings"] = new Dictionary<string, object?>
                {
                    ["mtu"] = 1350,
                    ["seed"] = node.Path ?? ""
                };
                break;

            case "tcp":
                break;

            default:
                warnings.Add($"Сеть «{network}» не описана в адаптере — параметры потока не добавлены.");
                break;
        }

        var serverName = node.Sni ?? node.HostHeader;

        if (security == "tls")
        {
            var tls = new Dictionary<string, object?>
            {
                ["serverName"] = serverName ?? "",
                ["allowInsecure"] = false
            };
            if (!string.IsNullOrWhiteSpace(node.Fingerprint)) tls["fingerprint"] = node.Fingerprint;
            if (!string.IsNullOrWhiteSpace(node.Alpn))
                tls["alpn"] = node.Alpn!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            stream["tlsSettings"] = tls;
        }
        else if (security == "reality")
        {
            stream["realitySettings"] = new Dictionary<string, object?>
            {
                ["serverName"] = serverName ?? "",
                ["fingerprint"] = node.Fingerprint ?? "chrome",
                ["publicKey"] = node.PublicKey ?? "",
                ["shortId"] = node.ShortId ?? "",
                ["spiderX"] = node.SpiderX ?? "/"
            };
        }
        else if (security != "none")
        {
            warnings.Add($"Тип безопасности «{security}» не поддержан адаптером, используется без TLS.");
            stream["security"] = "none";
        }

        return stream;
    }
}