using System.Text;

namespace WarpXray.Core;

public sealed class TunEditResult
{
    public bool Ok { get; init; }
    public bool Changed { get; init; }
    public string Message { get; init; } = "";
    public string Text { get; init; } = "";
}

/// <summary>
/// Включение/выключение TUN в готовом Mihomo YAML. Меняется только секция `tun`,
/// остальной файл сохраняется как есть.
/// </summary>
public static class TunConfigEditor
{
    private static readonly string[] DefaultBlock =
    {
        "tun:",
        "  enable: true",
        "  stack: mixed",
        "  auto-route: true",
        "  auto-detect-interface: true"
    };

    public static TunEditResult SetEnabled(string yamlText, bool enabled)
    {
        var text = (yamlText ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.Length == 0)
            return new TunEditResult { Ok = false, Message = "Пустой файл" };

        var lines = text.Split('\n').ToList();
        var sectionIndex = FindTunSection(lines);

        if (sectionIndex < 0 && HasInlineTun(lines))
        {
            return new TunEditResult
            {
                Ok = false,
                Message = "Секция tun записана в одну строку (inline-map). " +
                          "Откройте «YAML / Конфиг» и приведите её к обычному виду — автоматическая правка отменена."
            };
        }

        if (sectionIndex < 0)
        {
            if (!enabled)
                return new TunEditResult { Ok = true, Changed = false, Message = "TUN уже выключен", Text = yamlText ?? "" };

            if (lines.Count > 0 && lines[^1].Trim().Length != 0) lines.Add("");
            lines.AddRange(DefaultBlock);

            return new TunEditResult
            {
                Ok = true,
                Changed = true,
                Message = "Секция tun добавлена",
                Text = string.Join("\n", lines) + "\n"
            };
        }

        var end = sectionIndex + 1;
        while (end < lines.Count)
        {
            if (lines[end].Trim().Length == 0 || lines[end].TrimStart().StartsWith('#'))
            {
                end++;
                continue;
            }

            if (IndentOf(lines[end]) == 0) break;
            end++;
        }

        var enableIndex = -1;
        for (var i = sectionIndex + 1; i < end; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("enable:", StringComparison.OrdinalIgnoreCase))
            {
                enableIndex = i;
                break;
            }
        }

        var value = enabled ? "true" : "false";

        if (enableIndex >= 0)
        {
            var indent = new string(' ', IndentOf(lines[enableIndex]));
            var commentIndex = lines[enableIndex].IndexOf('#');
            var suffix = commentIndex > 0 ? "  " + lines[enableIndex][commentIndex..] : "";
            lines[enableIndex] = $"{indent}enable: {value}{suffix}";
        }
        else
        {
            lines.Insert(sectionIndex + 1, $"  enable: {value}");
        }

        var result = string.Join("\n", lines);
        if (!result.EndsWith('\n')) result += "\n";

        var changed = !string.Equals(result, (yamlText ?? "").Replace("\r\n", "\n"),
            StringComparison.Ordinal);

        return new TunEditResult
        {
            Ok = true,
            Changed = changed,
            Message = changed ? (enabled ? "TUN включён" : "TUN выключен") : "Изменений нет",
            Text = result
        };
    }

    private static int FindTunSection(List<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line.TrimStart().StartsWith('#')) continue;

            var trimmed = line.TrimEnd();
            if (trimmed.Equals("tun:", StringComparison.OrdinalIgnoreCase)) return i;

            // допускаем "tun:  # комментарий"
            if (trimmed.StartsWith("tun:", StringComparison.OrdinalIgnoreCase) &&
                trimmed[4..].TrimStart().StartsWith('#')) return i;
        }

        return -1;
    }

    private static bool HasInlineTun(List<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("tun:", StringComparison.OrdinalIgnoreCase)) continue;

            var rest = trimmed[4..].Trim();
            if (rest.StartsWith('{')) return true;
        }
        return false;
    }

    private static int IndentOf(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == ' ') count++;
            else if (c == '\t') count += 2;
            else break;
        }
        return count;
    }
}