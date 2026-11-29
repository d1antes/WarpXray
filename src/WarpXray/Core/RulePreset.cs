namespace WarpXray.Core;

/// <summary>
/// Сохранённые пользовательские правила. Применяются к любому новому конфигу
/// (сгенерированному warpscout или импортированному), чтобы правки не терялись.
/// </summary>
public static class RulePreset
{
    private static string FilePath => Path.Combine(Paths.DataDir, "rules-preset.json");

    public static List<string> Load() => JsonStore.Load<List<string>>(FilePath) ?? new List<string>();

    public static int Count => Load().Count;

    public static void Save(IEnumerable<string> ruleLines)
    {
        var rules = ruleLines
            .Select(r => r.Trim())
            .Where(r => r.Length > 0 && !r.StartsWith("MATCH", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        JsonStore.Save(FilePath, rules);
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch
        {
            // пресет — вспомогательный файл, ошибка не критична
        }
    }

    /// <summary>Добавляет сохранённые правила в YAML перед MATCH, если их там ещё нет.</summary>
    public static string ApplyToYaml(string yaml)
    {
        var preset = Load();
        if (preset.Count == 0) return yaml;

        var rules = MihomoConfig.ParseRules(yaml).Select(r => r.Raw).ToList();

        var match = rules.FirstOrDefault(r => r.StartsWith("MATCH", StringComparison.OrdinalIgnoreCase));
        rules.RemoveAll(r => r.StartsWith("MATCH", StringComparison.OrdinalIgnoreCase));

        var added = 0;
        foreach (var rule in preset)
        {
            if (rules.Any(r => r.Equals(rule, StringComparison.OrdinalIgnoreCase))) continue;
            rules.Add(rule);
            added++;
        }

        if (match != null) rules.Add(match);
        if (added == 0) return yaml;

        return MihomoConfig.ApplyRules(yaml, rules);
    }
}