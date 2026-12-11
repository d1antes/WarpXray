using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WarpXray.Core;

namespace WarpXray;

public partial class App : Application
{
    public static AppState State { get; private set; } = null!;

    private bool _quiet;
    private DispatcherTimer? _subscriptionTimer;
    private bool _subscriptionUpdating;
    private string? _shotPath;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Paths.EnsureCreated();

        AppState.Headless = e.Args.Any(a =>
            a.StartsWith("--", StringComparison.Ordinal) &&
            !a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) &&
            !a.Equals("--section", StringComparison.OrdinalIgnoreCase));

        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Task.Run(() => SelfTest.Run(e.Args)).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--flowtest", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var code = Task.Run(() => FlowTest.RunAsync()).GetAwaiter().GetResult();
            Shutdown(code);
            return;
        }

        var subIndex = Array.FindIndex(e.Args, a => a.Equals("--subtest", StringComparison.OrdinalIgnoreCase));
        if (subIndex >= 0 && subIndex + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var url = e.Args[subIndex + 1];
            Shutdown(Task.Run(() => SubscriptionProbe.RunAsync(url)).GetAwaiter().GetResult());
            return;
        }

        var yamlIndex = Array.FindIndex(e.Args, a => a.Equals("--yamlcheck", StringComparison.OrdinalIgnoreCase));
        if (yamlIndex >= 0 && yamlIndex + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var file = e.Args[yamlIndex + 1];
            Shutdown(Task.Run(() => ConfigImportProbe.RunAsync(file)).GetAwaiter().GetResult());
            return;
        }

        var chainIndex = Array.FindIndex(e.Args, a => a.Equals("--chainprobe", StringComparison.OrdinalIgnoreCase));
        if (chainIndex >= 0 && chainIndex + 2 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var yaml = e.Args[chainIndex + 1];
            var uri = e.Args[chainIndex + 2];
            Shutdown(Task.Run(() => ChainProbe.RunAsync(yaml, uri)).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--warpscout", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Task.Run(() => WarpscoutProbe.RunAsync()).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--warpjunk", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var modeIndex = Array.FindIndex(e.Args, a => a.Equals("--warpjunk", StringComparison.OrdinalIgnoreCase));
            var mode = modeIndex + 1 < e.Args.Length && !e.Args[modeIndex + 1].StartsWith("--", StringComparison.Ordinal)
                ? e.Args[modeIndex + 1]
                : "reset";
            Shutdown(Task.Run(() => WarpJunkProbe.RunAsync(mode)).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--subauto", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Task.Run(() => SubscriptionAutoProbe.RunAsync()).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--subcrud", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Task.Run(() => SubscriptionCrudProbe.RunAsync()).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--profilecrud", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Task.Run(() => ProfileCrudProbe.RunAsync()).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--nodeonly", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Task.Run(() => NodeOnlyProbe.RunAsync()).GetAwaiter().GetResult());
            return;
        }

        if (e.Args.Any(a => a.Equals("--updatetest", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var install = e.Args.Any(a => a.Equals("--install", StringComparison.OrdinalIgnoreCase));
            Shutdown(Task.Run(() => CoreUpdateProbe.RunAsync(install)).GetAwaiter().GetResult());
            return;
        }

        _quiet = e.Args.Any(a => a.Equals("--uitest", StringComparison.OrdinalIgnoreCase));

        var shotIndex = Array.FindIndex(e.Args, a => a.Equals("--shot", StringComparison.OrdinalIgnoreCase));
        if (shotIndex >= 0 && shotIndex + 1 < e.Args.Length)
        {
            _shotPath = e.Args[shotIndex + 1];
            _quiet = true;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            try { State?.Logs.Error("app", args.Exception.ToString()); } catch { }
            if (!_quiet)
            {
                MessageBox.Show(args.Exception.Message, "WarpXray — непредвиденная ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            args.Handled = true;
        };

        State = new AppState();
        State.Initialize();

        var window = new MainWindow();
        MainWindow = window;

        if (e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)))
            window.WindowState = WindowState.Minimized;

        // Для снимка уводим окно за пределы экрана: не мешаем рабочему столу.
        if (_shotPath != null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;
        }

        window.Show();

        var sectionArg = Array.FindIndex(e.Args, a => a.Equals("--section", StringComparison.OrdinalIgnoreCase));
        if (sectionArg >= 0 && sectionArg + 1 < e.Args.Length)
        {
            var section = e.Args[sectionArg + 1];
            Dispatcher.BeginInvoke(new Action(() => window.ShowSection(section)), DispatcherPriority.ApplicationIdle);
        }

        if (e.Args.Any(a => a.Equals("--uitest", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.BeginInvoke(new Action(() => RunUiTest(window)), DispatcherPriority.ApplicationIdle);
        }
        else if (_shotPath != null)
        {
            Dispatcher.BeginInvoke(new Action(() => _ = CaptureWindowAsync(window, _shotPath)),
                DispatcherPriority.ApplicationIdle);
        }
        else
        {
            StartSubscriptionTimer();

            var noAdminPrompt = e.Args.Any(a => a.Equals("--no-admin-prompt", StringComparison.OrdinalIgnoreCase));
            if (!noAdminPrompt && !State.IsElevated && State.Settings.AutoRequestAdmin)
                Dispatcher.BeginInvoke(new Action(() => AskAdmin(window)), DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>Один раз при запуске: предложить перезапуск от администратора, иначе TUN не поднимется.</summary>
    private void AskAdmin(Window window)
    {
        var ok = Views.Dialogs.Confirm(window, "Права администратора",
            "TUN-режим (весь трафик через VPN) работает только с правами администратора.\n\n" +
            "Без них правила по процессам будут действовать только для программ, " +
            "которые сами ходят через прокси-порт.\n\nЗапустить от администратора сейчас?",
            "Запустить от администратора");

        if (ok) RestartElevated();
    }

    /// <summary>
    /// Предлагает перезапуск с правами администратора (нужны для TUN).
    /// Возвращает true, если приложение уже перезапускается.
    /// </summary>
    public static bool OfferElevation(Window? owner, string reason)
    {
        if (owner == null) return false;

        var ok = Views.Dialogs.Confirm(owner, "Нужны права администратора", reason,
            "Перезапустить от администратора");
        return ok && RestartElevated();
    }

    private static bool RestartElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas"
            });

            // Иначе закрытие окна свернётся в трей и рядом останется второй экземпляр.
            if (Current.MainWindow is MainWindow main) main.AllowExit();
            Current.Shutdown();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось запросить права администратора: " + ex.Message,
                "WarpXray", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Автообновление подписок по интервалу из настроек (по умолчанию — раз в час).</summary>
    private void StartSubscriptionTimer()
    {
        _subscriptionTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _subscriptionTimer.Tick += async (_, _) =>
        {
            if (_subscriptionUpdating) return;
            if (!SubscriptionSchedule.IsDue(State.Settings, DateTime.Now)) return;

            _subscriptionUpdating = true;
            try
            {
                await State.RefreshAllSubscriptionsAsync();
            }
            catch (Exception ex)
            {
                State.Logs.Warn("sub", "Автообновление подписок: " + ex.Message);
            }
            finally
            {
                _subscriptionUpdating = false;
            }
        };
        _subscriptionTimer.Start();

        if (State.Subscriptions.Count > 0 && SubscriptionSchedule.IsDue(State.Settings, DateTime.Now))
            _ = AutoRefreshSubscriptionsAsync();
    }

    private async Task AutoRefreshSubscriptionsAsync()
    {
        _subscriptionUpdating = true;
        try
        {
            await State.RefreshAllSubscriptionsAsync();
        }
        catch (Exception ex)
        {
            State.Logs.Warn("sub", "Автообновление подписок: " + ex.Message);
        }
        finally
        {
            _subscriptionUpdating = false;
        }
    }

    /// <summary>Снимок окна без внешней автоматизации: WarpXray.exe --shot путь\файл.png [--section home].</summary>
    private async Task CaptureWindowAsync(Window window, string path)
    {
        try
        {
            await Task.Delay(2200); // ждём анимации появления и первые данные (пинг WARP)

            window.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(window);
            var width = Math.Max(1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
            var height = Math.Max(1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));

            var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);
            bitmap.Render(window);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            using (var stream = File.Create(path)) encoder.Save(stream);
            State.Logs.Info("app", "Снимок окна: " + path);
        }
        catch (Exception ex)
        {
            State.Logs.Warn("app", "Снимок окна не удался: " + ex.Message);
        }
        finally
        {
            State.Settings.MinimizeToTray = false;
            Shutdown(0);
        }
    }

    private void RunUiTest(MainWindow window)
    {
        var errors = new List<string>();
        var sections = new[] { "home", "servers", "warp", "routing", "settings" };

        foreach (var section in sections)
        {
            try
            {
                window.ShowSection(section);
                window.UpdateLayout();
            }
            catch (Exception ex)
            {
                errors.Add($"{section}: {ex}");
            }
        }

        File.WriteAllText(Path.Combine(Paths.DataDir, "uitest.txt"),
            errors.Count == 0
                ? "OK: все разделы построены" + Environment.NewLine + $"Время: {DateTime.Now}"
                : string.Join(Environment.NewLine, errors));

        Shutdown(errors.Count == 0 ? 0 : 1);
    }
}