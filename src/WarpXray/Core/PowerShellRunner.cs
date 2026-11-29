using System.Text;

namespace WarpXray.Core;

/// <summary>Запуск PowerShell-скриптов с выводом структурированного JSON (без разбора локализованного текста).</summary>
public static class PowerShellRunner
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<string> RunAsync(string scriptName, string script, int timeoutMs = 25000)
    {
        var dir = Path.Combine(Paths.RuntimeDir, "ps");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Paths.SafeFileName(scriptName, "diag") + ".ps1");

        var content = new StringBuilder()
            .AppendLine("$ErrorActionPreference = 'Stop'")
            .AppendLine("try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { }")
            .AppendLine(script)
            .ToString();

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await File.WriteAllTextAsync(path, "\uFEFF" + content, new UTF8Encoding(true)).ConfigureAwait(false);

            var result = await ProcessRunner
                .RunAsync("powershell.exe",
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{path}\"",
                    timeoutMs)
                .ConfigureAwait(false);

            if (result.TimedOut)
                throw new TimeoutException($"PowerShell не ответил за {timeoutMs / 1000} с");

            if (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.Output))
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error)
                    ? $"PowerShell завершился с кодом {result.ExitCode}"
                    : result.Error.Trim());

            return result.Output.Trim();
        }
        finally
        {
            Gate.Release();
        }
    }
}