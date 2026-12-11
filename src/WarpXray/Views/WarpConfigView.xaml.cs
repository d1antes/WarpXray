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
        Loaded += (_, _) =>
        {
            LoadOptions();
            RefreshStatusAsync();
        };
    }

    private Window? Owner => Window.GetWindow(this);

    private void LoadOptions()
    {
        var proto = WarpscoutService.ProtoName(_state.Settings);
        foreach (var item in ProtoBox.Items.OfType<ComboBoxItem>())
            if ((item.Tag as string) == proto) ProtoBox.SelectedItem = item;

        JunkAutoBox.IsChecked = _state.Settings.WarpJunkAuto;
        JunkText.Text = WarpscoutService.JunkText(_state.Settings);
        ScanBtn.Content = $"Сканировать ({proto})";
    }

    private void Proto_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ProtoBox.SelectedItem is not ComboBoxItem item || item.Tag is not string proto) return;

        _state.Settings.WarpProto = proto;
        _state.SaveState();
        ScanBtn.Content = $"Сканировать ({proto})";
        JunkText.Text = WarpscoutService.JunkText(_state.Settings);
    }

    private void JunkAuto_Changed(object sender, RoutedEventArgs e)
    {
        _state.Settings.WarpJunkAuto = JunkAutoBox.IsChecked == true;
        _state.SaveState();
        JunkText.Text = WarpscoutService.JunkText(_state.Settings);
    }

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
        var proto = WarpscoutService.ProtoName(_state.Settings);
        ScanStatus.Text = "скан идёт…";
        LogBox.Text = "warpscout " + WarpscoutService.ScanArguments(_state.Settings);

        try
        {
            var progress = new Progress<string>(text =>
            {
                ScanStatus.Text = text;
                LogBox.Text = text;
            });

            var result = await WarpscoutService.ScanWithRecoveryAsync(_state.Settings, progress);
            _state.SaveState();

            _endpoints = result.Endpoints;
            EndpointList.ItemsSource = _endpoints;
            JunkText.Text = WarpscoutService.JunkText(_state.Settings);

            if (!result.Ok)
            {
                ScanStatus.Text = string.IsNullOrEmpty(result.Note) ? "не удалось" : result.Note;
                LogBox.Text = result.Raw;

                var hint = string.IsNullOrEmpty(result.Note) ? "" : result.Note + "\n\n";
                MessageBox.Show("Скан не дал результатов.\n\n" + hint + FirstLine(result.Raw), "warpscout",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var best = _endpoints.FirstOrDefault(e => e.IsGood) ?? _endpoints.FirstOrDefault();
            EndpointList.SelectedItem = best;
            ScanStatus.Text = $"найдено {_endpoints.Count}, лучший {(best?.Endpoint ?? "—")}" +
                              (string.IsNullOrEmpty(result.Note) ? "" : $" · {result.Note}");
            LogBox.Text = result.Raw.Length > 4000 ? result.Raw[^4000..] : result.Raw;

            _state.Logs.Info("warpscout",
                $"Скан ({proto}): найдено {_endpoints.Count} endpoint'ов, лучший {best?.Endpoint} ({best?.PingText})." +
                (string.IsNullOrEmpty(result.Note) ? "" : " " + result.Note));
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

            // Дефолтные параметры не проходят — один раз подбираем обход и пробуем снова.
            if (!ok && _state.Settings.WarpJunkAuto && _state.Settings.WarpJunkJc <= 0 &&
                WarpscoutService.ProtoName(_state.Settings) != "masque")
            {
                LogBox.Text = "warpscout не отдал конфиг — подбираю параметры обхода (find-junk)…";
                var junk = await WarpscoutService.FindJunkAsync(_state.Settings);

                if (junk.ok && junk.junk != null)
                {
                    WarpscoutService.ApplyJunk(_state.Settings, junk.junk);
                    _state.SaveState();
                    JunkText.Text = WarpscoutService.JunkText(_state.Settings);

                    LogBox.Text = $"Обход jc {junk.junk.Jc} · {junk.junk.Jmin}–{junk.junk.Jmax} — повторяю сборку…";
                    (ok, block, raw) = await WarpscoutService.BuildProxyBlockAsync(
                        _state.Settings, split.Value.ip, split.Value.port);
                }
                else
                {
                    raw = raw + Environment.NewLine + Environment.NewLine + junk.raw;
                }
            }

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
                Name = $"WARP {WarpscoutService.ProtoDisplay(_state.Settings)} · {chosen.LocationText}",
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