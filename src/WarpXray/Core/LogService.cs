using System.Collections.ObjectModel;
using System.Text;

namespace WarpXray.Core;

/// <summary>Журнал приложения: кольцевой буфер для интерфейса + файл на диске.</summary>
public sealed class LogService
{
    private readonly SynchronizationContext? _ui;
    private readonly object _gate = new();

    public ObservableCollection<LogEntry> Entries { get; } = new();

    public event EventHandler? Added;

    public LogService(SynchronizationContext? uiContext = null) => _ui = uiContext;

    public string CurrentFile =>
        Path.Combine(Paths.LogsDir, $"warp-xray-{DateTime.Now:yyyy-MM-dd}.log");

    public void Info(string source, string message) => Write("INFO", source, message);
    public void Warn(string source, string message) => Write("WARN", source, message);
    public void Error(string source, string message) => Write("ERROR", source, message);
    public void Core(string message) => Write("CORE", "core", message);

    public void Write(string level, string source, string message)
    {
        var entry = new LogEntry
        {
            Time = DateTime.Now,
            Level = level,
            Source = source,
            Message = SecretMasker.Mask(message)
        };

        void Append()
        {
            Entries.Add(entry);
            while (Entries.Count > 3000) Entries.RemoveAt(0);
            Added?.Invoke(this, EventArgs.Empty);
        }

        if (_ui != null) _ui.Post(_ => Append(), null);
        else Append();

        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Paths.LogsDir);
                File.AppendAllText(CurrentFile,
                    $"{entry.Time:yyyy-MM-dd HH:mm:ss} [{entry.Level}] {entry.Source}: {entry.Message}{Environment.NewLine}",
                    new UTF8Encoding(false));
            }
        }
        catch
        {
            // журнал не должен ломать работу приложения
        }
    }

    public IReadOnlyList<LogEntry> Snapshot(int take = 500)
    {
        lock (_gate)
        {
            return Entries.Reverse().Take(take).Reverse().ToList();
        }
    }
}