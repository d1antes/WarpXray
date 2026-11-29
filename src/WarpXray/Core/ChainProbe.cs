using System.Net.Sockets;
using System.Text;

namespace WarpXray.Core;

/// <summary>
/// Диагностика цепочки: WarpXray.exe --chainprobe &lt;yaml-profile-file&gt; &lt;node-uri&gt;
/// Поднимает WARP (mihomo) и узел (xray), проверяет SOCKS и реальный запрос через узел.
/// </summary>
public static class ChainProbe
{
    public static async Task<int> RunAsync(string yamlFile, string uri)
    {
        var lines = new List<string>();

        try
        {
            var state = new AppState();
            state.Initialize();

            var yaml = state.Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml);
            if (yaml == null)
            {
                var name = "chain-" + Path.GetFileName(yamlFile);
                File.Copy(yamlFile, Path.Combine(Paths.ConfigsDir, name), true);
                yaml = new Profile { Name = "chain probe", Kind = ProfileKind.MihomoYaml, FileName = name };
                state.Profiles.Add(yaml);
                state.Settings.LastYamlProfileId = yaml.Id;
                state.SaveState();
            }

            lines.Add($"yaml: {yaml.FullPath}");
            lines.Add($"uri: {(uri.Length > 60 ? uri[..60] + "…" : uri)}");

            var parsed = UriParser.TryParse(uri, out var node, out var parseError);
            lines.Add($"node parsed: {parsed} {parseError}");
            if (!parsed)
            {
                Write(lines);
                return 2;
            }

            lines.Add($"node: {node.Protocol} {node.Host}:{node.Port}");

            var started = await state.ConnectChainAsync(node).ConfigureAwait(false);
            lines.Add($"chain start: ok={started.ok} message={started.message}");
            lines.Add($"warp state={state.Runner.State} pid={state.Runner.Pid} port={state.Runner.ProbePort}");
            lines.Add($"xray running={state.Xray.IsRunning} pid={state.Xray.Pid} socks={state.Xray.Port} node={state.Xray.NodeName}");

            if (state.Xray.IsRunning)
            {
                lines.Add($"socks port open: {CoreLocator.IsPortOpen(state.Xray.Port)}");

                var check = await ChainCheckService.RunAsync(state).ConfigureAwait(false);
                lines.Add($"chain check: {check.Summary} (allOk={check.AllOk})");
                foreach (var line in check.Lines) lines.Add($"  [{line.Ok}] {line.Text}");
            }

            await state.DisconnectAsync().ConfigureAwait(false);
            lines.Add($"after stop: warp={state.Runner.State} xray={state.Xray.IsRunning}");

            Write(lines);
            return started.ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Add("EXCEPTION: " + ex);
            Write(lines);
            return 2;
        }
    }

    private static async Task<string> FetchThroughSocksAsync(int port)
    {
        using var handler = new System.Net.Http.SocketsHttpHandler
        {
            Proxy = new System.Net.WebProxy($"socks5://127.0.0.1:{port}"),
            ConnectTimeout = TimeSpan.FromSeconds(6)
        };
        using var client = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        return await FetchAsync(client).ConfigureAwait(false);
    }

    private static async Task<string> FetchThroughPortAsync(int port)
    {
        if (port <= 0) return "порт не задан";

        using var handler = new System.Net.Http.SocketsHttpHandler
        {
            Proxy = new System.Net.WebProxy($"http://127.0.0.1:{port}"),
            ConnectTimeout = TimeSpan.FromSeconds(6)
        };
        using var client = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        return await FetchAsync(client).ConfigureAwait(false);
    }

    private static async Task<string> FetchAsync(System.Net.Http.HttpClient client)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var response = await client.GetAsync(ProxyPingService.TestUrl).ConfigureAwait(false);
            watch.Stop();
            return $"HTTP {(int)response.StatusCode}, {watch.ElapsedMilliseconds} мс";
        }
        catch (Exception ex)
        {
            watch.Stop();
            return $"ошибка: {ex.GetBaseException().Message}";
        }
    }

    private static void Write(List<string> lines) =>
        File.WriteAllText(Path.Combine(Paths.DataDir, "chainprobe.txt"),
            string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
}