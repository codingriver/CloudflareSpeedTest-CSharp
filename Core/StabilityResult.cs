namespace CloudflareST
{
/// <summary>独立 HTTP(S) GET 复测的完成状态。</summary>
public enum StabilityStatus
{
    Pending,
    Passed,
    Rejected,
    Incomplete
}

/// <summary>
/// 单 IP 的复测诊断。Attempts 包含预算耗尽时被中断的请求，
/// Interrupted 不计入网络失败；未开始的请求不增加 Attempts。
/// </summary>
public sealed class StabilityResult
{
    public StabilityStatus Status { get; internal set; } = StabilityStatus.Pending;
    public int Attempts { get; internal set; }
    public int Successes { get; internal set; }
    public int Timeouts { get; internal set; }
    public int Resets { get; internal set; }
    public int TlsErrors { get; internal set; }
    public int StatusErrors { get; internal set; }
    public int BodyErrors { get; internal set; }
    public int OtherErrors { get; internal set; }
    public int Interrupted { get; internal set; }
    public int Failures => Timeouts + Resets + TlsErrors + StatusErrors + BodyErrors + OtherErrors;
}
}
