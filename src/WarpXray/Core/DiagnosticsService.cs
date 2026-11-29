using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WarpXray.Core;

/// <summary>
/// Системная диагностика Windows. Источник данных — командлеты PowerShell с JSON-выводом и BCL,
/// чтобы не зависеть от локализованного текста консоли.
/// </summary>
public sealed class DiagnosticsService
{
    private static readonly Regex TunLike = new(
        @"(wintun|wireguard|amnezia|warp|mihomo|clash|\btun\b|utun|tap-windows)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<List<ListenerInfo>> GetListenersAsync()
    {
        const string script = @"
$out = New-Object System.Collections.ArrayList
foreach ($l in @(Get-NetTCPConnection -State Listen -ErrorAction Stop)) {
    $p = Get-Process -Id $l.OwningProcess -ErrorAction SilentlyContinue
    [void]$out.Add([pscustomobject]@{
        LocalAddress  = [string]$l.LocalAddress
        LocalPort     = [int]$l.LocalPort
        State         = [string]$l.State
        OwningProcess = [int]$l.OwningProcess
        ProcessName   = [string]$p.ProcessName
        ProcessPath   = [string]$p.Path
    })
}
ConvertTo-Json -InputObject @($out) -Depth 3 -Compress
";
        var json = await PowerShellRunner.RunAsync("listeners", script).ConfigureAwait(false);
        var result = new List<ListenerInfo>();

        foreach (var item in AsList(json))
        {
            result.Add(new ListenerInfo
            {
                LocalAddress = Str(item, "LocalAddress"),
                LocalPort = Int(item, "LocalPort"),
                State = Str(item, "State"),
                OwningProcess = Int(item, "OwningProcess"),
                ProcessName = Str(item, "ProcessName"),
                ProcessPath = Str(item, "ProcessPath")
            });
        }

        return result.OrderBy(l => l.LocalPort).ToList();
    }

    public async Task<List<ListenerInfo>> GetListenersForPortAsync(int port)
    {
        var all = await GetListenersAsync().ConfigureAwait(false);
        return all.Where(l => l.LocalPort == port).ToList();
    }

    public async Task<List<ConnectionInfo>> GetConnectionsAsync(int? processId = null)
    {
        var filter = processId is > 0 ? $"-OwningProcess {processId}" : "";
        var script = $@"
$out = New-Object System.Collections.ArrayList
foreach ($c in @(Get-NetTCPConnection {filter} -ErrorAction Stop)) {{
    [void]$out.Add([pscustomobject]@{{
        LocalAddress  = [string]$c.LocalAddress
        LocalPort     = [int]$c.LocalPort
        RemoteAddress = [string]$c.RemoteAddress
        RemotePort    = [int]$c.RemotePort
        State         = [string]$c.State
        OwningProcess = [int]$c.OwningProcess
    }})
}}
ConvertTo-Json -InputObject @($out) -Depth 3 -Compress
";
        var json = await PowerShellRunner.RunAsync("connections", script).ConfigureAwait(false);
        var result = new List<ConnectionInfo>();

        foreach (var item in AsList(json))
        {
            result.Add(new ConnectionInfo
            {
                LocalAddress = Str(item, "LocalAddress"),
                LocalPort = Int(item, "LocalPort"),
                RemoteAddress = Str(item, "RemoteAddress"),
                RemotePort = Int(item, "RemotePort"),
                State = Str(item, "State"),
                OwningProcess = Int(item, "OwningProcess")
            });
        }

        return result.OrderBy(c => c.RemoteAddress).ToList();
    }

    public async Task<List<AdapterInfo>> GetAdaptersAsync()
    {
        const string script = @"
$out = New-Object System.Collections.ArrayList
foreach ($a in @(Get-NetAdapter -ErrorAction Stop)) {
    [void]$out.Add([pscustomobject]@{
        Name        = [string]$a.Name
        Description = [string]$a.InterfaceDescription
        Status      = [string]$a.Status
        Mac         = [string]$a.MacAddress
        Speed       = [string]$a.LinkSpeed
    })
}
ConvertTo-Json -InputObject @($out) -Depth 3 -Compress
";
        var json = await PowerShellRunner.RunAsync("adapters", script).ConfigureAwait(false);
        var result = new List<AdapterInfo>();

        foreach (var item in AsList(json))
        {
            var name = Str(item, "Name");
            var description = Str(item, "Description");
            result.Add(new AdapterInfo
            {
                Name = name,
                Description = description,
                Status = Str(item, "Status"),
                Mac = Str(item, "Mac"),
                Speed = Str(item, "Speed"),
                IsTunLike = TunLike.IsMatch(name) || TunLike.IsMatch(description)
            });
        }

        return result;
    }

    public async Task<List<IpConfigInfo>> GetIpConfigAsync()
    {
        const string script = @"
$out = New-Object System.Collections.ArrayList
foreach ($c in @(Get-NetIPConfiguration -ErrorAction Stop)) {
    [void]$out.Add([pscustomobject]@{
        Alias     = [string]$c.InterfaceAlias
        Addresses = (@($c.IPv4Address.IPAddress) -join ', ')
        Gateways  = (@($c.IPv4DefaultGateway.NextHop) -join ', ')
        Dns       = (@($c.DNSServer | Where-Object { $_.AddressFamily -eq 2 } | ForEach-Object { $_.ServerAddresses } | ForEach-Object { $_ }) -join ', ')
    })
}
ConvertTo-Json -InputObject @($out) -Depth 4 -Compress
";
        var json = await PowerShellRunner.RunAsync("ipconfig", script).ConfigureAwait(false);
        var result = new List<IpConfigInfo>();

        foreach (var item in AsList(json))
        {
            result.Add(new IpConfigInfo
            {
                Alias = Str(item, "Alias"),
                Addresses = Str(item, "Addresses"),
                Gateways = Str(item, "Gateways"),
                Dns = Str(item, "Dns")
            });
        }

        return result;
    }

    public async Task<List<RouteInfo>> GetRoutesAsync(int limit = 200)
    {
        var script = $@"
$out = New-Object System.Collections.ArrayList
foreach ($r in @(Get-NetRoute -AddressFamily IPv4 -ErrorAction Stop | Sort-Object RouteMetric | Select-Object -First {limit})) {{
    [void]$out.Add([pscustomobject]@{{
        Destination = [string]$r.DestinationPrefix
        NextHop     = [string]$r.NextHop
        Interface   = [string]$r.InterfaceAlias
        Metric      = [int]$r.RouteMetric
    }})
}}
ConvertTo-Json -InputObject @($out) -Depth 3 -Compress
";
        var json = await PowerShellRunner.RunAsync("routes", script).ConfigureAwait(false);
        var result = new List<RouteInfo>();

        foreach (var item in AsList(json))
        {
            result.Add(new RouteInfo
            {
                Destination = Str(item, "Destination"),
                NextHop = Str(item, "NextHop"),
                Interface = Str(item, "Interface"),
                Metric = Int(item, "Metric")
            });
        }

        return result;
    }

    public async Task<(bool ok, string detail, long ms)> ResolveAsync(string host)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
            sw.Stop();
            var list = string.Join(", ", addresses.Take(6).Select(a => a.ToString()));
            return (addresses.Length > 0, list.Length > 0 ? list : "нет адресов", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public async Task<(bool ok, long ms, string detail)> TcpTestAsync(string host, int port, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            sw.Stop();
            return (true, sw.ElapsedMilliseconds, $"TCP {host}:{port} открыт, {sw.ElapsedMilliseconds} мс");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, sw.ElapsedMilliseconds, $"TCP {host}:{port} недоступен: {ex.Message}");
        }
    }

    public async Task<(bool ok, string ip, string detail)> ExternalIpAsync(int? proxyPort = null)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = proxyPort is > 0,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AllowAutoRedirect = true
        };

        if (proxyPort is > 0)
        {
            handler.Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}")
            {
                BypassProxyOnLocal = false
            };
        }

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WarpXray/0.9");

        var urls = new[]
        {
            "https://api.ipify.org?format=json",
            "https://ifconfig.me/ip",
            "https://icanhazip.com"
        };

        var lastError = "";
        foreach (var url in urls)
        {
            try
            {
                var text = (await http.GetStringAsync(url).ConfigureAwait(false)).Trim();
                var ip = text;

                if (text.StartsWith('{'))
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("ip", out var ipElement))
                        ip = ipElement.GetString() ?? "";
                }

                if (!string.IsNullOrWhiteSpace(ip))
                    return (true, ip, url);
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        return (false, "", string.IsNullOrEmpty(lastError) ? "не удалось определить внешний IP" : lastError);
    }

    public static bool IsTunLike(string name, string description) =>
        TunLike.IsMatch(name) || TunLike.IsMatch(description);

    private static List<JsonElement> AsList(string json)
    {
        var result = new List<JsonElement>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray()) result.Add(item.Clone());
            return result;
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("__error", out var error))
                throw new InvalidOperationException(error.GetString() ?? "ошибка PowerShell");
            result.Add(root.Clone());
        }

        return result;
    }

    private static string Str(JsonElement element, string name)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            return prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString() ?? "",
                JsonValueKind.Null => "",
                _ => prop.Value.ToString()
            };
        }
        return "";
    }

    private static int Int(JsonElement element, string name)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var number)) return number;
            if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), out var parsed)) return parsed;
        }
        return 0;
    }
}