using System.Collections.Concurrent;
using System.Text;

namespace WarpXray.Core;

/// <summary>
/// Проверка авто-подбора обхода: WarpXray.exe --warpjunk [reset|fail|awg31|masque].
/// reset — сбросить параметры и прогнать скан с восстановлением (по умолчанию);
/// fail — подсунуть заведомо нерабочий обход, чтобы проверить именно ветку find-junk;
/// awg31 / masque — то же для другого транспорта.
/// </summary>
public static class WarpJunkProbe
{
    public static async Task<int> RunAsync(string mode = "reset")
    {
        var lines = new ConcurrentQueue<string>();

        try
        {
            var state = new AppState();
            state.Initialize();

            state.Settings.WarpJunkMin = 0;
            state.Settings.WarpJunkMax = 0;
            state.Settings.WarpJunkJc = 0;
            state.Settings.WarpJunkI1 = "";
            state.Settings.WarpJunkAuto = true;
            state.Settings.WarpProto = "awg";

            if (mode.Equals("fail", StringComparison.OrdinalIgnoreCase))
            {
                // Несуществующий init packet: warpscout ругнётся на разбор -i1 и скан провалится.
                state.Settings.WarpJunkJc = 6;
                state.Settings.WarpJunkMin = 40;
                state.Settings.WarpJunkMax = 70;
                state.Settings.WarpJunkI1 = "not-a-valid-i1";
            }
            else if (mode.Equals("awg31", StringComparison.OrdinalIgnoreCase))
            {
                state.Settings.WarpProto = "awg31";
            }
            else if (mode.Equals("masque", StringComparison.OrdinalIgnoreCase))
            {
                state.Settings.WarpProto = "masque";
            }

            lines.Enqueue("mode: " + mode);
            lines.Enqueue("proto: " + WarpscoutService.ProtoName(state.Settings));
            lines.Enqueue("до: " + WarpscoutService.JunkText(state.Settings));

            var progress = new Progress<string>(text => lines.Enqueue("· " + text));
            var result = await WarpscoutService.ScanWithRecoveryAsync(state.Settings, progress).ConfigureAwait(false);
            state.SaveState();

            lines.Enqueue($"ok={result.Ok} found={result.Endpoints.Count} note={result.Note}");
            lines.Enqueue("после: " + WarpscoutService.JunkText(state.Settings));

            foreach (var endpoint in result.Endpoints.Take(5))
                lines.Enqueue($"  {endpoint.Endpoint}  node={endpoint.Node}  tun={endpoint.TunPingMs}ms  loss={endpoint.LossPct}%");

            if (!result.Ok)
                lines.Enqueue(result.Raw.Length > 1500 ? result.Raw[^1500..] : result.Raw);

            Write(lines);
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Enqueue("EXCEPTION: " + ex);
            Write(lines);
            return 2;
        }
    }

    private static void Write(ConcurrentQueue<string> lines) =>
        File.WriteAllText(Path.Combine(Paths.DataDir, "warpjunk.txt"),
            string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
}