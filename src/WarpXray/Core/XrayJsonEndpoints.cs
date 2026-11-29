using System.Text.Json;

namespace WarpXray.Core;

/// <summary>Извлекает адреса серверов из готового Xray JSON (для пинга и отображения).</summary>
public static class XrayJsonEndpoints
{
    public static List<OutboundInfo> Parse(string json)
    {
        var result = new List<OutboundInfo>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("outbounds", out var outbounds) ||
                outbounds.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var outbound in outbounds.EnumerateArray())
            {
                var protocol = outbound.TryGetProperty("protocol", out var p) ? p.GetString() ?? "" : "";
                var tag = outbound.TryGetProperty("tag", out var t) ? t.GetString() ?? protocol : protocol;

                if (protocol is not ("vless" or "vmess" or "trojan" or "shadowsocks" or "socks" or "http"))
                    continue;

                if (!outbound.TryGetProperty("settings", out var settings) ||
                    settings.ValueKind != JsonValueKind.Object)
                    continue;

                if (settings.TryGetProperty("vnext", out var vnext) && vnext.ValueKind == JsonValueKind.Array)
                {
                    foreach (var server in vnext.EnumerateArray())
                    {
                        var address = server.TryGetProperty("address", out var a) ? a.GetString() ?? "" : "";
                        var port = server.TryGetProperty("port", out var pt) && pt.TryGetInt32(out var value) ? value : 0;
                        if (address.Length == 0) continue;

                        result.Add(new OutboundInfo
                        {
                            Name = tag,
                            Type = protocol,
                            Server = address,
                            Port = port,
                            Order = result.Count
                        });
                    }
                }

                if (settings.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var server in servers.EnumerateArray())
                    {
                        var address = server.TryGetProperty("address", out var a) ? a.GetString() ?? "" : "";
                        var port = server.TryGetProperty("port", out var pt) && pt.TryGetInt32(out var value) ? value : 0;
                        if (address.Length == 0) continue;

                        result.Add(new OutboundInfo
                        {
                            Name = tag,
                            Type = protocol == "shadowsocks" ? "ss" : protocol,
                            Server = address,
                            Port = port,
                            Order = result.Count
                        });
                    }
                }
            }
        }
        catch
        {
            // некорректный JSON — вернём то, что успели прочитать
        }

        return result;
    }
}