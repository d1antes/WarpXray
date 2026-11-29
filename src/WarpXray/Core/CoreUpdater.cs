using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace WarpXray.Core;

public sealed class CoreRelease
{
    public string Core { get; init; } = "";          // mihomo | xray
    public string DisplayName { get; init; } = "";
    public string CurrentVersion { get; init; } = "";
    public string LatestVersion { get; init; } = "";
    public string? AssetName { get; init; }
    public string? DownloadUrl { get; init; }
    public string? Sha256 { get; init; }
    public bool UpdateAvailable { get; init; }
    public string? Error { get; init; }
    public string InstallPath { get; init; } = "";

    public string Summary
    {
        get
        {
            if (Error != null) return $"{DisplayName}: ошибка проверки — {Error}";
            if (string.IsNullOrEmpty(LatestVersion)) return $"{DisplayName}: версия не определена";
            if (UpdateAvailable)
                return $"{DisplayName}: {CurrentVersion} → {LatestVersion} (доступно обновление)";
            return $"{DisplayName}: {CurrentVersion} — актуально";
        }
    }
}

public sealed class CoreInstallResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>
/// Проверка и установка обновлений ядер с GitHub. Перед заменой новый бинарник тестируется,
/// старая версия сохраняется в cores\backup, при сбое выполняется откат.
/// </summary>
public static class CoreUpdater
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WarpXray/0.9");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<List<CoreRelease>> CheckAsync(AppSettings settings, CancellationToken ct = default)
    {
        var results = new List<CoreRelease>();

        results.Add(await CheckOneAsync(
            "mihomo",
            "Mihomo",
            "MetaCubeX/mihomo",
            CoreLocator.Mihomo(settings),
            Path.Combine(Paths.CoresDir, "mihomo.exe"),
            name => name.StartsWith("mihomo-windows-amd64-", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("-compatible", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("-go1", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("-v1-", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("-v2-", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("-v3-", StringComparison.OrdinalIgnoreCase),
            ct).ConfigureAwait(false));

        results.Add(await CheckOneAsync(
            "xray",
            "Xray",
            "XTLS/Xray-core",
            CoreLocator.Xray(settings),
            Path.Combine(Paths.CoresDir, "xray.exe"),
            name => name.Equals("Xray-windows-64.zip", StringComparison.OrdinalIgnoreCase),
            ct).ConfigureAwait(false));

        results.Add(await CheckOneAsync(
            "warpscout",
            "warpscout",
            "vernette/warpscout",
            WarpscoutService.Locate(settings) ?? Path.Combine(Paths.CoresDir, "warpscout.exe"),
            Path.Combine(Paths.CoresDir, "warpscout.exe"),
            name => name.Contains("windows_amd64", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            ct).ConfigureAwait(false));

        return results;
    }

    private static async Task<CoreRelease> CheckOneAsync(string core, string displayName, string repo,
        string? currentPath, string installPath, Func<string, bool> pickAsset, CancellationToken ct)
    {
        var currentText = "";
        if (!string.IsNullOrWhiteSpace(currentPath) && File.Exists(currentPath))
        {
            var probe = await CoreLocator.ProbeVersionAsync(currentPath).ConfigureAwait(false);
            currentText = probe.text;
        }

        var current = ExtractVersion(currentText) ?? "";

        try
        {
            var (tag, asset, url, sha) = await GetLatestAssetAsync(repo, pickAsset, ct).ConfigureAwait(false);

            if (asset == null || url == null)
                return new CoreRelease
                {
                    Core = core,
                    DisplayName = displayName,
                    CurrentVersion = current,
                    LatestVersion = tag.TrimStart('v'),
                    InstallPath = installPath,
                    Error = "в релизе нет подходящего Windows-архива"
                };

            var latest = tag.TrimStart('v');
            var available = CompareVersions(latest, current) > 0 || string.IsNullOrEmpty(current);

            return new CoreRelease
            {
                Core = core,
                DisplayName = displayName,
                CurrentVersion = string.IsNullOrEmpty(current) ? "не установлено" : current,
                LatestVersion = latest,
                AssetName = asset,
                DownloadUrl = url,
                Sha256 = sha,
                UpdateAvailable = available,
                InstallPath = installPath
            };
        }
        catch (Exception ex)
        {
            return new CoreRelease
            {
                Core = core,
                DisplayName = displayName,
                CurrentVersion = string.IsNullOrEmpty(current) ? "не установлено" : current,
                InstallPath = installPath,
                Error = ex.Message
            };
        }
    }

    private static async Task<(string Tag, string? Asset, string? Url, string? Sha)> GetLatestAssetAsync(
        string repo, Func<string, bool> pickAsset, CancellationToken ct)
    {
        var url = $"https://api.github.com/repos/{repo}/releases/latest";
        var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() ?? "" : "";

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return (tag, null, null, null);

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (name.Length == 0 || !pickAsset(name)) continue;

            var download = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
            string? sha = null;

            if (asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String)
            {
                var value = digest.GetString() ?? "";
                if (value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = value[7..];
            }

            return (tag, name, download, sha);
        }

        return (tag, null, null, null);
    }

    public static async Task<CoreInstallResult> InstallAsync(CoreRelease release, AppState state,
        IProgress<string>? progress = null)
    {
        if (release.DownloadUrl == null || release.AssetName == null)
            return new CoreInstallResult { Ok = false, Message = "Нет ссылки на архив обновления." };

        var target = release.InstallPath;
        if (string.IsNullOrWhiteSpace(target))
            return new CoreInstallResult { Ok = false, Message = "Не определён путь установки." };

        try
        {
            Directory.CreateDirectory(Paths.CoresDir);
            var workDir = Path.Combine(Paths.RuntimeDir, "updates");
            Directory.CreateDirectory(workDir);

            var archivePath = Path.Combine(workDir, release.AssetName);
            progress?.Report($"Скачивание {release.AssetName}…");
            await DownloadAsync(release.DownloadUrl!, archivePath, progress).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(release.Sha256))
            {
                progress?.Report("Проверка SHA-256…");
                var actual = ComputeSha256(archivePath);
                if (!actual.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new CoreInstallResult
                    {
                        Ok = false,
                        Message = $"SHA-256 не совпал.\nОжидался: {release.Sha256}\nПолучен: {actual}"
                    };
                }
            }

            progress?.Report("Распаковка…");
            var staged = Path.Combine(workDir, release.Core + ".new.exe");
            var extracted = ExtractExecutable(archivePath, release.Core, staged);
            if (!extracted)
                return new CoreInstallResult { Ok = false, Message = "В архиве не найден исполняемый файл ядра." };

            progress?.Report("Проверка нового бинарника…");
            var probe = await CoreLocator.ProbeVersionAsync(staged).ConfigureAwait(false);
            if (!probe.ok)
                return new CoreInstallResult { Ok = false, Message = "Новый бинарник не запускается: " + probe.text };

            if (release.Core == "mihomo")
            {
                var test = await TestMihomoAsync(staged).ConfigureAwait(false);
                if (!test.ok)
                    return new CoreInstallResult { Ok = false, Message = "mihomo -t не принял конфигурацию: " + test.output };
            }

            var wasRunning = state.Runner.State is CoreState.Running or CoreState.Starting;
            var activeProfile = state.Runner.Active;
            if (wasRunning)
            {
                progress?.Report("Остановка ядра перед заменой…");
                await state.Runner.StopAsync().ConfigureAwait(false);
            }

            string? backupPath = null;
            if (File.Exists(target))
            {
                var existingProbe = await CoreLocator.ProbeVersionAsync(target).ConfigureAwait(false);
                var existingVersion = ExtractVersion(existingProbe.text) ?? release.CurrentVersion;

                var backupDir = Path.Combine(Paths.CoresDir, "backup");
                Directory.CreateDirectory(backupDir);
                var safeVersion = Paths.SafeFileName(existingVersion, "old");
                backupPath = Path.Combine(backupDir, $"{release.Core}-{safeVersion}.exe");

                var counter = 1;
                while (File.Exists(backupPath))
                    backupPath = Path.Combine(backupDir, $"{release.Core}-{safeVersion}-{counter++}.exe");

                File.Copy(target, backupPath, false);
            }

            progress?.Report("Замена файла…");
            File.Move(staged, target, true);

            progress?.Report("Проверка установленной версии…");
            var installed = await CoreLocator.ProbeVersionAsync(target).ConfigureAwait(false);
            if (!installed.ok)
            {
                if (backupPath != null) File.Copy(backupPath, target, true);
                return new CoreInstallResult
                {
                    Ok = false,
                    Message = "Установленная версия не запускается. Выполнен откат" +
                              (backupPath != null ? $" из {backupPath}" : "") + "."
                };
            }

            if (release.Core == "mihomo") state.Settings.MihomoPath = target;
            else if (release.Core == "xray") state.Settings.XrayPath = target;
            else if (release.Core == "warpscout") state.Settings.WarpscoutPath = target;
            state.SaveState();

            if (wasRunning && activeProfile != null)
            {
                progress?.Report("Перезапуск ядра…");
                await state.Runner.StartAsync(activeProfile).ConfigureAwait(false);
            }

            state.Logs.Info("updater",
                $"{release.DisplayName} обновлён: {release.CurrentVersion} → {release.LatestVersion}. " +
                (backupPath != null ? "Копия: " + backupPath : "Копия не требовалась."));

            return new CoreInstallResult
            {
                Ok = true,
                Message = $"{release.DisplayName} {release.LatestVersion} установлен.\n" +
                          (backupPath != null ? "Резервная копия: " + backupPath : "Предыдущей версии не было.")
            };
        }
        catch (Exception ex)
        {
            state.Logs.Error("updater", $"Не удалось обновить {release.DisplayName}: {ex.Message}");
            return new CoreInstallResult { Ok = false, Message = "Ошибка обновления: " + ex.Message };
        }
    }

    private static async Task DownloadAsync(string url, string path, IProgress<string>? progress)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? 0;
        await using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await using var output = File.Create(path);

        var buffer = new byte[81920];
        long read = 0;
        var lastPercent = -10;
        int count;

        while ((count = await input.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
            read += count;

            if (total > 0)
            {
                var percent = (int)(read * 100 / total);
                if (percent >= lastPercent + 5)
                {
                    lastPercent = percent;
                    progress?.Report($"Скачивание… {percent}%");
                }
            }
        }
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool ExtractExecutable(string archivePath, string core, string destination)
    {
        using var archive = ZipFile.OpenRead(archivePath);

        var entry = archive.Entries.FirstOrDefault(e =>
                        e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        e.Name.Contains(core, StringComparison.OrdinalIgnoreCase))
                    ?? archive.Entries.FirstOrDefault(e =>
                        e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

        if (entry == null) return false;

        entry.ExtractToFile(destination, true);
        return true;
    }

    private static async Task<(bool ok, string output)> TestMihomoAsync(string exe)
    {
        Directory.CreateDirectory(Paths.RuntimeDir);
        var config = Path.Combine(Paths.RuntimeDir, "update-test.yaml");
        await File.WriteAllTextAsync(config, AppState.SampleChainYaml, new UTF8Encoding(false)).ConfigureAwait(false);

        var result = await ProcessRunner.RunAsync(exe, $"-t -f \"{config}\"", 30000).ConfigureAwait(false);
        return (result.ExitCode == 0, SecretMasker.Mask(result.Combined.Trim()));
    }

    private static int CompareVersions(string left, string right)
    {
        var a = ParseVersion(left);
        var b = ParseVersion(right);
        if (a == null) return b == null ? 0 : -1;
        if (b == null) return 1;
        return a.CompareTo(b);
    }

    private static Version? ParseVersion(string? text)
    {
        var match = Regex.Match(text ?? "", @"(\d+)\.(\d+)\.(\d+)");
        if (!match.Success) return null;

        return new Version(
            int.Parse(match.Groups[1].Value),
            int.Parse(match.Groups[2].Value),
            int.Parse(match.Groups[3].Value));
    }

    private static string? ExtractVersion(string? text) => ParseVersion(text)?.ToString();
}