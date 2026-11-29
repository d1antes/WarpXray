using System.Text;

namespace WarpXray.Core;

/// <summary>Диагностика обновлений: WarpXray.exe --updatetest [--install]</summary>
public static class CoreUpdateProbe
{
    public static async Task<int> RunAsync(bool install)
    {
        var lines = new List<string>();

        try
        {
            var state = new AppState();
            state.Initialize();

            var releases = await state.CheckCoreUpdatesAsync().ConfigureAwait(false);

            lines.Add("core update check");
            foreach (var release in releases)
            {
                lines.Add(release.Summary);
                lines.Add($"  asset: {release.AssetName}");
                lines.Add($"  url: {release.DownloadUrl}");
                lines.Add($"  sha256: {release.Sha256}");
                lines.Add($"  installPath: {release.InstallPath}");
            }

            if (install)
            {
                foreach (var release in releases.Where(r => r.UpdateAvailable))
                {
                    lines.Add($"installing {release.Core} {release.LatestVersion}…");
                    var progress = new InlineProgress(text => lines.Add("  " + text));
                    var result = await state.InstallCoreUpdateAsync(release, progress).ConfigureAwait(false);
                    lines.Add($"  result: {result.Ok} {result.Message.Replace("\n", " | ")}");
                }
            }

            var failed = releases.Count(r => r.Error != null);
            lines.Insert(0, failed == 0 ? "UPDATE CHECK OK" : "UPDATE CHECK PARTIAL");

            File.WriteAllText(Path.Combine(Paths.DataDir, "updatetest.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Add("EXCEPTION: " + ex);
            File.WriteAllText(Path.Combine(Paths.DataDir, "updatetest.txt"),
                string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
            return 2;
        }
    }

    private sealed class InlineProgress : IProgress<string>
    {
        private readonly Action<string> _report;
        public InlineProgress(Action<string> report) => _report = report;
        public void Report(string value) => _report(value);
    }
}