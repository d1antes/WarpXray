using System.Text;

namespace WarpXray.Core;

/// <summary>
/// Проверка удаления профиля из списка (крестик в «Маршрутизации»):
/// WarpXray.exe --profilecrud. Пишет profilecrud.txt в каталог данных.
/// </summary>
public static class ProfileCrudProbe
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
            // Тест меняет список профилей: гоняем только в portable-копии, не в рабочих данных.
            if (!Paths.IsPortable)
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(Path.Combine(Paths.DataDir, "profilecrud.txt"),
                    "SKIPPED: тест меняет данные — запускайте только в portable-копии (portable.flag).",
                    new UTF8Encoding(false));
                return 3;
            }

            var state = new AppState();
            state.Initialize();

            Directory.CreateDirectory(Paths.ConfigsDir);
            var fileName = "profilecrud-test.yaml";
            var path = Path.Combine(Paths.ConfigsDir, fileName);
            await File.WriteAllTextAsync(path, "mixed-port: 7999\nrules:\n  - MATCH,DIRECT\n",
                new UTF8Encoding(false)).ConfigureAwait(false);

            var first = new Profile { Name = "profilecrud-старый", Kind = ProfileKind.MihomoYaml, FileName = fileName };
            var second = new Profile { Name = "profilecrud-новый", Kind = ProfileKind.MihomoYaml, FileName = fileName };
            state.Profiles.Add(first);
            state.Profiles.Add(second);

            state.Settings.LastProfileId = first.Id;
            state.Settings.LastYamlProfileId = first.Id;
            state.Settings.ChainProfileId = first.Id;
            state.SaveState();

            await state.RemoveAsync(first).ConfigureAwait(false);

            Check("Профиль убран из списка", !state.Profiles.Any(p => p.Id == first.Id), first.Name);
            Check("Второй профиль остался", state.Profiles.Any(p => p.Id == second.Id), second.Name);
            Check("Последний выбранный профиль сброшен",
                state.Settings.LastProfileId == null && state.Settings.LastYamlProfileId == null,
                $"last={state.Settings.LastProfileId ?? "null"}, yaml={state.Settings.LastYamlProfileId ?? "null"}");
            Check("Профиль цепочки сброшен", state.Settings.ChainProfileId == null);
            Check("Удаление записано в state.json",
                !File.ReadAllText(Paths.StateFile).Contains(first.Id));
            Check("YAML-файл на диске не тронут", File.Exists(path));

            File.Delete(path);

            lines.Insert(0, $"PROFILE CRUD: {checks - failures}/{checks} успешно, {failures} ошибок");
            lines.Insert(1, $"Данные: {Paths.DataDir}");

            File.WriteAllText(Path.Combine(Paths.DataDir, "profilecrud.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Insert(0, "PROFILE CRUD EXCEPTION");
            lines.Add(ex.ToString());

            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(Path.Combine(Paths.DataDir, "profilecrud.txt"),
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