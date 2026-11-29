using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WarpXray.Core;

namespace WarpXray.Views;

/// <summary>Маршрутизация только по правилам YAML: таблица секции rules, правка и сохранение.</summary>
public partial class RoutingView : UserControl
{
    private readonly AppState _state;
    private readonly ListCollectionView _configs;
    private readonly ObservableCollection<RuleEntry> _rules = new();
    private Profile? _profile;
    private ChainAnalysis? _analysis;
    private string _originalText = "";
    private bool _suppress;

    public RoutingView(AppState state)
    {
        InitializeComponent();

        _state = state;
        RuleList.ItemsSource = _rules;

        _configs = new ListCollectionView(_state.Profiles)
        {
            Filter = o => o is Profile { Kind: ProfileKind.MihomoYaml }
        };
        ConfigCombo.ItemsSource = _configs;

        _state.Updated += (_, _) =>
        {
            if (IsLoaded && !_suppress) RefreshWarnings();
        };

        Loaded += (_, _) => Initialize();
    }

    private Window? Owner => Window.GetWindow(this);

    /// <summary>Подхватывает конфиг, выбранный на главной (например только что сгенерированный).</summary>
    public void SyncWithState()
    {
        var latest = _state.ById(_state.Settings.LastYamlProfileId) is { Kind: ProfileKind.MihomoYaml } chosen
            ? chosen
            : _state.Profiles.Where(p => p.Kind == ProfileKind.MihomoYaml)
                .OrderByDescending(p => p.UpdatedAt)
                .FirstOrDefault();

        if (latest == null)
        {
            Reload();
            return;
        }

        if (_profile?.Id == latest.Id) return;

        _suppress = true;
        ConfigCombo.SelectedItem = latest;
        _suppress = false;
        Reload();
    }

    private void Initialize()
    {
        _suppress = true;
        var current = _state.Runner.Active is { Kind: ProfileKind.MihomoYaml } active
            ? active
            : _state.ById(_state.Settings.LastYamlProfileId)
              ?? _state.Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml);
        if (current != null) ConfigCombo.SelectedItem = current;
        _suppress = false;

        Reload();
        UpdatePresetText();
    }

    private void Reload()
    {
        _profile = ConfigCombo.SelectedItem as Profile;

        _rules.Clear();
        EmptyRules.Visibility = Visibility.Collapsed;

        if (_profile == null)
        {
            ConfigInfo.Text = "Добавьте YAML-конфиг на главной («Создать» или «Импорт файла»).";
            WarningsText.Text = "";
            EmptyRules.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            _originalText = File.ReadAllText(_profile.FullPath);
        }
        catch (Exception ex)
        {
            ConfigInfo.Text = "Не удалось прочитать файл: " + ex.Message;
            EmptyRules.Visibility = Visibility.Visible;
            return;
        }

        _analysis = MihomoConfig.Analyze(_originalText, _profile.Name);

        var index = 0;
        foreach (var rule in _analysis.Rules)
        {
            rule.Index = ++index;
            _rules.Add(rule);
        }

        ConfigInfo.Text =
            $"режим: {_analysis.Mode ?? "—"} · TUN: {(_analysis.TunEnabled ? "включён" : "выключен")} · " +
            $"правил: {_analysis.Rules.Count} · групп: {_analysis.GroupNames.Count}";

        EmptyRules.Visibility = _rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshWarnings();
        UpdatePresetText();
    }

    private void RefreshWarnings()
    {
        if (_analysis == null)
        {
            WarningsText.Text = "";
            return;
        }

        var issues = _analysis.Errors.Concat(_analysis.Warnings)
            .Where(w => w.Contains("MATCH", StringComparison.OrdinalIgnoreCase) ||
                        w.Contains("правил", StringComparison.OrdinalIgnoreCase) ||
                        w.Contains("Deadlock", StringComparison.OrdinalIgnoreCase) ||
                        w.Contains("цель", StringComparison.OrdinalIgnoreCase) ||
                        w.Contains("дублирует", StringComparison.OrdinalIgnoreCase) ||
                        w.Contains("PROCESS", StringComparison.OrdinalIgnoreCase))
            .ToList();

        WarningsText.Text = issues.Count == 0
            ? "Замечаний по правилам нет."
            : string.Join("  •  ", issues.Take(5)) + (issues.Count > 5 ? $"  •  ещё {issues.Count - 5}…" : "");
        WarningsText.Foreground = (System.Windows.Media.Brush)FindResource(
            _analysis.Errors.Count > 0 ? "Err" : issues.Count > 0 ? "Warn" : "MutedBrush");
    }

    private void Config_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _suppress) return;

        if (ConfigCombo.SelectedItem is Profile profile)
        {
            _state.Settings.LastYamlProfileId = profile.Id;
            _state.SaveState();
        }

        Reload();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var owner = Owner;
        if (owner == null || _profile == null || _analysis == null) return;

        var targets = BuildTargets();

        var values = Dialogs.AskFields(owner, "Новое правило",
            "Правила применяются сверху вниз. Для MATCH значение не используется.",
            new Dialogs.FieldSpec
            {
                Key = "type",
                Label = "Тип правила",
                Value = "PROCESS-NAME",
                Options = new[]
                {
                    "PROCESS-NAME", "PROCESS-PATH", "DOMAIN", "DOMAIN-SUFFIX", "DOMAIN-KEYWORD",
                    "IP-CIDR", "IP-CIDR6", "DST-PORT", "MATCH"
                }
            },
            new Dialogs.FieldSpec { Key = "value", Label = "Значение (например steam.exe)", Value = "" },
            new Dialogs.FieldSpec { Key = "target", Label = "Куда направить", Value = targets[0], Options = targets.ToArray() });

        if (values == null) return;

        var type = values.GetValueOrDefault("type", "PROCESS-NAME").Trim();
        var value = values.GetValueOrDefault("value", "").Trim();
        var target = values.GetValueOrDefault("target", "DIRECT").Trim();

        if (target.Length == 0)
        {
            MessageBox.Show("Выберите, куда направить правило.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (type != "MATCH" && value.Length == 0)
        {
            MessageBox.Show("Для этого типа правила нужно значение.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var raw = type == "MATCH" ? $"MATCH,{target}" : $"{type},{value},{target}";
        var entry = new RuleEntry { Type = type, Value = type == "MATCH" ? "" : value, Target = target, Raw = raw };

        if (type == "MATCH")
        {
            var existing = _rules.FirstOrDefault(r => r.IsMatch);
            if (existing != null) _rules.Remove(existing);
            _rules.Add(entry);
        }
        else
        {
            var matchIndex = _rules.ToList().FindIndex(r => r.IsMatch);
            if (matchIndex >= 0) _rules.Insert(matchIndex, entry);
            else _rules.Add(entry);
        }

        Reindex();
        EmptyRules.Visibility = Visibility.Collapsed;
        _state.Logs.Info("routing", $"Добавлено правило: {raw} (не забудьте сохранить)");
    }

    private List<string> BuildTargets()
    {
        var targets = new List<string> { "DIRECT", "REJECT" };
        if (_analysis == null) return targets;

        targets.AddRange(_analysis.GroupNames);
        targets.AddRange(_analysis.Outbounds.Select(o => o.Name));
        return targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly string[] RuleTypes =
    {
        "PROCESS-NAME", "PROCESS-PATH", "DOMAIN", "DOMAIN-SUFFIX", "DOMAIN-KEYWORD",
        "IP-CIDR", "IP-CIDR6", "DST-PORT", "MATCH"
    };

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (RuleList.SelectedItem is not RuleEntry rule)
        {
            MessageBox.Show("Выберите правило в таблице.", "WarpXray", MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        EditRule(rule);
    }

    private void RuleList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (RuleList.SelectedItem is RuleEntry rule) EditRule(rule);
    }

    /// <summary>Правка готового правила: можно поменять тип, значение и цель (включая MATCH).</summary>
    private void EditRule(RuleEntry rule)
    {
        var owner = Owner;
        if (owner == null) return;

        var targets = BuildTargets();
        if (!targets.Contains(rule.Target, StringComparer.OrdinalIgnoreCase)) targets.Insert(0, rule.Target);

        var values = Dialogs.AskFields(owner, "Изменить правило",
            rule.IsMatch
                ? "MATCH — правило по умолчанию. У него можно поменять только цель."
                : "Можно поменять тип, значение и цель.",
            new Dialogs.FieldSpec
            {
                Key = "type",
                Label = "Тип правила",
                Value = rule.Type,
                Options = RuleTypes
            },
            new Dialogs.FieldSpec { Key = "value", Label = "Значение", Value = rule.Value },
            new Dialogs.FieldSpec
            {
                Key = "target",
                Label = "Куда направить",
                Value = rule.Target,
                Options = targets.ToArray()
            });

        if (values == null) return;

        var type = values.GetValueOrDefault("type", rule.Type).Trim();
        var value = values.GetValueOrDefault("value", rule.Value).Trim();
        var target = values.GetValueOrDefault("target", rule.Target).Trim();

        if (target.Length == 0)
        {
            MessageBox.Show("Выберите, куда направить правило.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (type != "MATCH" && value.Length == 0)
        {
            MessageBox.Show("Для этого типа правила нужно значение.", "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        rule.Type = type;
        rule.Value = type == "MATCH" ? "" : value;
        rule.Target = target;
        rule.Raw = type == "MATCH" ? $"MATCH,{target}" : $"{type},{rule.Value},{target}";

        Reindex();
        RuleList.Items.Refresh();
        _state.Logs.Info("routing", $"Правило изменено: {rule.Raw} (не забудьте сохранить)");
    }
    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (RuleList.SelectedItem is not RuleEntry rule)
        {
            MessageBox.Show("Выберите правило в таблице. Кнопка удаляет строку правила — " +
                            "профили удаляются крестиком в списке профилей сверху.",
                "WarpXray", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _rules.Remove(rule);
        Reindex();
        EmptyRules.Visibility = _rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Крестик в списке профилей: убирает старый профиль из выбора (файл остаётся на диске).</summary>
    private async void ProfileDelete_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;

        if (sender is not FrameworkElement { DataContext: Profile profile }) return;

        var owner = Owner;
        if (owner == null) return;

        if (_state.Runner.Active?.Id == profile.Id &&
            _state.Runner.State is CoreState.Running or CoreState.Starting)
        {
            MessageBox.Show($"Профиль «{profile.Name}» сейчас используется запущенным ядром.\n\n" +
                            "Сначала нажмите «Отключить» на главной.",
                "WarpXray", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Dialogs.Confirm(owner, "Удалить профиль",
                $"Убрать профиль «{profile.Name}» из списка?\n\n" +
                "YAML-файл останется в папке data\\configs — его можно импортировать снова.",
                "Удалить"))
            return;

        await _state.RemoveAsync(profile);

        var next = _state.Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml);
        _suppress = true;
        ConfigCombo.SelectedItem = next;
        _suppress = false;

        // Главная должна переключиться на оставшийся конфиг, а не на «не создан».
        _state.Settings.LastYamlProfileId = next?.Id;
        _state.SaveState();
        Reload();
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);

    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (RuleList.SelectedItem is not RuleEntry rule) return;

        var index = _rules.IndexOf(rule);
        var target = index + delta;
        if (target < 0 || target >= _rules.Count) return;

        _rules.Move(index, target);
        RuleList.SelectedItem = rule;
        Reindex();
    }

    private void Reindex()
    {
        var i = 0;
        foreach (var rule in _rules) rule.Index = ++i;
        RuleList.Items.Refresh();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var owner = Owner;
        if (owner == null || _profile == null) return;

        var newText = MihomoConfig.ApplyRules(_originalText, _rules.Select(r => r.Raw));
        if (_originalText.Contains("\r\n", StringComparison.Ordinal))
            newText = newText.Replace("\n", "\r\n");

        var changes = DiffService.CountChanges(DiffService.Compute(_originalText, newText));
        if (changes == 0)
        {
            MessageBox.Show("Изменений нет.", "WarpXray", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirmed = Dialogs.ConfirmDiff(owner, "Применить правила",
            $"Файл: {_profile.FileName}\nПравил: {_rules.Count}, изменённых строк: {changes}.\n\n" +
            "Перед записью будет создана резервная копия, остальные секции не изменяются.",
            _originalText, newText);

        if (!confirmed) return;

        var (valid, output) = await ValidateAsync(newText);
        if (!valid)
        {
            Dialogs.ShowText(owner, "Проверка не пройдена — файл не изменён", output);
            return;
        }

        try
        {
            var backup = BackupService.Backup(_profile.FullPath, "rules");
            await File.WriteAllTextAsync(_profile.FullPath, newText, new UTF8Encoding(false));

            RulePreset.Save(_rules.Where(r => !r.IsMatch).Select(r => r.Raw));
            _state.Logs.Info("routing", $"Правила сохранены в «{_profile.Name}». Резервная копия: {backup}");
            _state.SaveState();
            _state.Notify();

            Reload();

            if (_state.Runner.Active?.Id == _profile.Id && _state.Runner.State == CoreState.Running)
            {
                if (Dialogs.Confirm(owner, "Перезапустить ядро",
                        "Правила сохранены. Перезапустить ядро, чтобы применить их сейчас?", "Перезапустить"))
                {
                    await _state.Runner.RestartAsync();
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось сохранить: " + ex.Message, "WarpXray",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task<(bool ok, string output)> ValidateAsync(string text)
    {
        var mihomo = CoreLocator.Mihomo(_state.Settings);
        if (mihomo == null)
            return (false, "Ядро mihomo не найдено — проверка невозможна.");

        Directory.CreateDirectory(Paths.RuntimeDir);
        var path = Path.Combine(Paths.RuntimeDir, "rules-validate.yaml");
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));

        var result = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{path}\"", 30000);
        var output = SecretMasker.Mask(result.Combined.Trim());
        return (result.ExitCode == 0, output.Length == 0 ? "OK" : output);
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => Reload();

    private void UpdatePresetText()
    {
        var count = RulePreset.Count;
        PresetText.Text = count == 0
            ? "Сохранённых правил нет — после сохранения они будут применяться к новым конфигам."
            : $"Сохранённых правил: {count} — применяются к новым конфигам (генерация, импорт).";
        ForgetPresetBtn.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ForgetPreset_Click(object sender, RoutedEventArgs e)
    {
        RulePreset.Clear();
        UpdatePresetText();
        _state.Logs.Info("routing", "Сохранённые правила забыты.");
    }

    private void OpenYaml_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null) return;
        (Window.GetWindow(this) as MainWindow)?.ShowYamlFor(_profile);
    }

    private void RuleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // выделение используется операциями со списком
    }
}