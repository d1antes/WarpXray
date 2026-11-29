using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace WarpXray.Core;

public sealed class PingResult
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Type { get; set; } = "";

    public string? Address { get; set; }
    public bool DnsOk { get; set; }
    public long DnsMs { get; set; }

    public int Sent { get; set; }
    public int Received { get; set; }
    public long MinMs { get; set; }
    public long MaxMs { get; set; }
    public long AvgMs { get; set; }

    public bool TcpApplicable { get; set; }
    public bool TcpOk { get; set; }
    public int TcpSent { get; set; }
    public int TcpReceived { get; set; }
    public long? TcpMs { get; set; }

    public string Verdict { get; set; } = "";
    public string Status { get; set; } = "INFO"; // OK | WARN | ERR
    public string? Error { get; set; }

    public double LossPercent => Sent == 0 ? 100 : (Sent - Received) * 100.0 / Sent;
    public double TcpLossPercent => TcpSent == 0 ? 100 : (TcpSent - TcpReceived) * 100.0 / TcpSent;

    public string TransportText
    {
        get
        {
            var type = string.IsNullOrWhiteSpace(Type) ? "тип не указан" : Type;
            return IsUdp ? $"{type}/UDP" : $"{type}/TCP";
        }
    }

    public bool IsUdp => Type is "wireguard" or "masque" or "hysteria" or "hysteria2" or "tuic";

    /// <summary>Лучшая доступная задержка: ICMP, иначе TCP. null — узел не ответил.</summary>
    public long? BestMs => Received > 0 ? AvgMs : TcpOk ? TcpMs : null;

    public string ShortLatency => Received > 0
        ? $"{AvgMs} мс"
        : TcpOk ? $"{TcpMs} мс TCP" : DnsOk ? "нет ответа" : "DNS?";

    public string ShortText
    {
        get
        {
            if (Received > 0) return $"{AvgMs} мс";
            if (TcpOk) return $"{TcpMs} мс TCP";
            if (!DnsOk) return "DNS?";
            return "нет ответа";
        }
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Name} — {Host}:{Port} ({TransportText})");

        if (!DnsOk)
        {
            sb.AppendLine($"  DNS: не разрешается{(Error != null ? " — " + Error : "")}");
            sb.AppendLine($"  Итог: {Verdict}");
            return sb.ToString();
        }

        sb.AppendLine($"  IP: {Address} · DNS {DnsMs} мс");

        if (Received > 0)
            sb.AppendLine($"  ICMP: {Received}/{Sent}, потери {LossPercent:0}%, avg {AvgMs} мс (min {MinMs} / max {MaxMs})");
        else
            sb.AppendLine($"  ICMP: 0/{Sent}, ответа нет");

        if (TcpApplicable)
        {
            sb.AppendLine(TcpOk
                ? $"  TCP: {TcpReceived}/{TcpSent}, avg {TcpMs} мс"
                : $"  TCP: 0/{TcpSent}, порт не отвечает");
        }
        else
        {
            sb.AppendLine("  TCP: не применимо (UDP/QUIC)");
        }

        sb.AppendLine($"  Итог: {Verdict}");
        return sb.ToString();
    }
}

/// <summary>Задержка до endpoint из конфигурации: DNS, ICMP, TCP. Для UDP честно помечается, что TCP неприменим.</summary>
public static class PingService
{
    public static async Task<PingResult> ProbeAsync(OutboundInfo outbound, int attempts = 3,
        int icmpTimeoutMs = 1500, int tcpTimeoutMs = 2500)
    {
        var result = new PingResult
        {
            Name = string.IsNullOrWhiteSpace(outbound.Name) ? "endpoint" : outbound.Name,
            Host = outbound.Server,
            Port = outbound.Port,
            Type = outbound.Type ?? ""
        };

        if (string.IsNullOrWhiteSpace(result.Host))
        {
            result.Verdict = "адрес не задан";
            result.Status = "ERR";
            return result;
        }

        // --- DNS ---
        var watch = Stopwatch.StartNew();
        try
        {
            if (IPAddress.TryParse(result.Host, out var literal))
            {
                result.Address = literal.ToString();
                result.DnsOk = true;
                result.DnsMs = 0;
            }
            else
            {
                var addresses = await Dns.GetHostAddressesAsync(result.Host).ConfigureAwait(false);
                var preferred = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                                ?? addresses.FirstOrDefault();
                result.Address = preferred?.ToString();
                result.DnsOk = preferred != null;
                result.DnsMs = watch.ElapsedMilliseconds;
            }
        }
        catch (Exception ex)
        {
            result.DnsOk = false;
            result.DnsMs = watch.ElapsedMilliseconds;
            result.Error = ex.Message;
        }

        if (!result.DnsOk)
        {
            result.Verdict = "DNS не разрешается";
            result.Status = "ERR";
            return result;
        }

        // --- ICMP ---
        var rtts = new List<long>();
        try
        {
            using var ping = new Ping();
            var buffer = new byte[32];
            new Random().NextBytes(buffer);

            for (var i = 0; i < attempts; i++)
            {
                result.Sent++;
                try
                {
                    var reply = await ping.SendPingAsync(result.Address!, icmpTimeoutMs, buffer,
                        new PingOptions(64, true)).ConfigureAwait(false);

                    if (reply.Status == IPStatus.Success)
                    {
                        result.Received++;
                        rtts.Add(reply.RoundtripTime);
                    }
                }
                catch
                {
                    // ICMP может быть запрещён политикой — это не приговор для UDP
                }

                if (i < attempts - 1) await Task.Delay(120).ConfigureAwait(false);
            }
        }
        catch
        {
            // ICMP недоступен
        }

        if (rtts.Count > 0)
        {
            result.MinMs = rtts.Min();
            result.MaxMs = rtts.Max();
            result.AvgMs = (long)Math.Round(rtts.Average());
        }

        // --- TCP ---
        var tcpPossible = result.Port is > 0 and <= 65535 &&
                          (!result.IsUdp || string.IsNullOrWhiteSpace(result.Type));

        if (tcpPossible)
        {
            result.TcpApplicable = true;
            long total = 0;
            var success = 0;

            for (var i = 0; i < attempts; i++)
            {
                result.TcpSent++;
                var sw = Stopwatch.StartNew();
                try
                {
                    using var client = new TcpClient();
                    using var cts = new CancellationTokenSource(tcpTimeoutMs);
                    await client.ConnectAsync(result.Host, result.Port, cts.Token).ConfigureAwait(false);
                    sw.Stop();
                    success++;
                    total += sw.ElapsedMilliseconds;
                }
                catch
                {
                    sw.Stop();
                }

                if (i < attempts - 1) await Task.Delay(100).ConfigureAwait(false);
            }

            result.TcpReceived = success;
            result.TcpOk = success > 0;
            if (success > 0) result.TcpMs = (long)Math.Round((double)total / success);
        }

        // --- итог ---
        if (result.Received > 0 && result.TcpOk)
        {
            result.Verdict = $"отвечает: ICMP {result.AvgMs} мс, TCP {result.TcpMs} мс";
            result.Status = "OK";
        }
        else if (result.Received > 0)
        {
            result.Verdict = $"ICMP отвечает: {result.AvgMs} мс" +
                             (result.TcpApplicable ? ", TCP-порт закрыт" : " (UDP — TCP не проверяется)");
            result.Status = result.TcpApplicable ? "WARN" : "OK";
        }
        else if (result.TcpOk)
        {
            result.Verdict = $"ICMP молчит, TCP открыт: {result.TcpMs} мс";
            result.Status = "OK";
        }
        else if (result.TcpApplicable)
        {
            result.Verdict = "недоступен: ICMP и TCP не отвечают";
            result.Status = "ERR";
        }
        else
        {
            result.Verdict = "ICMP не отвечает — для UDP/QUIC это допустимо; проверьте подключением";
            result.Status = "WARN";
        }

        return result;
    }

    private static readonly Dictionary<string, (DateTime At, PingResult Result)> Cache = new();
    private static readonly object CacheGate = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(15);

    public static async Task<(string Text, List<PingResult> Results)> ProbeAllAsync(
        IReadOnlyList<OutboundInfo> outbounds, int limit = 128, IProgress<string>? progress = null,
        int concurrency = 12, bool useCache = true)
    {
        var all = outbounds.Where(o => !string.IsNullOrWhiteSpace(o.Server)).ToList();
        var unique = all
            .GroupBy(o => $"{o.Server}:{o.Port}")
            .Select(g => g.First())
            .Take(limit)
            .ToList();

        var results = new PingResult?[unique.Count];
        var watch = Stopwatch.StartNew();
        var done = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));

        var tasks = unique.Select(async (outbound, index) =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                PingResult result;

                if (useCache && TryGetCached(outbound, out var cached))
                {
                    result = cached!;
                }
                else
                {
                    result = await ProbeAsync(outbound, 1, 900, 1400).ConfigureAwait(false);
                    StoreCache(outbound, result);
                }

                results[index] = result;
                var finished = Interlocked.Increment(ref done);
                progress?.Report($"{finished}/{unique.Count}: {outbound.Name}");
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        watch.Stop();

        var list = results.Where(r => r != null).Select(r => r!).ToList();
        var text = new StringBuilder();

        foreach (var result in list) text.AppendLine(result.ToText());

        if (all.Count > unique.Count)
            text.AppendLine($"Проверено {unique.Count} из {all.Count} endpoints (лимит {limit}).");

        if (unique.Count == 0)
            text.AppendLine("В конфигурации нет прокси с адресом сервера.");
        else
            text.AppendLine($"Проверено {unique.Count} endpoints за {watch.Elapsed.TotalSeconds:0.0} с " +
                            $"(параллельно: {concurrency}).");

        text.AppendLine("ICMP — задержка до IP сервера, не задержка внутри туннеля.");
        text.AppendLine("Для UDP/WireGuard фактическая задержка туннеля измеряется только подключением.");

        return (text.ToString(), list);
    }

    /// <summary>
    /// Параллельный пинг узлов подписки: по одному замеру на узел, порядок результата
    /// совпадает с порядком входа (дубликаты не схлопываются — у одного сервера бывают разные узлы).
    /// </summary>
    public static async Task<List<PingResult>> ProbeNodesAsync(
        IReadOnlyList<OutboundInfo> outbounds, int concurrency = 16,
        IProgress<int>? progress = null, bool useCache = true)
    {
        var results = new PingResult?[outbounds.Count];
        var done = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));

        var tasks = outbounds.Select(async (outbound, index) =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                PingResult result;

                if (useCache && TryGetCached(outbound, out var cached))
                {
                    result = cached!;
                }
                else
                {
                    result = await ProbeAsync(outbound, 1, 800, 1200).ConfigureAwait(false);
                    StoreCache(outbound, result);
                }

                results[index] = result;
                progress?.Report(Interlocked.Increment(ref done));
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        return results.Where(r => r != null).Select(r => r!).ToList();
    }

    public static void ClearCache()
    {
        lock (CacheGate) Cache.Clear();
    }

    private static string CacheKey(OutboundInfo outbound) =>
        $"{outbound.Server}:{outbound.Port}:{outbound.Type}".ToLowerInvariant();

    private static bool TryGetCached(OutboundInfo outbound, out PingResult? result)
    {
        result = null;
        lock (CacheGate)
        {
            if (!Cache.TryGetValue(CacheKey(outbound), out var entry)) return false;
            if (DateTime.UtcNow - entry.At > CacheTtl) return false;
            result = entry.Result;
            return true;
        }
    }

    private static void StoreCache(OutboundInfo outbound, PingResult result)
    {
        lock (CacheGate)
        {
            Cache[CacheKey(outbound)] = (DateTime.UtcNow, result);
        }
    }
}