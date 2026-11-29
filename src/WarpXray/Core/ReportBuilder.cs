using System.Text;

namespace WarpXray.Core;

/// <summary>Обезличенный диагностический отчёт (секреты маскируются).</summary>
public static class ReportBuilder
{
    public static string Build(AppState state, IReadOnlyList<DiagnosticsResult> checks, IReadOnlyList<string>? coreInfo = null)
    {
        var sb = new StringBuilder();
        var runner = state.Runner;

        sb.AppendLine("# WarpXray — диагностический отчёт");
        sb.AppendLine();
        sb.AppendLine($"- Дата: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- ОС: {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "x64" : "x86")})");
        sb.AppendLine($"- Пользователь: {Environment.UserName}");
        sb.AppendLine($"- Версия приложения: {typeof(ReportBuilder).Assembly.GetName().Version}");
        sb.AppendLine($"- Каталог данных: {Paths.DataDir}");
        sb.AppendLine();

        sb.AppendLine("## Ядра");
        sb.AppendLine();
        sb.AppendLine($"- mihomo: {CoreLocator.Mihomo(state.Settings) ?? "не найдено"}");
        sb.AppendLine($"- xray: {CoreLocator.Xray(state.Settings) ?? "не найдено"}");
        sb.AppendLine($"- wintun.dll: {(CoreLocator.TunsSupported ? "найден" : "не найден")}");
        if (coreInfo != null)
        {
            foreach (var line in coreInfo) sb.AppendLine($"- {line}");
        }
        sb.AppendLine();

        sb.AppendLine("## Подключение");
        sb.AppendLine();
        sb.AppendLine($"- Состояние: {runner.State}");
        sb.AppendLine($"- Профиль: {runner.Active?.Name ?? "—"} ({runner.Active?.KindName ?? "—"})");
        sb.AppendLine($"- Ядро: {runner.CoreName} {runner.CorePath}");
        sb.AppendLine($"- PID: {runner.Pid?.ToString() ?? "—"}");
        sb.AppendLine($"- Порты: mixed {runner.MixedPort}, socks {runner.SocksPort}, http {runner.HttpPort}");
        if (runner.LastError != null) sb.AppendLine($"- Последняя ошибка: {runner.LastError}");

        var analysis = runner.Analysis;
        if (analysis != null)
        {
            sb.AppendLine($"- Цепочка: {(analysis.HasChain ? analysis.RouteText : "не обнаружена")}");
            sb.AppendLine($"- TUN: {(analysis.TunEnabled ? "включён" : "выключен")}, стек: {analysis.TunStack}");
            sb.AppendLine($"- DNS: {string.Join(", ", analysis.Nameservers)}");
            foreach (var warning in analysis.Warnings) sb.AppendLine($"- Предупреждение: {warning}");
        }
        sb.AppendLine();

        sb.AppendLine("## Проверки");
        sb.AppendLine();
        if (checks.Count == 0)
        {
            sb.AppendLine("Проверки не выполнялись.");
        }
        else
        {
            foreach (var check in checks)
            {
                sb.AppendLine($"### [{check.StatusText}] {check.Title}");
                sb.AppendLine();
                if (!string.IsNullOrWhiteSpace(check.Summary)) sb.AppendLine(check.Summary);
                if (!string.IsNullOrWhiteSpace(check.Details))
                {
                    sb.AppendLine();
                    sb.AppendLine("```");
                    sb.AppendLine(check.Details.Trim());
                    sb.AppendLine("```");
                }
                sb.AppendLine();
            }
        }

        sb.AppendLine("## Журнал (последние события)");
        sb.AppendLine();
        sb.AppendLine("```");
        foreach (var entry in state.Logs.Snapshot(120)) sb.AppendLine(entry.Full);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("_Секреты (ключи, UUID, пароли, токены) в отчёте замаскированы._");

        return SecretMasker.Mask(sb.ToString());
    }

    public static string Save(string report)
    {
        Directory.CreateDirectory(Paths.ReportsDir);
        var path = Path.Combine(Paths.ReportsDir, $"report-{DateTime.Now:yyyyMMdd-HHmmss}.md");
        File.WriteAllText(path, report, new UTF8Encoding(false));
        return path;
    }
}