using System.Text;

namespace WarpXray.Core;

/// <summary>Сквозной тест: запуск ядра через CoreRunner, проверка порта, остановка.</summary>
public static class FlowTest
{
    public static async Task<int> RunAsync()
    {
        var lines = new List<string>();
        var failures = 0;
        var checks = 0;

        void Check(string name, bool ok, string detail = "")
        {
            checks++;
            if (!ok) failures++;
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}{(string.IsNullOrWhiteSpace(detail) ? "" : " — " + detail)}");
        }

        try
        {
            var state = new AppState();
            state.Initialize();

            var port = CoreLocator.FindFreePort(17898);
            var fileName = "flowtest-chain.yaml";
            var path = Path.Combine(Paths.ConfigsDir, fileName);

            var yaml = AppState.SampleChainYaml.Replace("mixed-port: 7897", $"mixed-port: {port}");
            await File.WriteAllTextAsync(path, yaml, new UTF8Encoding(false)).ConfigureAwait(false);

            var profile = new Profile
            {
                Name = "flowtest",
                Kind = ProfileKind.MihomoYaml,
                FileName = fileName
            };

            var started = await state.Runner.StartAsync(profile).ConfigureAwait(false);

            Check("Ядро запущено через CoreRunner",
                started && state.Runner.State == CoreState.Running && state.Runner.Pid is > 0,
                state.Runner.LastError ?? $"PID {state.Runner.Pid}");

            Check("Локальный порт открыт", CoreLocator.IsPortOpen(port), $"порт {port}");

            var analysis = state.Runner.Analysis;
            Check("Цепочка распознана", analysis is { HasChain: true },
                analysis?.RouteText ?? "анализ отсутствует");

            Check("Правило Deadlock → DIRECT",
                analysis != null && analysis.Rules.Any(r =>
                    r.Value.Equals("project8.exe", StringComparison.OrdinalIgnoreCase) &&
                    r.Target.Equals("DIRECT", StringComparison.OrdinalIgnoreCase)));

            await state.Runner.StopAsync().ConfigureAwait(false);
            await Task.Delay(900).ConfigureAwait(false);

            Check("Ядро остановлено", state.Runner.State == CoreState.Stopped, state.Runner.State.ToString());
            Check("Порт освобождён", !CoreLocator.IsPortOpen(port), $"порт {port}");

            lines.Insert(0, $"WarpXray flow-test: {checks - failures}/{checks} успешно, {failures} ошибок");
            lines.Insert(1, $"Время: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        }
        catch (Exception ex)
        {
            failures++;
            lines.Add("FAIL  Исключение: " + ex);
        }

        File.WriteAllText(Path.Combine(Paths.DataDir, "flowtest.txt"),
            string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

        return failures == 0 ? 0 : 1;
    }
}