using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WarpXray.Core;

/// <summary>
/// Автономная проверка логики без интерфейса: парсинг ссылок, анализ цепочки, правила, diff,
/// сборка конфига Xray, проверка ядрами, PowerShell-диагностика.
/// Запуск: WarpXray.exe --selftest
/// </summary>
public static class SelfTest
{
    public static int Run(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        Paths.EnsureCreated();

        var lines = new List<string>();
        var failures = 0;
        var checks = 0;

        void Check(string name, bool ok, string detail = "")
        {
            checks++;
            if (!ok) failures++;
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}{(string.IsNullOrWhiteSpace(detail) ? "" : " — " + detail)}");
        }

        void Note(string text) => lines.Add("INFO  " + text);

        try
        {
            // ---------- ссылки ----------
            const string vless =
                "vless://11111111-2222-3333-4444-555555555555@example.com:443" +
                "?type=tcp&security=reality&pbk=m-oUZ3zZoF3KtaBNwcNMYIJONb9_3egdB_UR4g6HExA&sid=ab12" +
                "&sni=www.microsoft.com&fp=chrome&flow=xtls-rprx-vision#Test%20Node";

            Check("Разбор vless/reality",
                UriParser.TryParse(vless, out var vlessNode, out var vlessError)
                && vlessNode.Host == "example.com"
                && vlessNode.Port == 443
                && vlessNode.Security == "reality"
                && vlessNode.Sni == "www.microsoft.com"
                && vlessNode.Flow == "xtls-rprx-vision"
                && vlessNode.Name == "Test Node",
                vlessError);

            var vmessJson = """
                {"v":"2","ps":"VM Test","add":"203.0.113.5","port":"8080","id":"11111111-2222-3333-4444-555555555555","aid":"0","net":"ws","type":"none","host":"cdn.example.com","path":"/ws","tls":"tls","sni":"cdn.example.com"}
                """.Trim();

            var vmessLink = "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(vmessJson));
            Check("Разбор vmess",
                UriParser.TryParse(vmessLink, out var vmessNode, out var vmessError)
                && vmessNode.Name == "VM Test"
                && vmessNode.Port == 8080
                && vmessNode.Network == "ws"
                && vmessNode.Security == "tls",
                vmessError);

            const string trojan = "trojan://pass123@example.org:8443?security=tls&sni=example.org#T";
            Check("Разбор trojan",
                UriParser.TryParse(trojan, out var trojanNode, out var trojanError)
                && trojanNode.Password == "pass123"
                && trojanNode.Security == "tls"
                && trojanNode.Port == 8443,
                trojanError);

            const string ss = "ss://YWVzLTI1Ni1nY206cGFzcw==@198.51.100.7:8388#SS";
            Check("Разбор ss",
                UriParser.TryParse(ss, out var ssNode, out var ssError)
                && ssNode.Method == "aes-256-gcm"
                && ssNode.Password == "pass"
                && ssNode.Port == 8388,
                ssError);

            Check("Некорректная ссылка отклонена",
                !UriParser.TryParse("vless://not-a-uuid@host:443", out _, out var badError) && badError.Length > 0,
                badError);

            // ---------- анализ готового YAML ----------
            var sample = AppState.SampleChainYaml;
            var analysis = MihomoConfig.Analyze(sample);

            Check("Анализ YAML: цепочка найдена",
                analysis.HasChain && analysis.TransportName == "WARP-AWG" && analysis.EndpointName == "VLESS-СЕРВЕР",
                $"transport={analysis.TransportName}, endpoint={analysis.EndpointName}");

            Check("Анализ YAML: маршрут", analysis.RouteText.Contains("WARP/AWG", StringComparison.Ordinal), analysis.RouteText);
            Check("Анализ YAML: правила", analysis.Rules.Count == 8, $"правил: {analysis.Rules.Count}");
            Check("Анализ YAML: без ошибок", analysis.Errors.Count == 0, string.Join("; ", analysis.Errors));
            Check("Анализ YAML: Deadlock → DIRECT",
                analysis.Rules.Any(r => r.Value.Equals("project8.exe", StringComparison.OrdinalIgnoreCase) &&
                                        r.Target.Equals("DIRECT", StringComparison.OrdinalIgnoreCase)));

            var extended = MihomoConfig.ApplyRules(sample, analysis.Rules.Select(r => r.Raw).Append("PROCESS-NAME,firefox.exe,VPN"));
            var reAnalysis = MihomoConfig.Analyze(extended);

            Check("Правка правил: число правил", reAnalysis.Rules.Count == 9, $"правил: {reAnalysis.Rules.Count}");
            Check("Правка правил: остальной файл сохранён",
                extended.Contains("amnezia-wg-option", StringComparison.Ordinal) &&
                extended.Contains("find-process-mode: strict", StringComparison.Ordinal));

            // ---------- diff ----------
            var diff = DiffService.Compute("a\nb\nc", "a\nx\nc");
            Check("Diff: две замены", DiffService.CountChanges(diff) == 2, $"изменений: {DiffService.CountChanges(diff)}");

            // ---------- Xray ----------
            var json = XrayConfigBuilder.Build(vlessNode, 10808, 10809, out var buildWarnings);
            var jsonOk = false;
            try
            {
                using var doc = JsonDocument.Parse(json);
                jsonOk = doc.RootElement.TryGetProperty("outbounds", out _);
            }
            catch (JsonException ex)
            {
                buildWarnings.Add(ex.Message);
            }
            Check("Сборка конфига Xray", jsonOk, string.Join("; ", buildWarnings));

            var xray = CoreLocator.Xray(new AppSettings());
            if (xray != null)
            {
                var testPath = Path.Combine(Paths.RuntimeDir, "selftest-xray.json");
                await File.WriteAllTextAsync(testPath, json, new UTF8Encoding(false)).ConfigureAwait(false);

                var xrayTest = await ProcessRunner.RunAsync(xray, $"-test -c \"{testPath}\"", 20000).ConfigureAwait(false);
                Check("xray -test", xrayTest.ExitCode == 0,
                    SecretMasker.Mask(xrayTest.Combined.Split('\n').FirstOrDefault() ?? ""));

                var version = await CoreLocator.ProbeVersionAsync(xray).ConfigureAwait(false);
                Note($"xray: {version.text}");
            }
            else
            {
                Note("xray не найден — проверка конфига пропущена");
            }

            var mihomo = CoreLocator.Mihomo(new AppSettings());
            if (mihomo != null)
            {
                var mihomoVersion = await CoreLocator.ProbeVersionAsync(mihomo).ConfigureAwait(false);
                Note($"mihomo: {mihomoVersion.text}");

                var samplePath = Path.Combine(Paths.RuntimeDir, "selftest-chain.yaml");
                await File.WriteAllTextAsync(samplePath, sample, new UTF8Encoding(false)).ConfigureAwait(false);

                var mihomoTest = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{samplePath}\"", 30000).ConfigureAwait(false);
                var firstLine = mihomoTest.Combined.Split('\n')
                    .FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
                Note($"mihomo -t: код {mihomoTest.ExitCode}: {SecretMasker.Mask(firstLine)}");

                // Реальный запуск ядра на свободном порту: проверяем, что конфигурация поднимается.
                var port = CoreLocator.FindFreePort(17897);
                var launchConfig = sample.Replace("mixed-port: 7897", $"mixed-port: {port}");
                var launchPath = Path.Combine(Paths.RuntimeDir, "selftest-launch.yaml");
                await File.WriteAllTextAsync(launchPath, launchConfig, new UTF8Encoding(false)).ConfigureAwait(false);

                var runtimeDir = Path.Combine(Paths.RuntimeDir, "selftest-core");
                Directory.CreateDirectory(runtimeDir);

                var psi = new ProcessStartInfo(mihomo, $"-d \"{runtimeDir}\" -f \"{launchPath}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using var proc = new Process { StartInfo = psi };
                var launchLog = new StringBuilder();
                proc.OutputDataReceived += (_, e) => { if (e.Data != null) launchLog.AppendLine(e.Data); };
                proc.ErrorDataReceived += (_, e) => { if (e.Data != null) launchLog.AppendLine(e.Data); };

                var up = false;
                try
                {
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    var deadline = DateTime.UtcNow.AddSeconds(15);
                    while (DateTime.UtcNow < deadline && !proc.HasExited)
                    {
                        if (CoreLocator.IsPortOpen(port, 300))
                        {
                            up = true;
                            break;
                        }
                        await Task.Delay(300).ConfigureAwait(false);
                    }
                }
                finally
                {
                    try
                    {
                        if (!proc.HasExited) proc.Kill(true);
                        proc.WaitForExit(4000);
                    }
                    catch
                    {
                        // ядро могло завершиться само
                    }
                }

                var lastLog = launchLog.ToString().Split('\n')
                    .LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "нет вывода";
                Check($"Запуск mihomo (порт {port})", up,
                    up ? "ядро открыло локальный порт" : SecretMasker.Mask(lastLog));
            }
            else
            {
                Note("mihomo не найден — проверка конфига пропущена");
            }

            // ---------- YAML-якоря ----------
            const string anchoredYaml = """
x-warp-common: &warp-common
  type: wireguard
  ip: 172.16.0.2
  private-key: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
  public-key: "bmXOC+F1FxEMF9dyiK2H5/1SUtzH0JuVo51h2wPfgyo="
  allowed-ips: ['0.0.0.0/0', '::/0']
  udp: true
  mtu: 1280
  amnezia-wg-option:
    jc: 4
    jmin: 40
    jmax: 70
proxies:
- name: "[WARP-AWG] Default"
  <<: *warp-common
  server: 162.159.195.1
  port: 500
proxy-groups:
- name: Cloudflare
  type: select
  proxies:
    - "[WARP-AWG] Default"
rules:
  - PROCESS-NAME,project8.exe,DIRECT
  - MATCH,DIRECT
""";

            var anchoredAnalysis = MihomoConfig.Analyze(anchoredYaml);
            var warpOutbound = anchoredAnalysis.Outbounds.FirstOrDefault(o => o.Name.Contains("WARP-AWG"));
            Check("YAML: якоря и <<: *anchor",
                warpOutbound is { Type: "wireguard", HasAmnezia: true, Port: 500, Server: "162.159.195.1" },
                warpOutbound == null ? "прокси не найден" : $"{warpOutbound.Type}, {warpOutbound.Endpoint}, AWG={warpOutbound.HasAmnezia}");

            // ---------- TUN-редактор ----------
            var tunOn = TunConfigEditor.SetEnabled(sample, true);
            var tunOnAnalysis = MihomoConfig.Analyze(tunOn.Text);
            Check("TUN: включение в YAML",
                tunOn is { Ok: true, Changed: true } && tunOnAnalysis.TunEnabled,
                tunOn.Message);

            var tunOff = TunConfigEditor.SetEnabled(tunOn.Text, false);
            Check("TUN: выключение в YAML",
                tunOff is { Ok: true, Changed: true } && !MihomoConfig.Analyze(tunOff.Text).TunEnabled,
                tunOff.Message);

            var tunKeep = TunConfigEditor.SetEnabled(sample, false);
            Check("TUN: выключение без секции не меняет файл", tunKeep is { Ok: true, Changed: false },
                tunKeep.Message);

            if (mihomo != null)
            {
                var tunPath = Path.Combine(Paths.RuntimeDir, "selftest-tun.yaml");
                await File.WriteAllTextAsync(tunPath, tunOn.Text, new UTF8Encoding(false)).ConfigureAwait(false);
                var tunTest = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{tunPath}\"", 30000).ConfigureAwait(false);
                var tunLine = tunTest.Combined.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
                Check("TUN: mihomo -t принимает секцию", tunTest.ExitCode == 0, SecretMasker.Mask(tunLine));
            }

            Note($"Права администратора: {new AppState().IsElevated}");

            var guardState = new AppState();
            var guardFile = "selftest-tun-guard.yaml";
            var guardPath = Path.Combine(Paths.ConfigsDir, guardFile);
            await File.WriteAllTextAsync(guardPath, sample, new UTF8Encoding(false)).ConfigureAwait(false);

            var guardProfile = new Profile
            {
                Name = "selftest-tun-guard",
                Kind = ProfileKind.MihomoYaml,
                FileName = guardFile
            };

            var guard = await guardState.SetTunAsync(guardProfile, true).ConfigureAwait(false);
            if (!guardState.IsElevated)
            {
                Check("TUN: без прав администратора блокируется",
                    !guard.Ok && guard.Message.Contains("администратор", StringComparison.OrdinalIgnoreCase),
                    guard.Message);
            }
            else
            {
                Check("TUN: с правами администратора включается", guard.Ok, guard.Message);
            }

            // Запуск TUN-конфига без прав администратора должен отклоняться сразу:
            // иначе ядро стартует, через пару секунд наблюдение видит «нет TUN» и рвёт соединение.
            var launchPort = CoreLocator.FindFreePort(17896);
            var tunLaunchFile = "selftest-tun-launch.yaml";
            await File.WriteAllTextAsync(Path.Combine(Paths.ConfigsDir, tunLaunchFile),
                tunOn.Text.Replace("mixed-port: 7897", $"mixed-port: {launchPort}"),
                new UTF8Encoding(false)).ConfigureAwait(false);

            var launchState = new AppState();
            launchState.Initialize();
            var launchProfile = new Profile
            {
                Name = "selftest-tun-launch",
                Kind = ProfileKind.MihomoYaml,
                FileName = tunLaunchFile
            };

            var launched = await launchState.Runner.StartAsync(launchProfile).ConfigureAwait(false);
            await launchState.Runner.StopAsync().ConfigureAwait(false);

            if (!launchState.IsElevated)
            {
                Check("TUN: запуск без прав администратора отклоняется сразу",
                    !launched && (launchState.Runner.LastError?.Contains("администратор",
                        StringComparison.OrdinalIgnoreCase) ?? false),
                    launchState.Runner.LastError ?? "ошибка не задана");
            }
            else
            {
                Check("TUN: запуск с правами администратора", launched,
                    launchState.Runner.LastError ?? "");
            }

            // ---------- пинг ----------
            var cloudflarePing = await PingService.ProbeAsync(new OutboundInfo
            {
                Name = "Cloudflare",
                Server = "1.1.1.1",
                Port = 443,
                Type = "vless"
            }).ConfigureAwait(false);

            Check("Пинг endpoint (DNS/ICMP/TCP)",
                cloudflarePing.DnsOk && (cloudflarePing.Received > 0 || cloudflarePing.TcpOk),
                cloudflarePing.Verdict);
            Note(cloudflarePing.ToText().TrimEnd());

            var warpPing = await PingService.ProbeAsync(new OutboundInfo
            {
                Name = "[WARP-AWG] Default",
                Server = "162.159.195.1",
                Port = 500,
                Type = "wireguard"
            }).ConfigureAwait(false);
            Note("WARP endpoint: " + warpPing.Verdict);

            // Точка входа для строки «Пинг WARP»: в новых конфигах server лежит внутри peers.
            var peersYaml = """
                            proxies:
                              - name: "AWG"
                                type: wireguard
                                ip: 172.16.0.2
                                peers:
                                  - server: 162.159.192.1
                                    port: 500
                              - name: "AWG-PROXY"
                                type: socks5
                                server: 127.0.0.1
                                port: 10808
                            """;

            var entry = WarpPingService.EntryPoint(peersYaml);
            Check("Пинг WARP: точка входа из peers",
                entry is { host: "162.159.192.1", port: 500 },
                entry is { } e ? $"{e.host}:{e.port}" : "не найдена");

            var nodePings = await PingService.ProbeNodesAsync(new List<OutboundInfo>
            {
                new() { Name = "node-a", Server = "1.1.1.1", Port = 443, Type = "vless" },
                new() { Name = "node-b", Server = "1.0.0.1", Port = 443, Type = "vless" },
                new() { Name = "node-c", Server = "127.0.0.1", Port = 9, Type = "ss" }
            }, 3).ConfigureAwait(false);

            Check("Пинг узлов подписки (порядок сохраняется)",
                nodePings.Count == 3 && nodePings[0].Name == "node-a" && nodePings[2].Name == "node-c" &&
                nodePings.Take(2).Any(p => p.BestMs.HasValue),
                string.Join("; ", nodePings.Select(p => $"{p.Name}={p.ShortLatency}")));

            // ---------- автообновление подписок ----------
            var now = DateTime.Now;
            var dueOn = new AppSettings
            {
                AutoUpdateSubscriptions = true,
                SubscriptionUpdateMinutes = 60,
                LastSubscriptionUpdate = now.AddMinutes(-61)
            };
            var dueFresh = new AppSettings
            {
                AutoUpdateSubscriptions = true,
                SubscriptionUpdateMinutes = 60,
                LastSubscriptionUpdate = now.AddMinutes(-10)
            };
            var dueOff = new AppSettings { AutoUpdateSubscriptions = false, LastSubscriptionUpdate = null };

            Check("Подписки: расписание автообновления",
                SubscriptionSchedule.IsDue(dueOn, now) &&
                !SubscriptionSchedule.IsDue(dueFresh, now) &&
                !SubscriptionSchedule.IsDue(dueOff, now),
                $"{SubscriptionSchedule.IntervalText(dueOn)}, следующее " +
                $"{SubscriptionSchedule.NextRun(dueOn):HH:mm}");

            Check("Подписки: ссылка без https приводится к https",
                SubscriptionService.NormalizeUrl("mifa.world/tasty") == "https://mifa.world/tasty" &&
                SubscriptionService.NormalizeUrl("//mifa.world/tasty") == "https://mifa.world/tasty" &&
                SubscriptionService.NormalizeUrl("http://x.y/z") == "http://x.y/z",
                SubscriptionService.NormalizeUrl("mifa.world/tasty"));

            // ---------- структура генерируемого конфига ----------
            var generatedWarp = WarpscoutService.BuildProfile(
                "proxies:\n  - name: \"TEST-WARP\"\n    type: wireguard\n    server: 1.2.3.4\n    port: 500\n" +
                "    private-key: \"x\"\n    public-key: \"y\"\n    ip: 172.16.0.2\n", 7899, null, 10808);

            var generatedAnalysis = MihomoConfig.Analyze(generatedWarp);

            Check("WARP-конфиг: цели DIRECT / AWG / AWG-PROXY",
                generatedAnalysis.Outbounds.Any(o => o.Name == "AWG") &&
                generatedAnalysis.Outbounds.Any(o => o.Name == "AWG-PROXY") &&
                generatedWarp.Contains("name: \"AWG\"", StringComparison.Ordinal) &&
                generatedWarp.Contains("AWG-PROXY", StringComparison.Ordinal) &&
                generatedWarp.Contains("type: socks5", StringComparison.Ordinal) &&
                generatedWarp.Contains("MATCH,AWG", StringComparison.Ordinal) &&
                !generatedWarp.Contains("MATCH,Cloudflare", StringComparison.Ordinal),
                "AWG + socks AWG-PROXY");
            // ---------- подбор параметров обхода ----------
            var junk = WarpscoutService.ParseJunkCommand(
                "Attempt 1: jc=6 jmin=43 jmax=103  14/14 working\n" +
                "warpscout.exe scan -proto awg -jc 6 -jmin 43 -jmax 103 -i1 \"<b 0x11><r 2>\"");

            Check("WARP: разбор find-junk",
                junk is { Jc: 6, Jmin: 43, Jmax: 103 } && junk.I1 == "<b 0x11><r 2>",
                junk == null ? "не разобрано" : $"jc {junk.Jc} · {junk.Jmin}–{junk.Jmax} · i1 {(junk.I1.Length > 0 ? "есть" : "нет")}");

            var protoArgs = WarpscoutService.ScanArguments(new AppSettings
            {
                WarpProto = "awg31",
                WarpJunkJc = 6,
                WarpJunkMin = 43,
                WarpJunkMax = 103,
                WarpJunkI1 = "<b 0x11>"
            });

            Check("WARP: протокол и обход в команде скана",
                protoArgs.Contains("-p awg31", StringComparison.Ordinal) &&
                protoArgs.Contains("-jc 6", StringComparison.Ordinal) &&
                protoArgs.Contains("-jmin 43", StringComparison.Ordinal) &&
                protoArgs.Contains("-jmax 103", StringComparison.Ordinal) &&
                protoArgs.Contains("-i1 \"<b 0x11>\"", StringComparison.Ordinal),
                protoArgs);

            // ---------- сохранённые правила ----------
            var presetPath = Path.Combine(Paths.DataDir, "rules-preset.json");
            var hadPreset = File.Exists(presetPath);
            var presetBackup = hadPreset ? File.ReadAllText(presetPath) : null;

            try
            {
                RulePreset.Save(new[] { "PROCESS-NAME,notepad.exe,DIRECT" });

                const string freshYaml =
                    "mixed-port: 7899\nproxies:\n  - name: X\n    type: socks5\n    server: 1.2.3.4\n    port: 1080\n" +
                    "proxy-groups:\n  - name: Cloudflare\n    type: select\n    proxies: [X]\n" +
                    "rules:\n  - PROCESS-NAME,xray.exe,Cloudflare\n  - MATCH,Cloudflare\n";

                var mergedYaml = RulePreset.ApplyToYaml(freshYaml);
                var lastRule = mergedYaml.Split('\n').Last(l => l.Trim().Length > 0).Trim();

                Check("Правила: сохранённые добавляются в новый конфиг",
                    mergedYaml.Contains("PROCESS-NAME,notepad.exe,DIRECT", StringComparison.Ordinal) &&
                    lastRule == "- MATCH,Cloudflare",
                    lastRule);
            }
            finally
            {
                RulePreset.Clear();
                if (hadPreset && presetBackup != null) File.WriteAllText(presetPath, presetBackup);
            }
            // ---------- PowerShell ----------
            var diag = new DiagnosticsService();
            var listeners = await diag.GetListenersAsync().ConfigureAwait(false);
            Check("PowerShell: слушающие порты", listeners.Count > 0, $"портов: {listeners.Count}");

            // TCP-пробу проверяем на своём слушателе: чужой порт из списка может быть
            // занят сервисом, который не принимает с loopback, и тест падал бы зря.
            var probePort = CoreLocator.FindFreePort(0);
            var probeListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, probePort);
            probeListener.Start();
            var probeSeen = CoreLocator.IsPortOpen(probePort);
            probeListener.Stop();
            Check("TCP-проба порта (loopback)", probeSeen, probeSeen ? "" : $"порт {probePort} не отвечает");

            // ---------- маскирование ----------
            const string secret = "private-key: \"REALSECRETKEYVALUE1234567890\"";
            var masked = SecretMasker.Mask(secret);
            Check("Маскирование секретов", !masked.Contains("REALSECRETKEYVALUE", StringComparison.Ordinal), masked);

            // ---------- отчёт ----------
            var state = new AppState();
            var report = ReportBuilder.Build(state, new List<DiagnosticsResult>
            {
                new() { Title = "Самотест", Status = "OK", Summary = "проверка отчёта" }
            });
            Check("Отчёт собирается", report.Contains("# WarpXray", StringComparison.Ordinal) && report.Contains("## Ядра", StringComparison.Ordinal));

            // ---------- итог ----------
            lines.Insert(0, $"WarpXray self-test: {checks - failures}/{checks} успешно, {failures} ошибок");
            lines.Insert(1, $"Время: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            lines.Insert(2, new string('-', 60));

            var text = string.Join(Environment.NewLine, lines);
            File.WriteAllText(Path.Combine(Paths.DataDir, "selftest.txt"), text, new UTF8Encoding(false));

            // дублируем в журнал приложения
            var log = new LogService();
            log.Info("selftest", failures == 0 ? "Все проверки пройдены" : $"Ошибок: {failures}");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  Исключение: " + ex);
            File.WriteAllText(Path.Combine(Paths.DataDir, "selftest.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
            return 2;
        }
    }
}