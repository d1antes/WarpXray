using System.Diagnostics;
using System.Text;

namespace WarpXray.Core;

/// <summary>Диагностика подписки: WarpXray.exe --subtest &lt;url&gt;</summary>
public static class SubscriptionProbe
{
    public static async Task<int> RunAsync(string url)
    {
        var lines = new List<string>();

        try
        {
            var state = new AppState();
            var profile = new Profile { Name = "probe", Kind = ProfileKind.Subscription, Source = url };

            var result = await SubscriptionService.FetchAsync(profile, state.Settings).ConfigureAwait(false);

            var refresh = await state.RefreshSubscriptionAsync(profile).ConfigureAwait(false);

            lines.Add($"url: {url}");
            lines.Add($"ok: {result.Ok}");
            lines.Add($"message: {result.Message}");
            lines.Add($"refresh: ok={refresh.ok} count={profile.NodeCount} text={profile.LastCheckText}");
            lines.Add($"rawLength: {result.RawLength}");
            lines.Add($"isYaml: {result.IsYaml}");
            lines.Add($"nodes: {result.Nodes.Count}");
            lines.Add($"errors: {result.Errors.Count}");

            foreach (var error in result.Errors.Take(20)) lines.Add("  ERR " + error);

            foreach (var node in result.Nodes.Take(20))
            {
                lines.Add($"  {node.Protocol} {node.Host}:{node.Port} security={node.Security} net={node.Network} flow={node.Flow} name={node.Name}");
            }

            // Пинг через узел (как в Happ/Incy): xray + GET generate_204, а не ICMP до IP.
            if (result.Nodes.Count > 0)
            {
                var watch = Stopwatch.StartNew();
                var pings = await ProxyPingService.ProbeAsync(state.Settings, result.Nodes, 20, 2).ConfigureAwait(false);
                watch.Stop();

                for (var i = 0; i < result.Nodes.Count && i < pings.Count; i++)
                {
                    result.Nodes[i].PingMs = pings[i].Ms;
                    result.Nodes[i].PingText = pings[i].Ms is { } ms ? $"{ms} мс" : "n/a";
                }

                var answered = pings.Count(p => p.Ok);
                lines.Add($"proxy ping: answered {answered}/{pings.Count} за {watch.Elapsed.TotalSeconds:0.0} с");

                foreach (var node in result.Nodes.Where(n => n.PingMs.HasValue).OrderBy(n => n.PingMs).Take(5))
                    lines.Add($"  fast {node.PingMs} мс  {node.Name} ({node.Host}:{node.Port})");

                var slowest = result.Nodes.Where(n => n.PingMs.HasValue).OrderByDescending(n => n.PingMs).FirstOrDefault();
                if (slowest != null) lines.Add($"  slow {slowest.PingMs} мс  {slowest.Name}");
            }

            // Проверяем, что из реальных узлов подписки собирается валидный конфиг Xray.
            var xray = CoreLocator.Xray(new AppSettings());
            if (xray != null && result.Nodes.Count > 0)
            {
                Directory.CreateDirectory(Paths.RuntimeDir);

                for (var i = 0; i < Math.Min(3, result.Nodes.Count); i++)
                {
                    try
                    {
                        var node = result.Nodes[i];
                        var json = XrayConfigBuilder.Build(node, 10808, 10809, out var warns);
                        var path = Path.Combine(Paths.RuntimeDir, $"subtest-node-{i}.json");
                        await File.WriteAllTextAsync(path, json, new UTF8Encoding(false)).ConfigureAwait(false);

                        var test = await ProcessRunner.RunAsync(xray, $"-test -c \"{path}\"", 20000).ConfigureAwait(false);
                        var first = test.Combined.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
                        if (first.Length > 100) first = first[..100];
                        lines.Add($"  xray -test #{i} {node.Protocol} {node.Host}:{node.Port}: exit={test.ExitCode} {first}");
                        if (warns.Count > 0) lines.Add("    warnings: " + string.Join("; ", warns));
                    }
                    catch (Exception ex)
                    {
                        lines.Add($"  xray -test #{i}: EXCEPTION {ex.Message}");
                    }
                }
            }

            // Проверяем полный путь: узел из подписки → runtime-конфиг → процесс xray.
            if (result.Nodes.Count > 0)
            {
                try
                {
                    var first = result.Nodes[0];
                    var nodeProfile = new Profile
                    {
                        Name = "subtest-node",
                        Kind = ProfileKind.XrayUri,
                        Source = first.Raw,
                        Host = first.Host,
                        Port = first.Port,
                        Protocol = first.Protocol
                    };

                    var started = await state.Runner.StartAsync(nodeProfile).ConfigureAwait(false);
                    lines.Add($"CoreRunner xray: ok={started} state={state.Runner.State} pid={state.Runner.Pid} socks={state.Runner.SocksPort}");

                    if (started)
                        lines.Add($"xray port open: {CoreLocator.IsPortOpen(state.Runner.SocksPort)}");

                    await state.Runner.StopAsync().ConfigureAwait(false);
                    lines.Add($"CoreRunner stopped: state={state.Runner.State}");
                }
                catch (Exception ex)
                {
                    lines.Add("CoreRunner xray EXCEPTION: " + ex.Message);
                }
            }

            var ok = result.Ok && (result.Nodes.Count > 0 || result.IsYaml);
            lines.Insert(0, ok ? "SUBSCRIPTION OK" : "SUBSCRIPTION FAILED");

            if (result.Nodes.Count > 0)
                File.WriteAllText(Path.Combine(Paths.DataDir, "subtest-nodes.json"),
                    JsonStore.Serialize(result.Nodes), new UTF8Encoding(false));

            File.WriteAllText(Path.Combine(Paths.DataDir, "subtest.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Add("EXCEPTION: " + ex);
            File.WriteAllText(Path.Combine(Paths.DataDir, "subtest.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
            return 2;
        }
    }
}