using System.Net.Http;

namespace WarpXray.Core;

public sealed class SubscriptionResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
    public List<NodeInfo> Nodes { get; init; } = new();
    public List<string> Errors { get; init; } = new();
    public int RawLength { get; init; }
    public string? YamlText { get; init; }
    public bool IsYaml => !string.IsNullOrWhiteSpace(YamlText);
}

/// <summary>Загрузка подписок: список ссылок (base64/plain) или Clash YAML.</summary>
public static class SubscriptionService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>Приводит вставленную ссылку к http(s): можно вставить «mifa.world/tasty» без схемы.</summary>
    public static string NormalizeUrl(string? url)
    {
        var text = (url ?? "").Trim().Trim('"', '\'');
        if (text.Length == 0) return "";

        if (text.StartsWith("//", StringComparison.Ordinal)) return "https:" + text;

        if (!text.Contains("://", StringComparison.Ordinal))
            return "https://" + text.TrimStart('/');

        return text;
    }

    public static async Task<SubscriptionResult> FetchAsync(Profile profile, AppSettings settings, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profile.Source))
            return new SubscriptionResult { Ok = false, Message = "У подписки не задан URL" };

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, profile.Source.Trim());
            try { request.Headers.UserAgent.ParseAdd(settings.SubscriptionUserAgent); } catch { }

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return new SubscriptionResult { Ok = false, Message = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}" };

            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text))
                return new SubscriptionResult { Ok = false, Message = "Пустой ответ" };

            if (text.Contains("proxy-groups:", StringComparison.Ordinal) ||
                (text.Contains("proxies:", StringComparison.Ordinal) && text.Contains("rules:", StringComparison.Ordinal)))
            {
                return new SubscriptionResult { Ok = true, Message = "Получен Clash/Mihomo YAML", YamlText = text, RawLength = text.Length };
            }

            var nodes = UriParser.ParseMany(text, out var errors);
            if (nodes.Count == 0)
            {
                return new SubscriptionResult
                {
                    Ok = false,
                    RawLength = text.Length,
                    Errors = errors,
                    Message = errors.Count > 0
                        ? "Не удалось разобрать узлы: " + string.Join("; ", errors.Take(3))
                        : "В ответе нет поддерживаемых ссылок"
                };
            }

            return new SubscriptionResult
            {
                Ok = true,
                RawLength = text.Length,
                Errors = errors,
                Message = $"Узлов: {nodes.Count}" + (errors.Count > 0 ? $", ошибок: {errors.Count}" : ""),
                Nodes = nodes
            };
        }
        catch (OperationCanceledException)
        {
            return new SubscriptionResult { Ok = false, Message = "Превышено время ожидания" };
        }
        catch (Exception ex)
        {
            return new SubscriptionResult { Ok = false, Message = ex.Message };
        }
    }

    public static void SaveNodes(string profileId, List<NodeInfo> nodes)
    {
        Directory.CreateDirectory(Paths.SubsDir);
        JsonStore.Save(Path.Combine(Paths.SubsDir, $"{Paths.SafeFileName(profileId)}.json"), nodes);
    }

    public static List<NodeInfo> LoadNodes(string profileId)
    {
        var path = Path.Combine(Paths.SubsDir, $"{Paths.SafeFileName(profileId)}.json");
        return JsonStore.Load<List<NodeInfo>>(path) ?? new List<NodeInfo>();
    }
}