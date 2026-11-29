using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace WarpXray.Core;

/// <summary>Результат «честного» пинга: реальный запрос через узел, а не ICMP до IP.</summary>
public sealed class ProxyPingResult
{
    public NodeInfo Node { get; init; } = new();
    public long? Ms { get; set; }
    public string? Error { get; set; }
    public bool Ok => Ms.HasValue;
}

/// <summary>
/// Пинг как в Happ/Incy: поднимаем xray на узел, шлём GET на generate_204 через SOCKS5
/// и берём лучший из двух замеров. Это задержка самого узла, а не ICMP до CDN.
/// </summary>
public static class ProxyPingService
{
    public const string TestUrl = "https://www.gstatic.com/generate_204";

    public static async Task<List<ProxyPingResult>> ProbeAsync(
        AppSettings settings, IReadOnlyList<NodeInfo> nodes, int concurrency = 10,
        int attempts = 2, IProgress<int>? progress = null, IProgress<ProxyPingResult>? nodeProgress = null,
        CancellationToken ct = default)
    {
        var results = new ProxyPingResult[nodes.Count];
        var xray = CoreLocator.Xray(settings);
        var done = 0;

        if (xray == null)
        {
            for (var i = 0; i < nodes.Count; i++)
                results[i] = new ProxyPingResult { Node = nodes[i], Error = "xray.exe не найден" };
            return results.ToList();
        }

        Directory.CreateDirectory(Paths.RuntimeDir);
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));

        // Каждый узел — отдельный xray: запускаем на пуле потоков, чтобы не подвешивать интерфейс.
        var tasks = nodes.Select((node, index) => Task.Run(async () =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                results[index] = await ProbeOneAsync(xray, node, attempts, ct).ConfigureAwait(false);
                nodeProgress?.Report(results[index]!);
                progress?.Report(Interlocked.Increment(ref done));
            }
            finally
            {
                gate.Release();
            }
        }, ct));

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.ToList();
    }

    private static async Task<ProxyPingResult> ProbeOneAsync(string xray, NodeInfo node, int attempts, CancellationToken ct)
    {
        var result = new ProxyPingResult { Node = node };
        var port = CoreLocator.FindFreePort(20000 + Random.Shared.Next(0, 2000));
        var path = Path.Combine(Paths.RuntimeDir, $"ping-{Guid.NewGuid():n}.json");
        Process? process = null;

        try
        {
            var json = XrayConfigBuilder.Build(node, port, port + 1, out var warnings);
            if (warnings.Count > 0 && json.Length == 0)
            {
                result.Error = string.Join("; ", warnings);
                return result;
            }

            await File.WriteAllTextAsync(path, json, ct).ConfigureAwait(false);

            process = Process.Start(new ProcessStartInfo(xray)
            {
                Arguments = $"-c \"{path}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            if (process == null)
            {
                result.Error = "не удалось запустить xray";
                return result;
            }

            if (!await WaitPortAsync(port, 4000, ct).ConfigureAwait(false))
            {
                result.Error = "ядро не открыло порт";
                return result;
            }

            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"socks5://127.0.0.1:{port}"),
                ConnectTimeout = TimeSpan.FromSeconds(6),
                UseProxy = true
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };

            for (var i = 0; i < attempts; i++)
            {
                var watch = Stopwatch.StartNew();
                try
                {
                    using var response = await client.GetAsync(TestUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                        .ConfigureAwait(false);
                    watch.Stop();

                    if ((int)response.StatusCode < 500)
                        result.Ms = result.Ms is null ? watch.ElapsedMilliseconds : Math.Min(result.Ms.Value, watch.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    watch.Stop();
                    result.Error ??= ex.GetBaseException().Message;
                }
            }

            if (result.Ms is null) result.Error ??= "нет ответа";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.GetBaseException().Message;
            return result;
        }
        finally
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch { /* процесс уже завершился */ }
            process?.Dispose();
            try { File.Delete(path); } catch { /* временный файл */ }
        }
    }

    private static async Task<bool> WaitPortAsync(int port, int timeoutMs, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (CoreLocator.IsPortOpen(port)) return true;
            await Task.Delay(60, ct).ConfigureAwait(false);
        }

        return CoreLocator.IsPortOpen(port);
    }
}