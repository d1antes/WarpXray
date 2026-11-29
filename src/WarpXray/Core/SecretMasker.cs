using System.Text.RegularExpressions;

namespace WarpXray.Core;

/// <summary>Маскирование секретов перед записью в журнал и диагностический отчёт.</summary>
public static class SecretMasker
{
    private static readonly Regex KeyValue = new(
        @"(?im)\b(private[-_]?key|password|passwd|secret|token|uuid|public[-_]?key|short[-_]?id|pre-shared-key)\b\s*[:=]\s*(""?)([^\s"",}]{3,})\2",
        RegexOptions.Compiled);

    private static readonly Regex Uuid = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.Compiled);

    private static readonly Regex UriUserInfo = new(
        @"(?i)\b(vless|vmess|trojan|ss|hysteria2?)://([^@\s/]+)@",
        RegexOptions.Compiled);

    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var result = KeyValue.Replace(text, m => $"{m.Groups[1].Value}: {MaskValue(m.Groups[3].Value)}");
        result = Uuid.Replace(result, m => MaskValue(m.Value));
        result = UriUserInfo.Replace(result, m => $"{m.Groups[1].Value}://***@");
        return result;
    }

    public static string MaskValue(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "***";
        value = value.Trim().Trim('"');
        if (value.Length <= 8) return "***";
        return $"{value[..4]}…{value[^4..]}";
    }

    public static bool LooksSecret(string line)
    {
        return KeyValue.IsMatch(line) || Uuid.IsMatch(line) || UriUserInfo.IsMatch(line);
    }
}