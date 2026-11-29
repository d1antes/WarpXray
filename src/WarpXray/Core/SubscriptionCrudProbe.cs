using System.Text;

namespace WarpXray.Core;

/// <summary>
/// Проверка «добавить / удалить подписку» тем же кодом, что и кнопки на главной:
/// WarpXray.exe --subcrud. Пишет subcrud.txt в каталог данных.
/// </summary>
public static class SubscriptionCrudProbe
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
            // Тест добавляет и удаляет подписку: гоняем только в portable-копии.
            if (!Paths.IsPortable)
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(Path.Combine(Paths.DataDir, "subcrud.txt"),
                    "SKIPPED: тест меняет данные — запускайте только в portable-копии (portable.flag).",
                    new UTF8Encoding(false));
                return 3;
            }

            var state = new AppState();
            state.Initialize();

            var profile = state.AddSubscription("Тестовая подписка", "mifa.world/tasty");
            Check("Подписка добавлена в список", state.Subscriptions.Any(p => p.Id == profile.Id), profile.Name);
            Check("URL приведён к https", profile.Source == "https://mifa.world/tasty", profile.Source);
            Check("Подписка записана в state.json",
                File.ReadAllText(Paths.StateFile).Contains(profile.Id));

            var (ok, message) = await state.RefreshSubscriptionAsync(profile).ConfigureAwait(false);
            var nodes = state.SubscriptionNodes(profile);
            Check("Обновление подписки", ok && nodes.Count > 0, $"{message}, узлов: {nodes.Count}");

            // Подписка-YAML создаёт связанный профиль — он тоже должен уйти при удалении.
            var linked = new Profile
            {
                Name = profile.Name + " (YAML)",
                Kind = ProfileKind.MihomoYaml,
                FileName = $"sub-{profile.Id}.yaml"
            };
            state.Profiles.Add(linked);

            await state.RemoveAsync(profile).ConfigureAwait(false);

            Check("Подписка удалена из списка", !state.Subscriptions.Any(p => p.Id == profile.Id));
            Check("Связанный YAML-профиль удалён", !state.Profiles.Any(p => p.Id == linked.Id));
            Check("Удаление записано в state.json",
                !File.ReadAllText(Paths.StateFile).Contains(profile.Id));

            lines.Insert(0, $"SUB CRUD: {checks - failures}/{checks} успешно, {failures} ошибок");
            lines.Insert(1, $"Данные: {Paths.DataDir}");

            File.WriteAllText(Path.Combine(Paths.DataDir, "subcrud.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Insert(0, "SUB CRUD EXCEPTION");
            lines.Add(ex.ToString());

            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(Path.Combine(Paths.DataDir, "subcrud.txt"),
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