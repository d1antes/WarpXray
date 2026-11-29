namespace WarpXray.Core;

/// <summary>Пути приложения. Пользовательские конфиги никогда не изменяются без резервной копии.</summary>
public static class Paths
{
    /// <summary>Portable-режим включается файлом portable.flag рядом с exe: данные лежат в .\data.</summary>
    public static bool IsPortable { get; } =
        File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));

    public static string DataDir { get; } = IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WarpXray");

    public static string ConfigsDir => Path.Combine(DataDir, "configs");
    public static string RuntimeDir => Path.Combine(DataDir, "runtime");
    public static string BackupsDir => Path.Combine(DataDir, "backups");
    public static string LogsDir => Path.Combine(DataDir, "logs");
    public static string ReportsDir => Path.Combine(DataDir, "reports");
    public static string SubsDir => Path.Combine(DataDir, "subscriptions");
    public static string StateFile => Path.Combine(DataDir, "state.json");

    /// <summary>Каталог, рядом с которым лежит exe (там ищется папка cores).</summary>
    public static string AppDir => AppContext.BaseDirectory;
    public static string CoresDir => Path.Combine(AppDir, "cores");

    public static void EnsureCreated()
    {
        foreach (var dir in new[] { DataDir, ConfigsDir, RuntimeDir, BackupsDir, LogsDir, ReportsDir, SubsDir, CoresDir })
        {
            try { Directory.CreateDirectory(dir); } catch { /* каталог может быть недоступен — сообщим при операции */ }
        }
    }

    public static string Timestamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    public static string ShortTime() => DateTime.Now.ToString("HH:mm:ss");

    /// <summary>Безопасное имя файла из произвольной строки.</summary>
    public static string SafeFileName(string name, string fallback = "config")
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? "").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        cleaned = cleaned.Replace(' ', '_');
        if (cleaned.Length > 60) cleaned = cleaned[..60];
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }
}