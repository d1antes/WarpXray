using System.Diagnostics;
using System.Text;

namespace WarpXray.Core;

/// <summary>
/// Отдельный xray-процесс с узлом подписки: слушает SOCKS5 (по умолчанию 10808) и работает
/// рядом с mihomo. В связке с правилом PROCESS-NAME,xray.exe → WARP даёт цепочку
/// «приложение → xray(узел) → WARP → интернет».
/// </summary>
public sealed class XraySidecar : ObservableObject
{
    private readonly AppState _state;
    private Process? _process;

    public XraySidecar(AppState state) => _state = state;

    public int Port { get; private set; }
    public int? Pid { get; private set; }
    public string? NodeName { get; private set; }
    public string? LastError { get; private set; }

    public bool IsRunning => _process is { HasExited: false };

    public string StatusText => IsRunning
        ? $"узел: {NodeName} · socks {Port}"
        : "узел не запущен";

    public async Task<bool> StartAsync(NodeInfo node)
    {
        Stop();

        var xray = CoreLocator.Xray(_state.Settings);
        if (xray == null)
        {
            LastError = "xray.exe не найден — проверьте Настройки → Ядра.";
            return false;
        }

        try
        {
            Directory.CreateDirectory(Paths.RuntimeDir);

            var socks = CoreLocator.FindFreePort(_state.Settings.XraySocksPort);
            var http = CoreLocator.FindFreePort(socks + 1);
            var json = XrayConfigBuilder.Build(node, socks, http, out var warnings);
            foreach (var warning in warnings) _state.Logs.Warn("xray", warning);

            var path = Path.Combine(Paths.RuntimeDir, "xray-sidecar.json");
            await File.WriteAllTextAsync(path, json, new UTF8Encoding(false)).ConfigureAwait(true);

            var process = Process.Start(new ProcessStartInfo(xray)
            {
                Arguments = $"-c \"{path}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            if (process == null)
            {
                LastError = "не удалось запустить xray";
                return false;
            }

            _process = process;

            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline && !CoreLocator.IsPortOpen(socks))
            {
                // Ссылка на процесс берётся локально: параллельный Stop() обнуляет поле,
                // и обращение к нему давало NullReference вместо понятной ошибки.
                if (process.HasExited)
                {
                    LastError = "xray завершился сразу после старта";
                    return false;
                }

                await Task.Delay(80).ConfigureAwait(true);
            }

            if (!CoreLocator.IsPortOpen(socks))
            {
                LastError = "xray не открыл SOCKS-порт";
                Stop();
                return false;
            }

            Port = socks;
            Pid = process.Id;
            NodeName = node.Name;
            LastError = null;

            _state.Logs.Info("xray", $"Узел «{node.Name}» поднят: socks {socks}, PID {Pid}.");
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(StatusText));
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.GetBaseException().Message;
            _state.Logs.Error("xray", "Запуск узла не удался: " + ex);
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        try
        {
            if (_process is { HasExited: false }) _process.Kill(true);
        }
        catch
        {
            // процесс уже завершился
        }

        _process?.Dispose();
        _process = null;

        if (Pid.HasValue) _state.Logs.Info("xray", $"Узел «{NodeName}» остановлен.");
        Port = 0;
        Pid = null;
        NodeName = null;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StatusText));
    }
}