using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WarpXray.Core;
using WarpXray.Views;

namespace WarpXray;

public partial class MainWindow : Window
{
    private readonly AppState _state;
    private readonly Dictionary<string, UserControl> _views = new();
    private readonly DispatcherTimer _timer;
    private bool _exitRequested;
    private bool _trayHintShown;
    private string _current = "home";
    private System.Windows.Forms.NotifyIcon? _tray;

    public MainWindow()
    {
        InitializeComponent();

        _state = App.State;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) =>
        {
            if (!IsVisible) return;
            RefreshStatus();
        };
        _timer.Start();

        _state.Updated += (_, _) =>
        {
            if (IsVisible) RefreshStatus();
        };

        // Если WARP оборвался не по кнопке, а из-за сбоя, пользователь должен увидеть причину.
        _state.Monitor.ChainFailed += (_, reason) => Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                MessageBox.Show(this,
                    $"WARP отключён автоматически: {reason}.\n\nПодробности — в журнале приложения.",
                    "WarpXray", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch
            {
                // окно могло уже закрываться
            }
        }));

        LoadView("home");
        RefreshStatus();
        SetupTray();
    }

    /// <summary>Разрешает реальное закрытие (перезапуск от администратора), минуя сворачивание в трей.</summary>
    public void AllowExit() => _exitRequested = true;

    public void ShowSection(string tag)
    {
        if (tag is "routing" or "settings" or "servers" or "home" or "warp")
            LoadView(tag);
    }

    public void ShowYamlFor(Profile profile)
    {
        if (string.IsNullOrEmpty(profile.FullPath) || !File.Exists(profile.FullPath)) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(profile.FullPath)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // файл не открылся — остаётся путь в профиле
        }
    }

    private void LoadView(string tag)
    {
        if (!_views.TryGetValue(tag, out var view))
        {
            view = tag switch
            {
                "servers" => new ServersView(_state),
                "routing" => new RoutingView(_state),
                "settings" => new SettingsView(_state),
                "warp" => new WarpConfigView(_state),
                _ => new MainPageView(_state)
            };
            _views[tag] = view;
        }

        Host.Content = view;
        BackBtn.Visibility = tag == "home" ? Visibility.Collapsed : Visibility.Visible;
        _current = tag;

        if (view is RoutingView routing) routing.SyncWithState();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => LoadView("home");

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && _current != "home")
        {
            LoadView("home");
            e.Handled = true;
        }
    }

    private void RefreshStatus()
    {
        var runner = _state.Runner;
        var connected = runner.State == CoreState.Running || _state.Xray.IsRunning;

        StatusDot.Fill = (Brush)FindResource(connected ? "Ok" : "Err");
        StatusText.Text = connected ? "Подключено" : "Отключено";
        StatusText.Foreground = (Brush)FindResource(connected ? "Ok" : "MutedBrush");
        StatusPill.Background = (Brush)new BrushConverter().ConvertFrom(connected ? "#0E211B" : "#11251E")!;
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        menu.Items.Add(MenuItem("Серверы и подписки", () => LoadView("servers")));
        menu.Items.Add(MenuItem("Создать WARP-конфиг…", OpenWarpConfig));
        menu.Items.Add(MenuItem("Импорт WARP-конфига…", () => _ = ImportConfigAsync()));
        menu.Items.Add(MenuItem("Папка конфигов", () => OpenFolder(Paths.ConfigsDir)));
        menu.Items.Add(MenuItem("Канал в Telegram", OpenTelegram));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Маршрутизация", () => LoadView("routing")));
        menu.Items.Add(MenuItem("Настройки", () => LoadView("settings")));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Выход", ExitFromTray));

        menu.IsOpen = true;
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void OpenWarpConfig()
    {
        var window = new Window
        {
            Title = "Создать WARP-конфиг",
            Width = 1120,
            Height = 780,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("Bg"),
            Content = new WarpConfigView(_state)
        };

        window.ShowDialog();
        LoadView("home");
    }

    private async Task ImportConfigAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт конфигурации WARP",
            Filter = "Конфигурации|*.yaml;*.yml;*.json;*.conf|Все файлы|*.*"
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var profile = _state.AddFile(dialog.FileName);
            _state.Settings.LastYamlProfileId = profile.Id;
            _state.SaveState();

            if (profile.Kind == ProfileKind.MihomoYaml) await ApplySavedRulesAsync(profile);
            LoadView("home");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Не удалось импортировать", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Дописывает сохранённые правила в импортированный YAML (с проверкой и бэкапом).</summary>
    private async Task ApplySavedRulesAsync(Profile profile)
    {
        if (RulePreset.Count == 0) return;

        try
        {
            var original = await File.ReadAllTextAsync(profile.FullPath);
            var updated = RulePreset.ApplyToYaml(original);
            if (string.Equals(original, updated, StringComparison.Ordinal)) return;

            var mihomo = CoreLocator.Mihomo(_state.Settings);
            if (mihomo == null) return;

            Directory.CreateDirectory(Paths.RuntimeDir);
            var probe = Path.Combine(Paths.RuntimeDir, "import-validate.yaml");
            await File.WriteAllTextAsync(probe, updated, new System.Text.UTF8Encoding(false));

            var test = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{probe}\"", 30000);
            if (test.ExitCode != 0)
            {
                _state.Logs.Warn("routing", "Сохранённые правила не добавлены: mihomo -t не принял конфиг.");
                return;
            }

            BackupService.Backup(profile.FullPath, "import-rules");
            await File.WriteAllTextAsync(profile.FullPath, updated, new System.Text.UTF8Encoding(false));
            _state.Logs.Info("routing", $"К импортированному конфигу «{profile.Name}» добавлены сохранённые правила.");
        }
        catch (Exception ex)
        {
            _state.Logs.Warn("routing", "Не удалось применить сохранённые правила: " + ex.Message);
        }
    }

    private static void OpenTelegram()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://t.me/dagneuxproxy")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть Telegram: " + ex.Message, "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть папку: " + ex.Message, "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TryEnableDarkTitleBar();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_exitRequested && _state.Settings.MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _timer.Stop();
        _state.Monitor.Stop();
        try { _tray?.Dispose(); } catch { /* значок уже снят */ }

        if (_state.Runner.State is CoreState.Running or CoreState.Starting)
        {
            try
            {
                _state.Runner.StopAsync().Wait(4000);
            }
            catch
            {
                // при выходе достаточно попытки корректной остановки
            }
        }

        _state.Xray.Stop();
        base.OnClosing(e);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        if (WindowState == WindowState.Minimized && _state.Settings.MinimizeToTray)
            HideToTray();
    }

    /// <summary>Значок в трее: окно можно свернуть/закрыть, приложение остаётся работать в фоне.</summary>
    private void SetupTray()
    {
        try
        {
            var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream;
            if (stream == null) return;

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Открыть WarpXray", null, (_, _) => RestoreFromTray());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Отключить VPN", null, async (_, _) => await _state.DisconnectAsync());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Выход", null, (_, _) => ExitFromTray());

            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = new System.Drawing.Icon(stream),
                Text = "WarpXray",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.DoubleClick += (_, _) => RestoreFromTray();
        }
        catch
        {
            // без трея приложение продолжает работать обычным окном
        }
    }

    private void HideToTray()
    {
        if (_tray == null)
        {
            WindowState = WindowState.Minimized;
            return;
        }

        Hide();
        ShowInTaskbar = false;
        WindowState = WindowState.Minimized;

        if (_trayHintShown) return;
        _trayHintShown = true;
        try
        {
            _tray.ShowBalloonTip(2500, "WarpXray", "Свёрнуто в трей — двойной клик, чтобы открыть.",
                System.Windows.Forms.ToolTipIcon.Info);
        }
        catch
        {
            // подсказки могут быть отключены в системе
        }
    }

    private void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = WindowState.Normal;
        Activate();
        RefreshStatus();
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        if (_tray != null) _tray.Visible = false;
        Close();
    }

    private void TryEnableDarkTitleBar()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var enabled = 1;
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch
        {
            // на старых сборках Windows заголовок останется системным
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}