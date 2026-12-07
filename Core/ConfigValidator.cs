using System;

namespace CloudflareST
{
internal static class ConfigValidator
{
    public static void Validate(Config config)
    {
        if (config.PingThreads < 1 || config.PingCount < 1 || config.Port < 1 || config.Port > 65535 || config.TimeoutMs < 1)
            throw new ArgumentException("延迟测试并发数、次数、超时必须大于 0，端口必须在 1~65535 之间。");
        if (!config.DisableSpeedTest && (config.SpeedNum < 1 || config.SpeedThreads < 1 || config.DownloadTimeoutSeconds < 1))
            throw new ArgumentException("下载候选数、并发数和超时必须大于 0。");
        if (!config.DisableSpeedTest)
            ValidateSeconds(config.DownloadTimeoutSeconds, "-dt");
        if (double.IsNaN(config.SpeedMinMbps) || double.IsInfinity(config.SpeedMinMbps) || config.SpeedMinMbps < 0)
            throw new ArgumentException("下载速度下限必须是非负有限数值。");
        if (config.HttpingMode && (config.HttpingTimeoutSeconds < 1 ||
            (config.HttpingStatusCode != 0 && (config.HttpingStatusCode < 100 || config.HttpingStatusCode > 599))))
            throw new ArgumentException("HTTPing 超时必须大于 0，有效状态码必须为 0 或 100~599。");
        if (config.HttpingMode)
            ValidateSeconds(config.HttpingTimeoutSeconds, "HttpingTimeoutSeconds");
        if (config.HttpingMode || !config.DisableSpeedTest)
            ValidateUrl(config.SpeedUrl, "-url");
        if (config.EnableStabilityTest)
            ValidateStability(config);
        if (config.EnableStabilityTest || config.HttpingMode || !config.DisableSpeedTest)
            IpHttpClient.EnsureSupported();
    }

    internal static Uri ValidateStability(Config config)
    {
        var uri = ValidateUrl(config.StabilityUrl, "-stability-url");
        if (config.StabilityCandidateCount < 1 || config.StabilityAttempts < 1 ||
            config.StabilityMinSuccess < 1 || config.StabilityMinSuccess > config.StabilityAttempts ||
            config.StabilityConcurrency < 1 || config.StabilityBytes < 1)
            throw new ArgumentException("复测候选数、次数、并发和字节数必须大于 0，成功次数须在 1~复测次数之间。");
        ValidateSeconds(config.StabilityTimeoutSeconds, "-stability-timeout");
        ValidateSeconds(config.StabilityBudgetSeconds, "-stability-budget");
        return uri;
    }

    private static Uri ValidateUrl(string value, string name)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"{name} 必须为绝对 HTTP 或 HTTPS URL。");
        return uri;
    }

    private static void ValidateSeconds(double seconds, string name)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0.001 || seconds > int.MaxValue / 1000.0)
            throw new ArgumentException($"{name} 必须为 0.001~{int.MaxValue / 1000.0} 秒之间的有限数值。");
    }
}
}
