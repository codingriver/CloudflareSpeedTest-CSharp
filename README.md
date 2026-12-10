# Cloudflare Speed Test - C# 版支持Hosts和定时任务

从 Cloudflare CDN 的众多 IP 中，帮你测出**延迟低、速度快**的节点，方便自建优选。基于 [XIU2/CloudflareSpeedTest](https://github.com/XIU2/CloudflareSpeedTest) 的 C# 实现。

## 快速开始

### Linux / macOS 一键安装（推荐）

安装脚本会自动识别系统和 CPU 架构，从 GitHub Releases 下载匹配的 `.tar.gz` 软件包，并校验文件大小与 SHA-256。重复执行同一条命令即可检查更新。

```bash
curl -fsSL https://raw.githubusercontent.com/codingriver/CloudflareSpeedTest-CSharp/master/install.sh | sh
~/.local/share/cfst/cfst
```

安装到当前目录并运行：

```bash
curl -fsSL https://raw.githubusercontent.com/codingriver/CloudflareSpeedTest-CSharp/master/install.sh -o install.sh && \
chmod +x install.sh && \
./install.sh . && \
./cfst
```

指定安装目录：

```bash
curl -fsSL https://raw.githubusercontent.com/codingriver/CloudflareSpeedTest-CSharp/master/install.sh | \
  sh -s -- "$HOME/apps/cfst"
```

常用安装器参数：

```bash
./install.sh --force "$HOME/apps/cfst"              # 强制重装或允许降级
./install.sh --target linux-x64-musl "$HOME/apps/cfst" # 覆盖自动平台识别
```

安装器不会自动修改 `PATH`，也不会覆盖已有的 `ip.txt`、`ipv6.txt`、`result.csv`、`onlyip.txt` 等运行数据。当前版本通过固定启动器 `cfst` 启动，旧版本保留在安装目录的 `releases/` 下。

### Windows 一键安装（推荐）

安装脚本会自动从 GitHub Releases 下载 `windows-x64` 软件包，校验文件大小与 SHA-256，安装到独立版本目录并生成固定启动器 `cfst.cmd`。重复执行同一条命令即可检查更新。

```powershell
irm https://raw.githubusercontent.com/codingriver/CloudflareSpeedTest-CSharp/master/install.ps1 | iex
```

> `irm` 是 `Invoke-RestMethod` 的别名。若系统禁止脚本直跑，可先下载再执行：
> `curl.exe -L -o install.ps1 https://raw.githubusercontent.com/codingriver/CloudflareSpeedTest-CSharp/master/install.ps1`
> 然后 `powershell -ExecutionPolicy Bypass -File .\install.ps1`

默认安装到 `%LOCALAPPDATA%\Programs\cfst`，运行：

```powershell
& "$env:LOCALAPPDATA\Programs\cfst\cfst.cmd"
```

指定安装目录与常用参数：

```powershell
.\install.ps1 D:\apps\cfst                    # 安装到指定目录
.\install.ps1 -Force D:\apps\cfst             # 强制重装或允许降级
.\install.ps1 -Target windows-x64 D:\apps\cfst # 覆盖平台识别
```

也可设置环境变量 `CFST_HOME`（安装目录）、`CFST_MANIFEST_URL`（清单地址）覆盖默认值。国内网络下载失败时，安装器会自动逐个尝试内置 GitHub 镜像。

安装器不会修改 `PATH`，也不会覆盖已有配置与运行数据。当前版本通过固定启动器 `cfst.cmd` 启动，旧版本保留在安装目录的 `releases\` 下。

**手动下载**：也可以在 [Release 页面](https://github.com/codingriver/CloudflareSpeedTest-CSharp/releases) 直接下载 `cfst-windows-x64.exe`（非 UPX，杀软友好）或 `cfst-windows-x64-upx.exe`（体积更小）运行，无需安装：

```powershell
.\cfst-windows-x64.exe
```

**测速方式**：默认用 ICMP Ping，程序会自动检测 ICMP 权限，不可用时自动切换 TCPing。也可手动指定：

```powershell
.\cfst-windows-x64.exe                # ICMP Ping（默认，不可用时自动切换 TCPing）
.\cfst-windows-x64.exe -tcping        # 手动指定 TCPing：走 TCP 443
.\cfst-windows-x64.exe -httping       # HTTPing
.\cfst-windows-x64.exe -icmp          # 强制 ICMP，禁止自动切换
```

### Linux

推荐使用上方安装脚本。也可以在 [Release 页面](https://github.com/codingriver/CloudflareSpeedTest-CSharp/releases) 手动下载对应版本：

| 产物名称 | 适用场景 |
|---------|---------|
| `cfst-linux-glibc-x64` | **默认选择**。大多数 Linux 发行版（Ubuntu/Debian/CentOS/Fedora 等） |
| `cfst-linux-musl-x64` | Alpine Linux、轻量容器、嵌入式系统 |
| `cfst-linux-glibc-arm64` | ARM64 服务器（如 AWS Graviton、树莓派 64 位系统） |
| `cfst-linux-musl-arm64` | ARM64 Alpine/容器环境 |
| `cfst-linux-x64.tar.gz` | 安装脚本使用的软件包（glibc x64） |
| `cfst-linux-x64-musl.tar.gz` | 安装脚本使用的软件包（musl x64） |
| `-upx` 后缀 | 体积更小（~5 MB），但部分杀软可能误报 |
| 无 `-upx` | 体积稍大（~10 MB），杀软友好 |

**x64 示例：**

```bash
chmod +x cfst-linux-glibc-x64
./cfst-linux-glibc-x64
```

**测速方式**：容器/非 root 环境通常无 ICMP 权限，程序会自动检测并切换 TCPing。

```bash
./cfst-linux-glibc-x64          # ICMP Ping（默认，无权限时自动切换 TCPing）
./cfst-linux-glibc-x64 -tcping  # 手动指定 TCPing
./cfst-linux-glibc-x64 -httping # HTTPing
./cfst-linux-glibc-x64 -icmp    # 强制 ICMP，禁止自动切换
```

### macOS

推荐使用上方安装脚本。也可以在 [Release 页面](https://github.com/codingriver/CloudflareSpeedTest-CSharp/releases) 下载：Intel 用 `cfst-macos-x64` 或 `cfst-macos-x64.tar.gz`，Apple Silicon 用 `cfst-macos-arm64` 或 `cfst-macos-arm64.tar.gz`。

```bash
chmod +x cfst-macos-x64    # 或 cfst-macos-arm64
./cfst-macos-x64           # 或 ./cfst-macos-arm64
```

**测速方式**：默认 ICMP Ping，不可用时自动切换 TCPing。

```bash
# Intel
./cfst-macos-x64          # ICMP Ping（默认，不可用时自动切换 TCPing）
./cfst-macos-x64 -tcping  # 手动指定 TCPing
./cfst-macos-x64 -httping # HTTPing

# Apple Silicon
./cfst-macos-arm64          # ICMP Ping（默认）
./cfst-macos-arm64 -tcping  # TCPing
./cfst-macos-arm64 -httping # HTTPing
```

首次运行会自动下载 Cloudflare IP 列表到 `ip.txt`，无需手动准备。

## 常用示例

### 只测延迟

```bash
./cfst -dd
./cfst -tcping -dd
./cfst -httping -dd
```

### 换测速地址

```bash
# 用 HTTP 测速（端口 80）
./cfst -url "http://speed.cloudflare.com/__down?bytes=52428800" -tp 80

# 用 Cloudflare 官方测速（推荐）
./cfst -url "https://speed.cloudflare.com/__down?bytes=52428800"
```

### 限制测速 IP 数量

```bash
./cfst -ipn 2000
./cfst -ipn 500 -dd
```

### 限量 HTTPS 稳定性复测

```bash
# 推荐：廉价 TCP 初筛 → 下载测速 → 前 10 个下载达标候选做 HTTPS 复测
./cfst -tcping -dn 10 -stability -progress

# 严格筛选：本轮出现任何失败就淘汰（5/5 成功）
./cfst -tcping -dn 10 -stability -stability-pass 5

# 扩大备选池（复测仍有 40 秒总预算，不保证全部测完）
./cfst -tcping -dn 20 -stability -stability-n 20

# 不测吞吐量：延迟排名前 10 个直接做 HTTPS 复测
./cfst -tcping -dd -stability
```

`-stability` 默认关闭。开启后，默认每个候选最多做 **5 次独立 HTTPS GET，至少成功 4 次**；每次读取完整的 1024 字节响应，要求状态码 200。默认并发 8、单次总超时 5 秒、额外复测阶段总预算 40 秒。第 2 次失败即提前淘汰；预算不足的候选记为 `Incomplete`，不计作网络失败，也不进入最终排名。不会自动扩充候选或用失败/未测 IP 补足输出数量。

控制台和 `-progress` 逐 IP 显示超时、重置、TLS、状态码、正文等错误；CSV 在开启复测时追加成功次数及错误统计。最终 CSV、onlyip、hosts 和返回值均只使用达标结果，并保留下载速度排序（`-dd` 时保留延迟排序）。关闭下载时，结果没有吞吐量达标保证。

**HTTPing 与复测互相独立。** `-httping` 用 `-url` 做 HEAD，URL 是 HTTPS 时也会进行 TLS；通过预检的每个 IP 还会执行 `-t` 次独立 HEAD。因此 HTTPS HTTPing 会增加全量初筛耗时，但不会更改后续 GET 的成功条件、次数或 40 秒预算。HEAD 成功不能证明正文完整，不能抵扣复测样本。也可用 HTTP 初筛后做 HTTPS 复测：

```bash
./cfst -httping -url "http://speed.cloudflare.com/__down?bytes=52428800" -tp 80 -stability
```

复测使用独立的 `-stability-url`（默认 `https://speed.cloudflare.com/__down?bytes=1024`）及其 URL 端口；不受 `-url`、`-tp`、`-httping-code` 影响。自定义地址必须支持在待测 IP 上访问其 Host/SNI，并返回固定长度的小正文；任意公共网站不一定能绑定 Cloudflare IP。改成 HTTP 复测将不再验证 TLS。

该能力直接连接候选 IP，关闭系统代理、自动重定向并校验证书，不能代替完整 VLESS/Shadowrocket 链路测试。当前逐 IP HTTP(S) 测试支持 .NET 8 CLI；netstandard2.1/Unity 构建会明确报不支持，可用 `DisableSpeedTest=true` 做 ICMP/TCPing。[设计、预算与验证说明](docs/https-stability.md)。

### 指定 IP 段

```bash
./cfst -ip "173.245.48.0/20,104.16.0.0/13"
./cfst -f my-ip.txt
```

### 按地区筛选（仅 HTTPing）

```bash
./cfst -httping -cfcolo "HKG,NRT,LAX"
```

### 调高并发

```bash
./cfst -allip
./cfst -n 500 -dn 20 -t 8
```

### 静默模式（只输出 IP）

```bash
./cfst -silent
./cfst -q
```

适合脚本、管道等自动化场景。

### 定时调度

```bash
# 每 6 小时按固定计划点执行一次（错过的周期不补跑）
./cfst -interval 360 -silent -dd

# 每天 6:00、12:00、18:00 按系统本地时区执行（错过的时段不补跑）
./cfst -at "6:00,12:00,18:00" -silent
```

### Hosts 自动更新
**Hosts写入更新 Windows 需以管理员运行；Linux/macOS 需 root 或 sudo。无权限时内容会输出到 hosts-pending.txt。**

```bash
# 测速后更新 hosts，有则更新、无则添加
./cfst -host "cdn.example.com" -host "*.example.com" -silent

# 使用第 2 名 IP，仅预览不写入
./cfst -host "a.com" 2 -hosts-dry-run
```

### 定时调度 + Hosts 综合示例
**Hosts写入更新 Windows 需以管理员运行；Linux/macOS 需 root 或 sudo。无权限时内容会输出到 hosts-pending.txt。**

```bash
# TCPing 测速，每 12 小时执行，更新 hosts
./cfst -tcping -interval 720 -host "a.b.com" -silent 

# HTTPing 测速，每天早上 6 点执行，更新 hosts
./cfst -httping -at "6:00" -host "a.b.com" -host "c.b.com" -silent

# HTTPing 测速，每天 6:00 和 18:00，多域名 hosts
./cfst -httping -at "6:00,18:00" -host "cdn.example.com" -host "api.example.com" -host "*.example.com"
```

**注意**：  
- 在 **Windows** 上，更新 hosts 会写入 `C:\Windows\System32\drivers\etc\hosts`，需要**以管理员身份运行**终端或双击 exe；  
- 在 **Linux** 上，更新 hosts 会写入 `/etc/hosts`，需要使用 **root 用户或 `sudo`** 运行；  
- 在 **macOS** 上，同样写入 `/etc/hosts`，需要使用 **sudo/root** 运行。  
如果权限不足，程序不会直接修改系统 hosts，而是把待写入内容输出到当前目录的 `hosts-pending.txt`，可手动合并。

## 功能

- **三种测速方式**：ICMP Ping（默认）、TCPing（无需 ICMP 权限）、HTTPing（可测地区码）
- **ICMP 自动降级**：默认模式下自动检测 ICMP 权限，无权限或网络屏蔽时自动切换 TCPing；`-icmp` 可强制保持 ICMP
- **下载测速**：测延迟后还会测下载速度，结果更直观
- **稳定性复测**：可选、限候选数和总时间预算的独立 HTTPS GET，过滤反复超时、重置及不完整响应
- **地区码**：支持 Cloudflare、AWS、Fastly、CDN77、Bunny、Gcore
- **IP 列表**：缺 `ip.txt` 时自动从 CloudflareIP-Sync 下载
- **CSV 导出**：含地区码、地区中文名
- **定时调度**：支持 `-interval` 固定间隔、`-at` 每日定点（均跳过错过的触发点，不补跑）
- **Hosts 更新**：`-hosts "a.com,*.b.com"` 自动更新/添加 hosts 条目

## 环境

- Windows / Linux / macOS
- 无需安装 .NET：直接下载 Release 的可执行文件即可

## 编译

```bash
dotnet build
```

## 参数一览

| 参数 | 默认值 | 说明 |
|------|--------|------|
| **IP 来源** | | |
| `-f <file>` | ip.txt ipv6.txt | IP 段文件路径，可多次指定：`-f ip.txt -f ipv6.txt`；未指定时默认同时加载 `ip.txt` 和 `ipv6.txt` |
| `-ip <cidr>` | - | 直接指定 CIDR，逗号分隔，如 `-ip "173.245.48.0/20,104.16.0.0/13"` |
| `-ipn <n>` | 0 | 加载 IP 数量上限，0=不限制，>0 时随机抽取指定数量 |
| **延迟测速** | | |
| `-n <n>` | 200 | 延迟测速并发数 |
| `-t <n>` | 4 | 单 IP 测速次数（发包数） |
| `-tl <ms>` | 9999 | 延迟上限(ms)，超过则过滤 |
| `-tll <ms>` | 0 | 延迟下限(ms)，低于则过滤 |
| `-tlr <rate>` | 1.0 | 丢包率上限（0.0~1.0），超过则过滤 |
| `-tcping` | false | 使用 TCPing（默认 ICMP，无权限时自动切换） |
| `-httping` | false | 使用 HTTPing（同时可获取地区码） |
| `-icmp` | false | 强制使用 ICMP，禁止自动切换 TCPing |
| `-httping-code <code>` | 0 | HTTPing 有效状态码，0=接受 200/301/302，否则仅接受指定状态码 |
| `-cfcolo <codes>` | - | 地区码过滤，逗号分隔（仅 HTTPing），如 `-cfcolo "HKG,NRT,LAX"` |
| **下载测速** | | |
| `-url <url>` | Cloudflare 官方 | 测速下载地址，默认 `https://speed.cloudflare.com/__down?bytes=52428800` |
| `-tp <port>` | 443 | 测速端口，HTTP 测速用 80 |
| `-dn <n>` | 10 | 参与下载测速的 IP 数量上限 |
| `-dt <sec>` | 10 | 下载测试总时限，覆盖连接、TLS、响应头和正文；到时已有数据可作为吞吐量样本 |
| `-sl <mbps>` | 0 | 速度下限(MB/s)，低于则过滤，0=不限制 |
| `-dd` | false | 禁用下载测速；与 `-stability` 同用时仍执行稳定性复测 |
| **稳定性复测** | | |
| `-stability` | false | 启用独立 HTTP(S) GET 复测，仅输出完整达标候选 |
| `-stability-url <url>` | Cloudflare 1 KiB HTTPS | 复测 URL，使用 URL 自带端口；状态码必须是 200 |
| `-stability-n <n>` | 10 | 参与复测的候选上限；下载开启时只从下载达标列表取 |
| `-stability-count <n>` | 5 | 每个候选的完整复测次数，与 `-t` 无关 |
| `-stability-pass <n>` | 4 | 至少成功次数，范围 1~复测次数；失败过多时提前淘汰 |
| `-stability-concurrency <n>` | 8 | 最大同时请求数，同一 IP 同时最多一个请求 |
| `-stability-bytes <n>` | 1024 | 预期完整正文长度，修改 URL 时须相应修改 |
| `-stability-timeout <sec>` | 5 | 单次从连接到读完正文的总超时，支持小数 |
| `-stability-budget <sec>` | 40 | 整个额外复测阶段预算，含排队，支持小数 |
| **输出** | | |
| `-o <path>` | result.csv | 输出 CSV 文件路径；仅文件名时与当前目录（或 `-outputdir`）拼接，含路径分隔符时直接使用 |
| `-p <n>` | 10 | 最终输出的 IP 数量上限（控制台、CSV、onlyip.txt 均受此限制；0 或负数时按 10 处理） |
| `-onlyip <path>` | - | 输出纯 IP 列表文件路径；**传了此参数才输出**（silent 模式未传时默认输出到 `onlyip.txt`）；仅文件名受 `-outputdir` 影响，含路径分隔符时直接使用 |
| `-cdnproxy <url>` | - | CDN 自动下载 IP 文件时使用的 HTTP 代理，如 `-cdnproxy http://127.0.0.1:7890`；不传则不使用任何代理（含系统代理） |
| **其他** | | |
| `-allip` | false | 全量 IP 模式（默认每 /24 随机取一个，开启后遍历全部） |
| `-debug` | false | 调试输出 |
| `-silent` / `-q` | false | 静默模式：只输出 IP，每行一个，适合脚本/管道调用 |
| **定时调度** | | |
| `-interval <min>` | 0 | 间隔分钟数，>0 时按固定计划点每 N 分钟执行一次；若上一轮尚未结束，则跳过已错过的周期，不补跑 |
| `-at <times>` | - | 每日定点执行，如 `-at "6:00,18:00"`；使用系统本地时区，若错过某个时段则直接跳到下一个时段，不补跑 |
| **Hosts 更新** | | |
| `-host <domain> [N]` | - | 要更新/添加的域名（支持通配符 `*.b.com`），可多次指定；`N` 为可选排名（默认第 1 名），如 `-host a.com -host b.com 2` |
| `-hosts-file <path>` | 系统默认 | 自定义 hosts 文件路径（默认 Windows: `C:\Windows\System32\drivers\etc\hosts`，Linux/macOS: `/etc/hosts`） |
| `-hosts-dry-run` | false | 仅输出待写入内容，不实际写入 hosts 文件 |
| **进度输出** | | |
| `-progress` | false | 启用结构化进度行；每条以 `PROGRESS:{json}` 格式输出到 stdout，供父进程/GUI 解析实时进度。消息类型：`init` `ping` `ping_done` `speed` `speed_done` `stability` `stability_done` `output` `done` `error` `schedule_wait` |

## 自行打包

需要从源码构建时，可用脚本一键打包：

```powershell
# Windows
.\build.ps1
.\build.ps1 win-x64
.\build.ps1 -fd           # 依赖框架版，体积小，需本机安装 .NET 8
.\build.ps1 -aot          # NativeAOT，自动限定为当前平台
.\build.ps1 -unity        # Unity DLL (netstandard2.1)
```

```bash
# Linux / macOS
./build.sh
./build.sh win-x64
./build.sh -fd
```

输出在 `publish/` 目录下。

## 项目结构

```
CloudflareSeedTest-CSharp/
├── CloudflareST.csproj
├── Program.cs        # 主程序入口
├── Config.cs         # 配置
├── IPInfo.cs         # 数据结构
├── IpProvider.cs     # IP 列表加载
├── IcmpPinger.cs    # ICMP Ping 延迟测试（默认）
├── PingTester.cs    # TCPing 延迟测试
├── HttpingTester.cs # HTTPing 延迟测试
├── ColoProvider.cs  # CDN 地区码解析
├── SpeedTester.cs   # HTTP 下载测速
├── OutputWriter.cs  # 结果输出
├── Scheduler.cs     # 定时调度（interval/at）
├── HostsUpdater.cs # Hosts 更新
├── build/          # 打包脚本
└── docs/           # 使用文档
```

## 输出说明

### 控制台

运行后会显示表格，包含 IP、丢包率、延迟、下载速度、地区码等：

```
序号    IP 地址            丢包率    平均延迟    下载速度      地区码    地区
------------------------------------------------------------------------------
1       104.19.55.123      0%        50 ms       82.63 Mbps   HKG      香港
```

### CSV 文件

结果会保存到 `result.csv`（可用 `-o` 指定），方便导入 Excel 或脚本：

```csv
IP,丢包率,平均延迟(ms),下载速度(Mbps),地区码,地区
104.19.55.123,0.00%,50,82.63,HKG,香港
```

## 地区码说明

- **ICMP/TCPing**：地区码在下载测速时从 HTTP 响应头解析
- **HTTPing**：测延迟时就能拿到地区码，可用 `-cfcolo` 筛选（如 HKG、NRT、LAX）
- 支持 Cloudflare、AWS、Fastly、CDN77、Bunny、Gcore

## 常见问题

**Q: 没有 ip.txt 怎么办？**  
A: 首次运行会自动下载，无需手动准备。

**Q: 只想测延迟，不测下载？**  
A: 加 `-dd` 参数。

**Q: TCPing 和 ICMP 有啥区别？**  
A: ICMP 需要系统允许 Ping；TCPing 走 TCP 443，不依赖 ICMP，网络受限时更稳。

**Q: Linux 容器里测不出结果怎么办？**  
A: 容器通常无 ICMP 权限，程序默认会自动检测并切换 TCPing。若仍无结果，可手动加 `-tcping` 参数。

**Q: `-icmp` 和默认（不加参数）有什么区别？**  
A: 默认模式会在 ICMP 不可用时自动切换 TCPing；`-icmp` 强制使用 ICMP，即使检测到无权限也不切换，适合需要明确测试 ICMP 可达性的场景。

**Q: 测速 URL 用 HTTP 还是 HTTPS？**  
A: 都行，端口要对应：HTTP 用 80，HTTPS 用 443，用 `-tp` 指定。

**Q: 修改 hosts 提示无权限？**  
A: Windows 需以管理员运行；Linux/macOS 需 root 或 sudo。无权限时内容会输出到 `hosts-pending.txt`。

## 参考

- [Cloudflare IP 段](https://www.cloudflare.com/ips-v4)

---

## 开源协议

本项目采用 [MIT License](LICENSE) 开源协议。您可自由使用、修改、分发本软件，但需保留版权声明。

## 版权声明

Copyright (c) 2024-2026 codingriver

基于 [XIU2/CloudflareSpeedTest](https://github.com/XIU2/CloudflareSpeedTest) 的 C# 实现。原项目采用 GPL-3.0 协议。

## 免责声明

- 本工具仅供学习、研究与合法网络优化用途，请遵守当地法律法规及 Cloudflare 服务条款。
- 作者不对使用本工具造成的任何直接或间接损失负责。
- 测速结果受网络环境、运营商策略等因素影响，仅供参考。
