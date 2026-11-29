namespace WarpXray.Core;

public sealed class BackupItem
{
    public string Path { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTime Time { get; set; }
    public long Size { get; set; }

    public string TimeText => Time.ToString("dd.MM.yyyy HH:mm:ss");
    public string SizeText => Size < 1024 ? $"{Size} Б" : $"{Size / 1024.0:0.#} КБ";
}

/// <summary>Резервные копии конфигураций. Автоматическое удаление не выполняется.</summary>
public static class BackupService
{
    public static string Backup(string sourcePath, string reason)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Файл не найден", sourcePath);

        var dayDir = Path.Combine(Paths.BackupsDir, DateTime.Now.ToString("yyyy-MM-dd"));
        Directory.CreateDirectory(dayDir);

        var name = Path.GetFileName(sourcePath);
        var tag = Paths.SafeFileName(reason, "edit");
        var target = Path.Combine(dayDir, $"{name}.{DateTime.Now:HHmmss}.{tag}.bak");

        var counter = 1;
        while (File.Exists(target))
        {
            target = Path.Combine(dayDir, $"{name}.{DateTime.Now:HHmmss}.{tag}-{counter++}.bak");
        }

        File.Copy(sourcePath, target, false);
        return target;
    }

    public static IReadOnlyList<BackupItem> List()
    {
        var result = new List<BackupItem>();
        try
        {
            if (!Directory.Exists(Paths.BackupsDir)) return result;
            foreach (var file in Directory.EnumerateFiles(Paths.BackupsDir, "*.bak", SearchOption.AllDirectories))
            {
                var info = new FileInfo(file);
                result.Add(new BackupItem
                {
                    Path = file,
                    FileName = info.Name,
                    Time = info.LastWriteTime,
                    Size = info.Length
                });
            }
        }
        catch
        {
            // список может быть недоступен — вернём то, что успели прочитать
        }

        return result.OrderByDescending(b => b.Time).ToList();
    }

    public static void Restore(string backupPath, string targetPath)
    {
        if (!File.Exists(backupPath)) throw new FileNotFoundException("Резервная копия не найдена", backupPath);
        if (File.Exists(targetPath)) Backup(targetPath, "before-restore");
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.Copy(backupPath, targetPath, true);
    }
}