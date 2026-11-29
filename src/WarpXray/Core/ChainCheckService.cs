using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace WarpXray.Core;

public sealed class ChainCheckLine
{
    public ChainCheckLine(string text, bool? ok)
    {
        Text = text;
        Ok = ok;
    }

    public string Text { get; }
    public bool? Ok { get; }
}

public sealed class ChainCheckResult
{
    public List<ChainCheckLine> Lines { get; } = new();
    public bool AllOk { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>Одна кнопка «Проверить всю цепочку»: WARP, сервер подписки и внешний IP через туннель.</summary>
public static class ChainCheckService
{
    public static async Task<ChainCheckResult> RunAsync(AppState state, CancellationToken ct = default)
    {
        var result = new ChainCheckResult();

        var warpRunning = state.Runner.State == CoreState.Running;
        var warpPort = warpRunning ? state.Runner.ProbePort : 0;
        var warpOpen = warpPort > 0 && CoreLocator.IsPortOpen(warpPort);

        result.Lines.Add(new ChainCheckLine(
            warpOpen ? $"WARP: работает · порт {warpPort}" : "WARP: не запущен",
            warpOpen));

        var nodeRunning = state.Xray.IsRunning;
        var nodePort = nodeRunning ? state.Xray.Port : 0;
        var nodeOpen = nodePort > 0 && CoreLocator.IsPortOpen(nodePort);

        result.Lines.Add(new ChainCheckLine(
            nodeOpen ? $"Сервер подписки: {state.Xray.NodeName} · socks {nodePort}" : "Сервер подписки: не подключён",
            nodeOpen));

        var (directIp, directMs) = await GetIpAsync(null, ct).ConfigureAwait(false);

        var proxyPort = nodeOpen ? nodePort : warpOpen ? warpPort : 0;
        var (viaIp, viaMs) = await GetIpAsync(proxyPort > 0 ? proxyPort : null, ct).ConfigureAwait(false);

        result.Lines.Add(new ChainCheckLine(
            directIp == null ? "IP напрямую: не удалось получить" : $"IP напрямую: {directIp} · {directMs} мс",
            directIp == null ? false : null));

        var changed = directIp != null && viaIp != null &&
                      !string.Equals(directIp, viaIp, StringComparison.OrdinalIgnoreCase);

        result.Lines.Add(new ChainCheckLine(
            viaIp == null ? "IP через VPN: нет ответа" : $"IP через VPN: {viaIp} · {viaMs} мс",
            viaIp == null ? false : changed));

        result.AllOk = warpOpen && nodeOpen && changed;
        result.Summary = result.AllOk
            ? "Цепочка работает"
            : "Цепочка не работает: " + FirstProblem(result);

        return result;
    }

    private static string FirstProblem(ChainCheckResult result)
    {
        if (result.Lines[0].Ok != true) return "WARP не запущен";
        if (result.Lines[1].Ok != true) return "сервер подписки не подключён";
        if (result.Lines[3].Ok == false) return "нет выхода через VPN";
        if (result.Lines[4].Ok == false) return "IP через VPN не получен";
        return "IP не изменился";
    }

    private static async Task<(string? ip, long ms)> GetIpAsync(int? socksPort, CancellationToken ct)
    {
        foreach (var url in new[] { "https://api.ipify.org", "https://ifconfig.me/ip" })
        {
            var watch = Stopwatch.StartNew();
            try
            {
                using var handler = new SocketsHttpHandler
                {
                    ConnectTimeout = TimeSpan.FromSeconds(6),
                    Proxy = socksPort is { } port ? new WebProxy($"socks5://127.0.0.1:{port}") : null
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(9) };

                var response = await client.GetStringAsync(url, ct).ConfigureAwait(false);
                watch.Stop();

                var ip = response.Trim();
                if (ip.Length is > 0 and <= 64 && ip.Contains('.')) return (ip, watch.ElapsedMilliseconds);
            }
            catch
            {
                watch.Stop();
            }
        }

        return (null, 0);
    }
}