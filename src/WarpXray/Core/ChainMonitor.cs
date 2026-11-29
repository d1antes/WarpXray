using System.Windows.Threading;

namespace WarpXray.Core;

/// <summary>
/// Наблюдение за звенями цепочки: процесс ядра, локальный порт, TUN-адаптер, доступность узла.
/// При сбое применяется выбранная политика, но незаметного перехода на DIRECT не происходит.
/// </summary>
public sealed class ChainMonitor
{
    private readonly AppState _state;
    private readonly DispatcherTimer _timer;
    private bool _busy;
    private bool _failureHandled;
    private bool _tunWarned;
    private int _portFails;
    private DateTime _lastEndpointCheck = DateTime.MinValue;

    public ChainMonitor(AppState state)
    {
        _state = state;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _timer.Tick += async (_, _) =>
        {
            try { await TickAsync(); } catch { }
        };
    }

    public bool PortOpen { get; private set; }
    public bool TunPresent { get; private set; }
    public bool EndpointReachable { get; private set; }
    public string EndpointDetail { get; private set; } = "";
    public string TunAdapters { get; private set; } = "";
    public string? FailureMessage { get; private set; }
    public DateTime? LastCheck { get; private set; }

    public event EventHandler? Updated;

    /// <summary>Цепочка остановлена наблюдением: причина для показа пользователю.</summary>
    public event EventHandler<string>? ChainFailed;

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    public async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;

        try
        {
            var runner = _state.Runner;
            if (runner.State != CoreState.Running)
            {
                Reset();
                Raise();
                return;
            }

            var analysis = runner.Analysis;
            // Под нагрузкой (пинг 122 узлов, проверка цепочки) порт отвечает не с первой попытки,
            // поэтому три промаха подряд не должны выглядеть как «ядро упало».
            PortOpen = runner.ProbePort <= 0 || await IsPortOpenWithRetriesAsync(runner.ProbePort).ConfigureAwait(true);
            _portFails = PortOpen ? 0 : _portFails + 1;

            if (analysis is { TunEnabled: true })
            {
                try
                {
                    var adapters = await _state.Diag.GetAdaptersAsync().ConfigureAwait(true);
                    var tun = adapters.Where(a => a.IsTunLike).ToList();
                    TunAdapters = string.Join(", ", tun.Select(a => $"{a.Name} ({a.Status})"));
                    TunPresent = tun.Any(a => a.Status.Equals("Up", StringComparison.OrdinalIgnoreCase));
                }
                catch
                {
                    TunPresent = false;
                }
            }
            else
            {
                TunPresent = true;
                TunAdapters = "";
            }

            if (analysis is { HasChain: true } &&
                DateTime.UtcNow - _lastEndpointCheck > TimeSpan.FromSeconds(20))
            {
                _lastEndpointCheck = DateTime.UtcNow;
                var endpoint = analysis.Outbounds.FirstOrDefault(o => o.Name == analysis.EndpointName);
                if (endpoint != null && !string.IsNullOrWhiteSpace(endpoint.Server))
                {
                    if (endpoint.Type is "vless" or "vmess" or "trojan" or "ss")
                    {
                        var (ok, _, detail) = await _state.Diag
                            .TcpTestAsync(endpoint.Server, endpoint.Port, 3000)
                            .ConfigureAwait(true);
                        EndpointReachable = ok;
                        EndpointDetail = detail;
                    }
                    else
                    {
                        var ping = await PingService.ProbeAsync(endpoint, 1).ConfigureAwait(true);
                        EndpointReachable = ping.Received > 0;
                        EndpointDetail = ping.Verdict;
                    }
                }
            }

            LastCheck = DateTime.Now;
            await HandleFailureAsync(analysis).ConfigureAwait(true);
            Raise();
        }
        catch (Exception ex)
        {
            _state.Logs.Warn("monitor", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    public async Task<List<DiagnosticsResult>> CheckLinksAsync()
    {
        var results = new List<DiagnosticsResult>();
        var runner = _state.Runner;
        var analysis = runner.Analysis;

        results.Add(new DiagnosticsResult
        {
            Title = "Ядро",
            Status = runner.State == CoreState.Running ? "OK" : "ERR",
            Summary = $"{runner.CoreName} · PID {runner.Pid?.ToString() ?? "—"} · {runner.State}",
            Details = runner.CorePath
        });

        if (runner.ProbePort > 0)
        {
            var open = CoreLocator.IsPortOpen(runner.ProbePort);
            PortOpen = open;
            results.Add(new DiagnosticsResult
            {
                Title = "Локальный порт",
                Status = open ? "OK" : "ERR",
                Summary = open ? $"127.0.0.1:{runner.ProbePort} слушает" : $"127.0.0.1:{runner.ProbePort} не отвечает",
                Details = "Проверка TCP-подключением к локальному порту ядра."
            });
        }
        else
        {
            results.Add(new DiagnosticsResult
            {
                Title = "Локальный порт",
                Status = "INFO",
                Summary = "В конфигурации нет локального порта (режим TUN)",
                Details = "Проверка порта пропущена."
            });
        }

        if (analysis is { HasChain: true })
        {
            results.Add(new DiagnosticsResult
            {
                Title = "Маршрут цепочки",
                Status = analysis.Errors.Count == 0 ? "OK" : "ERR",
                Summary = analysis.RouteText,
                Details = "Звенья: " + analysis.ChainPathText
            });
        }

        if (analysis is { HasChain: true, EndpointName: not null })
        {
            var transport = analysis.Outbounds.FirstOrDefault(o => o.Name == analysis.TransportName);
            if (transport != null && !string.IsNullOrWhiteSpace(transport.Server))
            {
                var ping = await PingService.ProbeAsync(transport).ConfigureAwait(true);
                results.Add(new DiagnosticsResult
                {
                    Title = $"Пинг транспорта {transport.Name}",
                    Status = ping.Status,
                    Summary = ping.Verdict,
                    Details = ping.ToText()
                });
            }

            var endpoint = analysis.Outbounds.FirstOrDefault(o => o.Name == analysis.EndpointName);
            if (endpoint != null && !string.IsNullOrWhiteSpace(endpoint.Server))
            {
                var ping = await PingService.ProbeAsync(endpoint).ConfigureAwait(true);
                EndpointReachable = ping.Received > 0 || ping.TcpOk;
                EndpointDetail = ping.Verdict;

                results.Add(new DiagnosticsResult
                {
                    Title = $"Конечный узел {endpoint.Name}",
                    Status = ping.Status,
                    Summary = $"{endpoint.Endpoint}: {ping.Verdict}",
                    Details = ping.ToText()
                });

                var (dnsOk, dnsDetail, dnsMs) = await _state.Diag.ResolveAsync(endpoint.Server).ConfigureAwait(true);
                results.Add(new DiagnosticsResult
                {
                    Title = "DNS узла",
                    Status = dnsOk ? "OK" : "WARN",
                    Summary = dnsOk ? $"{endpoint.Server} → {dnsDetail} ({dnsMs} мс)" : dnsDetail,
                    Details = "Разрешение имени выполняется системным DNS. Если узел задан IP — шаг информативный."
                });
            }
        }

        if (analysis is { TunEnabled: true })
        {
            var adapters = await _state.Diag.GetAdaptersAsync().ConfigureAwait(true);
            var tun = adapters.Where(a => a.IsTunLike).ToList();
            TunPresent = tun.Any(a => a.Status.Equals("Up", StringComparison.OrdinalIgnoreCase));
            var tunError = _state.Runner.TunErrorSeen;

            results.Add(new DiagnosticsResult
            {
                Title = "TUN-интерфейс",
                Status = tunError ? "ERR" : "OK",
                Summary = tunError
                    ? "Ядро сообщило об ошибке TUN: " + (_state.Runner.TunErrorText ?? "см. журнал")
                    : tun.Count > 0
                        ? string.Join(", ", tun.Select(a => $"{a.Name}: {a.Status}"))
                        : "Ядро подняло TUN; в списке сетевых карт он не виден (wintun — не NDIS-карта)",
                Details = "Состояние TUN определяется по выводу ядра mihomo (" +
                          "«Tun adapter listening» / «Start TUN listening error»), а не по Get-NetAdapter."
            });
        }

        var direct = await _state.Diag.ExternalIpAsync().ConfigureAwait(true);
        results.Add(new DiagnosticsResult
        {
            Title = "Внешний IP напрямую",
            Status = direct.ok ? "INFO" : "WARN",
            Summary = direct.ok ? direct.ip : direct.detail,
            Details = direct.ok ? $"Источник: {direct.detail}" : "Проверьте подключение к интернету."
        });

        if (runner.ProbePort > 0)
        {
            var viaProxy = await _state.Diag.ExternalIpAsync(runner.ProbePort).ConfigureAwait(true);
            results.Add(new DiagnosticsResult
            {
                Title = "Внешний IP через ядро",
                Status = viaProxy.ok ? "OK" : "ERR",
                Summary = viaProxy.ok ? viaProxy.ip : viaProxy.detail,
                Details = viaProxy.ok
                    ? $"Запрос выполнен через http://127.0.0.1:{runner.ProbePort}. Если IP отличается от «напрямую» — трафик идёт через VPN."
                    : $"Не удалось выполнить запрос через локальный прокси (порт {runner.ProbePort})."
            });
        }

        LastCheck = DateTime.Now;
        Raise();
        _state.Notify();
        return results;
    }

    private async Task HandleFailureAsync(ChainAnalysis? analysis)
    {
        var runner = _state.Runner;
        var portFailed = !PortOpen && _portFails >= 2;

        // Wintun-адаптер не отображается в Get-NetAdapter (это не NDIS-карта), поэтому
        // судить о TUN можно только по выводу ядра: «Tun adapter listening» против ошибки.
        var tunFailed = analysis is { TunEnabled: true } && runner.TunErrorSeen;

        if (analysis is { TunEnabled: true } && !tunFailed && !TunPresent && !_tunWarned)
        {
            _tunWarned = true;
            _state.Logs.Info("monitor",
                "TUN-адаптер не виден в списке сетевых карт — для wintun это норма, " +
                "ориентируемся на вывод ядра.");
        }

        var failed = portFailed || tunFailed;

        if (!failed)
        {
            if (_failureHandled)
            {
                _failureHandled = false;
                FailureMessage = null;
                _state.Logs.Info("monitor", "Соединение восстановлено.");
            }
            return;
        }

        if (_failureHandled) return;
        _failureHandled = true;
        FailureMessage = portFailed
            ? "Локальный порт ядра не отвечает"
            : "TUN не поднялся: " + (runner.TunErrorText ?? "ядро сообщило об ошибке");
        _state.Logs.Error("monitor", FailureMessage);

        if (_state.Settings.KillSwitch)
        {
            _state.Logs.Warn("monitor", "Усиленный режим: ядра останавливаются, трафик не выпускается напрямую.");
            await runner.StopAsync().ConfigureAwait(true);
            RaiseFailed();
            return;
        }

        if (_state.Settings.FailurePolicy == "Fallback")
        {
            var fallback = _state.Profiles.FirstOrDefault(p => p.Id == _state.Settings.FallbackProfileId);
            if (fallback != null)
            {
                _state.Logs.Warn("monitor", $"Переход на резервный профиль «{fallback.Name}»");
                await _state.ConnectAsync(fallback).ConfigureAwait(true);
                RaiseFailed();
                return;
            }
            _state.Logs.Warn("monitor", "Резервный профиль не выбран — применяется остановка цепочки.");
        }

        _state.Logs.Warn("monitor", "Цепочка останавливается. Переход на DIRECT не выполняется.");
        await runner.StopAsync().ConfigureAwait(true);
        RaiseFailed();
    }

    private void RaiseFailed()
    {
        try
        {
            ChainFailed?.Invoke(this, FailureMessage ?? "соединение разорвано наблюдением");
        }
        catch
        {
            // сообщать о сбое не удалось — приложение продолжает работать
        }
    }

    private async Task<bool> IsPortOpenWithRetriesAsync(int port)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CoreLocator.IsPortOpen(port, 400)) return true;
            if (attempt < 2) await Task.Delay(200).ConfigureAwait(true);
        }

        return false;
    }

    private void Reset()
    {
        PortOpen = false;
        TunPresent = false;
        EndpointReachable = false;
        EndpointDetail = "";
        TunAdapters = "";
        _failureHandled = false;
        _tunWarned = false;
        _portFails = 0;
    }

    private void Raise() => Updated?.Invoke(this, EventArgs.Empty);
}