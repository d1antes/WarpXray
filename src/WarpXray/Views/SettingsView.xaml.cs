using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WarpXray.Core;

namespace WarpXray.Views;

public partial class SettingsView : UserControl
{
    private readonly AppState _state;
    private bool _loading;

    public SettingsView(AppState state)
    {
        InitializeComponent();

        _state = state;
        PolicyBox.Items.Add(new ComboBoxItem { Content = "Останавливать цепочку", Tag = "StopChain" });
        PolicyBox.Items.Add(new ComboBoxItem { Content = "Переходить на резервный профиль", Tag = "Fallback" });
        PolicyBox.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            FallbackBox.IsEnabled = GetPolicy() == "Fallback";
        };

        foreach (var minutes in SubscriptionSchedule.Intervals)
            SubIntervalBox.Items.Add(new ComboBoxItem { Content = SubscriptionSchedule.Label(minutes), Tag = minutes });

        Loaded += (_, _) => Fill();
    }

    private void Fill()
    {
        _loading = true;
        try
        {
            var settings = _state.Settings;

            MihomoPathBox.Text = settings.MihomoPath;
            XrayPathBox.Text = settings.XrayPath;
            AwgPathBox.Text = settings.AwgPath;

            SocksPortBox.Text = settings.XraySocksPort.ToString();
            HttpPortBox.Text = settings.XrayHttpPort.ToString();

            PolicyBox.SelectedIndex = settings.FailurePolicy == "Fallback" ? 1 : 0;

            var choices = new List<ChainChoice> { new() { Id = "", Name = "— не выбран —" } };
            choices.AddRange(_state.Profiles.Where(p => p.CanRun)
                .Select(p => new ChainChoice { Id = p.Id, Name = p.Name }));

            FallbackBox.ItemsSource = choices;
            FallbackBox.SelectedItem = choices.FirstOrDefault(c => c.Id == settings.FallbackProfileId) ?? choices[0];
            FallbackBox.IsEnabled = settings.FailurePolicy == "Fallback";

            KillSwitchBox.IsChecked = settings.KillSwitch;
            AutoStartBox.IsChecked = AutoStart.IsEnabled();
            TrayBox.IsChecked = settings.MinimizeToTray;
            AdminPromptBox.IsChecked = settings.AutoRequestAdmin;

            AutoCheckUpdatesBox.IsChecked = settings.AutoCheckCoreUpdates;
            AutoInstallUpdatesBox.IsChecked = settings.AutoInstallCoreUpdates;

            AutoSubsBox.IsChecked = settings.AutoUpdateSubscriptions;
            SubIntervalBox.SelectedItem = SubIntervalBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => (int)(i.Tag ?? 0) == settings.SubscriptionUpdateMinutes)
                ?? SubIntervalBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)(i.Tag ?? 0) == 60);
            RenderSubStatus();
            PortableText.Text = _state.IsPortable
                ? "Portable: профили, логи и конфиги лежат в папке data рядом с exe."
                : "Установка: данные лежат в %APPDATA%\\WarpXray.";
            RenderUpdates(_state.CoreReleases, settings.LastCoreUpdateCheck);

            DataDirText.Text = Paths.DataDir;

            TunText.Text = CoreLocator.TunsSupported
                ? "wintun.dll найден: TUN возможен (нужны права администратора)"
                : "wintun.dll не найден рядом с приложением";

            CoreStatusText.Text = "Нажмите «Проверить все ядра», чтобы получить версии.";
        }
        finally
        {
            _loading = false;
        }
    }

    private string GetPolicy() =>
        (PolicyBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "StopChain";

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var owner = Window.GetWindow(this);
        if (owner == null) return;

        var dialog = new OpenFileDialog
        {
            Title = "Выберите исполняемый файл ядра",
            Filter = "Исполняемые файлы|*.exe|Все файлы|*.*"
        };

        if (dialog.ShowDialog(owner) != true) return;

        switch (button.Tag as string)
        {
            case "mihomo": MihomoPathBox.Text = dialog.FileName; break;
            case "xray": XrayPathBox.Text = dialog.FileName; break;
            case "awg": AwgPathBox.Text = dialog.FileName; break;
        }
    }

    private async void CheckOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;

        var path = (button.Tag as string) switch
        {
            "mihomo" => MihomoPathBox.Text.Trim(),
            "xray" => XrayPathBox.Text.Trim(),
            "awg" => AwgPathBox.Text.Trim(),
            _ => ""
        };

        var (ok, _) = await CoreLocator.ProbeVersionAsync(path);
        var name = (button.Tag as string) ?? "ядро";

        CoreStatusText.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "Ok" : "Err");
        CoreStatusText.Text = ok ? $"{name}: OK" : $"{name}: не найден или не запускается";
    }

    private async void CheckCores_Click(object sender, RoutedEventArgs e)
    {
        CoreStatusText.Text = "Проверка…";

        var lines = new List<string>();
        var allOk = true;

        var (okM, _) = await CoreLocator.ProbeVersionAsync(MihomoPathBox.Text.Trim());
        lines.Add(okM ? "mihomo: OK" : "mihomo: не найден");
        allOk &= okM;

        var (okX, _) = await CoreLocator.ProbeVersionAsync(XrayPathBox.Text.Trim());
        lines.Add(okX ? "xray: OK" : "xray: не найден");
        allOk &= okX;

        var awg = AwgPathBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(awg))
        {
            var (okA, _) = await CoreLocator.ProbeVersionAsync(awg, "-version");
            lines.Add(okA ? "awg: OK" : "awg: не запускается");
            allOk &= okA;
        }
        else
        {
            lines.Add("awg: не требуется");
        }

        lines.Add(CoreLocator.TunsSupported ? "TUN: доступен" : "TUN: нет wintun.dll");
        allOk &= CoreLocator.TunsSupported;

        CoreStatusText.Foreground = (System.Windows.Media.Brush)FindResource(allOk ? "Ok" : "Err");
        CoreStatusText.Text = string.Join(Environment.NewLine, lines);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SocksPortBox.Text.Trim(), out var socks) || socks is < 1 or > 65535)
        {
            MessageBox.Show("SOCKS-порт должен быть числом от 1 до 65535.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(HttpPortBox.Text.Trim(), out var http) || http is < 1 or > 65535)
        {
            MessageBox.Show("HTTP-порт должен быть числом от 1 до 65535.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (socks == http)
        {
            MessageBox.Show("SOCKS и HTTP порты должны различаться.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var settings = _state.Settings;
        settings.MihomoPath = MihomoPathBox.Text.Trim();
        settings.XrayPath = XrayPathBox.Text.Trim();
        settings.AwgPath = AwgPathBox.Text.Trim();
        settings.XraySocksPort = socks;
        settings.XrayHttpPort = http;
        settings.FailurePolicy = GetPolicy();
        settings.FallbackProfileId = (FallbackBox.SelectedItem as ChainChoice) is { Id.Length: > 0 } choice
            ? choice.Id
            : null;
        settings.KillSwitch = KillSwitchBox.IsChecked == true;
        settings.MinimizeToTray = TrayBox.IsChecked == true;
        settings.AutoRequestAdmin = AdminPromptBox.IsChecked == true;
        settings.AutoCheckCoreUpdates = AutoCheckUpdatesBox.IsChecked == true;
        settings.AutoInstallCoreUpdates = AutoInstallUpdatesBox.IsChecked == true;
        settings.AutoUpdateSubscriptions = AutoSubsBox.IsChecked == true;
        settings.SubscriptionUpdateMinutes =
            (SubIntervalBox.SelectedItem as ComboBoxItem)?.Tag as int? ?? 60;

        var autoStartOk = AutoStart.Set(AutoStartBox.IsChecked == true);

        _state.SaveState();
        _state.Logs.Info("settings", "Настройки сохранены.");
        _state.Notify();

        if (!autoStartOk)
            MessageBox.Show("Настройки сохранены, но автозапуск изменить не удалось (нет доступа к реестру HKCU).",
                "Автозапуск", MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            MessageBox.Show("Настройки сохранены.", "WarpXray", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void RenderSubStatus()
    {
        var settings = _state.Settings;
        var lines = new List<string> { $"подписок: {_state.Subscriptions.Count}" };

        if (!settings.AutoUpdateSubscriptions)
        {
            lines.Add("автообновление выключено");
        }
        else
        {
            lines.Add($"интервал: {SubscriptionSchedule.IntervalText(settings)}");
            if (settings.LastSubscriptionUpdate is { } last) lines.Add($"последнее: {last:dd.MM HH:mm}");
            if (SubscriptionSchedule.NextRun(settings) is { } next) lines.Add($"следующее: {next:dd.MM HH:mm}");
        }

        SubStatusText.Text = string.Join(" · ", lines);
    }

    private async void RefreshSubs_Click(object sender, RoutedEventArgs e)
    {
        if (_state.Subscriptions.Count == 0)
        {
            MessageBox.Show("Подписок пока нет — добавьте их на главной странице кнопкой «+» в блоке «Подписки».", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SubStatusText.Text = "Обновление подписок…";
        var updated = await _state.RefreshAllSubscriptionsAsync();
        _state.Settings.LastSubscriptionUpdate = DateTime.Now;
        RenderSubStatus();
        SubStatusText.Text += $" · обновлено: {updated}";
    }

    private void RenderUpdates(IReadOnlyList<CoreRelease> releases, DateTime? lastCheck)
    {
        if (releases.Count == 0)
        {
            UpdateStatusText.Text = lastCheck.HasValue
                ? $"Последняя проверка: {lastCheck:dd.MM.yyyy HH:mm}. Нажмите «Проверить обновления»."
                : "Не проверялось.";
            return;
        }

        var lines = releases.Select(r => r.Summary).ToList();
        if (lastCheck.HasValue) lines.Add($"Проверено: {lastCheck:dd.MM.yyyy HH:mm}");
        UpdateStatusText.Text = string.Join(Environment.NewLine, lines);
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (owner == null) return;

        UpdateStatusText.Text = "Проверка релизов на GitHub…";
        var releases = await _state.CheckCoreUpdatesAsync();
        RenderUpdates(releases, _state.Settings.LastCoreUpdateCheck);

        if (releases.All(r => r.Error != null))
            MessageBox.Show("Не удалось получить данные GitHub. Проверьте интернет или повторите позже.",
                "Обновление ядер", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void InstallUpdates_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (owner == null) return;

        var available = _state.CoreReleases.Where(r => r.UpdateAvailable).ToList();
        if (available.Count == 0)
        {
            MessageBox.Show("Нет данных об обновлениях. Сначала нажмите «Проверить обновления».",
                "Обновление ядер", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if ((_state.Runner.State is CoreState.Running or CoreState.Starting) &&
            !Dialogs.Confirm(owner, "Обновление ядер",
                "Ядро будет остановлено на время замены и запущено снова. Продолжить?", "Обновить"))
        {
            return;
        }

        var messages = new List<string>();
        var progress = new Progress<string>(text => UpdateStatusText.Text = text);

        foreach (var release in available)
        {
            var result = await _state.InstallCoreUpdateAsync(release, progress);
            messages.Add((result.Ok ? "OK: " : "ОШИБКА: ") + result.Message);
        }

        Dialogs.ShowText(owner, "Обновление ядер",
            string.Join(Environment.NewLine + Environment.NewLine, messages));

        var refreshed = await _state.CheckCoreUpdatesAsync();
        RenderUpdates(refreshed, _state.Settings.LastCoreUpdateCheck);
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => OpenFolder(Paths.DataDir);

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => OpenFolder(Paths.LogsDir);

    private void OpenBackups_Click(object sender, RoutedEventArgs e) => OpenFolder(Paths.BackupsDir);

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть папку: " + ex.Message, "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Admin_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (owner == null) return;

        var confirmed = Dialogs.Confirm(owner, "Перезапуск от администратора",
            "Приложение будет закрыто и запущено с правами администратора. Текущее подключение будет остановлено.",
            "Перезапустить");
        if (!confirmed) return;

        await _state.DisconnectAsync();

        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось запросить права администратора: " + ex.Message,
                "WarpXray", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}