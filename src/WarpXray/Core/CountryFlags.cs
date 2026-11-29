using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WarpXray.Core;

/// <summary>
/// Флажки стран для списка серверов: код страны берём из имени узла,
/// флаг рисуем сами (нативные полоски/цвета), без картинок и внешних шрифтов.
/// </summary>
public static class CountryFlags
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["russia"] = "RU", ["russian federation"] = "RU", ["moscow"] = "RU",
        ["germany"] = "DE", ["deutschland"] = "DE", ["frankfurt"] = "DE",
        ["netherlands"] = "NL", ["amsterdam"] = "NL", ["holland"] = "NL",
        ["usa"] = "US", ["united states"] = "US", ["america"] = "US",
        ["united kingdom"] = "GB", ["britain"] = "GB", ["england"] = "GB", ["london"] = "GB",
        ["uae"] = "AE", ["emirates"] = "AE", ["dubai"] = "AE",
        ["cyprus"] = "CY", ["ireland"] = "IE", ["spain"] = "ES", ["france"] = "FR",
        ["italy"] = "IT", ["poland"] = "PL", ["sweden"] = "SE", ["finland"] = "FI",
        ["norway"] = "NO", ["denmark"] = "DK", ["austria"] = "AT", ["switzerland"] = "CH",
        ["canada"] = "CA", ["turkey"] = "TR", ["turkiye"] = "TR", ["kazakhstan"] = "KZ",
        ["bulgaria"] = "BG", ["romania"] = "RO", ["latvia"] = "LV", ["lithuania"] = "LT",
        ["estonia"] = "EE", ["ukraine"] = "UA", ["czechia"] = "CZ", ["czech republic"] = "CZ",
        ["hungary"] = "HU", ["serbia"] = "RS", ["greece"] = "GR", ["portugal"] = "PT",
        ["belgium"] = "BE", ["india"] = "IN", ["singapore"] = "SG", ["japan"] = "JP",
        ["hong kong"] = "HK", ["south korea"] = "KR", ["korea"] = "KR", ["brazil"] = "BR",
        ["australia"] = "AU", ["israel"] = "IL", ["armenia"] = "AM", ["georgia"] = "GE",
        ["moldova"] = "MD", ["belarus"] = "BY", ["uzbekistan"] = "UZ"
    };

    private static readonly Dictionary<string, BitmapSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    /// <summary>ISO-код страны из имени узла: «🇦🇪 UAE MIFA BH7», «Germany MIFA BGP», «RU ...».</summary>
    public static string Detect(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";

        var cleaned = new string(name.Where(c => c < 0x1F1E6 || c > 0x1F1FF).ToArray()).Trim();
        var tokens = cleaned.Split(new[] { ' ', '·', '|', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var token in tokens)
        {
            if (token.Length == 2 && token.All(char.IsLetter) &&
                RegionInfoExists(token.ToUpperInvariant()))
                return token.ToUpperInvariant();

            if (Names.TryGetValue(token, out var code)) return code;
        }

        foreach (var pair in Names)
        {
            if (cleaned.Contains(pair.Key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        }

        return "";
    }

    private static bool RegionInfoExists(string code)
    {
        try
        {
            _ = new RegionInfo(code);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Флаг 24×16: полоски/цвета, для незнакомых стран — серая плашка с кодом.</summary>
    public static BitmapSource? Get(string? countryCode)
    {
        var code = (countryCode ?? "").ToUpperInvariant();
        if (code.Length != 2) return null;

        lock (Gate)
        {
            if (Cache.TryGetValue(code, out var cached)) return cached;
        }

        var bitmap = Draw(code);
        lock (Gate) Cache[code] = bitmap;
        return bitmap;
    }

    public static string Title(string? countryCode) =>
        string.IsNullOrEmpty(countryCode) ? "" : countryCode!;

    private static BitmapSource Draw(string code)
    {
        const int width = 24;
        const int height = 16;
        var visual = new DrawingVisual();

        using (var dc = visual.RenderOpen())
        {
            var palette = Palette(code);
            var stripes = palette.Count;

            for (var i = 0; i < stripes; i++)
            {
                var y = height * i / (double)stripes;
                var next = height * (i + 1) / (double)stripes;
                dc.DrawRectangle(palette[i], null, new Rect(0, y, width, next - y));
            }

            // тонкая рамка, чтобы светлые флаги не сливались с фоном
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 1),
                new Rect(0.5, 0.5, width - 1, height - 1));
        }

        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    private static List<Brush> Palette(string code)
    {
        static Brush B(string hex) =>
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

        return code switch
        {
            "RU" => new List<Brush> { B("#FFFFFF"), B("#0039A6"), B("#D52B1E") },
            "DE" => new List<Brush> { B("#000000"), B("#DD0000"), B("#FFCE00") },
            "NL" => new List<Brush> { B("#AE1C28"), B("#FFFFFF"), B("#21468B") },
            "AT" => new List<Brush> { B("#ED2939"), B("#FFFFFF"), B("#ED2939") },
            "FR" => new List<Brush> { B("#0055A4"), B("#FFFFFF"), B("#EF4135") },
            "IT" => new List<Brush> { B("#009246"), B("#FFFFFF"), B("#CE2B37") },
            "IE" => new List<Brush> { B("#169B62"), B("#FFFFFF"), B("#FF883E") },
            "BE" => new List<Brush> { B("#000000"), B("#FDDA24"), B("#EF3340") },
            "PL" => new List<Brush> { B("#FFFFFF"), B("#DC143C") },
            "ID" => new List<Brush> { B("#CE1126"), B("#FFFFFF") },
            "UA" => new List<Brush> { B("#0057B7"), B("#FFD700") },
            "SE" => new List<Brush> { B("#006AA7"), B("#FECC02") },
            "FI" => new List<Brush> { B("#FFFFFF"), B("#003580") },
            "DK" => new List<Brush> { B("#C8102E"), B("#FFFFFF") },
            "NO" => new List<Brush> { B("#BA0C2F"), B("#FFFFFF"), B("#00205B") },
            "LV" => new List<Brush> { B("#9E3039"), B("#FFFFFF"), B("#9E3039") },
            "LT" => new List<Brush> { B("#FDB913"), B("#006A44"), B("#C1272D") },
            "EE" => new List<Brush> { B("#0072CE"), B("#000000"), B("#FFFFFF") },
            "BG" => new List<Brush> { B("#FFFFFF"), B("#00966E"), B("#D62612") },
            "RO" => new List<Brush> { B("#002B7F"), B("#FCD116"), B("#CE1126") },
            "HU" => new List<Brush> { B("#CD2A3E"), B("#FFFFFF"), B("#436F4D") },
            "CZ" => new List<Brush> { B("#FFFFFF"), B("#D7141A") },
            "RS" => new List<Brush> { B("#C6363C"), B("#0C4076"), B("#FFFFFF") },
            "GR" => new List<Brush> { B("#0D5EAF"), B("#FFFFFF"), B("#0D5EAF") },
            "TR" => new List<Brush> { B("#E30A17"), B("#FFFFFF"), B("#E30A17") },
            "AE" => new List<Brush> { B("#00732F"), B("#FFFFFF"), B("#000000") },
            "CY" => new List<Brush> { B("#FFFFFF"), B("#D57800") },
            "ES" => new List<Brush> { B("#AA151B"), B("#F1BF00"), B("#AA151B") },
            "PT" => new List<Brush> { B("#046A38"), B("#DA291C") },
            "CH" => new List<Brush> { B("#D52B1E"), B("#D52B1E") },
            "US" => new List<Brush> { B("#3C3B6E"), B("#FFFFFF"), B("#B22234") },
            "GB" => new List<Brush> { B("#012169"), B("#FFFFFF"), B("#C8102E") },
            "CA" => new List<Brush> { B("#D80621"), B("#FFFFFF"), B("#D80621") },
            "KZ" => new List<Brush> { B("#00AFCA"), B("#FEC50C") },
            "UZ" => new List<Brush> { B("#0099B5"), B("#FFFFFF"), B("#1EB53A") },
            "BY" => new List<Brush> { B("#C8313E"), B("#4AA657") },
            "MD" => new List<Brush> { B("#003DA5"), B("#FFD200"), B("#C8102E") },
            "AM" => new List<Brush> { B("#D90012"), B("#0033A0"), B("#F2A800") },
            "GE" => new List<Brush> { B("#FFFFFF"), B("#FF0000") },
            "IN" => new List<Brush> { B("#FF9933"), B("#FFFFFF"), B("#138808") },
            "SG" => new List<Brush> { B("#EF3340"), B("#FFFFFF") },
            "JP" => new List<Brush> { B("#FFFFFF"), B("#BC002D") },
            "KR" => new List<Brush> { B("#FFFFFF"), B("#CD2E3A"), B("#0047A0") },
            "HK" => new List<Brush> { B("#DE2910"), B("#FFFFFF") },
            "BR" => new List<Brush> { B("#009C3B"), B("#FFDF00"), B("#002776") },
            "AU" => new List<Brush> { B("#00247D"), B("#FFFFFF"), B("#FF0000") },
            "IL" => new List<Brush> { B("#FFFFFF"), B("#0038B8") },
            _ => new List<Brush> { B("#39445A") }
        };
    }

    /// <summary>Короткий код для плашки, когда флаг не нарисован (незнакомая страна).</summary>
    public static Visibility TextVisibility(string? countryCode) =>
        string.IsNullOrEmpty(countryCode) ? Visibility.Visible : Visibility.Collapsed;
}