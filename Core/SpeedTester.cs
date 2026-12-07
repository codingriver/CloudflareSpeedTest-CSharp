using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace CloudflareST
{
/// <summary>下载测速：连接目标为候选 IP，Host/SNI 为 URL 域名。</summary>
public static class SpeedTester
{
    public static async Task<IReadOnlyList<IPInfo>> RunDownloadSpeedAsync(
        IReadOnlyList<IPInfo> candidates,
        Config config,
        IProgress<int>? progress = null,
        CancellationToken ct = default,
        IProgress<IPInfo>? resultProgress = null)
    {
        IpHttpClient.EnsureSupported();
        ct.ThrowIfCancellationRequested();
        if (config.SpeedThreads < 1)
            throw new ArgumentOutOfRangeException(nameof(config.SpeedThreads));
        var toTest = candidates.Take(Math.Max(0, config.SpeedNum)).ToList();
        foreach (var info in candidates)
            info.DownloadSpeedMbps = 0;
        var queue = new System.Collections.Concurrent.ConcurrentQueue<IPInfo>(toTest);
        var completed = 0;

        async Task WorkerAsync()
        {
            while (queue.TryDequeue(out var info))
            {
                ct.ThrowIfCancellationRequested();
                var (speed, colo) = await DownloadSpeedAsync(info.IP, config.SpeedUrl, config.Port,
                    config.DownloadTimeoutSeconds, ct).ConfigureAwait(false);
                info.DownloadSpeedMbps = speed;
                if (!string.IsNullOrEmpty(colo))
                    info.Colo = colo;
                resultProgress?.Report(info);
                progress?.Report(Interlocked.Increment(ref completed));
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Math.Min(config.SpeedThreads, toTest.Count))
            .Select(_ => WorkerAsync())).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // Failed, unmeasured and below-threshold candidates must never fill the output.
        return toTest.Where(x => x.DownloadSpeedMbps > 0 && x.DownloadSpeedMbps >= config.SpeedMinMbps)
            .OrderByDescending(x => x.DownloadSpeedMbps).ThenBy(x => x.DelayMs).ToList();
    }

    /// <summary>
    /// timeoutSec is a wall-clock limit covering connect, TLS, headers and body.
    /// Reaching the limit after receiving bytes yields a timed throughput sample;
    /// it does not establish complete-response stability. Cancellation by the caller throws.
    /// </summary>
    public static async Task<(double speedMbps, string colo)> DownloadSpeedAsync(
        IPAddress ip, string url, int port, int timeoutSec, CancellationToken ct = default)
    {
        IpHttpClient.EnsureSupported();
        ct.ThrowIfCancellationRequested();
        if (timeoutSec <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeoutSec));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        try
        {
            using var client = IpHttpClient.Create(ip, new Uri(url), port, TimeSpan.FromSeconds(timeoutSec));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return (0, "");

            var colo = ColoProvider.GetColoFromHeaders(response.Headers) ?? "";
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                var totalBytes = 0L;
                var sw = Stopwatch.StartNew();
                try
                {
                    while (true)
                    {
                        var read = await stream.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            // HttpClient normally throws for truncation; retain an explicit length check.
                            if (response.Content.Headers.ContentLength is long expected && totalBytes != expected)
                                return (0, "");
                            break;
                        }
                        totalBytes += read;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
                {
                    // A timed download intentionally samples only part of a large resource.
                }
                ct.ThrowIfCancellationRequested();
                var elapsedSec = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
                return (totalBytes * 8.0 / (elapsedSec * 1_000_000), colo);
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            ct.ThrowIfCancellationRequested();
            return (0, "");
        }
    }
}
}
