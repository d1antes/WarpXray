using System.Diagnostics;
using System.Text;

namespace WarpXray.Core;

/// <summary>Поиск бинарников ядер и запуск коротких процессов с захватом вывода.</summary>
public static class CoreLocator
{
    public static string? Mihomo(AppSettings settings) => FirstExisting(
        settings.MihomoPath,
        Path.Combine(Paths.CoresDir, "mihomo.exe"),
        Path.Combine(Paths.CoresDir, "verge-mihomo.exe"),
        Path.Combine(Paths.AppDir, "mihomo.exe"),
        @"C:\Program Files\Clash Verge\verge-mihomo.exe",
        @"C:\Program Files\Clash Verge\verge-mihomo-alpha.exe",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Programs\Clash Verge\verge-mihomo.exe"),
        FindOnPath("mihomo.exe"),
        FindOnPath("verge-mihomo.exe"));

    public static string? Xray(AppSettings settings) => FirstExisting(
        settings.XrayPath,
        Path.Combine(Paths.CoresDir, "xray.exe"),
        Path.Combine(Paths.AppDir, "xray.exe"),
        FindOnPath("xray.exe"));

    public static string? AmneziaWg(AppSettings settings) => FirstExisting(
        settings.AwgPath,
        Path.Combine(Paths.CoresDir, "amneziawg.exe"),
        Path.Combine(Paths.CoresDir, "awg.exe"),
        FindOnPath("awg.exe"));

    public static bool TunsSupported => File.Exists(Path.Combine(Paths.CoresDir, "wintun.dll")) ||
                                       File.Exists(Path.Combine(Paths.AppDir, "wintun.dll"));

    private static string? FirstExisting(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                var full = Path.GetFullPath(candidate);
                if (File.Exists(full)) return full;
            }
            catch
            {
                // некорректный путь — пропускаем
            }
        }
        return null;
    }

    private static string? FindOnPath(string exe)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var full = Path.Combine(dir.Trim(), exe);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    public static async Task<(bool ok, string text)> ProbeVersionAsync(string? path, string args = "-v")
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return (false, "файл не найден");

        // Xray 26.x не поддерживает -v: версия выводится подкомандой version.
        if (args == "-v" && Path.GetFileNameWithoutExtension(path).Contains("xray", StringComparison.OrdinalIgnoreCase))
            args = "version";

        // warpscout печатает версию только подкомандой version (флага -v у него нет).
        if (args == "-v" && Path.GetFileNameWithoutExtension(path).Contains("warpscout", StringComparison.OrdinalIgnoreCase))
            args = "version";

        var result = await ProcessRunner.RunAsync(path!, args, 6000).ConfigureAwait(false);
        var text = string.IsNullOrWhiteSpace(result.Output) ? result.Error : result.Output;
        text = (text ?? "").Trim();
        var firstLine = text.Split('\n').FirstOrDefault()?.Trim() ?? "";
        return (result.ExitCode == 0 && firstLine.Length > 0, firstLine);
    }

    public static bool IsPortOpen(int port, int timeoutMs = 400)
    {
        if (port <= 0) return false;
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            return task.Wait(timeoutMs) && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static int FindFreePort(int preferred)
    {
        if (preferred > 0 && !IsPortOpen(preferred)) return preferred;

        try
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
        catch
        {
            return preferred;
        }
    }
}

public sealed class ProcessResult
{
    public int ExitCode { get; init; }
    public string Output { get; init; } = "";
    public string Error { get; init; } = "";
    public bool TimedOut { get; init; }

    public string Combined => string.Join(Environment.NewLine,
        new[] { Output, Error }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string exe, string args, int timeoutMs = 15000, string? workDir = null)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workDir ?? Path.GetDirectoryName(exe) ?? Paths.AppDir
            };

            using var process = new Process { StartInfo = psi };
            var output = new StringBuilder();
            var error = new StringBuilder();

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) output.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) error.AppendLine(e.Data);
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                return new ProcessResult
                {
                    ExitCode = -1,
                    Output = output.ToString().Trim(),
                    Error = error.ToString().Trim(),
                    TimedOut = true
                };
            }

            // дать время асинхронным обработчикам вывода
            await Task.Delay(60).ConfigureAwait(false);

            return new ProcessResult
            {
                ExitCode = process.ExitCode,
                Output = output.ToString().Trim(),
                Error = error.ToString().Trim()
            };
        }
        catch (Exception ex)
        {
            return new ProcessResult { ExitCode = -1, Error = ex.Message };
        }
    }
}