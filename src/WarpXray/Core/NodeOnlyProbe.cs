using System.Text;

namespace WarpXray.Core;

/// <summary>
/// Проверка режима «Без WARP»: поднять узел подписки на xray без mihomo.
/// WarpXray.exe --nodeonly. Пишет nodeonly.txt в каталог данных.
/// </summary>
public static class NodeOnlyProbe
{
    public static async Task<int> RunAsync()
    {
        var lines = new List<string>();
        var checks = 0;
        var failures = 0;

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

            var subscription = state.Subscriptions.FirstOrDefault();
            if (subscription == null)
            {
                lines.Insert(0, "NODE ONLY: пропуск — подписок нет");
                File.WriteAllText(Path.Combine(Paths.DataDir, "nodeonly.txt"),
                    string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
                return 3;
            }

            var nodes = state.SubscriptionNodes(subscription);
            if (nodes.Count == 0)
            {
                await state.RefreshSubscriptionAsync(subscription).ConfigureAwait(false);
                nodes = state.SubscriptionNodes(subscription);
            }

            var node = nodes.FirstOrDefault(n => n.PingMs.HasValue) ?? nodes.FirstOrDefault();
            if (node == null)
            {
                lines.Insert(0, "NODE ONLY: в подписке нет узлов");
                File.WriteAllText(Path.Combine(Paths.DataDir, "nodeonly.txt"),
                    string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
                return 1;
            }

            var (ok, message) = await state.ConnectNodeOnlyAsync(node).ConfigureAwait(false);

            Check("Узел запущен без WARP", ok, message);
            Check("xray слушает socks-порт", state.Xray.Port > 0 && CoreLocator.IsPortOpen(state.Xray.Port),
                $"порт {state.Xray.Port}");
            Check("mihomo/WARP не запускался", state.Runner.State == CoreState.Stopped,
                state.Runner.State.ToString());

            await state.DisconnectAsync().ConfigureAwait(false);
            await Task.Delay(600).ConfigureAwait(false);

            Check("После отключения узел остановлен", !state.Xray.IsRunning,
                state.Xray.StatusText);

            lines.Insert(0, $"NODE ONLY: {checks - failures}/{checks} успешно, {failures} ошибок");
            File.WriteAllText(Path.Combine(Paths.DataDir, "nodeonly.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Insert(0, "NODE ONLY EXCEPTION");
            lines.Add(ex.ToString());

            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(Path.Combine(Paths.DataDir, "nodeonly.txt"),
                    string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
            }
            catch
            {
                // каталог данных может быть недоступен
            }

            return 2;
        }
    }
}