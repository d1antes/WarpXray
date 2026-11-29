using System.Diagnostics;
using System.Text;

namespace WarpXray.Core;

/// <summary>
/// Проверка автообновления подписок тем же кодом, что и таймер приложения:
/// WarpXray.exe --subauto. Пишет subauto.txt в каталог данных.
/// </summary>
public static class SubscriptionAutoProbe
{
    public static async Task<int> RunAsync()
    {
        var lines = new List<string>();

        try
        {
            var state = new AppState();
            state.Initialize();

            var settings = state.Settings;
            settings.LastSubscriptionUpdate = DateTime.Now.AddDays(-2);

            lines.Add("AUTO-UPDATE PROBE");
            lines.Add($"подписок: {state.Subscriptions.Count}");
            lines.Add($"просрочено до запуска: {SubscriptionSchedule.IsDue(settings, DateTime.Now)}");
            lines.Add($"следующее до запуска: {SubscriptionSchedule.NextRun(settings):dd.MM HH:mm}");

            var watch = Stopwatch.StartNew();
            var updated = await state.RefreshAllSubscriptionsAsync().ConfigureAwait(false);
            watch.Stop();

            lines.Add($"обновлено: {updated} за {watch.Elapsed.TotalSeconds:0.0} с");
            lines.Add($"lastSubscriptionUpdate: {settings.LastSubscriptionUpdate:dd.MM HH:mm:ss}");
            lines.Add($"просрочено после: {SubscriptionSchedule.IsDue(settings, DateTime.Now)}");
            lines.Add($"следующее после: {SubscriptionSchedule.NextRun(settings):dd.MM HH:mm}");

            foreach (var sub in state.Subscriptions)
            {
                var nodes = state.SubscriptionNodes(sub);
                lines.Add($"  {sub.Name}: узлов={sub.NodeCount}, в файле={nodes.Count}, ok={sub.LastCheckOk}, " +
                          $"текст={sub.LastCheckText}, обновлено={sub.UpdatedAt:HH:mm:ss}");
            }

            var ok = updated > 0;
            lines.Insert(0, ok ? "SUB AUTO OK" : "SUB AUTO FAILED");

            File.WriteAllText(Path.Combine(Paths.DataDir, "subauto.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Insert(0, "SUB AUTO EXCEPTION");
            lines.Add(ex.ToString());

            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(Path.Combine(Paths.DataDir, "subauto.txt"),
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