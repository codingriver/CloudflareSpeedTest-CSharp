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
/// <summary>
/// HTTPing 延迟测试：通过 HTTP HEAD 请求测量应用层延迟，并解析 CDN 地区码
/// </summary>
public static class HttpingTester
{
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/98.0.4758.80 Safari/537.36";

    /// <summary>
    /// 对 IP 列表并发执行 HTTPing，返回达标结果
    /// </summary>
    public static async Task<IReadOnlyList<IPInfo>> RunHttpingAsync(
        IReadOnlyList<IPAddress> ips,
        Config config,
        IProgress<(int Completed, int Qualified)>? progress = null,
        CancellationToken ct = default)
    {
        IpHttpClient.EnsureSupported();
        ct.ThrowIfCancellationRequested();
        // 预分配结果数组，避免 ConcurrentBag 排序开销
        var results = new IPInfo[ips.Count];
        var resultCount = 0;
        var resultLock = new object();

        var queue = new System.Collections.Concurrent.ConcurrentQueue<IPAddress>(ips);
        using var semaphore = new SemaphoreSlim(config.PingThreads);
        var completed = 0;

        var workers = Enumerable.Range(0, config.PingThreads).Select(_ => Task.Run(async () =>
        {
            while (queue.TryDequeue(out var ip))
            {
                ct.ThrowIfCancellationRequested();
                await semaphore.WaitAsync(ct);
                try
                {
                    var (received, totalDelayMs, colo, samples) = await HttpingAsync(ip, config, ct);
                    var (jitter, minDelay, maxDelay) = IPInfo.CalcJitter(samples);
                    var info = new IPInfo
                    {
                        IP = ip,
                        Sended = config.PingCount,
                        Received = received,
                        DelayMs = received > 0 ? totalDelayMs / received : 0,
                        Colo = colo ?? "",
                        JitterMs = jitter,
                        MinDelayMs = minDelay,
                        MaxDelayMs = maxDelay,
                    };
                    if (received > 0 &&
                        info.DelayMs <= config.DelayThresholdMs &&
                        info.DelayMs >= config.DelayMinMs &&
                        info.LossRate <= config.LossRateThreshold)
                    {
                        lock (resultLock)
                        {
                            results[resultCount++] = info;
                        }
                    }
                }
                finally
                {
                    semaphore.Release();
                    var c = Interlocked.Increment(ref completed);
                    progress?.Report((c, resultCount));
                }
            }
        }, ct));

        await Task.WhenAll(workers);
        ct.ThrowIfCancellationRequested();

        // 只取有效结果排序，避免对空槽排序
        var validResults = new List<IPInfo>(resultCount);
        for (var i = 0; i < resultCount; i++)
            validResults.Add(results[i]);

        return validResults.OrderBy(x => x.LossRate).ThenBy(x => x.DelayMs).ToList();
    }

    /// <summary>
    /// 单 IP HTTPing：预检 + 循环测延迟
    /// </summary>
    public static async Task<(int received, double totalDelayMs, string? colo, List<double> samples)> HttpingAsync(IPAddress ip, Config config, CancellationToken ct = default)
    {
        IpHttpClient.EnsureSupported();
        ct.ThrowIfCancellationRequested();
        var allowedColos = ColoProvider.ParseCfColo(config.CfColo);
        var timeout = TimeSpan.FromSeconds(config.HttpingTimeoutSeconds);
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(config.HttpingTimeoutSeconds));
        try
        {
            using var client = IpHttpClient.Create(ip, new Uri(config.SpeedUrl), config.Port, timeout);
            string? colo;
            // HEAD only establishes header availability; it is not a GET/body stability sample.
            using (var preDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (var preReq = CreateHeadRequest(config.SpeedUrl))
            {
                preDeadline.CancelAfter(timeout);
                using var preResp = await client.SendAsync(preReq, HttpCompletionOption.ResponseHeadersRead,
                    preDeadline.Token).ConfigureAwait(false);
                if (config.Debug)
                    CfstRunner.WriteLineLog($"[调试] IP: {ip}, StatusCode: {(int)preResp.StatusCode}, URL: {config.SpeedUrl}");
                if (!IsValidStatusCode((int)preResp.StatusCode, config))
                    return (0, 0, null, new List<double>());
                colo = ColoProvider.GetColoFromHeaders(preResp.Headers);
                if (!ColoProvider.IsColoAllowed(colo, allowedColos))
                    return (0, 0, null, new List<double>());
            }

            var received = 0;
            var totalMs = 0.0;
            var samples = new List<double>(config.PingCount);
            for (var i = 0; i < config.PingCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(timeout);
                using var req = CreateHeadRequest(config.SpeedUrl);
                var sw = Stopwatch.StartNew();
                try
                {
                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead,
                        deadline.Token).ConfigureAwait(false);
                    if (IsValidStatusCode((int)resp.StatusCode, config))
                    {
                        received++;
                        var elapsed = sw.Elapsed.TotalMilliseconds;
                        totalMs += elapsed;
                        samples.Add(elapsed);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    ct.ThrowIfCancellationRequested();
                    // Request timeout or transport failure counts as a lost latency sample.
                }
            }
            ct.ThrowIfCancellationRequested();
            return (received, totalMs, colo, samples);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            if (config.Debug)
                CfstRunner.WriteLineLog($"[调试] IP: {ip}, 异常: {ex.Message}");
            return (0, 0, null, new List<double>());
        }
    }

    private static HttpRequestMessage CreateHeadRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Head, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        // Independent connections include connect/TLS overhead in every latency sample.
        request.Headers.ConnectionClose = true;
        return request;
    }

    private static bool IsValidStatusCode(int code, Config config)
    {
        if (config.HttpingStatusCode == 0)
            return code == 200 || code == 301 || code == 302;
        return code == config.HttpingStatusCode;
    }
}
}
