using System.Text;

namespace WarpXray.Core;

/// <summary>Диагностика сохранения конфигурации из редактора: WarpXray.exe --yamlcheck &lt;file&gt;</summary>
public static class ConfigImportProbe
{
    public static async Task<int> RunAsync(string file)
    {
        var lines = new List<string>();

        try
        {
            if (!File.Exists(file))
            {
                lines.Add($"file not found: {file}");
                Write(lines);
                return 2;
            }

            var text = (await File.ReadAllTextAsync(file).ConfigureAwait(false)).Replace("\r\n", "\n");
            var kind = text.TrimStart().StartsWith('{') ? ProfileKind.XrayJson : ProfileKind.MihomoYaml;

            lines.Add($"file: {file}");
            lines.Add($"kind: {kind}");
            lines.Add($"length: {text.Length}");

            var state = new AppState();
            state.Initialize();
            lines.Add($"profiles before: {state.Profiles.Count}");

            // 1. Проверка ядром — то же, что делает кнопка «Проверить».
            var mihomo = CoreLocator.Mihomo(state.Settings);
            var valid = false;
            var output = "ядро mihomo не найдено";

            if (mihomo != null && kind == ProfileKind.MihomoYaml)
            {
                Directory.CreateDirectory(Paths.RuntimeDir);
                var probe = Path.Combine(Paths.RuntimeDir, "yamlcheck-validate.yaml");
                await File.WriteAllTextAsync(probe, text + "\n", new UTF8Encoding(false)).ConfigureAwait(false);

                var result = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{probe}\"", 30000).ConfigureAwait(false);
                valid = result.ExitCode == 0;
                output = SecretMasker.Mask(result.Combined.Trim());
            }

            lines.Add($"mihomo -t: exit={(valid ? 0 : 1)}");
            lines.Add($"validate: {(output.Length == 0 ? "OK" : output.Split('\n').Last().Trim())}");

            if (!valid)
            {
                Write(lines);
                return 1;
            }

            // 2. Сохранение как нового профиля — тот же код, что у кнопки «Сохранить как профиль».
            var profile = ConfigImportService.Create(state, "Проверка импорта", text, kind);

            lines.Add($"profile id: {profile.Id}");
            lines.Add($"profile name: {profile.Name}");
            lines.Add($"file: {profile.FileName}");
            lines.Add($"exists: {File.Exists(profile.FullPath)}");
            lines.Add($"size: {(File.Exists(profile.FullPath) ? new FileInfo(profile.FullPath).Length : 0)}");
            lines.Add($"profiles after: {state.Profiles.Count}");

            var reloaded = JsonStore.Load<AppStateFile>(Paths.StateFile);
            lines.Add($"state saved: {reloaded?.Profiles.Any(p => p.Id == profile.Id) == true}");

            Write(lines);
            return 0;
        }
        catch (Exception ex)
        {
            lines.Add("EXCEPTION: " + ex);
            Write(lines);
            return 2;
        }
    }

    private static void Write(List<string> lines) =>
        File.WriteAllText(Path.Combine(Paths.DataDir, "yamlcheck.txt"),
            string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
}