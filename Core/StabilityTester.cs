using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

namespace CloudflareST
{
/// <summary>
/// 只对排名靠前的少量候选执行独立 GET，验证完整正文并统计超时和连接重置。
/// 每轮每个 IP 最多一个请求；不复用连接，也不复用下载/HTTPing 的成功样本。
/// </summary>
public static class StabilityTester
{
    public static async Task<IReadOnlyList<IPInfo>> RunAsync(
        IReadOnlyList<IPInfo> candidates,
        Config config,
        IProgress<IPInfo>? progress = null,
        CancellationToken ct = default)
    {
#if UNITY_BUILD
        await Task.CompletedTask;
        throw new PlatformNotSupportedException("HTTPS 稳定性复测需要 .NET 8 的逐 IP 连接能力，netstandard/Unity 版本暂不支持。");
#else
        ct.ThrowIfCancellationRequested();
        var uri = ConfigValidator.ValidateStability(config);
        foreach (var info in candidates)
            info.Stability = null;

        var selected = candidates.GroupBy(x => x.IP).Select(g => g.First())
            .Take(config.StabilityCandidateCount).ToList();
        foreach (var info in selected)
            info.Stability = new StabilityResult();

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(config.StabilityBudgetSeconds));
        using var concurrency = new SemaphoreSlim(config.StabilityConcurrency);

        for (var round = 0; round < config.StabilityAttempts && !budget.IsCancellationRequested; round++)
        {
            // 等本轮所有候选完成后才开始下一轮，避免前几个慢 IP 独占全部预算。
            var active = selected.Where(x => x.Stability!.Status == StabilityStatus.Pending).ToList();
            if (active.Count == 0) break;
            await Task.WhenAll(active.Select(async info =>
            {
                try
                {
                    await concurrency.WaitAsync(budget.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return; // 排队期间预算耗尽：没有发起请求，也没有网络失败。
                }

                try
                {
                    if (budget.IsCancellationRequested) return;
                    var result = info.Stability!;
                    result.Attempts++;
                    var outcome = await ProbeAsync(info.IP, uri, config, budget.Token, ct).ConfigureAwait(false);
                    Record(result, outcome);
                    if (outcome == ProbeOutcome.Interrupted)
                        return;
                    if (result.Failures > config.StabilityAttempts - config.StabilityMinSuccess)
                        result.Status = StabilityStatus.Rejected;
                    else if (result.Attempts == config.StabilityAttempts)
                        result.Status = result.Successes >= config.StabilityMinSuccess
                            ? StabilityStatus.Passed : StabilityStatus.Rejected;
                    if (result.Status != StabilityStatus.Pending)
                        progress?.Report(info);
                }
                finally
                {
                    concurrency.Release();
                }
            })).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        foreach (var info in selected.Where(x => x.Stability!.Status == StabilityStatus.Pending))
        {
            info.Stability!.Status = StabilityStatus.Incomplete;
            progress?.Report(info);
        }
        return selected.Where(x => x.Stability!.Status == StabilityStatus.Passed).ToList();
#endif
    }

#if !UNITY_BUILD
    private enum ProbeOutcome { Success, Timeout, Reset, Tls, Status, Body, Other, Interrupted }

    private static async Task<ProbeOutcome> ProbeAsync(IPAddress ip, Uri uri, Config config,
        CancellationToken budget, CancellationToken caller)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
        deadline.CancelAfter(TimeSpan.FromSeconds(config.StabilityTimeoutSeconds));
        try
        {
            using var client = IpHttpClient.Create(ip, uri, uri.Port, TimeSpan.FromSeconds(config.StabilityTimeoutSeconds));
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            request.Headers.ConnectionClose = true;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (response.StatusCode != HttpStatusCode.OK)
                return ProbeOutcome.Status;
            if (response.Content.Headers.ContentLength is long length && length != config.StabilityBytes)
                return ProbeOutcome.Body;

            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            // 多读一个字节即可识别过长正文，不会因自定义 URL 下载无限内容。
            var buffer = new byte[(int)Math.Min(4096L, (long)config.StabilityBytes + 1)];
            long total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0,
                    (int)Math.Min(buffer.Length, (long)config.StabilityBytes + 1 - total)), deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (read == 0)
                    return total == config.StabilityBytes ? ProbeOutcome.Success : ProbeOutcome.Body;
                total += read;
                if (total > config.StabilityBytes)
                    return ProbeOutcome.Body;
            }
        }
        catch (Exception ex)
        {
            caller.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) return ProbeOutcome.Interrupted;
            if (deadline.IsCancellationRequested || ex is OperationCanceledException)
                return ProbeOutcome.Timeout;
            // 只依据可识别的底层错误分类，普通 IOException 不冒充连接重置。
            var tlsError = false;
            for (Exception? error = ex; error != null; error = error.InnerException)
            {
                if (error is SocketException socket &&
                    (socket.SocketErrorCode == SocketError.ConnectionReset ||
                     socket.SocketErrorCode == SocketError.ConnectionAborted ||
                     socket.SocketErrorCode == SocketError.NetworkReset))
                    return ProbeOutcome.Reset;
                if (error is SocketException timedOut && timedOut.SocketErrorCode == SocketError.TimedOut)
                    return ProbeOutcome.Timeout;
                if (error is AuthenticationException)
                    tlsError = true;
            }
            if (tlsError) return ProbeOutcome.Tls;
            if (ex is HttpRequestException requestError && requestError.HttpRequestError == HttpRequestError.SecureConnectionError)
                return ProbeOutcome.Tls;
            if (ex is HttpIOException io && io.HttpRequestError == HttpRequestError.ResponseEnded)
                return ProbeOutcome.Body;
            if (ex is HttpRequestException responseError && responseError.HttpRequestError == HttpRequestError.ResponseEnded)
                return ProbeOutcome.Body;
            return ProbeOutcome.Other;
        }
    }

    private static void Record(StabilityResult result, ProbeOutcome outcome)
    {
        switch (outcome)
        {
            case ProbeOutcome.Success: result.Successes++; break;
            case ProbeOutcome.Timeout: result.Timeouts++; break;
            case ProbeOutcome.Reset: result.Resets++; break;
            case ProbeOutcome.Tls: result.TlsErrors++; break;
            case ProbeOutcome.Status: result.StatusErrors++; break;
            case ProbeOutcome.Body: result.BodyErrors++; break;
            case ProbeOutcome.Other: result.OtherErrors++; break;
            case ProbeOutcome.Interrupted: result.Interrupted++; break;
        }
    }

#endif
}
}
