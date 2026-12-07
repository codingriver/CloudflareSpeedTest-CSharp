using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace CloudflareST
{
/// <summary>
/// 测速配置
/// </summary>
public class Config
{
    public int PingThreads { get; set; } = 200;
    public int PingCount { get; set; } = 4;
    public int SpeedThreads { get; set; } = 10;
    public int SpeedNum { get; set; } = 10;
    public int DelayThresholdMs { get; set; } = 9999;
    public int DelayMinMs { get; set; } = 0;
    public double LossRateThreshold { get; set; } = 1.0;
    public double SpeedMinMbps { get; set; } = 0;
    public int Port { get; set; } = 443;
    // 不传 -f 时默认同时加载 ip.txt 和 ipv6.txt；传 -f 时只加载指定文件（可多次）
    public List<string> IpFiles { get; set; } = new List<string> { "ip.txt", "ipv6.txt" };
    public string? IpRanges { get; set; }
    public int MaxIpCount { get; set; } = 0;  // 0=不限制，>0 时随机抽取指定数量
    public string OutputFile { get; set; } = "result.csv";
    /// <summary>
    /// onlyip 输出文件路径。null 表示不输出（未传 -onlyip 时）。
    /// 传 -onlyip 时：仅文件名 → 受 -outputdir 影响；含路径分隔符 → 直接用绝对/相对完整路径。
    /// silent 模式下若为 null 则用默认值 "onlyip.txt"。
    /// </summary>
    public string? OnlyIpFile { get; set; } = null;
    public string? OutputDir { get; set; }  // -outputdir 指定 csv 输出目录，以及仅文件名的 OnlyIpFile 的目录
    public int OutputNum { get; set; } = 10;
    public bool TcpPingMode { get; set; } = false;  // -tcping 时使用 TCPing
    public bool HttpingMode { get; set; } = false;
    public bool ForceIcmp { get; set; } = false;  // -icmp 时强制 ICMP，即使预检失败也不自动切换
    public int HttpingStatusCode { get; set; } = 0;  // 0=200/301/302，否则仅接受指定状态码
    public int HttpingTimeoutSeconds { get; set; } = 5;
    public string? CfColo { get; set; }  // 地区码过滤，逗号分隔，如 SJC,NRT,LAX
    public bool DisableSpeedTest { get; set; } = false;
    //public string SpeedUrl { get; set; } = "http://speedtest.303066.xyz/__down?bytes=104857600";
    public string SpeedUrl { get; set; } = "https://speed.cloudflare.com/__down?bytes=52428800";
    public int TimeoutMs { get; set; } = 1000;
    public int DownloadTimeoutSeconds { get; set; } = 10;

    // 有限候选的独立 HTTP(S) GET 复测；与延迟模式、下载 URL/端口分开配置。
    public bool EnableStabilityTest { get; set; } = false;
    internal const string DefaultStabilityUrl = "https://speed.cloudflare.com/__down?bytes=1024";
    public string StabilityUrl { get; set; } = DefaultStabilityUrl;
    public int StabilityCandidateCount { get; set; } = 10;
    public int StabilityAttempts { get; set; } = 5;
    public int StabilityMinSuccess { get; set; } = 4;
    public int StabilityConcurrency { get; set; } = 8;
    public int StabilityBytes { get; set; } = 1024;
    public double StabilityTimeoutSeconds { get; set; } = 5;
    public double StabilityBudgetSeconds { get; set; } = 40;
    public bool AllIp { get; set; } = false;
    public bool Debug { get; set; } = false;
    public bool Silent { get; set; } = false;  // -silent/-q 静默模式：仅输出 IP，出错或 0 结果时输出空并写 onlyip.txt

    // 定时调度
    public int IntervalMinutes { get; set; } = 0;   // >0 时每 N 分钟按固定计划点执行一次
    public string? AtTimes { get; set; }           // 每日定点，如 "6:00,18:00"（使用系统本地时区）

    // Hosts 更新
    public List<HostEntry> HostEntries { get; set; } = new List<HostEntry>();  // -host 参数列表
    public string? HostsFilePath { get; set; }                // 自定义 hosts 路径
    public bool HostsDryRun { get; set; } = false;            // 仅输出不写入

    // 结构化进度输出
    /// <summary>
    /// 启用结构化进度行输出 (-progress)
    /// 启用后每条进度消息以 "PROGRESS:{json}" 格式单独一行输出到 stdout。
    /// 与 -silent 正交：-silent -progress 时仅输出 PROGRESS: 行和最终 IP 列表。
    /// </summary>
    public bool ShowProgress { get; set; } = false;

    // CDN 下载 IP 列表代理
    /// <summary>
    /// CDN 下载 IP 文件时使用的 HTTP 代理地址，如 http://127.0.0.1:7890。
    /// 不设置时显式禁用系统代理（不读取环境变量）。
    /// 仅影响 IpProvider 中的 CDN 下载，不影响测速/Ping。
    /// </summary>
    public string? CdnProxy { get; set; }
}

/// <summary>
/// 单条 hosts 更新项：域名 + 使用第几名 IP（1-based，0=默认第1名）
/// </summary>
public class HostEntry
{
    public string Domain { get; set; } = "";
    public int IpIndex { get; set; } = 1;  // 1-based，0 或不填均视为 1

    public int ResolvedIndex => IpIndex <= 0 ? 0 : IpIndex - 1;  // 转为 0-based 数组索引
}
}
