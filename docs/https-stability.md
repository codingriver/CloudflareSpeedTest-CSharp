# 有限候选的 HTTP(S) 稳定性复测

## 目标和流程

已有下载测试能测吞吐量，但一次成功下载不能排除间歇性超时或连接重置。1 KiB URL 本来就能由 `-url` 指定；新功能的价值在于独立连接的重复观测、完整正文检查、错误分类和淘汰规则。

实施流程：

1. 加载并去重 IP 后应用 `-ipn` 数量上限。保留 ICMP/TCPing/HTTPing 初筛，沿用延迟、丢包率等条件。
2. 开启下载时只测前 `-dn` 个，淘汰失败、未测、低于 `-sl` 的候选，以下载速度排序。
3. 开启 `-stability` 时，只对前 `-stability-n` 个达标候选做独立 GET 复测。
4. 合格者保留原排名；失败、未完成以及未入选复测者不进入 CSV、onlyip、hosts 或返回列表。数量不足时输出实际数量。

`-dd -stability` 跳过第 2 步，按延迟排名选有限候选。`-p` 只限制最终展示/文件条数；hosts 的显式排名可引用完整的合格列表。

## 控制 HTTPS 成本

| 限制 | 默认 | 作用 |
|---|---:|---|
| 候选数 | 10 | 不对所有 IP 增加 HTTPS 请求 |
| 每候选次数 | 5 | 每次独立 TCP/TLS 连接，无连接池复用 |
| 成功下限 | 4 | 第 2 次失败立即淘汰，不再消耗后续请求 |
| 请求并发 | 8 | 每轮每 IP 至多一次，完成本轮再进入下一轮 |
| 正文 | 1024 字节 | 小 GET，减少流量但仍覆盖正文读取 |
| 单次总时限 | 5 秒 | 包含 TCP、TLS、响应头、正文 |
| 阶段预算 | 40 秒 | 包含排队；预算到时取消进行中的请求 |

默认最多发起 50 次应用层 GET，成功正文约 50 KiB，另有 TLS/HTTP 协议开销。总时长取决于慢请求和逐轮调度，不能只用请求数除以并发做保证；40 秒是额外阶段的取消预算，结束清理与日志输出可能增加少量时间。初筛和下载不包含在这 40 秒内。增加候选数不会自动增加预算；需要自行权衡预算和未完成数。

快速模式可显式使用 `-stability-count 3 -stability-pass 3`，但样本更少。即使每次有 20% 的独立失败概率，仍有约 51% 的机会连续三次成功；默认 4/5 也只是短时筛选，不是长期可靠性保证。

默认 4/5 允许一次失败，包括超时或重置。希望本轮出现任何失败即淘汰时，使用 `-stability-pass 5`；首次失败即可结束该 IP，但短暂波动也会造成淘汰。

## 成功定义和错误诊断

每次 GET 都以 URL 保留 Host/SNI，底层 TCP 直接连接候选 IP。HTTP 客户端负责 TLS 和正常证书校验，禁止系统代理、自动重定向和 cookies。复测端口只取自 `StabilityUrl`，不使用延迟/下载端口。

成功需要状态码 **200**、正文准确等于 `StabilityBytes`，并在单次总时限内读到 HTTP 正文结束。声明了 Content-Length 时也要匹配。超过预期长度即失败，不会继续下载巨大内容。默认公共端点不需要登录或代理凭据。

`IPInfo.Stability` 保存独立统计，不改变延迟测试的 `LossRate`：

- `Passed`：全部规定次数已结束，成功数达到门槛。
- `Rejected`：失败数已超过允许数量，可提前结束。
- `Incomplete`：阶段预算不足，未完成全部次数；不能作为合格结果。
- `Attempts`、`Successes` 和 `Timeouts/Resets/TlsErrors/StatusErrors/BodyErrors/OtherErrors` 记录观测。
- `Interrupted` 记录被阶段预算中断的已发起请求，不算超时或网络失败；尚未发起的请求不增加 Attempts。

重置分类依据底层 Socket 错误；没有明确重置信息的 IO 错误不会硬标为 reset。响应提前结束属于正文错误。网络重置、超时、证书错误等都会影响通过门槛。

控制台和 `stability` 进度事件包含每个入选候选的最终诊断，包括被淘汰者。`stability_done` 汇总 passed/rejected/incomplete。最终 CSV 只包含合格者并追加复测列；如需保留全部诊断，可保存 `-progress` 输出。直接调用 `StabilityTester.RunAsync` 的宿主也可在传入候选上读取 `Stability`，或使用进度回调。

## HTTPing 的关系

HTTPing 使用 `SpeedUrl`（CLI `-url`）做 HEAD：先预检一次，通过后再做 `PingCount`（CLI `-t`）次。HTTPS URL 每次都包含 TLS 开销，默认四次探测意味着通过预检的每个 IP 共五次 HEAD；HTTP URL 不包含 TLS。

HTTPing 只验证响应头，不读取 GET 正文，因此不能抵扣复测次数。它只通过初筛结果影响哪些候选有资格进入后续步骤，不会改变复测 URL、端口、超时或成功状态码。`-httping-code` 只影响 HEAD，预检和循环现在都遵守该配置；复测仍要求 200。

大量 IP 优选推荐 `-tcping -stability`。如果需要 HTTPing 的地区筛选，可以保留 `-httping -cfcolo ... -stability`，接受全量 HEAD 的额外耗时；也可以先用 HTTP URL 初筛，再以默认 HTTPS URL 复测。

## 修复和实现边界

`IpHttpClient` 统一绑定候选 IP 的 HTTP 传输；`StabilityTester` 负责有预算的复测；`CfstRunner` 在输出和 hosts 更新之前统一过滤。配置验证在 CLI 与库入口执行，进度阶段数随可选流程计算。

同步修复下载失败/未测试回填、`-sl` 不生效、正文停滞不受超时限制、HTTPing 自定义状态码不一致、取消被吞掉和进度数据错误。下载在达到自身总时限时，已收到的数据仍可用于吞吐量测量；该样本不代表完整响应成功，由独立复测负责完整性验证。

逐 IP HTTP(S) 测试目前支持 .NET 8。原 netstandard2.1/Unity 回退实现按 DNS 访问域名，无法证明请求到了指定候选 IP；现在明确拒绝 HTTPing/下载/复测，保留 ICMP/TCPing（设置 `DisableSpeedTest=true`）。将来可单独设计由宿主注入逐 IP 传输的接口。

这些结果描述当前电脑到指定公共 HTTP(S) 服务的直连路径。它们不能覆盖 VLESS 协议、WebSocket、Shadowrocket 规则、隧道到源站或 SSH 链路。自定义复测域名必须支持绑定候选 IP，且其服务响应满足固定小正文约定；更换为 HTTP URL 将不验证 TLS。

升级时，依赖固定输出条数的脚本应接受较少或零条合格 IP。关闭复测时 CSV 列保持原样，开启时追加复测列，进度消费者可识别 `stability` 和 `stability_done`。`RunDownloadSpeedAsync` 和 `ExportCsvAsync` 增加了可选参数，通过旧 DLL 调用这些方法的宿主需要重新编译。

## 验证

```bash
dotnet build CloudflareST.csproj -c Release
dotnet run --project Tests/CloudflareST.RegressionTests.csproj -c Release
```

回归验证使用本地 HTTP/TLS fixture。除了独立连接、状态码、正文截断和停滞、重置、证书拒绝、取消与预算，还覆盖默认关闭复测、`-dd -stability`、HTTPing 和复测使用不同端口、重复地址去重、输出过滤，以及请求阶段取消后保留上一轮结果。当前 CSV、onlyip 和 hosts 分别写入，输出阶段的中断仍可能留下部分更新。测试详情见 [Tests/README.md](../Tests/README.md)。
