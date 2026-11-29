using System.Text;

namespace WarpXray.Core;

/// <summary>Диагностика генератора: WarpXray.exe --warpscout (нужен cores\warpscout.exe и аккаунт).</summary>
public static class WarpscoutProbe
{
    public static async Task<int> RunAsync()
    {
        var lines = new List<string>();

        try
        {
            var state = new AppState();
            state.Initialize();

            lines.Add("warpscout: " + (WarpscoutService.Locate(state.Settings) ?? "не найден"));
            lines.Add("version: " + await WarpscoutService.VersionAsync(state.Settings).ConfigureAwait(false));
            lines.Add("account: " + (WarpscoutService.HasAccount ? WarpscoutService.AccountFile : "нет"));

            if (!WarpscoutService.HasAccount)
            {
                Write(lines);
                return 2;
            }

            var scan = await WarpscoutService.ScanAsync(state.Settings, "DME,LED", 1).ConfigureAwait(false);
            lines.Add($"scan ok={scan.ok} found={scan.endpoints.Count}");

            if (!scan.ok)
            {
                lines.Add(scan.raw.Length > 1500 ? scan.raw[^1500..] : scan.raw);
                Write(lines);
                return 1;
            }

            foreach (var endpoint in scan.endpoints.Take(5))
            {
                lines.Add($"  {endpoint.Endpoint}  node={endpoint.Node}  {endpoint.LocationText}  " +
                          $"tun={endpoint.TunPingMs}ms  loss={endpoint.LossPct}%");
            }

            var best = scan.endpoints.FirstOrDefault(e => e.IsGood) ?? scan.endpoints[0];
            var split = WarpscoutService.SplitEndpoint(best.Endpoint);
            lines.Add($"chosen: {best.Endpoint} ({best.Node}, {best.PingText})");

            if (split == null)
            {
                Write(lines);
                return 1;
            }

            var block = await WarpscoutService.BuildProxyBlockAsync(state.Settings, split.Value.ip, split.Value.port)
                .ConfigureAwait(false);
            lines.Add($"proxy block ok={block.ok} length={block.yaml.Length}");
            lines.Add(block.yaml.Length > 800 ? block.yaml[..800] : block.yaml);

            if (!block.ok)
            {
                Write(lines);
                return 1;
            }

            var port = CoreLocator.FindFreePort(7899);
            var yaml = WarpscoutService.BuildProfile(block.yaml, port, null, state.Settings.XraySocksPort);
            var path = Path.Combine(Paths.DataDir, "warp-probe.yaml");
            await File.WriteAllTextAsync(path, yaml, new UTF8Encoding(false)).ConfigureAwait(false);
            lines.Add($"profile written: {path} ({yaml.Length} bytes), mixed-port {port}");

            var mihomo = CoreLocator.Mihomo(state.Settings);
            var valid = mihomo != null;
            if (mihomo != null)
            {
                var test = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{path}\"", 30000).ConfigureAwait(false);
                valid = test.ExitCode == 0;
                lines.Add($"mihomo -t exit={test.ExitCode}: {SecretMasker.Mask(test.Combined.Trim().Split('\n').Last())}");
            }

            if (valid)
            {
                var profile = ConfigImportService.Create(state,
                    $"WARP AWG · {best.Node} · {best.Endpoint}", yaml, ProfileKind.MihomoYaml);
                lines.Add($"profile: {profile.Name} -> {profile.FullPath}");
                lines.Add($"profile id: {profile.Id}");
            }
            else
            {
                lines.Add("profile НЕ добавлен: конфиг не прошёл проверку");
            }

            Write(lines);
            return valid ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Add("EXCEPTION: " + ex);
            Write(lines);
            return 2;
        }
    }

    private static void Write(List<string> lines) =>
        File.WriteAllText(Path.Combine(Paths.DataDir, "warpscout.txt"),
            string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
}