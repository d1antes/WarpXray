using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WarpXray.Core;

namespace WarpXray.Views;

/// <summary>Подписки и серверы: список узлов, пинг, выбор сервера для большой кнопки.</summary>
public partial class ServersView : UserControl
{
    private readonly AppState _state;
    private bool _refreshingSubs;
    private string _subsStamp = "";
    private DateTime _nodesStamp = DateTime.MinValue;
    private bool _pinging;
    private int _pingDone;

    public ServersView(AppState state)
    {
        InitializeComponent();

        _state = state;
        NoWarpBox.IsChecked = _state.Settings.NodeOnlyMode;

        Loaded += (_, _) => RefreshAll();
        _state.Updated += (_, _) => { if (IsLoaded) SyncSubscriptions(); };
    }

    private Window? Owner => Window.GetWindow(this);

    private void RefreshAll()
    {
        RefreshSubs();
        SubAutoText.Text = AutoUpdateText();
    }

    private void RefreshSubs()
    {
        var keepId = (SubList.SelectedItem as Profile)?.Id;
        var subscriptions = _state.Subscriptions;

        _refreshingSubs = true;
        try
        {
            SubList.ItemsSource = null;
            SubList.ItemsSource = subscriptions;
            SubList.SelectedItem = subscriptions.FirstOrDefault(p => p.Id == keepId) ?? subscriptions.FirstOrDefault();
            SubAutoText.Text = AutoUpdateText();
        }
        finally
        {
            _refreshingSubs = false;
        }

        _subsStamp = SubsStamp();
        _nodesStamp = DateTime.MinValue;

        if (subscriptions.Count == 0)
        {
            NodeList.ItemsSource = null;
            PingText.Text = "Подписок нет — нажмите «+» слева и вставьте ссылку.";
            return;
        }

        LoadNodes(true);
    }

    private void SyncSubscriptions()
    {
        if (_state.Subscriptions.Count == 0) return;
        if (SubsStamp() == _subsStamp) return;

        var keepId = (SubList.SelectedItem as Profile)?.Id;
        _subsStamp = SubsStamp();
        RefreshSubs();

        if (keepId != null) SubList.SelectedItem = _state.Subscriptions.FirstOrDefault(p => p.Id == keepId);
    }

    private string SubsStamp() => string.Join("|", _state.Subscriptions.Select(s =>
        $"{s.Id}:{s.UpdatedAt.Ticks}:{s.NodeCount}:{s.LastCheckOk}"));

    private string AutoUpdateText()
    {
        var settings = _state.Settings;
        if (!settings.AutoUpdateSubscriptions) return "Авто: выключено";

        var next = SubscriptionSchedule.NextRun(settings);
        return $"Авто: {SubscriptionSchedule.IntervalText(settings)}" +
               (next is { } time ? $" · в {time:HH:mm}" : "");
    }

    private void LoadNodes(bool force = false)
    {
        if (SubList.SelectedItem is not Profile profile)
        {
            NodeList.ItemsSource = null;
            PingText.Text = "Выберите подписку слева.";
            return;
        }

        if (!force && profile.UpdatedAt == _nodesStamp && NodeList.ItemsSource is IEnumerable<NodeInfo>) return;
        _nodesStamp = profile.UpdatedAt;

        var nodes = _state.SubscriptionNodes(profile);
        var sorted = nodes.OrderBy(n => n.PingMs ?? long.MaxValue).ToList();
        NodeList.ItemsSource = sorted;

        var selected = _state.Settings.LastNodeRaw;
        if (!string.IsNullOrEmpty(selected))
            NodeList.SelectedItem = sorted.FirstOrDefault(n => n.Raw == selected);

        if (nodes.Count == 0)
            PingText.Text = $"«{profile.Name}»: серверов нет — нажмите «↻», чтобы обновить подписку.";
        else if (nodes.All(n => n.PingMs is null))
            PingText.Text = $"«{profile.Name}»: {nodes.Count} серверов · пинг не проверялся";
        else
            PingText.Text = $"«{profile.Name}»: {nodes.Count} серверов · проверено {nodes.Count(n => n.PingMs is not null)}";
    }

    private void Sub_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingSubs || !IsLoaded) return;
        LoadNodes(true);
    }

    private void Node_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (NodeList.SelectedItem is NodeInfo node) _state.SelectNode(node);
    }

    private void NoWarp_Changed(object sender, RoutedEventArgs e)
    {
        _state.Settings.NodeOnlyMode = NoWarpBox.IsChecked == true;
        _state.SaveState();
        _state.Logs.Info("chain", NoWarpBox.IsChecked == true
            ? "Режим «Без WARP»: будет подниматься только узел на socks."
            : "Режим по умолчанию: WARP + узел.");
    }

    private async void ConnectNode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NodeInfo node }) return;

        _state.SelectNode(node);

        if (_state.Settings.NodeOnlyMode)
        {
            var (ok, message) = await _state.ConnectNodeOnlyAsync(node);
            if (!ok) MessageBox.Show(message, "Не удалось подключиться", MessageBoxButton.OK, MessageBoxImage.Warning);
            else (Owner as MainWindow)?.ShowSection("home");
            return;
        }

        var (chainOk, chainText) = await _state.ConnectChainAsync(node);
        if (!chainOk) MessageBox.Show(chainText, "Не удалось подключиться", MessageBoxButton.OK, MessageBoxImage.Warning);
        else (Owner as MainWindow)?.ShowSection("home");
    }

    private async void Ping_Click(object sender, RoutedEventArgs e)
    {
        if (_pinging || SubList.SelectedItem is not Profile profile)
        {
            if (!_pinging) PingText.Text = "Сначала добавьте подписку.";
            return;
        }

        // Пинг считается через WARP: без него узлы провайдера часто недоступны.
        if (!_state.Settings.NodeOnlyMode && _state.Runner.State != CoreState.Running)
        {
            var yaml = _state.ById(_state.Settings.LastYamlProfileId) is { Kind: ProfileKind.MihomoYaml } chosen
                ? chosen
                : _state.Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml);

            if (yaml == null)
            {
                PingText.Text = "Нет WARP-конфига — создайте его в «Ещё → Создать WARP-конфиг».";
                PingText.Foreground = (Brush)FindResource("Err");
                return;
            }

            PingText.Text = "Поднимаю WARP — пинг пойдёт через него…";
            PingText.Foreground = (Brush)FindResource("MutedBrush");

            if (!_state.IsElevated && TunNeedsAdmin(yaml))
            {
                PingText.Text = "Для пинга через WARP нужны права администратора — перезапустите приложение от админа.";
                PingText.Foreground = (Brush)FindResource("Err");
                return;
            }

            if (!await _state.ConnectAsync(yaml))
            {
                PingText.Text = "WARP не поднялся: " + (_state.Runner.LastError ?? "см. журнал");
                PingText.Foreground = (Brush)FindResource("Err");
                return;
            }
        }

        var nodes = (NodeList.ItemsSource as IEnumerable<NodeInfo>)?.ToList() ?? new List<NodeInfo>();
        if (nodes.Count == 0)
        {
            await _state.RefreshSubscriptionAsync(profile);
            nodes = _state.SubscriptionNodes(profile);
            NodeList.ItemsSource = nodes;
        }

        if (nodes.Count == 0)
        {
            PingText.Text = "В подписке нет серверов.";
            return;
        }

        _pinging = true;
        _pingDone = 0;
        PingText.Text = $"Проверяю {nodes.Count} серверов через узел…";

        try
        {
            var progress = new Progress<int>(done => PingText.Text = $"Пинг: {done}/{nodes.Count}…");

            var live = new Progress<ProxyPingResult>(result =>
            {
                result.Node.PingMs = result.Ms;
                result.Node.PingText = result.Ms is { } liveMs ? $"{liveMs} мс" : "n/a";
                if (++_pingDone % 5 == 0) ResortNodes();
            });

            var selected = NodeList.SelectedItem as NodeInfo;
            await ProxyPingService.ProbeAsync(_state.Settings, nodes, 20, 2, progress, live);

            var sorted = nodes.OrderBy(n => n.PingMs ?? long.MaxValue).ToList();
            NodeList.ItemsSource = sorted;

            if (selected != null)
                NodeList.SelectedItem = sorted.FirstOrDefault(n => ReferenceEquals(n, selected));

            var answered = sorted.Count(n => n.PingMs.HasValue);
            PingText.Text = answered == 0
                ? "Ни один сервер не ответил"
                : $"Пинг: лучший {sorted[0].Name} — {sorted[0].PingMs} мс, отвечают {answered} из {sorted.Count}";
            PingText.Foreground = (Brush)FindResource(answered == 0 ? "Err" : "MutedBrush");

            _state.Logs.Info("ping", $"{profile.Name}: отвечают {answered} из {sorted.Count} через узел.");
        }
        catch (Exception ex)
        {
            PingText.Text = "Пинг не удался: " + ex.Message;
            PingText.Foreground = (Brush)FindResource("Err");
        }
        finally
        {
            _pinging = false;
        }
    }

    private void ResortNodes()
    {
        if (NodeList.ItemsSource is not IEnumerable<NodeInfo> source) return;

        var selected = NodeList.SelectedItem as NodeInfo;
        var list = source.OrderBy(n => n.PingMs ?? long.MaxValue).ToList();
        NodeList.ItemsSource = list;

        if (selected != null)
            NodeList.SelectedItem = list.FirstOrDefault(n => ReferenceEquals(n, selected));
    }

    private async void AddSub_Click(object sender, RoutedEventArgs e)
    {
        if (Owner is not Window owner) return;

        var initial = "";
        try
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText().Trim();
                if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    (text.Contains('.') && !text.Contains(' ')))
                    initial = text;
            }
        }
        catch
        {
            // буфер обмена может быть недоступен
        }

        var values = Dialogs.AskFields(owner, "Новая подписка",
            "Вставьте ссылку подписки — серверы и пинг появятся здесь же. " +
            "Можно без https:// — добавится автоматически.",
            new Dialogs.FieldSpec { Key = "name", Label = "Название", Value = "Подписка" },
            new Dialogs.FieldSpec { Key = "url", Label = "URL или домен подписки", Value = initial });

        if (values == null) return;

        try
        {
            var profile = _state.AddSubscription(values.GetValueOrDefault("name", "Подписка"),
                values.GetValueOrDefault("url", ""));

            PingText.Text = $"Загружаю «{profile.Name}»…";
            await _state.RefreshSubscriptionAsync(profile);

            RefreshSubs();
            SubList.SelectedItem = _state.Subscriptions.FirstOrDefault(p => p.Id == profile.Id) ?? profile;
            LoadNodes(true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Подписка не добавлена", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RefreshSub_Click(object sender, RoutedEventArgs e)
    {
        if (SubList.SelectedItem is not Profile profile)
        {
            MessageBox.Show("Сначала выберите подписку слева.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        PingText.Text = $"Обновляю «{profile.Name}»…";
        PingText.Foreground = (Brush)FindResource("MutedBrush");

        var (ok, message) = await _state.RefreshSubscriptionAsync(profile);

        RefreshSubs();
        SubList.SelectedItem = _state.Subscriptions.FirstOrDefault(p => p.Id == profile.Id);
        LoadNodes(true);

        if (!ok)
        {
            PingText.Text = "Не удалось обновить: " + message;
            PingText.Foreground = (Brush)FindResource("Err");
        }
    }

    private async void DeleteSub_Click(object sender, RoutedEventArgs e)
    {
        if (SubList.SelectedItem is not Profile profile)
        {
            MessageBox.Show("Сначала выберите подписку слева.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (Owner is Window owner && !Dialogs.Confirm(owner, "Удалить подписку",
                $"Удалить подписку «{profile.Name}»?\n\n" +
                "Её серверы исчезнут из списка. Скачанные файлы останутся в папке data\\configs.",
                "Удалить"))
            return;

        await _state.RemoveAsync(profile);
        RefreshSubs();
    }

    private void SubAuto_Click(object sender, RoutedEventArgs e)
    {
        (Owner as MainWindow)?.ShowSection("settings");
    }

    /// <summary>TUN в конфиге требует прав администратора — заранее предупреждаем, а не ловим «ядро упало».</summary>
    private static bool TunNeedsAdmin(Profile yaml)
    {
        try
        {
            if (!File.Exists(yaml.FullPath)) return false;
            return MihomoConfig.Analyze(File.ReadAllText(yaml.FullPath)).TunEnabled;
        }
        catch
        {
            return false;
        }
    }
}