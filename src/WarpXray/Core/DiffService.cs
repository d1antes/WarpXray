namespace WarpXray.Core;

public enum DiffKind
{
    Same,
    Added,
    Removed
}

public sealed class DiffLine
{
    public DiffKind Kind { get; init; }
    public string Text { get; init; } = "";
    public int LeftNo { get; init; }
    public int RightNo { get; init; }

    public string Sign => Kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", _ => " " };
    public string KindName => Kind.ToString();
    public string LeftNoText => LeftNo > 0 ? LeftNo.ToString() : "";
    public string RightNoText => RightNo > 0 ? RightNo.ToString() : "";
}

/// <summary>Построчный diff (LCS) для предпросмотра изменений конфигурации.</summary>
public static class DiffService
{
    public static List<DiffLine> Compute(string? oldText, string? newText)
    {
        var a = SplitLines(oldText);
        var b = SplitLines(newText);
        var result = new List<DiffLine>();

        if (a.Count * b.Count > 4_000_000)
        {
            for (var i = 0; i < a.Count; i++)
                result.Add(new DiffLine { Kind = DiffKind.Removed, Text = a[i], LeftNo = i + 1 });
            for (var j = 0; j < b.Count; j++)
                result.Add(new DiffLine { Kind = DiffKind.Added, Text = b[j], RightNo = j + 1 });
            return result;
        }

        var dp = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
        {
            for (var j = b.Count - 1; j >= 0; j--)
            {
                dp[i, j] = a[i] == b[j]
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        int x = 0, y = 0;
        while (x < a.Count && y < b.Count)
        {
            if (a[x] == b[y])
            {
                result.Add(new DiffLine { Kind = DiffKind.Same, Text = a[x], LeftNo = x + 1, RightNo = y + 1 });
                x++; y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                result.Add(new DiffLine { Kind = DiffKind.Removed, Text = a[x], LeftNo = x + 1 });
                x++;
            }
            else
            {
                result.Add(new DiffLine { Kind = DiffKind.Added, Text = b[y], RightNo = y + 1 });
                y++;
            }
        }

        while (x < a.Count) result.Add(new DiffLine { Kind = DiffKind.Removed, Text = a[x], LeftNo = ++x });
        while (y < b.Count) result.Add(new DiffLine { Kind = DiffKind.Added, Text = b[y], RightNo = ++y });

        return result;
    }

    public static int CountChanges(IEnumerable<DiffLine> lines) =>
        lines.Count(l => l.Kind != DiffKind.Same);

    private static List<string> SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new List<string>();
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
    }
}