using System.Text;
using System.Windows;
using System.Windows.Controls;
using WarpXray.Core;

namespace WarpXray.Views;

public partial class WarpConfigView : UserControl
{
    private readonly AppState _state;
    private List<WarpscoutEndpoint> _endpoints = new();
    private bool _busy;

    public WarpConfigView(AppState state)
    {
        InitializeComponent();
        _state = state;
        Loaded += (_, _) => RefreshStatusAsync();
    }

    private Window? Owner => Window.GetWindow(this);

    private async void RefreshStatusAsync()
    {
        var exe = WarpscoutService.Locate(_state.Settings);
        if (exe == null)
        {
            AccountText.Text = " warpscout.exe не найден. Положите его в папку cores рядом с WarpXray.exe.";
            return;
        }

        var version = await WarpscoutService.VersionAsync(_state.Settings);
        AccountText.Text = $"warpscout: {version}  ·  аккаунт WARP: " +
                           (WarpscoutService.HasAccount
                               ? "есть (" + WarpscoutService.AccountFile + ")"
                               : "нет — нажмите «Регистрация WARP»");
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => RefreshStatusAsync();

    private async void Register_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        LogBox.Text = "Регистрация WARP-аккаунта…";

        try
        {
            var (ok, output) = await WarpscoutService.RegisterAsync(_state.Settings);
            LogBox.Text = output;
            _state.Logs.Info("warpscout", ok
                ? "WARP-аккаунт зарегистрирован."
                : "Регистрация WARP не удалась: " + FirstLine(output));
            RefreshStatusAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        if (!WarpscoutService.HasAccount)
        {
            MessageBox.Show("Сначала зарегистрируйте WARP-аккаунт.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _busy = true;
        ScanBtn.IsEnabled = false;
        ScanStatus.Text = "скан идёт…";
        LogBox.Text = "warpscout scan -p awg -P -exclude-node DME,LED -json";

        try
        {
            var (ok, endpoints, raw) = await WarpscoutService.ScanAsync(_state.Settings);

            _endpoints = endpoints;
            EndpointList.ItemsSource = _endpoints;

            if (!ok)
            {
                ScanStatus.Text = "не удалось";
                LogBox.Text = raw;
                MessageBox.Show("Скан не дал результатов.\n\n" + FirstLine(raw), "warpscout",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var best = _endpoints.FirstOrDefault(e => e.IsGood) ?? _endpoints.FirstOrDefault();
            EndpointList.SelectedItem = best;
            ScanStatus.Text = $"найдено {_endpoints.Count}, лучший {(best?.Endpoint ?? "—")}";
            LogBox.Text = raw.Length > 4000 ? raw[^4000..] : raw;

            _state.Logs.Info("warpscout", $"Скан: найдено {_endpoints.Count} endpoint'ов, лучший {best?.Endpoint} ({best?.PingText}).");
        }
        finally
        {
            ScanBtn.IsEnabled = true;
            _busy = false;
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var chosen = EndpointList.SelectedItem as WarpscoutEndpoint
                     ?? _endpoints.FirstOrDefault(x => x.IsGood)
                     ?? _endpoints.FirstOrDefault();

        if (chosen == null)
        {
            MessageBox.Show("Сначала просканируйте endpoint'ы.", "WarpXray", MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var split = WarpscoutService.SplitEndpoint(chosen.Endpoint);
        if (split == null)
        {
            MessageBox.Show("Не удалось разобрать endpoint: " + chosen.Endpoint, "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _busy = true;
        CreateBtn.IsEnabled = false;
        LogBox.Text = $"Собираю WARP-конфиг для {chosen.Endpoint}…";

        try
        {
            var (ok, block, raw) = await WarpscoutService.BuildProxyBlockAsync(
                _state.Settings, split.Value.ip, split.Value.port);

            if (!ok)
            {
                LogBox.Text = raw;
                MessageBox.Show("warpscout не отдал блок proxies.\n\n" + FirstLine(raw), "WarpXray",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var port = CoreLocator.FindFreePort(7899);
            var yaml = WarpscoutService.BuildProfile(block, port, null, _state.Settings.XraySocksPort);

            Directory.CreateDirectory(Paths.ConfigsDir);
            var fileName = $"warp-{DateTime.Now:yyyyMMdd-HHmmss}.yaml";
            var path = Path.Combine(Paths.ConfigsDir, fileName);
            await File.WriteAllTextAsync(path, yaml, new UTF8Encoding(false));

            var mihomo = CoreLocator.Mihomo(_state.Settings);
            var valid = true;
            var output = "ядро mihomo не найдено — проверка пропущена";

            if (mihomo != null)
            {
                var test = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{path}\"", 30000);
                valid = test.ExitCode == 0;
                output = SecretMasker.Mask(test.Combined.Trim());
            }

            LogBox.Text = output;

            if (!valid)
            {
                MessageBox.Show("Конфиг не прошёл проверку mihomo -t, профиль не добавлен.\n\n" + output,
                    "WarpXray", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var profile = new Profile
            {
                Name = $"WARP AWG · {chosen.LocationText}",
                Kind = ProfileKind.MihomoYaml,
                FileName = fileName,
                Source = "warpscout",
                Group = "WARP",
                LastCheckOk = true,
                LastCheckText = $"endpoint {chosen.Endpoint}, TUN"
            };

            _state.Profiles.Add(profile);
            _state.Settings.LastYamlProfileId = profile.Id;
            _state.SaveState();
            _state.Notify();
            _state.Logs.Info("warpscout",
                $"Создан профиль «{profile.Name}»: {path} (endpoint {chosen.Endpoint}, {chosen.PingText}).");

            MessageBox.Show(
                $"Профиль «{profile.Name}» создан.\n\n" +
                $"Endpoint: {chosen.Endpoint}\nУзел: {chosen.Node} · {chosen.LocationText}\nПинг в туннеле: {chosen.PingText}\n\n" +
                "В нём уже есть TUN, группа Cloudflare и правила под цепочку с xray.\n" +
                "Дальше: Подписки → «Подключить» у сервера — WARP соберётся с узлом.",
                "Готово", MessageBoxButton.OK, MessageBoxImage.Information);

            (Window.GetWindow(this) as MainWindow)?.ShowSection("profiles");
        }
        catch (Exception ex)
        {
            LogBox.Text = ex.Message;
            MessageBox.Show("Не удалось собрать профиль: " + ex.Message, "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            CreateBtn.IsEnabled = true;
            _busy = false;
        }
    }

    private void OpenYaml_Click(object sender, RoutedEventArgs e)
    {
        (Window.GetWindow(this) as MainWindow)?.ShowSection("yaml");
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
        return line.Length > 200 ? line[..200] : line;
    }
}