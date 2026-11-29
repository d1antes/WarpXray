using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;

namespace WarpXray.Core;

public sealed class WarpPingResult
{
    public bool Ok { get; init; }
    public long? Ms { get; init; }
    public bool ViaTunnel { get; init; }
    public string Host { get; init; } = "";

    /// <summary>Одна готовая фраза для карточки WARP-конфига.</summary>
    public string Text { get; init; } = "";
}

/// <summary>
/// Пинг WARP-конфига одной строкой. Когда WARP поднят — реальная задержка через туннель
/// (HTTP generate_204 через mixed-port mihomo), иначе ICMP до точки входа из конфига.
/// </summary>
public static class WarpPingService
{
    public static async Task<WarpPingResult> ProbeAsync(AppState state, Profile? yaml, CancellationToken ct = default)
    {
        if (yaml == null || !File.Exists(yaml.FullPath))
            return new WarpPingResult { Text = "Пинг WARP: конфиг не создан" };

        string text;
        try
        {
            text = await File.ReadAllTextAsync(yaml.FullPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new WarpPingResult { Text = "Пинг WARP: файл не читается — " + ex.Message };
        }

        var endpoint = EntryPoint(text);

        // 1. WARP запущен — меряем то, что реально идёт через туннель.
        if (state.Runner.State == CoreState.Running)
        {
            var port = MihomoConfig.Analyze(text).MixedPort ?? state.Runner.ProbePort;
            if (port is > 0 and <= 65535)
            {
                var (ms, answered, sent) = await TunnelAsync(port, ct).ConfigureAwait(false);
                if (answered > 0)
                {
                    var loss = sent > 0 ? (sent - answered) * 100 / sent : 0;
                    return new WarpPingResult
                    {
                        Ok = true,
                        Ms = ms,
                        ViaTunnel = true,
                        Host = endpoint?.host ?? "",
                        Text = $"Пинг WARP: {ms} мс · через WARP" + (loss > 0 ? $", потери {loss}%" : "")
                    };
                }

                return new WarpPingResult
                {
                    Ok = false,
                    ViaTunnel = true,
                    Host = endpoint?.host ?? "",
                    Text = "Пинг WARP: WARP запущен, но ответа через туннель нет"
                };
            }
        }

        // 2. WARP не запущен — задержка до точки входа (ICMP, для UDP это единственный доступный замер).
        if (endpoint is not { } ep)
            return new WarpPingResult { Text = "Пинг WARP: точка входа не найдена в конфиге" };

        var (rtt, replies) = await IcmpAsync(ep.host, ct).ConfigureAwait(false);
        if (replies > 0)
            return new WarpPingResult
            {
                Ok = true,
                Ms = rtt,
                Host = ep.host,
                Text = $"Пинг WARP: {rtt} мс · до {ep.host}:{ep.port}"
            };

        return new WarpPingResult
        {
            Ok = false,
            Host = ep.host,
            Text = $"Пинг WARP: нет ответа от {ep.host} (UDP, ICMP закрыт)"
        };
    }

    /// <summary>Точка входа WARP из YAML: server/port прокси типа wireguard (в т.ч. внутри peers).</summary>
    public static (string host, int port)? EntryPoint(string yaml)
    {
        var lines = yaml.Split('\n');
        var typeLine = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!line.Contains("type:", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Contains("wireguard", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("amnezia", StringComparison.OrdinalIgnoreCase))
            {
                typeLine = i;
                break;
            }
        }

        if (typeLine < 0) return null;

        var from = typeLine;
        for (var i = typeLine; i >= 0; i--)
        {
            if (lines[i].TrimStart().StartsWith("- name:", StringComparison.Ordinal))
            {
                from = i;
                break;
            }
        }

        var to = lines.Length;
        for (var i = typeLine + 1; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("- name:", StringComparison.Ordinal) ||
                trimmed.StartsWith("tun:", StringComparison.Ordinal) ||
                trimmed.StartsWith("rules:", StringComparison.Ordinal) ||
                trimmed.StartsWith("proxy-groups:", StringComparison.Ordinal))
            {
                to = i;
                break;
            }
        }

        string? host = null;
        var port = 0;

        for (var i = from; i < to; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("- ", StringComparison.Ordinal)) line = line[2..].TrimStart();

            if (host == null && line.StartsWith("server:", StringComparison.OrdinalIgnoreCase))
                host = Value(line, "server:");
            if (port == 0 && line.StartsWith("port:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(Value(line, "port:"), out var parsed))
                port = parsed;
        }

        return string.IsNullOrWhiteSpace(host) ? null : (host!, port);
    }

    private static string Value(string line, string key)
    {
        var value = line[key.Length..].Trim().Trim('"', '\'').Trim();
        var comment = value.IndexOf(" #", StringComparison.Ordinal);
        return comment > 0 ? value[..comment].Trim() : value;
    }

    private static async Task<(long ms, int answered, int sent)> TunnelAsync(int port, CancellationToken ct)
    {
        var rtts = new List<long>();
        const int attempts = 3;

        for (var i = 0; i < attempts; i++)
        {
            if (ct.IsCancellationRequested) break;
            var watch = Stopwatch.StartNew();
            try
            {
                using var handler = new SocketsHttpHandler
                {
                    Proxy = new WebProxy($"socks5://127.0.0.1:{port}"),
                    ConnectTimeout = TimeSpan.FromSeconds(4),
                    UseProxy = true
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };

                using var response = await client
                    .GetAsync("http://cp.cloudflare.com/generate_204", ct)
                    .ConfigureAwait(false);

                watch.Stop();
                if (response.IsSuccessStatusCode) rtts.Add(watch.ElapsedMilliseconds);
            }
            catch
            {
                watch.Stop();
            }

            if (i < attempts - 1) await Task.Delay(120, CancellationToken.None).ConfigureAwait(false);
        }

        return (rtts.Count > 0 ? (long)Math.Round(rtts.Average()) : 0, rtts.Count, attempts);
    }

    private static async Task<(long ms, int replies)> IcmpAsync(string host, CancellationToken ct)
    {
        var rtts = new List<long>();
        const int attempts = 2;

        try
        {
            using var ping = new Ping();
            for (var i = 0; i < attempts; i++)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var reply = await ping.SendPingAsync(host, 900).ConfigureAwait(false);
                    if (reply.Status == IPStatus.Success) rtts.Add(reply.RoundtripTime);
                }
                catch
                {
                    // ICMP может быть запрещён политикой — это не приговор для UDP
                }

                if (i < attempts - 1) await Task.Delay(80, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            // ICMP недоступен
        }

        return (rtts.Count > 0 ? (long)Math.Round(rtts.Average()) : 0, rtts.Count);
    }
}