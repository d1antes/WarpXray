using System.Collections.ObjectModel;
using System.Text;

namespace WarpXray.Core;

/// <summary>Состояние приложения: настройки, профили, ядро, журнал, наблюдение за цепочкой.</summary>
public sealed class AppState
{
    private readonly SynchronizationContext? _ui;
    private bool _connecting;
    private bool _chainConnecting;

    public AppState()
    {
        _ui = SynchronizationContext.Current;
        IsElevated = CheckElevated();
        Logs = new LogService(_ui);
        Runner = new CoreRunner(this);
        Monitor = new ChainMonitor(this);
        Xray = new XraySidecar(this);
    }

    /// <summary>Отдельный xray-узел рядом с mihomo — вторая половина цепочки WARP → узел.</summary>
    public XraySidecar Xray { get; }

    /// <summary>Запущено ли приложение с правами администратора (нужно для TUN).</summary>
    public bool IsElevated { get; }

    private static bool CheckElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public AppSettings Settings { get; private set; } = new();
    public ObservableCollection<Profile> Profiles { get; } = new();
    public LogService Logs { get; }
    public CoreRunner Runner { get; }
    public DiagnosticsService Diag { get; } = new();
    public ChainMonitor Monitor { get; }

    /// <summary>Последние известные релизы ядер (для раздела настроек).</summary>
    public List<CoreRelease> CoreReleases { get; private set; } = new();

    public bool IsPortable => Paths.IsPortable;

    public event EventHandler? Updated;

    public static bool Headless { get; set; }

    public void Initialize()
    {
        Paths.EnsureCreated();

        var file = JsonStore.Load<AppStateFile>(Paths.StateFile);
        if (file != null)
        {
            Settings = file.Settings ?? new AppSettings();
            foreach (var profile in file.Profiles ?? new List<Profile>()) Profiles.Add(profile);
        }

        DetectCores();

        Runner.Changed += (_, _) => Notify();
        Monitor.Updated += (_, _) => Notify();
        Logs.Added += (_, _) => Notify();

        Monitor.Start();
        Logs.Info("app", $"WarpXray запущен. Данные: {Paths.DataDir}");
        Logs.Info("app", Paths.IsPortable ? "Режим: portable (данные рядом с exe)" : "Режим: установка (данные в %APPDATA%)");
        _ = LogCoreVersionsAsync();

        if (!Headless && Settings.AutoCheckCoreUpdates &&
            (Settings.LastCoreUpdateCheck == null ||
             DateTime.UtcNow - Settings.LastCoreUpdateCheck.Value > TimeSpan.FromHours(24)))
        {
            _ = AutoCheckUpdatesAsync();
        }

        if (Settings.FirstRun)
        {
            Settings.FirstRun = false;
            Logs.Info("app", "Первый запуск: пути к ядрам определены автоматически, их можно изменить в настройках.");
        }

        SaveState();
        Notify();
    }

    public Profile? ById(string? id) =>
        string.IsNullOrEmpty(id) ? null : Profiles.FirstOrDefault(p => p.Id == id);

    public Profile? Active => Runner.Active;

    public Profile AddUri(string uri, string? name = null, string? group = null)
    {
        var trimmed = (uri ?? "").Trim();

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Это ссылка подписки (http/https), а не отдельный узел.\n\n" +
                "Используйте «Профили → Добавить ссылку» и вставьте URL — приложение само загрузит список узлов. " +
                "Либо кнопку «Подписка».");
        }

        if (trimmed.Contains("proxies:", StringComparison.Ordinal) ||
            trimmed.Contains("proxy-groups:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Это YAML-конфигурация, а не ссылка на узел.\n\n" +
                "Откройте «YAML / Конфиг», нажмите «Ещё → Вставить из буфера» и затем «Сохранить как профиль». " +
                "Либо «Профили → Импорт файла».");
        }

        if (!UriParser.TryParse(trimmed, out var node, out var error))
            throw new InvalidOperationException(error);

        var profile = new Profile
        {
            Name = string.IsNullOrWhiteSpace(name) ? node.Name : name!.Trim(),
            Kind = ProfileKind.XrayUri,
            Source = trimmed,
            Host = node.Host,
            Port = node.Port,
            Protocol = node.Protocol,
            Group = string.IsNullOrWhiteSpace(group) ? "Ссылки" : group,
            LastCheckOk = true,
            LastCheckText = node.Detail
        };

        Profiles.Add(profile);
        SaveState();
        Notify();
        Logs.Info("profiles", $"Добавлена ссылка «{profile.Name}» ({node.Protocol} {node.Host}:{node.Port})");
        return profile;
    }

    public Profile AddFile(string sourcePath, string? name = null)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Файл не найден", sourcePath);

        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        var kind = ext switch
        {
            ".yaml" or ".yml" => ProfileKind.MihomoYaml,
            ".json" => ProfileKind.XrayJson,
            ".conf" => ProfileKind.AwgConf,
            _ => throw new InvalidOperationException(
                $"Расширение «{ext}» не поддерживается. Ожидается .yaml/.yml (Mihomo), .json (Xray) или .conf (AWG).")
        };

        Directory.CreateDirectory(Paths.ConfigsDir);

        var baseName = Paths.SafeFileName(Path.GetFileNameWithoutExtension(sourcePath), "config");
        var fileName = $"{DateTime.Now:yyyyMMdd-HHmmss}_{baseName}{ext}";
        var target = Path.Combine(Paths.ConfigsDir, fileName);
        var counter = 1;
        while (File.Exists(target))
        {
            fileName = $"{DateTime.Now:yyyyMMdd-HHmmss}_{baseName}-{counter++}{ext}";
            target = Path.Combine(Paths.ConfigsDir, fileName);
        }

        File.Copy(sourcePath, target, false);

        var profile = new Profile
        {
            Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(sourcePath) : name!.Trim(),
            Kind = kind,
            FileName = fileName,
            Group = kind switch
            {
                ProfileKind.MihomoYaml => "YAML",
                ProfileKind.XrayJson => "Xray JSON",
                _ => "AWG/WARP"
            }
        };

        if (kind == ProfileKind.AwgConf)
        {
            profile.Notes = SummarizeAwg(File.ReadAllText(target));
        }

        Profiles.Add(profile);
        SaveState();
        Notify();
        Logs.Info("profiles", $"Импортирован файл «{profile.Name}» → {fileName}");
        return profile;
    }

    public Profile AddSubscription(string name, string url)
    {
        url = SubscriptionService.NormalizeUrl(url);

        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("URL подписки должен начинаться с http:// или https://");

        var profile = new Profile
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Подписка" : name.Trim(),
            Kind = ProfileKind.Subscription,
            Source = url.Trim(),
            Group = "Подписки",
            LastCheckText = "не обновлялась"
        };

        Profiles.Add(profile);
        SaveState();
        Notify();
        Logs.Info("profiles", $"Добавлена подписка «{profile.Name}»");
        return profile;
    }

    public async Task<(bool ok, string message)> RefreshSubscriptionAsync(Profile profile)
    {
        Logs.Info("sub", $"Обновление подписки «{profile.Name}»…");
        var result = await SubscriptionService.FetchAsync(profile, Settings).ConfigureAwait(true);

        profile.UpdatedAt = DateTime.Now;

        if (!result.Ok)
        {
            profile.LastCheckOk = false;
            profile.LastCheckText = result.Message;
            SaveState();
            Notify();
            Logs.Warn("sub", $"Подписка «{profile.Name}»: {result.Message}");
            return (false, result.Message);
        }

        if (result.IsYaml && result.YamlText != null)
        {
            Directory.CreateDirectory(Paths.ConfigsDir);
            var fileName = $"sub-{profile.Id}.yaml";
            await File.WriteAllTextAsync(Path.Combine(Paths.ConfigsDir, fileName), result.YamlText, new UTF8Encoding(false))
                .ConfigureAwait(true);

            var analysis = MihomoConfig.Analyze(result.YamlText);
            profile.NodeCount = analysis.Outbounds.Count;

            var existing = Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml && p.FileName == fileName);
            if (existing == null)
            {
                existing = new Profile
                {
                    Name = profile.Name + " (YAML)",
                    Kind = ProfileKind.MihomoYaml,
                    FileName = fileName,
                    Group = profile.Name
                };
                Profiles.Add(existing);
            }

            existing.UpdatedAt = DateTime.Now;
            existing.NodeCount = profile.NodeCount;
            existing.LastCheckOk = analysis.Errors.Count == 0;
            existing.LastCheckText = analysis.Errors.Count == 0
                ? $"прокси: {analysis.Outbounds.Count}, правил: {analysis.Rules.Count}"
                : string.Join("; ", analysis.Errors);

            profile.Notes = $"YAML сохранён как профиль «{existing.Name}»";
            profile.LastCheckText = $"YAML: прокси {analysis.Outbounds.Count}";
            Logs.Info("sub", $"«{profile.Name}»: получен YAML, создан профиль «{existing.Name}»");
        }
        else
        {
            SubscriptionService.SaveNodes(profile.Id, result.Nodes);
            profile.NodeCount = result.Nodes.Count;
            profile.LastCheckText = $"узлов: {profile.NodeCount}";
            profile.Notes = null;
            Logs.Info("sub", $"«{profile.Name}»: узлов {profile.NodeCount}");
        }

        profile.LastCheckOk = true;
        SaveState();
        Notify();
        return (true, result.Message);
    }

    public List<NodeInfo> SubscriptionNodes(Profile profile) => SubscriptionService.LoadNodes(profile.Id);

    /// <summary>Все узлы всех подписок — для поиска выбранного сервера.</summary>
    public IEnumerable<NodeInfo> AllNodes() => Subscriptions.SelectMany(SubscriptionNodes);

    /// <summary>Сервер для большой кнопки: сохранённый выбор, иначе самый быстрый из известных.</summary>
    public NodeInfo? SelectedNode()
    {
        var nodes = AllNodes().ToList();
        if (nodes.Count == 0) return null;

        var saved = nodes.FirstOrDefault(n => !string.IsNullOrEmpty(Settings.LastNodeRaw) &&
                                              n.Raw == Settings.LastNodeRaw);
        if (saved != null) return saved;

        return nodes.OrderBy(n => n.PingMs ?? long.MaxValue).FirstOrDefault();
    }

    public void SelectNode(NodeInfo? node)
    {
        if (node == null) return;
        Settings.LastNodeRaw = node.Raw;
        SaveState();
        Notify();
        Logs.Info("profiles", $"Сервер для кнопки: «{node.Name}»");
    }

    public List<Profile> Subscriptions => Profiles.Where(p => p.Kind == ProfileKind.Subscription).ToList();

    /// <summary>Обновляет все подписки подряд. Возвращает число успешно обновлённых.</summary>
    public async Task<int> RefreshAllSubscriptionsAsync()
    {
        var subscriptions = Subscriptions;
        if (subscriptions.Count == 0)
        {
            // Не сдвигаем отметку времени: иначе первая добавленная подписка
            // ждала бы автообновления целый интервал.
            SaveState();
            return 0;
        }

        // Отметка ставится до обхода: упавшая подписка иначе повторялась бы каждую минуту.
        Settings.LastSubscriptionUpdate = DateTime.Now;
        SaveState();

        var updated = 0;
        foreach (var subscription in subscriptions)
        {
            var (ok, _) = await RefreshSubscriptionAsync(subscription).ConfigureAwait(true);
            if (ok) updated++;
        }

        Settings.LastSubscriptionUpdate = DateTime.Now;
        SaveState();
        Notify();
        Logs.Info("sub", $"Обновление подписок: {updated} из {subscriptions.Count} (следующее — " +
                         $"{(SubscriptionSchedule.NextRun(Settings) is { } next ? next.ToString("HH:mm") : "выключено")}).");
        return updated;
    }

    public void Rename(Profile profile, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        profile.Name = newName.Trim();
        SaveState();
        Notify();
        Logs.Info("profiles", $"Профиль переименован в «{profile.Name}»");
    }

    public async Task RemoveAsync(Profile profile)
    {
        if (Runner.Active?.Id == profile.Id) await Runner.StopAsync().ConfigureAwait(true);

        Profiles.Remove(profile);

        // У подписки мог появиться сгенерированный YAML-профиль — убираем и его строку,
        // иначе в выборе конфига остаётся «призрак» удалённой подписки.
        if (profile.Kind == ProfileKind.Subscription)
        {
            var linkedName = $"sub-{profile.Id}.yaml";
            foreach (var linked in Profiles
                         .Where(p => p.Kind == ProfileKind.MihomoYaml && p.FileName == linkedName)
                         .ToList())
                Profiles.Remove(linked);
        }

        // Удалённый профиль не должен оставаться «последним выбранным» ни на главной, ни в цепочке.
        if (Settings.LastProfileId == profile.Id) Settings.LastProfileId = null;
        if (Settings.LastYamlProfileId == profile.Id) Settings.LastYamlProfileId = null;
        if (Settings.ChainProfileId == profile.Id) Settings.ChainProfileId = null;

        SaveState();
        Notify();
        Logs.Info("profiles", $"Профиль «{profile.Name}» убран из списка. Копия файла осталась в {Paths.ConfigsDir}");
    }

    public async Task<bool> ConnectAsync(Profile profile)
    {
        if (_connecting)
        {
            Logs.Warn("core", "Подключение уже выполняется.");
            return false;
        }

        if (!profile.CanRun)
        {
            Logs.Warn("core", "Подписка не запускается напрямую: выберите узел или YAML-профиль.");
            return false;
        }

        _connecting = true;
        try
        {
            Settings.LastProfileId = profile.Id;
            if (profile.Kind == ProfileKind.MihomoYaml) Settings.LastYamlProfileId = profile.Id;
            SaveState();

            var ok = await Runner.StartAsync(profile).ConfigureAwait(true);

            profile.LastCheckOk = ok;
            profile.LastCheckText = ok ? "запущен" : Runner.LastError ?? "ошибка запуска";
            profile.UpdatedAt = DateTime.Now;

            SaveState();
            Notify();
            return ok;
        }
        finally
        {
            _connecting = false;
        }
    }

    public async Task DisconnectAsync()
    {
        Xray.Stop();
        await Runner.StopAsync().ConfigureAwait(true);
        Notify();
    }

    /// <summary>
    /// Цепочка в два шага: сначала WARP (mihomo с TUN по YAML), затем узел подписки на xray.
    /// Правила YAML должны отправлять xray.exe в WARP-группу — приложение об этом предупреждает.
    /// </summary>
    public async Task<(bool ok, string message)> ConnectChainAsync(NodeInfo node)
    {
        // Повторные клики по «Подключить» запускали второй xray параллельно с первым:
        // предыдущий гасился, а новый падал с NullReference — отсюда «цепочка работает» + ошибка.
        if (_chainConnecting) return (false, "Подключение уже выполняется — подождите пару секунд.");

        _chainConnecting = true;
        try
        {
            return await ConnectChainCoreAsync(node).ConfigureAwait(true);
        }
        finally
        {
            _chainConnecting = false;
        }
    }

    private async Task<(bool ok, string message)> ConnectChainCoreAsync(NodeInfo node)
    {
        var yaml = ById(Settings.LastYamlProfileId) is { Kind: ProfileKind.MihomoYaml } chosen
            ? chosen
            : Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml);

        if (yaml == null)
            return (false, "Сначала добавьте YAML-профиль с WARP (Профили → Импорт файла).");

        var analysis = File.Exists(yaml.FullPath)
            ? MihomoConfig.Analyze(await File.ReadAllTextAsync(yaml.FullPath).ConfigureAwait(true))
            : null;

        if (analysis is { TunEnabled: true } && !IsElevated)
            return (false, "В YAML включён TUN, а приложение запущено без прав администратора. " +
                           "Перезапустите от администратора — иначе TUN-интерфейс не поднимется.");

        if (analysis != null &&
            !analysis.Rules.Any(r => r.Type.Equals("PROCESS-NAME", StringComparison.OrdinalIgnoreCase) &&
                                     r.Value.Contains("xray", StringComparison.OrdinalIgnoreCase)))
        {
            Logs.Warn("chain",
                "В YAML нет правила PROCESS-NAME,xray.exe → WARP: трафик узла пойдёт напрямую. " +
                "Добавьте правило в разделе «Маршрутизация».");
        }

        if (Runner.Active?.Id != yaml.Id || Runner.State != CoreState.Running)
        {
            var started = await ConnectAsync(yaml).ConfigureAwait(true);
            if (!started)
                return (false, "WARP не поднялся: " + (Runner.LastError ?? "см. журнал"));
        }

        var nodeOk = await Xray.StartAsync(node).ConfigureAwait(true);
        Notify();

        if (!nodeOk)
            return (false, "WARP поднят, но узел не запустился: " + (Xray.LastError ?? "см. журнал"));

        Logs.Info("chain",
            $"Цепочка собрана: WARP «{yaml.Name}» → узел «{node.Name}» (socks {Xray.Port}).");

        return (true, $"Цепочка работает: WARP + «{node.Name}», socks {Xray.Port}");
    }

    /// <summary>
    /// Одна кнопка: сначала WARP, потом честный пинг серверов через WARP и подключение лучшего.
    /// Без поднятого WARP пинг невозможен — узлы провайдера часто доступны только из-под него.
    /// </summary>
    public async Task<(bool ok, string message)> ConnectAutoAsync(IProgress<string>? progress = null)
    {
        if (_chainConnecting) return (false, "Подключение уже выполняется — подождите пару секунд.");

        _chainConnecting = true;
        try
        {
            var yaml = ById(Settings.LastYamlProfileId) is { Kind: ProfileKind.MihomoYaml } chosen
                ? chosen
                : Profiles.FirstOrDefault(p => p.Kind == ProfileKind.MihomoYaml);

            if (yaml == null)
                return (false, "Нет WARP-конфига — создайте его в «Ещё → Создать WARP-конфиг».");

            var analysis = File.Exists(yaml.FullPath)
                ? MihomoConfig.Analyze(await File.ReadAllTextAsync(yaml.FullPath).ConfigureAwait(true))
                : null;

            if (analysis is { TunEnabled: true } && !IsElevated)
                return (false, "В WARP-конфиге включён TUN, а приложение без прав администратора. " +
                               "Перезапустите от администратора.");

            if (Runner.Active?.Id != yaml.Id || Runner.State != CoreState.Running)
            {
                progress?.Report("Поднимаю WARP…");
                var started = await ConnectAsync(yaml).ConfigureAwait(true);
                if (!started)
                    return (false, "WARP не поднялся: " + (Runner.LastError ?? "см. журнал"));
            }

            progress?.Report("Проверяю пинг через WARP…");

            var nodes = AllNodes().ToList();
            if (nodes.Count == 0)
            {
                var subscription = Subscriptions.FirstOrDefault();
                if (subscription != null)
                {
                    await RefreshSubscriptionAsync(subscription).ConfigureAwait(true);
                    nodes = SubscriptionNodes(subscription);
                }
            }

            if (nodes.Count == 0)
                return (false, "В подписке нет серверов — обновите её в «Ещё → Серверы и подписки».");

            // xray-процессы уходят в WARP по правилу PROCESS-NAME,xray.exe → AWG,
            // поэтому это задержка «WARP + сервер», а не прямой ping до IP.
            await ProxyPingService.ProbeAsync(Settings, nodes, 16, 1).ConfigureAwait(true);

            var answered = nodes.Where(n => n.PingMs.HasValue).OrderBy(n => n.PingMs).ToList();
            var best = answered.FirstOrDefault() ?? nodes.First();

            SelectNode(best);
            progress?.Report($"Подключаю {best.Name}…");

            var nodeOk = await Xray.StartAsync(best).ConfigureAwait(true);
            Notify();

            if (!nodeOk)
                return (false, "WARP поднят, но сервер не запустился: " + (Xray.LastError ?? "см. журнал"));

            Logs.Info("chain", answered.Count == 0
                ? $"Автоподбор: ни один сервер не ответил, взят первый «{best.Name}»."
                : $"Автоподбор через WARP: «{best.Name}» — {best.PingMs} мс, ответили {answered.Count} из {nodes.Count}.");

            return (true, answered.Count == 0
                ? $"Подключено: {best.Name} (пинг не ответил)"
                : $"Подключено: {best.Name} · {best.PingMs} мс");
        }
        finally
        {
            _chainConnecting = false;
        }
    }

    /// <summary>
    /// Узел без WARP: только xray и локальный SOCKS-порт. TUN не поднимается,
    /// поэтому автоматического перехвата трафика нет — приложения должны сами идти в socks.
    /// </summary>
    public async Task<(bool ok, string message)> ConnectNodeOnlyAsync(NodeInfo node)
    {
        if (_chainConnecting) return (false, "Подключение уже выполняется — подождите пару секунд.");

        _chainConnecting = true;
        try
        {
            await Runner.StopAsync().ConfigureAwait(true);

            var ok = await Xray.StartAsync(node).ConfigureAwait(true);
            Notify();

            if (!ok)
                return (false, "Узел не запустился: " + (Xray.LastError ?? "см. журнал"));

            Logs.Info("chain",
                $"Узел «{node.Name}» подключён без WARP (socks {Xray.Port}, TUN не используется).");

            return (true, $"Узел «{node.Name}» работает без WARP: socks 127.0.0.1:{Xray.Port}");
        }
        finally
        {
            _chainConnecting = false;
        }
    }

    /// <summary>Включает/выключает TUN в YAML с проверкой ядром и резервной копией.</summary>
    public async Task<TunEditResult> SetTunAsync(Profile profile, bool enabled)
    {
        if (profile.Kind != ProfileKind.MihomoYaml)
            return new TunEditResult { Ok = false, Message = "TUN настраивается только в YAML-профиле Mihomo." };

        if (!File.Exists(profile.FullPath))
            return new TunEditResult { Ok = false, Message = "Файл конфигурации не найден: " + profile.FullPath };

        if (enabled && !IsElevated)
            return new TunEditResult
            {
                Ok = false,
                Message = "Для TUN нужны права администратора.\n\n" +
                          "Нажмите «Перезапустить от администратора» и включите TUN снова."
            };

        try
        {
            var raw = await File.ReadAllTextAsync(profile.FullPath).ConfigureAwait(true);
            var newLine = raw.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            var edit = TunConfigEditor.SetEnabled(raw, enabled);
            if (!edit.Ok || !edit.Changed) return edit;

            var (valid, output) = await ValidateMihomoAsync(edit.Text).ConfigureAwait(true);
            if (!valid)
                return new TunEditResult
                {
                    Ok = false,
                    Message = "Файл не изменён: mihomo -t не принял конфигурацию.\n\n" + output
                };

            var backup = BackupService.Backup(profile.FullPath, "tun");
            var content = newLine == "\r\n" ? edit.Text.Replace("\n", "\r\n") : edit.Text;
            await File.WriteAllTextAsync(profile.FullPath, content, new UTF8Encoding(false)).ConfigureAwait(true);

            profile.UpdatedAt = DateTime.Now;
            Logs.Info("tun", $"{(enabled ? "Включён" : "Выключен")} TUN в «{profile.Name}». Копия: {backup}");
            SaveState();
            Notify();

            return new TunEditResult
            {
                Ok = true,
                Changed = true,
                Message = edit.Message + ". Перезапустите ядро, чтобы применить.",
                Text = edit.Text
            };
        }
        catch (Exception ex)
        {
            Logs.Error("tun", "Не удалось изменить TUN: " + ex.Message);
            return new TunEditResult { Ok = false, Message = "Не удалось изменить TUN: " + ex.Message };
        }
    }

    private async Task<(bool ok, string output)> ValidateMihomoAsync(string text)
    {
        var mihomo = CoreLocator.Mihomo(Settings);
        if (mihomo == null) return (false, "Ядро mihomo не найдено — проверка невозможна.");

        Directory.CreateDirectory(Paths.RuntimeDir);
        var path = Path.Combine(Paths.RuntimeDir, "tun-validate.yaml");
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false)).ConfigureAwait(true);

        var result = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{path}\"", 30000).ConfigureAwait(true);
        return (result.ExitCode == 0, SecretMasker.Mask(result.Combined.Trim()));
    }

    public async Task<List<CoreRelease>> CheckCoreUpdatesAsync(bool installIfConfigured = false)
    {
        try
        {
            Logs.Info("updater", "Проверка обновлений ядер…");
            var releases = await CoreUpdater.CheckAsync(Settings).ConfigureAwait(true);
            CoreReleases = releases;
            Settings.LastCoreUpdateCheck = DateTime.UtcNow;

            foreach (var release in releases)
            {
                if (release.Error != null) Logs.Warn("updater", release.Summary);
                else Logs.Info("updater", release.Summary);
            }

            if (installIfConfigured && Settings.AutoInstallCoreUpdates &&
                Runner.State is not (CoreState.Running or CoreState.Starting))
            {
                foreach (var release in releases.Where(r => r.UpdateAvailable))
                {
                    var result = await InstallCoreUpdateAsync(release).ConfigureAwait(true);
                    if (result.Ok) Logs.Info("updater", result.Message);
                    else Logs.Warn("updater", result.Message);
                }
            }

            SaveState();
            Notify();
            return releases;
        }
        catch (Exception ex)
        {
            Logs.Warn("updater", "Не удалось проверить обновления: " + ex.Message);
            return CoreReleases;
        }
    }

    public async Task<CoreInstallResult> InstallCoreUpdateAsync(CoreRelease release, IProgress<string>? progress = null)
    {
        var result = await CoreUpdater.InstallAsync(release, this, progress).ConfigureAwait(true);
        if (result.Ok) SaveState();
        Notify();
        return result;
    }

    private async Task AutoCheckUpdatesAsync()
    {
        try
        {
            var releases = await CheckCoreUpdatesAsync(Settings.AutoInstallCoreUpdates).ConfigureAwait(false);
            var available = releases.Count(r => r.UpdateAvailable);
            if (available > 0) Logs.Info("updater", $"Доступно обновлений ядер: {available}.");
        }
        catch
        {
            // фоновая проверка не должна мешать запуску
        }
    }

    public void SaveState()
    {
        var file = new AppStateFile { Settings = Settings, Profiles = Profiles.ToList() };
        if (!JsonStore.Save(Paths.StateFile, file))
            Logs.Warn("app", "Не удалось сохранить состояние приложения.");
    }

    public void Notify()
    {
        if (_ui != null) _ui.Post(_ => Updated?.Invoke(this, EventArgs.Empty), null);
        else Updated?.Invoke(this, EventArgs.Empty);
    }

    public async Task LogCoreVersionsAsync()
    {
        var mihomo = CoreLocator.Mihomo(Settings);
        var xray = CoreLocator.Xray(Settings);

        var (okM, textM) = await CoreLocator.ProbeVersionAsync(mihomo).ConfigureAwait(true);
        Logs.Info("cores", okM ? $"mihomo: {textM}" : $"mihomo: {textM}");

        var (okX, textX) = await CoreLocator.ProbeVersionAsync(xray).ConfigureAwait(true);
        Logs.Info("cores", okX ? $"xray: {textX}" : $"xray: {textX}");

        Logs.Info("cores", CoreLocator.TunsSupported
            ? "wintun.dll найден — TUN-режим доступен (нужны права администратора)."
            : "wintun.dll не найден рядом с приложением — TUN-режим недоступен.");
    }

    public Profile CreateSampleChain()
    {
        Directory.CreateDirectory(Paths.ConfigsDir);
        var fileName = $"sample-chain-{DateTime.Now:yyyyMMdd-HHmmss}.yaml";
        var target = Path.Combine(Paths.ConfigsDir, fileName);

        if (!File.Exists(target))
            File.WriteAllText(target, SampleChainYaml, new UTF8Encoding(false));

        var profile = new Profile
        {
            Name = "ШАБЛОН: WARP → VLESS",
            Kind = ProfileKind.MihomoYaml,
            FileName = fileName,
            Group = "Примеры",
            Notes = "Замените server, private-key и uuid на свои. Без ваших данных подключение не установится."
        };

        Profiles.Add(profile);
        SaveState();
        Notify();
        Logs.Info("profiles", "Создан шаблон цепочки WARP → VLESS");
        return profile;
    }

    private void DetectCores()
    {
        if (string.IsNullOrWhiteSpace(Settings.MihomoPath) || !File.Exists(Settings.MihomoPath))
            Settings.MihomoPath = CoreLocator.Mihomo(Settings) ?? "";

        if (string.IsNullOrWhiteSpace(Settings.XrayPath) || !File.Exists(Settings.XrayPath))
            Settings.XrayPath = CoreLocator.Xray(Settings) ?? "";

        if (string.IsNullOrWhiteSpace(Settings.AwgPath) || !File.Exists(Settings.AwgPath))
            Settings.AwgPath = CoreLocator.AmneziaWg(Settings) ?? "";
    }

    private static string SummarizeAwg(string content)
    {
        var parts = new List<string>();
        foreach (var key in new[] { "Address", "Endpoint", "MTU", "Jc", "H1" })
        {
            var line = content.Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith(key, StringComparison.OrdinalIgnoreCase) && l.Contains('='));
            if (line != null) parts.Add(line);
        }
        return parts.Count == 0 ? "Параметры .conf не распознаны" : string.Join(" · ", parts);
    }

    /// <summary>Пример готовой цепочки: транспорт WARP/AWG + VLESS через dialer-proxy.</summary>
    public const string SampleChainYaml = """
# WarpXray — пример конфигурации цепочки WARP/AWG → VLESS
# Значения ниже — заглушки. Замените server, private-key и uuid на свои.
mixed-port: 7897
allow-lan: false
mode: rule
log-level: info
find-process-mode: strict

proxies:
  - name: "WARP-AWG"
    type: wireguard
    server: 162.159.192.1
    port: 2408
    ip: 172.16.0.2/32
    private-key: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
    public-key: "bmXOC+F1FxEMF9dyiK2H5/1SUtzH0JuVo51h2wPfgyo="
    allowed-ips:
      - 0.0.0.0/0
      - ::/0
    udp: true
    mtu: 1280
    amnezia-wg-option:
      jc: 4
      jmin: 40
      jmax: 70
      h1: 1
      h2: 2
      h3: 3
      h4: 4

  - name: "VLESS-СЕРВЕР"
    type: vless
    server: 203.0.113.10
    port: 443
    uuid: 00000000-0000-0000-0000-000000000000
    network: tcp
    tls: true
    servername: example.com
    udp: true
    dialer-proxy: "WARP-AWG"

proxy-groups:
  - name: "VPN"
    type: select
    proxies:
      - "VLESS-СЕРВЕР"
      - "DIRECT"

rules:
  - PROCESS-NAME,project8.exe,DIRECT
  - PROCESS-NAME,deadlock.exe,DIRECT
  - PROCESS-NAME,steam.exe,VPN
  - PROCESS-NAME,steamwebhelper.exe,VPN
  - PROCESS-NAME,Discord.exe,VPN
  - PROCESS-NAME,Telegram.exe,VPN
  - PROCESS-NAME,chrome.exe,VPN
  - MATCH,DIRECT
""";
}