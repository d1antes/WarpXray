using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WarpXray.Core;

public enum CoreState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Failed
}

/// <summary>Управление процессом сетевого ядра: запуск, остановка, перезапуск, журнал, состояние порта.</summary>
public sealed class CoreRunner : ObservableObject
{
    private readonly AppState _state;
    private readonly List<string> _tail = new();
    private readonly object _gate = new();
    private Process? _process;
    private bool _stopping;

    public CoreRunner(AppState state) => _state = state;

    public CoreState State { get; private set; } = CoreState.Stopped;
    public string CoreName { get; private set; } = "";
    public string CorePath { get; private set; } = "";
    public int? Pid { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public string? LastError { get; private set; }
    public Profile? Active { get; private set; }
    public int SocksPort { get; private set; }
    public int HttpPort { get; private set; }
    public int MixedPort { get; private set; }
    public ChainAnalysis? Analysis { get; private set; }
    public string? ConfigPath { get; private set; }

    /// <summary>Ядро сообщило, что TUN-интерфейс поднять не удалось.</summary>
    public bool TunErrorSeen { get; private set; }
    public string? TunErrorText { get; private set; }

    public bool IsRunning => State is CoreState.Running or CoreState.Starting;
    public int ProbePort => MixedPort > 0 ? MixedPort : SocksPort > 0 ? SocksPort : HttpPort;

    public TimeSpan Uptime => StartedAt.HasValue ? DateTime.Now - StartedAt.Value : TimeSpan.Zero;

    public event EventHandler? Changed;

    public async Task<bool> StartAsync(Profile profile, CancellationToken ct = default)
    {
        await StopAsync().ConfigureAwait(false);

        LastError = null;
        Active = profile;
        Analysis = null;
        ConfigPath = null;
        TunErrorSeen = false;
        TunErrorText = null;
        SocksPort = HttpPort = MixedPort = 0;
        _state.Logs.Info("core", $"Запуск профиля «{profile.Name}» ({profile.KindName})");

        string exe;
        string args;
        string workDir;
        string coreName;

        switch (profile.Kind)
        {
            case ProfileKind.MihomoYaml:
            {
                if (!File.Exists(profile.FullPath))
                {
                    Fail($"Файл конфигурации не найден: {profile.FullPath}");
                    return false;
                }

                string text;
                try
                {
                    text = await File.ReadAllTextAsync(profile.FullPath, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Fail($"Не удалось прочитать конфигурацию: {ex.Message}");
                    return false;
                }

                Analysis = MihomoConfig.Analyze(text, profile.Name);
                ConfigPath = profile.FullPath;
                MixedPort = Analysis.MixedPort ?? 0;
                SocksPort = Analysis.SocksPort ?? 0;
                HttpPort = Analysis.HttpPort ?? Analysis.MixedPort ?? 0;

                foreach (var warning in Analysis.Warnings)
                    _state.Logs.Warn("config", warning);
                foreach (var error in Analysis.Errors)
                    _state.Logs.Error("config", error);

                // Без прав администратора mihomo не создаст TUN-интерфейс: порт откроется,
                // а через пару секунд наблюдение увидит «TUN отсутствует» и оборвёт соединение.
                // Лучше не запускать вовсе и сразу сказать причину.
                if (Analysis.TunEnabled && !_state.IsElevated)
                {
                    Fail("В конфиге включён TUN, а WarpXray запущен без прав администратора.\n" +
                         "mihomo не сможет поднять TUN-интерфейс (Access is denied) — соединение сразу оборвётся.\n\n" +
                         "Перезапустите приложение от администратора или выключите TUN в конфиге.");
                    return false;
                }

                var mihomo = CoreLocator.Mihomo(_state.Settings);
                if (mihomo == null)
                {
                    Fail("Ядро mihomo не найдено. Укажите путь в «Настройки → Ядра» или положите mihomo.exe в папку cores.");
                    return false;
                }

                exe = mihomo;
                coreName = Path.GetFileName(mihomo);
                args = $"-d \"{Paths.RuntimeDir}\" -f \"{profile.FullPath}\"";
                workDir = Path.GetDirectoryName(profile.FullPath) ?? Paths.ConfigsDir;
                break;
            }

            case ProfileKind.XrayUri:
            {
                if (!UriParser.TryParse(profile.Source, out var node, out var parseError))
                {
                    Fail($"Ссылка не разобрана: {parseError}");
                    return false;
                }

                var xray = CoreLocator.Xray(_state.Settings);
                if (xray == null)
                {
                    Fail("Ядро xray не найдено. Укажите путь в «Настройки → Ядра» или положите xray.exe в папку cores.");
                    return false;
                }

                SocksPort = CoreLocator.FindFreePort(_state.Settings.XraySocksPort);
                HttpPort = CoreLocator.FindFreePort(_state.Settings.XrayHttpPort);
                if (HttpPort == SocksPort) HttpPort = CoreLocator.FindFreePort(SocksPort + 1);

                try
                {
                    ConfigPath = XrayConfigBuilder.WriteRuntimeConfig(profile, node, SocksPort, HttpPort, out var warnings);
                    foreach (var warning in warnings) _state.Logs.Warn("xray", warning);
                }
                catch (Exception ex)
                {
                    Fail($"Не удалось собрать runtime-конфиг Xray: {ex.Message}");
                    return false;
                }

                exe = xray;
                coreName = Path.GetFileName(xray);
                args = $"run -c \"{ConfigPath}\"";
                workDir = Paths.RuntimeDir;
                break;
            }

            case ProfileKind.XrayJson:
            {
                if (!File.Exists(profile.FullPath))
                {
                    Fail($"Файл конфигурации не найден: {profile.FullPath}");
                    return false;
                }

                var xray = CoreLocator.Xray(_state.Settings);
                if (xray == null)
                {
                    Fail("Ядро xray не найдено. Укажите путь в «Настройки → Ядра».");
                    return false;
                }

                ConfigPath = profile.FullPath;
                var (socks, http) = ReadXrayPorts(profile.FullPath);
                SocksPort = socks;
                HttpPort = http;

                exe = xray;
                coreName = Path.GetFileName(xray);
                args = $"run -c \"{profile.FullPath}\"";
                workDir = Path.GetDirectoryName(profile.FullPath) ?? Paths.ConfigsDir;
                break;
            }

            case ProfileKind.AwgConf:
                Fail("Профиль AmneziaWG (.conf) не запускается отдельным ядром. WARP/AWG поднимается внутри mihomo " +
                     "через outbound wireguard + amnezia-wg-option. Добавьте .conf как справочный профиль и используйте " +
                     "готовый YAML-профиль цепочки.");
                return false;

            default:
                Fail("Профиль-подписка не запускается напрямую. Разверните узел или используйте YAML-конфигурацию.");
                return false;
        }

        CoreName = coreName;
        CorePath = exe;
        State = CoreState.Starting;
        Notify();

        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workDir
            };

            // mihomo и xray пишут цветной вывод в терминал; отключаем цвет, чтобы не мешал разбору.
            psi.Environment["NO_COLOR"] = "1";

            lock (_gate) _tail.Clear();

            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _process.OutputDataReceived += (_, e) => OnCoreOutput(e.Data, false);
            _process.ErrorDataReceived += (_, e) => OnCoreOutput(e.Data, true);
            _process.Exited += OnExited;

            _process.Start();
            Pid = _process.Id;
            StartedAt = DateTime.Now;

            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            _state.Logs.Info("core", $"{coreName} запущен, PID {Pid}, аргументы: {SecretMasker.Mask(args)}");
        }
        catch (Exception ex)
        {
            Fail($"Не удалось запустить {coreName}: {ex.Message}");
            return false;
        }

        var probePort = ProbePort;
        var started = DateTime.UtcNow;
        var deadline = started.AddSeconds(18);

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            var process = _process;
            if (process == null || process.HasExited)
            {
                Fail("Ядро завершилось сразу после запуска." + Tail());
                return false;
            }

            if (probePort > 0 && CoreLocator.IsPortOpen(probePort, 350))
            {
                State = CoreState.Running;
                _state.Logs.Info("core", $"Порт {probePort} открыт, ядро готово к работе.");
                Notify();

                // Порт открывается раньше TUN: без прав/драйвера ядро пишет ошибку и продолжает
                // работать «наполовину». Не показываем «подключено», если TUN не встал.
                if (Analysis is { TunEnabled: true })
                {
                    await Task.Delay(700, ct).ConfigureAwait(false);
                    if (TunErrorSeen)
                    {
                        try { _process?.Kill(true); } catch { }
                        _process = null;
                        Pid = null;
                        Fail("TUN не поднялся: " + (TunErrorText ?? "ядро сообщило об ошибке") + Tail());
                        return false;
                    }
                }

                return true;
            }

            if (probePort <= 0 && (DateTime.UtcNow - started).TotalSeconds >= 3)
            {
                State = CoreState.Running;
                _state.Logs.Info("core", "Локальный порт в конфигурации не задан (режим TUN) — ядро работает.");
                Notify();
                return true;
            }

            await Task.Delay(350, ct).ConfigureAwait(false);
        }

        if (_process is { HasExited: false })
        {
            var hint = probePort > 0
                ? $"Порт {probePort} не открылся за 18 секунд."
                : "Ядро не подтвердило готовность за 18 секунд.";

            try { _process.Kill(true); } catch { }
            _process = null;
            Pid = null;

            Fail(hint + Tail());
            return false;
        }

        Fail("Ядро завершилось." + Tail());
        return false;
    }

    public async Task StopAsync()
    {
        var process = _process;
        if (process == null)
        {
            if (State != CoreState.Stopped)
            {
                State = CoreState.Stopped;
                Notify();
            }
            return;
        }

        _stopping = true;
        State = CoreState.Stopping;
        Notify();
        _state.Logs.Info("core", $"Остановка {CoreName} (PID {Pid})");

        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                using var cts = new CancellationTokenSource(4000);
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // процесс мог уже завершиться
        }

        try { process.Dispose(); } catch { }

        _process = null;
        _stopping = false;
        Pid = null;
        StartedAt = null;
        State = CoreState.Stopped;
        _state.Logs.Info("core", "Ядро остановлено.");
        Notify();
    }

    public async Task<bool> RestartAsync()
    {
        if (Active == null) return false;
        var profile = Active;
        await StopAsync().ConfigureAwait(false);
        return await StartAsync(profile).ConfigureAwait(false);
    }

    private void OnCoreOutput(string? line, bool isError)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        lock (_gate)
        {
            _tail.Add(line);
            while (_tail.Count > 200) _tail.RemoveAt(0);
        }

        if (isError) _state.Logs.Warn("core", line);
        else _state.Logs.Core(line);

        // Провал TUN — причина, по которой соединение не работает, пишем как ошибку и запоминаем.
        if (line.Contains("TUN", StringComparison.OrdinalIgnoreCase) &&
            line.Contains("error", StringComparison.OrdinalIgnoreCase))
        {
            TunErrorSeen = true;
            TunErrorText = line;

            if (line.Contains("listening", StringComparison.OrdinalIgnoreCase))
                _state.Logs.Error("core", "TUN не поднялся: " + line);
        }
    }

    private void OnExited(object? sender, EventArgs e)
    {
        if (_stopping) return;

        var code = -1;
        try { code = _process?.ExitCode ?? -1; } catch { }

        Pid = null;
        State = CoreState.Failed;
        LastError = $"Ядро {CoreName} завершилось (код {code})." + Tail();
        _state.Logs.Error("core", LastError);
        Notify();
    }

    private void Fail(string message)
    {
        State = CoreState.Failed;
        LastError = SecretMasker.Mask(message);
        _state.Logs.Error("core", message);
        Notify();
    }

    private string Tail(int count = 10)
    {
        lock (_gate)
        {
            if (_tail.Count == 0) return "";
            var lines = _tail.TakeLast(count).Select(SecretMasker.Mask).ToList();
            return Environment.NewLine + "Последние строки журнала:" + Environment.NewLine + string.Join(Environment.NewLine, lines);
        }
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Pid));
        OnPropertyChanged(nameof(Active));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static (int socks, int http) ReadXrayPorts(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("inbounds", out var inbounds) ||
                inbounds.ValueKind != JsonValueKind.Array) return (0, 0);

            var socks = 0;
            var http = 0;

            foreach (var inbound in inbounds.EnumerateArray())
            {
                var protocol = inbound.TryGetProperty("protocol", out var p) ? p.GetString() ?? "" : "";
                var port = inbound.TryGetProperty("port", out var po) && po.TryGetInt32(out var number) ? number : 0;

                if (protocol.Equals("socks", StringComparison.OrdinalIgnoreCase) && socks == 0) socks = port;
                if (protocol.Equals("http", StringComparison.OrdinalIgnoreCase) && http == 0) http = port;
            }

            return (socks, http);
        }
        catch
        {
            return (0, 0);
        }
    }

    /// <summary>Проверка конфигурации ядром (без запуска) или структурная проверка.</summary>
    public static async Task<(bool ok, string output)> TestConfigAsync(Profile profile, AppSettings settings)
    {
        try
        {
            switch (profile.Kind)
            {
                case ProfileKind.MihomoYaml:
                {
                    var mihomo = CoreLocator.Mihomo(settings);
                    if (mihomo == null) return (false, "Ядро mihomo не найдено. Укажите путь в «Настройки → Ядра».");
                    if (!File.Exists(profile.FullPath)) return (false, "Файл не найден: " + profile.FullPath);

                    var result = await ProcessRunner.RunAsync(mihomo, $"-t -f \"{profile.FullPath}\"", 30000)
                        .ConfigureAwait(false);

                    var text = result.Combined.Trim();
                    if (text.Length == 0) text = result.ExitCode == 0 ? "Конфигурация корректна." : "Ядро не дало пояснений.";
                    return (result.ExitCode == 0, SecretMasker.Mask(text));
                }

                case ProfileKind.XrayJson:
                {
                    var xray = CoreLocator.Xray(settings);
                    if (xray == null) return (false, "Ядро xray не найдено.");
                    if (!File.Exists(profile.FullPath)) return (false, "Файл не найден: " + profile.FullPath);

                    var result = await ProcessRunner.RunAsync(xray, $"-test -c \"{profile.FullPath}\"", 20000)
                        .ConfigureAwait(false);
                    return (result.ExitCode == 0, SecretMasker.Mask(result.Combined.Trim()));
                }

                case ProfileKind.XrayUri:
                {
                    if (!UriParser.TryParse(profile.Source, out var node, out var error))
                        return (false, "Ссылка не разобрана: " + error);

                    var xray = CoreLocator.Xray(settings);
                    if (xray == null) return (false, "Ядро xray не найдено.");

                    Directory.CreateDirectory(Paths.RuntimeDir);
                    var testPath = Path.Combine(Paths.RuntimeDir, "validate.json");
                    var json = XrayConfigBuilder.Build(node, 10808, 10809, out var warnings);
                    await File.WriteAllTextAsync(testPath, json, new UTF8Encoding(false)).ConfigureAwait(false);

                    var result = await ProcessRunner.RunAsync(xray, $"-test -c \"{testPath}\"", 20000)
                        .ConfigureAwait(false);

                    var text = SecretMasker.Mask(result.Combined.Trim());
                    if (warnings.Count > 0) text += Environment.NewLine + "Предупреждения: " + string.Join("; ", warnings);
                    return (result.ExitCode == 0, text);
                }

                case ProfileKind.AwgConf:
                {
                    if (!File.Exists(profile.FullPath)) return (false, "Файл не найден: " + profile.FullPath);
                    var content = await File.ReadAllTextAsync(profile.FullPath).ConfigureAwait(false);
                    var problems = new List<string>();

                    if (!content.Contains("PrivateKey", StringComparison.OrdinalIgnoreCase)) problems.Add("нет PrivateKey");
                    if (!content.Contains("Address", StringComparison.OrdinalIgnoreCase)) problems.Add("нет Address");
                    if (!content.Contains("Endpoint", StringComparison.OrdinalIgnoreCase)) problems.Add("нет Endpoint");

                    if (problems.Count > 0)
                        return (false, "Структурная проверка .conf: " + string.Join(", ", problems));

                    return (true, "Структура .conf корректна (PrivateKey, Address, Endpoint). " +
                                  "Запуск выполняется ядром mihomo как outbound wireguard/amnezia-wg-option.");
                }

                default:
                    return (true, "Подписка проверяется обновлением списка узлов.");
            }
        }
        catch (Exception ex)
        {
            return (false, "Ошибка проверки: " + ex.Message);
        }
    }
}