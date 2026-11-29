using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WarpXray.Core;

namespace WarpXray.Views;

/// <summary>Главная на одну кнопку: подключить/отключить WARP + выбранный сервер.</summary>
public partial class MainPageView : UserControl
{
    private readonly AppState _state;
    private readonly DispatcherTimer _timer;
    private Profile? _config;
    private ChainAnalysis? _analysis;
    private DateTime _analysisStamp;
    private bool _busy;
    private bool _warpPinging;
    private string _warpPingStamp = "";
    private string _ipText = "не проверялся";
    private bool? _ipOk;
    private bool _animActive;
    private bool _lastConnected;
    private string _busyText = "подождите";
    private Storyboard? _idle;
    private Storyboard? _active;

    public MainPageView(AppState state)
    {
        InitializeComponent();

        _state = state;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => RefreshStatus();

        Loaded += (_, _) =>
        {
            RefreshConfig();
            RefreshStatus();
            _timer.Start();
            StartIdlePulse();
            _ = CheckWarpPingAsync(false);
        };

        Unloaded += (_, _) => _timer.Stop();

        _state.Updated += (_, _) =>
        {
            if (IsLoaded) RefreshStatus();
        };
    }

    private Window? Owner => Window.GetWindow(this);

    private static Brush Brush(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    private void RefreshConfig()
    {
        var yaml = _state.ById(_state.Settings.LastYamlProfileId) is { Kind: ProfileKind.MihomoYaml } chosen
            ? chosen
            : _state.Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml);

        if (yaml == null)
        {
            _config = null;
            _analysis = null;
            ConfigText.Text = "WARP-конфиг не создан — «Ещё → Создать WARP-конфиг»";
            return;
        }

        var stamp = File.Exists(yaml.FullPath) ? File.GetLastWriteTime(yaml.FullPath) : DateTime.MinValue;
        if (_config?.Id != yaml.Id || stamp != _analysisStamp)
        {
            _config = yaml;
            _analysisStamp = stamp;

            try
            {
                _analysis = File.Exists(yaml.FullPath) ? MihomoConfig.Analyze(File.ReadAllText(yaml.FullPath)) : null;
            }
            catch
            {
                _analysis = null;
            }

            ConfigText.Text = $"WARP-конфиг: {yaml.Name} · правил: {_analysis?.Rules.Count ?? 0}";
            ConfigText.ToolTip = yaml.FullPath;
            _ = CheckWarpPingAsync(false);
        }
    }

    private void RefreshStatus()
    {
        var warpRunning = _state.Runner.State == CoreState.Running;
        var nodeRunning = _state.Xray.IsRunning;
        var connected = warpRunning || nodeRunning;

        if (connected != _lastConnected)
        {
            _lastConnected = connected;
            SetAnimation(connected);
            _ = CheckWarpPingAsync(true);
        }

        if (_busy)
        {
            BtnTitle.Text = "Подключаю…";
            BtnSub.Text = _busyText;
        }
        else if (connected)
        {
            BtnTitle.Text = "Отключить";
            BtnSub.Text = _state.Settings.NodeOnlyMode && nodeRunning && !warpRunning
                ? "только сервер"
                : "WARP + сервер";
        }
        else
        {
            BtnTitle.Text = "Подключить";
            BtnSub.Text = _state.Settings.NodeOnlyMode ? "только сервер" : "WARP + сервер";
        }

        MainBtn.Background = (Brush)FindResource(connected ? "PanelAlt" : "Accent");
        MainBtn.BorderBrush = Brush(connected ? "#39775D" : "#3E7F63");
        var text = Brush(connected ? "#8FF0C4" : "#062219");
        BtnTitle.Foreground = text;
        BtnSub.Foreground = text;

        StateText.Text = connected ? "Подключено" : "Отключено";
        StateText.Foreground = (Brush)FindResource(connected ? "Ok" : "Text");

        if (warpRunning)
        {
            StateSub.Text = $"WARP работает · порт {_state.Runner.ProbePort}" +
                            (nodeRunning ? $" · сервер {_state.Xray.NodeName}" : "");
        }
        else if (nodeRunning)
        {
            StateSub.Text = $"Только сервер {_state.Xray.NodeName} · socks {_state.Xray.Port} — без WARP и TUN";
        }
        else
        {
            StateSub.Text = "Одно нажатие: WARP и выбранный сервер";
        }

        WarpLine.Text = warpRunning ? $"работает · порт {_state.Runner.ProbePort}" : "не запущен";
        WarpLine.Foreground = (Brush)FindResource(warpRunning ? "Ok" : "MutedBrush");

        var node = nodeRunning
            ? new NodeInfo { Name = _state.Xray.NodeName ?? "—" }
            : _state.SelectedNode();

        if (node == null)
        {
            NodeLine.Text = "не выбран";
            NodeLine.Foreground = (Brush)FindResource("MutedBrush");
            ServerText.Text = "Выбрать сервер";
        }
        else
        {
            var ping = nodeRunning ? "" : node.PingMs is { } ms ? $" · {ms} мс" : "";
            NodeLine.Text = node.Name + ping;
            NodeLine.Foreground = (Brush)FindResource("Text");
            ServerText.Text = "Сменить сервер";
        }

        IpLine.Text = _ipText;
        IpLine.Foreground = (Brush)FindResource(_ipOk switch
        {
            true => "Ok",
            false => "Err",
            _ => "MutedBrush"
        });

        MainBtn.IsEnabled = !_busy;
    }

    private void SetAnimation(bool active)
    {
        if (_animActive == active) return;
        _animActive = active;

        if (active)
        {
            StopIdlePulse();
            _active ??= (Storyboard)FindResource("ActiveStory");
            _active.Begin(this, true);
        }
        else
        {
            try { _active?.Stop(this); } catch { /* не запускалась */ }
            Pulse1.Opacity = 0;
            Pulse2.Opacity = 0;
            StartIdlePulse();
        }
    }

    private void StartIdlePulse()
    {
        _idle ??= (Storyboard)FindResource("IdleStory");
        try { _idle.Begin(this, true); } catch { /* уже идёт */ }
    }

    private void StopIdlePulse()
    {
        try { _idle?.Stop(this); } catch { /* не запускалась */ }
        RingIdle.Opacity = 0.1;
    }

    private async void Main_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var connected = _state.Runner.State == CoreState.Running || _state.Xray.IsRunning;

        if (connected)
        {
            _busy = true;
            _busyText = "отключаю…";
            RefreshStatus();
            try
            {
                await _state.DisconnectAsync();
            }
            finally
            {
                _busy = false;
                RefreshStatus();
                _ = CheckWarpPingAsync(true);
            }
            return;
        }

        var nodeOnly = _state.Settings.NodeOnlyMode;
        var saved = string.IsNullOrEmpty(_state.Settings.LastNodeRaw) ? null : _state.SelectedNode();

        if (nodeOnly && saved == null)
        {
            MessageBox.Show("Выберите сервер в «Ещё → Серверы и подписки»: в режиме «Без WARP» он обязателен.",
                "WarpXray", MessageBoxButton.OK, MessageBoxImage.Information);
            (Owner as MainWindow)?.ShowSection("servers");
            return;
        }

        if (!nodeOnly && !TunReady()) return;

        _busy = true;
        _busyText = nodeOnly || saved != null ? "подождите" : "поднимаю WARP";
        RefreshStatus();

        try
        {
            (bool ok, string message) result;

            if (nodeOnly)
            {
                result = await _state.ConnectNodeOnlyAsync(saved!);
            }
            else if (saved != null)
            {
                result = await _state.ConnectChainAsync(saved);
            }
            else
            {
                // Нет выбранного сервера: WARP → пинг через WARP → лучший по сортировке.
                var progress = new Progress<string>(text =>
                {
                    _busyText = text;
                    RefreshStatus();
                });

                result = await _state.ConnectAutoAsync(progress);
            }

            if (!result.ok)
                MessageBox.Show(result.message, "Не удалось подключиться", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            RefreshStatus();
            _ = CheckWarpPingAsync(true);
        }
    }

    /// <summary>TUN без прав администратора не поднимется: предлагаем перезапуск.</summary>
    private bool TunReady()
    {
        if (_analysis is not { TunEnabled: true } || _state.IsElevated) return true;

        var restarting = WarpXray.App.OfferElevation(Owner,
            "В WARP-конфиге включён TUN. Без прав администратора трафик не пойдёт — " +
            "подключение сразу оборвётся.\n\nПерезапустить WarpXray от администратора?");

        if (!restarting)
            MessageBox.Show("Без прав администратора WARP не запустится: TUN создать нельзя.",
                "Нужны права администратора", MessageBoxButton.OK, MessageBoxImage.Warning);

        return false;
    }

    private void Servers_Click(object sender, RoutedEventArgs e)
    {
        (Owner as MainWindow)?.ShowSection("servers");
    }

    private async void CheckChain_Click(object sender, RoutedEventArgs e)
    {
        CheckBtn.IsEnabled = false;
        _ipText = "проверяю…";
        _ipOk = null;
        RefreshStatus();

        try
        {
            var result = await ChainCheckService.RunAsync(_state);

            WarpLine.Text = result.Lines[0].Ok == true ? "работает" : "не запущен";
            WarpLine.Foreground = (Brush)FindResource(result.Lines[0].Ok == true ? "Ok" : "Err");

            var ipLine = result.Lines[3];
            _ipText = ipLine.Text.Replace("IP через VPN: ", "");
            _ipOk = ipLine.Ok;

            StateSub.Text = result.Summary;
            _state.Logs.Info("chain", result.Summary + " | " + string.Join(" | ", result.Lines.Select(l => l.Text)));
        }
        catch (Exception ex)
        {
            _ipText = "ошибка: " + ex.Message;
            _ipOk = false;
        }
        finally
        {
            CheckBtn.IsEnabled = true;
            RefreshStatus();
        }
    }

    private async Task CheckWarpPingAsync(bool force)
    {
        if (_warpPinging) return;

        var stamp = $"{_config?.Id}:{_analysisStamp.Ticks}:{_state.Runner.State}";
        if (!force && stamp == _warpPingStamp) return;
        _warpPingStamp = stamp;

        _warpPinging = true;
        try
        {
            WarpPingText.Text = "…";
            WarpPingText.Foreground = (Brush)FindResource("MutedBrush");

            var result = await WarpPingService.ProbeAsync(_state, _config);
            WarpPingText.Text = result.Ms is { } ms
                ? $"{ms} мс" + (result.ViaTunnel ? " · через WARP" : "")
                : result.Text.Replace("Пинг WARP: ", "");
            WarpPingText.Foreground = (Brush)FindResource(result.Ok ? "Ok" : "Err");
        }
        catch (Exception ex)
        {
            WarpPingText.Text = "ошибка: " + ex.Message;
            WarpPingText.Foreground = (Brush)FindResource("Err");
        }
        finally
        {
            _warpPinging = false;
        }
    }

    private async void WarpPing_Click(object sender, MouseButtonEventArgs e)
    {
        await CheckWarpPingAsync(true);
    }
}