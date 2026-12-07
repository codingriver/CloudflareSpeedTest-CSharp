using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
namespace CloudflareST
{
/// <summary>
/// 结果输出：控制台表格与 CSV 导出
/// </summary>
public static class OutputWriter
{
    private const int ColNo = 4, ColIp = 16, ColLoss = 6, ColDelay = 10, ColJitter = 10, ColSpeed = 14, ColColo = 6, ColRegion = 8;
    private const string ColGap = "  ";

    public static void PrintToConsole(IReadOnlyList<IPInfo> results, int maxRows = 10)
    {
        var take = Math.Min(maxRows <= 0 ? 10 : maxRows, results.Count);
        if (take == 0)
        {
            CfstRunner.WriteLineLog("没有符合条件的 IP。");
            return;
        }

        CfstRunner.WriteLineLog();
        var showStability = results.Any(r => r.Stability != null);
        var header = Pad("序号", ColNo) + ColGap + Pad("IP 地址", ColIp) + ColGap + Pad("丢包率", ColLoss) + ColGap + Pad("平均延迟", ColDelay) + ColGap + Pad("延迟抖动", ColJitter) + ColGap + Pad("下载速度", ColSpeed) + ColGap + Pad("地区码", ColColo) + ColGap + Pad("地区", ColRegion);
        if (showStability) header += ColGap + "复测成功/已测";
        CfstRunner.WriteLineLog(header);
        CfstRunner.WriteLineLog(new string('-', GetDisplayWidth(header)));

        for (var i = 0; i < take; i++)
        {
            var r = results[i];
            var loss = $"{r.LossRate:P0}";
            var delay = $"{r.DelayMs:F0} ms";
            var jitter = $"{r.JitterMs:F1} ms";
            var speed = r.DownloadSpeedMbps > 0 ? $"{r.DownloadSpeedMbps:F2} Mbps" : "-";
            var colo = string.IsNullOrEmpty(r.Colo) ? "N/A" : r.Colo;
            var coloZh = ColoProvider.GetColoNameZh(r.Colo);
            var stability = showStability ? ColGap + (r.Stability == null ? "-" : $"{r.Stability.Successes}/{r.Stability.Attempts}") : "";
            CfstRunner.WriteLineLog(Pad($"{i + 1}", ColNo) + ColGap + Pad($"{r.IP}", ColIp) + ColGap + Pad(loss, ColLoss) + ColGap + Pad(delay, ColDelay) + ColGap + Pad(jitter, ColJitter) + ColGap + Pad(speed, ColSpeed) + ColGap + Pad(colo, ColColo) + ColGap + Pad(coloZh, ColRegion) + stability);
        }

        CfstRunner.WriteLineLog();
    }

    /// <summary>
    /// 终端显示宽度：ASCII 1 列，CJK 等 2 列
    /// </summary>
    private static int GetDisplayWidth(string s)
    {
        var w = 0;
        foreach (var c in s)
            w += c > 127 ? 2 : 1;
        return w;
    }

    /// <summary>
    /// 按显示宽度右填充空格，保证列对齐
    /// </summary>
    private static string Pad(string s, int width)
    {
        var w = GetDisplayWidth(s);
        return w >= width ? s : s + new string(' ', width - w);
    }

    public static async Task ExportCsvAsync(IReadOnlyList<IPInfo> results, string path, CancellationToken ct = default, bool includeStability = false)
    {
        if (string.IsNullOrEmpty(path)) return;

        ct.ThrowIfCancellationRequested();
        includeStability |= results.Any(r => r.Stability != null);
        await using var writer = new StreamWriter(path, false, System.Text.Encoding.UTF8);
        await writer.WriteLineAsync("IP,丢包率,平均延迟(ms),抖动(ms),最小延迟(ms),最大延迟(ms),下载速度(Mbps),地区码,地区" +
            (includeStability ? ",复测状态,复测次数,成功次数,超时,重置,TLS错误,状态码错误,正文错误,其他错误,预算中断" : ""));
        foreach (var r in results)
        {
            ct.ThrowIfCancellationRequested();
            var colo = string.IsNullOrEmpty(r.Colo) ? "N/A" : r.Colo;
            var coloZh = ColoProvider.GetColoNameZh(r.Colo);
            var line = FormattableString.Invariant($"{r.IP},{r.LossRate:P2},{r.DelayMs:F0},{r.JitterMs:F1},{r.MinDelayMs:F0},{r.MaxDelayMs:F0},{r.DownloadSpeedMbps:F2},{Csv(colo)},{Csv(coloZh)}");
            var s = r.Stability;
            if (includeStability)
                line += s == null ? ",,,,,,,,,," : $",{s.Status},{s.Attempts},{s.Successes},{s.Timeouts},{s.Resets},{s.TlsErrors},{s.StatusErrors},{s.BodyErrors},{s.OtherErrors},{s.Interrupted}";
            await writer.WriteLineAsync(line);
        }
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
}
