using System.Text;

namespace WarpXray.Core;

/// <summary>Создание профиля из текста конфигурации (редактор YAML → «Сохранить как профиль»).</summary>
public static class ConfigImportService
{
    public static Profile Create(AppState state, string name, string text, ProfileKind kind)
    {
        Directory.CreateDirectory(Paths.ConfigsDir);

        var extension = kind == ProfileKind.XrayJson ? ".json" : ".yaml";
        var fileName = $"custom-{DateTime.Now:yyyyMMdd-HHmmss}{extension}";
        var path = Path.Combine(Paths.ConfigsDir, fileName);

        File.WriteAllText(path, text.TrimEnd('\n') + "\n", new UTF8Encoding(false));

        var profile = new Profile
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Новый профиль" : name.Trim(),
            Kind = kind,
            FileName = fileName,
            Source = "editor",
            LastCheckOk = true,
            LastCheckText = "создан в редакторе"
        };

        state.Profiles.Add(profile);
        state.Settings.LastYamlProfileId = profile.Id;
        state.SaveState();
        state.Notify();
        state.Logs.Info("yaml", $"Создан профиль «{profile.Name}» из редактора: {path}");

        return profile;
    }
}