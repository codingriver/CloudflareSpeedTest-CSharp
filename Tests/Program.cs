using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CloudflareST;

// No internet, proxy credentials, certificate trust-store changes, or external test packages.
var tests = new (string Name, Func<Task> Run)[]
{
    ("GET pins candidate IP, keeps Host and uses fresh connections", PinnedGet),
    ("four successes out of five pass without early acceptance", ThresholdPass),
    ("status failures reject early; redirect is not followed", StatusFailure),
    ("short and oversized response bodies fail validation", InvalidBodies),
    ("body deadline records timeout and excludes candidate", BodyDeadline),
    ("TCP reset is classified separately from timeout", ResetFailure),
    ("untrusted HTTPS certificate is rejected and classified", StrictTls),
    ("global budget records incomplete instead of network failure", StageBudget),
    ("caller cancellation propagates", CallerCancellation),
    ("invalid CLI and library configurations fail before network work", InvalidConfiguration),
    ("candidate cap, bounded concurrency and round fairness", CandidateLimits),
    ("HTTPing applies custom code to all samples", HttpingCustomStatus),
    ("HTTPing timeout is a failed candidate, not cancellation", HttpingTimeout),
    ("download excludes failed, untested and below-minimum results", DownloadFiltering),
    ("download wall-clock deadline bounds a stalled body", DownloadDeadline),
    ("download caller cancellation propagates", DownloadCancellation),
    ("runner outputs only stability survivors and valid progress JSON", RunnerOutputs),
    ("default runner skips stability and preserves the CSV columns", RunnerDefault),
    ("HTTPing with -dd uses separate stability settings and the top unique IP", RunnerHttpingStability),
    ("runner publishes completed candidates when the budget interrupts others", RunnerBudget),
    ("cancelling during download or stability preserves existing output files", RunnerCancellation),
};
var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {ex}");
    }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} regression tests passed.");
return failures == 0 ? 0 : 1;

static Config StabilityConfig(TestServer server) => new()
{
    EnableStabilityTest = true,
    StabilityUrl = server.Url,
    StabilityBytes = 1024,
    StabilityAttempts = 5,
    StabilityMinSuccess = 4,
    StabilityTimeoutSeconds = 1,
    StabilityBudgetSeconds = 10,
    StabilityConcurrency = 2,
    StabilityCandidateCount = 10,
};
static IPInfo Candidate(string ip = "127.0.0.1") => new()
{
    IP = IPAddress.Parse(ip), Sended = 1, Received = 1, DelayMs = 1, DownloadSpeedMbps = 8,
};
static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
static async Task MustCancel(Func<Task> action)
{
    try { await action(); }
    catch (OperationCanceledException) { return; }
    throw new InvalidOperationException("Expected caller cancellation to propagate.");
}
static async Task PinnedGet()
{
    await using var server = new TestServer(async r => await r.Reply());
    var candidate = Candidate();
    var result = await StabilityTester.RunAsync(new[] { candidate }, StabilityConfig(server));
    Check(result.Count == 1 && ReferenceEquals(result[0], candidate), "Qualified candidate/ranking lost.");
    Check(candidate.Stability?.Successes == 5, "Expected five independent successful GETs.");
    Check(server.Requests.Count == 5 && server.Connections == 5, "Each attempt must use a new connection.");
    Check(server.Requests.All(r => r.Method == "GET" && r.Host == $"candidate.invalid:{server.Port}"),
        "Candidate dial must retain the URL Host, including its port.");
    Check(server.MaxActive == 1, "A single candidate may not have concurrent requests.");
}
static async Task ThresholdPass()
{
    var attempts = 0;
    await using var server = new TestServer(async r =>
        await r.Reply(Interlocked.Increment(ref attempts) == 5 ? 503 : 200));
    var candidate = Candidate();
    var result = await StabilityTester.RunAsync(new[] { candidate }, StabilityConfig(server));
    Check(result.Count == 1 && candidate.Stability?.Successes == 4 && candidate.Stability.Attempts == 5 &&
        candidate.Stability.StatusErrors == 1, "4/5 policy should allow one failure and still finish all attempts.");

    var strict = StabilityConfig(server);
    strict.StabilityMinSuccess = 5;
    await using var failing = new TestServer(async r => await r.Reply(503));
    strict.StabilityUrl = failing.Url;
    result = await StabilityTester.RunAsync(new[] { candidate }, strict);
    Check(result.Count == 0 && candidate.Stability is { Status: StabilityStatus.Rejected, Attempts: 1, StatusErrors: 1 },
        "5/5 policy must reject on the first failure and replace the previous run's result.");
}
static async Task StatusFailure()
{
    await using var server = new TestServer(async r => await r.Reply(302, 0,
        $"Location: http://candidate.invalid:{r.Server.Port}/redirected\r\n"));
    var candidate = Candidate();
    var result = await StabilityTester.RunAsync(new[] { candidate }, StabilityConfig(server));
    Check(result.Count == 0, "Redirect response must not qualify.");
    Check(candidate.Stability?.StatusErrors == 2 && candidate.Stability.Attempts == 2,
        "Second failure must reject early.");
    Check(server.Requests.Count == 2, "Redirects must not issue an extra request.");
}
static async Task InvalidBodies()
{
    foreach (var size in new[] { 512, 2048 })
    {
        await using var server = new TestServer(async r => await r.Reply(200, size));
        var candidate = Candidate();
        var result = await StabilityTester.RunAsync(new[] { candidate }, StabilityConfig(server));
        Check(result.Count == 0 && candidate.Stability?.BodyErrors == 2,
            $"Wrong body length {size} must be rejected and classified.");
    }
    await using var truncated = new TestServer(async r =>
    {
        await r.Write("HTTP/1.1 200 OK\r\nContent-Length: 1024\r\nConnection: close\r\n\r\nshort");
    });
    var shortCandidate = Candidate();
    Check((await StabilityTester.RunAsync(new[] { shortCandidate }, StabilityConfig(truncated))).Count == 0,
        "Premature body EOF must not qualify.");
    Check(shortCandidate.Stability?.BodyErrors == 2, "Premature EOF should be a body error.");
}
static async Task BodyDeadline()
{
    await using var server = new TestServer(async r =>
    {
        await r.Write("HTTP/1.1 200 OK\r\nContent-Length: 1024\r\n\r\n");
        await Task.Delay(Timeout.InfiniteTimeSpan, r.Token);
    });
    var config = StabilityConfig(server);
    config.StabilityTimeoutSeconds = .15;
    var candidate = Candidate();
    var sw = Stopwatch.StartNew();
    var result = await StabilityTester.RunAsync(new[] { candidate }, config);
    Check(result.Count == 0 && candidate.Stability?.Timeouts == 2, "Stalled reads must be timeout failures.");
    Check(sw.Elapsed < TimeSpan.FromSeconds(3), "Body read exceeded its deadline.");
}
static async Task ResetFailure()
{
    for (var repeat = 0; repeat < 10; repeat++)
    {
        await using var server = new TestServer(async r =>
        {
            await r.Write("HTTP/1.1 200 OK\r\nContent-Length: 1024\r\n\r\n");
            await Task.Delay(25, r.Token);
            r.Client.Client.LingerState = new LingerOption(true, 0);
            // Abort the raw socket. TcpClient/NetworkStream disposal may issue a graceful
            // shutdown first, turning the intended RST into an EOF on some runtimes.
            r.Client.Client.Dispose();
        });
        var candidate = Candidate();
        var result = await StabilityTester.RunAsync(new[] { candidate }, StabilityConfig(server));
        Check(result.Count == 0 && candidate.Stability?.Resets == 2 && candidate.Stability.Timeouts == 0,
            $"Expected reset classification, got {Describe(candidate)}.");
    }
}
static async Task StrictTls()
{
    await using var server = new TestServer(async r => await r.Reply(), tls: true);
    var candidate = Candidate();
    var result = await StabilityTester.RunAsync(new[] { candidate }, StabilityConfig(server));
    Check(result.Count == 0 && candidate.Stability?.TlsErrors == 2,
        $"Self-signed certificate must fail strict TLS validation: {Describe(candidate)}.");
    Check(server.SniNames.All(n => n == "candidate.invalid") && server.SniNames.Count >= 2,
        "TLS SNI must use the original URL domain.");
}
static async Task StageBudget()
{
    await using var server = new TestServer(async r => await Task.Delay(Timeout.InfiniteTimeSpan, r.Token));
    var config = StabilityConfig(server);
    config.StabilityBudgetSeconds = .15;
    config.StabilityTimeoutSeconds = 5;
    config.StabilityConcurrency = 1;
    var candidates = new[] { Candidate(), Candidate("::1") };
    var result = await StabilityTester.RunAsync(candidates, config);
    Check(result.Count == 0, "Incomplete candidates cannot be returned.");
    Check(candidates.All(c => c.Stability?.Status.ToString() == "Incomplete" && c.Stability.Failures == 0),
        "Stage budget is not evidence of network failure.");
    Check(candidates.Sum(c => c.Stability!.Interrupted) == 1, "Only an in-flight attempt was interrupted.");
    Check(candidates.Sum(c => c.Stability!.Attempts) == 1, "Queued candidates must not start after budget expiry.");
}
static async Task CallerCancellation()
{
    await using var server = new TestServer(async r => await Task.Delay(Timeout.InfiniteTimeSpan, r.Token));
    using var cts = new CancellationTokenSource(150);
    await MustCancel(async () => await StabilityTester.RunAsync(new[] { Candidate() }, StabilityConfig(server), ct: cts.Token));
}
static async Task InvalidConfiguration()
{
    var oldLog = CfstRunner.LogHandler;
    CfstRunner.LogHandler = _ => { };
    try
    {
        foreach (var args in new[]
        {
            new[] { "-stability", "-stability-count", "oops" },
            new[] { "-stability", "-stability-timeout" },
            new[] { "-stability", "-stability-timeout", "NaN" },
            new[] { "-stability", "-stability-count", "3", "-stability-pass", "4" },
            new[] { "-stability", "-stability-url", "ftp://example.invalid/file" },
            new[] { "-stability", "-stability-url" },
            new[] { "-dt", "2147483647" },
        })
            Check(await CfstRunner.RunCliAsync(args) == 1, "Invalid CLI configuration should return exit code 1.");

        try
        {
            await CfstRunner.RunSpeedTestAsync(new Config
            {
                EnableStabilityTest = true, StabilityAttempts = 3, StabilityMinSuccess = 4,
            });
            throw new InvalidOperationException("Library accepted an impossible success threshold.");
        }
        catch (ArgumentException) { }

        var direct = new Config { StabilityTimeoutSeconds = .0001 };
        try
        {
            await StabilityTester.RunAsync(Array.Empty<IPInfo>(), direct);
            throw new InvalidOperationException("Direct stability call accepted a timeout below the runner's minimum.");
        }
        catch (ArgumentException) { }

        try
        {
            await CfstRunner.RunSpeedTestAsync(new Config
            {
                HttpingMode = true, HttpingTimeoutSeconds = int.MaxValue,
            });
            throw new InvalidOperationException("Library accepted a timeout beyond the timer limit.");
        }
        catch (ArgumentException) { }
    }
    finally { CfstRunner.LogHandler = oldLog; }
}
static async Task CandidateLimits()
{
    // IPv4 and IPv6 loopback work on macOS without adding 127/8 aliases.
    await using var server = new TestServer(async r =>
    {
        await Task.Delay(40, r.Token);
        await r.Reply();
    });
    var config = StabilityConfig(server);
    config.StabilityCandidateCount = 2;
    config.StabilityConcurrency = 2;
    var candidates = new[] { Candidate(), Candidate("::1"), Candidate("192.0.2.1") };
    var results = await StabilityTester.RunAsync(candidates, config);
    Check(results.Count == 2 && server.Requests.Count == 10, "Only capped candidates may be verified.");
    Check(results.SequenceEqual(candidates.Take(2)), "Input ranking must be preserved.");
    Check(candidates.Skip(2).All(c => c.Stability == null), "Unselected candidates must remain unverified.");
    Check(server.MaxActive <= 2 && server.MaxActive >= 2, "Configured concurrency bound not respected.");

    config.StabilityCandidateCount = 1;
    results = await StabilityTester.RunAsync(candidates, config);
    Check(results.Count == 1 && candidates[1].Stability == null,
        "A previously successful candidate outside this run's cap must have no current results.");

    await using var slow = new TestServer(async r =>
    {
        await Task.Delay(90, r.Token);
        await r.Reply();
    });
    config = StabilityConfig(slow);
    config.StabilityConcurrency = 1;
    config.StabilityBudgetSeconds = .13;
    candidates = new[] { Candidate(), Candidate("::1") };
    await StabilityTester.RunAsync(candidates, config);
    Check(candidates.All(c => c.Stability?.Attempts == 1), "Candidates should share the first round before repeat attempts.");
}
static async Task HttpingCustomStatus()
{
    foreach (var code in new[] { 204, 401 })
    {
        await using var server = new TestServer(async r => await r.Reply(code, 0));
        var config = new Config { SpeedUrl = server.Url, Port = server.Port, PingCount = 3, HttpingStatusCode = code };
        var (received, _, _, samples) = await HttpingTester.HttpingAsync(IPAddress.Loopback, config);
        Check(received == 3 && samples.Count == 3 && server.Requests.Count == 4,
            $"Custom status {code} must apply to precheck and all measured HEAD requests.");
        Check(server.Requests.All(r => r.Method == "HEAD"), "HTTPing should remain a HEAD probe.");
    }
}
static async Task HttpingTimeout()
{
    await using var server = new TestServer(async r => await Task.Delay(Timeout.InfiniteTimeSpan, r.Token));
    var config = new Config { SpeedUrl = server.Url, Port = server.Port, HttpingTimeoutSeconds = 1, PingCount = 1 };
    var result = await HttpingTester.HttpingAsync(IPAddress.Loopback, config);
    Check(result.received == 0, "Own HTTPing deadline should fail a candidate, not throw caller cancellation.");
    using var cts = new CancellationTokenSource(100);
    await MustCancel(async () => await HttpingTester.HttpingAsync(IPAddress.Loopback, config, cts.Token));
}
static async Task DownloadFiltering()
{
    await using var good = new TestServer(async r => await r.Reply(200, 64 * 1024));
    var config = new Config { SpeedUrl = good.Url, Port = good.Port, SpeedNum = 1, SpeedThreads = 1 };
    var candidates = new[] { Candidate(), Candidate("192.0.2.1") };
    var results = await SpeedTester.RunDownloadSpeedAsync(candidates, config);
    Check(results.Count == 1 && results[0].IP.Equals(IPAddress.Loopback) && results[0].DownloadSpeedMbps > 0,
        "Untested IPs must not fill output.");
    config.SpeedMinMbps = double.MaxValue;
    Check((await SpeedTester.RunDownloadSpeedAsync(candidates, config)).Count == 0, "Speed minimum must be applied.");
    await using var bad = new TestServer(async r => await r.Reply(503, 0));
    config.SpeedUrl = bad.Url;
    config.Port = bad.Port;
    config.SpeedMinMbps = 0;
    Check((await SpeedTester.RunDownloadSpeedAsync(candidates, config)).Count == 0,
        "All-download-failed case must not return latency-only fallback.");
}
static async Task DownloadDeadline()
{
    await using var server = new TestServer(async r =>
    {
        await r.Write("HTTP/1.1 200 OK\r\nContent-Length: 1048576\r\n\r\n");
        await Task.Delay(Timeout.InfiniteTimeSpan, r.Token);
    });
    var sw = Stopwatch.StartNew();
    var (speed, _) = await SpeedTester.DownloadSpeedAsync(IPAddress.Loopback, server.Url, server.Port, 1);
    Check(speed == 0 && sw.Elapsed < TimeSpan.FromSeconds(3), "Empty stalled body must fail within the download deadline.");
}
static async Task DownloadCancellation()
{
    await using var server = new TestServer(async r => await Task.Delay(Timeout.InfiniteTimeSpan, r.Token));
    using var cts = new CancellationTokenSource(150);
    await MustCancel(async () => await SpeedTester.DownloadSpeedAsync(IPAddress.Loopback, server.Url, server.Port, 5, cts.Token));
}
static async Task RunnerOutputs()
{
    await using var server = new TestServer(async r => await r.Reply(r.Path == "/verify" ? 503 : 200, 1024));
    using var runner = new RunnerFixture();
    var config = runner.Configure(StabilityConfig(server), server);
    config.StabilityUrl = server.Url + "verify";
    var results = await CfstRunner.RunSpeedTestAsync(config);
    Check(results?.Count == 0, "Rejected candidate leaked from runner.");
    Check(File.ReadAllText(runner.OnlyIp).Length == 0, "Rejected candidate leaked into onlyip.");
    Check(File.ReadAllLines(runner.Csv).Length == 1, "Rejected candidate leaked into CSV.");
    Check(File.ReadAllText(runner.Hosts) == RunnerFixture.PreviousHosts, "Rejected candidate must not update hosts.");
    Check(runner.Event("stability_done").GetProperty("rejected").GetInt32() == 1,
        "Expected rejection in the stability summary.");
    var done = runner.Event("done");
    Check(done.GetProperty("totalIps").GetInt32() == 1 && done.GetProperty("pingPassed").GetInt32() == 1 &&
        done.GetProperty("speedPassed").GetInt32() == 1 && done.GetProperty("outputCount").GetInt32() == 0,
        "Done must report stage counts separately from the final ranking.");

    config.StabilityUrl = server.Url;
    runner.Progress.Clear();
    results = await CfstRunner.RunSpeedTestAsync(config);
    Check(results?.Count == 1, "Valid candidate must survive runner.");
    var first = runner.Event("done").GetProperty("results")[0];
    Check(first.GetProperty("colo").GetString() == "NRT" && first.GetProperty("stability").GetProperty("successes").GetInt32() == 5,
        "Done must include valid result JSON with the colo and stability counts.");
    Check(File.ReadAllText(runner.OnlyIp) == "127.0.0.1", "Qualified candidate must reach onlyip.");
}

static async Task RunnerDefault()
{
    await using var download = new TestServer(async r => await r.Reply());
    await using var verify = new TestServer(async r => await r.Reply());
    using var runner = new RunnerFixture();
    var config = runner.Configure(new Config { StabilityUrl = verify.Url }, download);

    var results = await CfstRunner.RunSpeedTestAsync(config);
    Check(results?.Count == 1 && results[0].Stability == null && download.Requests.Count == 1 && verify.Requests.IsEmpty,
        "Default run must only download once and skip the stability endpoint.");
    Check(File.ReadLines(runner.Csv).First() == "IP,丢包率,平均延迟(ms),抖动(ms),最小延迟(ms),最大延迟(ms),下载速度(Mbps),地区码,地区",
        "Default CSV columns must remain compatible.");
    Check(!runner.Events().Any(e => e.GetProperty("stageName").GetString() is "stability" or "stability_done"),
        "Opt-out must not report stability events.");
    Check(runner.Event("done").GetProperty("totalStages").GetInt32() == 5, "Default run has five progress stages.");
}

static async Task RunnerHttpingStability()
{
    await using var head = new TestServer(async r =>
    {
        // IPv6 receives one failed sample, making the ranking independent of timing.
        var sequence = r.Server.Requests.Count(request => request.LocalIp.Equals(r.LocalIp));
        var status = r.LocalIp.Equals(IPAddress.IPv6Loopback) && sequence == 3 ? 503 : 204;
        await r.Reply(status, 0);
    });
    await using var verify = new TestServer(async r => await r.Reply());
    using var runner = new RunnerFixture();
    var config = runner.Configure(CfstRunner.ParseArgs(new[]
    {
        "-httping", "-dd", "-httping-code", "204", "-cfcolo", "NRT", "-stability",
        "-stability-url", verify.Url + "verify", "-stability-n", "1",
        "-stability-count", "3", "-stability-pass", "3",
    }), head);
    config.PingCount = 2;
    config.IpRanges = "::1/128,127.0.0.1/32,127.0.0.1";

    var results = await CfstRunner.RunSpeedTestAsync(config);
    Check(results?.Count == 1 && results[0].IP.Equals(IPAddress.Loopback) && results[0].DownloadSpeedMbps == 0,
        "Only the top latency candidate should survive -dd -stability.");
    Check(head.Requests.Count == 6 && head.Requests.All(r => r.Method == "HEAD" && r.Path == "/"),
        "Two unique IPs must each get one precheck and two HEAD samples; -dd must skip downloads.");
    Check(verify.Requests.Count == 3 && verify.Requests.All(r => r.Method == "GET" && r.Path == "/verify" && r.LocalIp.Equals(IPAddress.Loopback)),
        "The stability URL, port, method and count must apply only to the top candidate.");
    Check(File.ReadAllText(runner.OnlyIp) == "127.0.0.1" && File.ReadAllLines(runner.Csv).Length == 2 &&
        File.ReadAllText(runner.Hosts) == "127.0.0.1  kept.example\n", "The unselected IP must not enter any output.");
    Check(runner.Event("ping_done").GetProperty("passed").GetInt32() == 2 &&
        runner.Event("stability_done").GetProperty("stageIndex").GetInt32() == 2 &&
        runner.Event("output").GetProperty("stageIndex").GetInt32() == 3 &&
        runner.Event("done").GetProperty("stageIndex").GetInt32() == 4, "Unexpected progress stages for -dd -stability.");
}

static async Task RunnerBudget()
{
    await using var server = new TestServer(async r =>
    {
        if (r.LocalIp.Equals(IPAddress.IPv6Loopback))
            await Task.Delay(Timeout.InfiniteTimeSpan, r.Token);
        else
            await r.Reply();
    });
    using var runner = new RunnerFixture();
    var config = runner.Configure(StabilityConfig(server), server);
    config.IpRanges = "127.0.0.1/32,::1/128";
    config.DisableSpeedTest = true;
    config.StabilityAttempts = 1;
    config.StabilityMinSuccess = 1;
    config.StabilityBudgetSeconds = .6;
    config.StabilityTimeoutSeconds = 5;

    var results = await CfstRunner.RunSpeedTestAsync(config);
    Check(results?.Count == 1 && results[0].IP.Equals(IPAddress.Loopback), "Budget-incomplete candidate leaked into results.");
    Check(File.ReadAllText(runner.OnlyIp) == "127.0.0.1" && File.ReadAllLines(runner.Csv).Length == 2 &&
        File.ReadAllText(runner.Hosts) == "127.0.0.1  kept.example\n", "Budget-incomplete candidate leaked into output files.");
    var summary = runner.Event("stability_done");
    Check(summary.GetProperty("passed").GetInt32() == 1 && summary.GetProperty("incomplete").GetInt32() == 1 &&
        summary.GetProperty("rejected").GetInt32() == 0, "Budget-incomplete candidate was misclassified in the summary.");
    var interrupted = runner.Events().Single(e => e.GetProperty("stageName").GetString() == "stability" &&
        e.GetProperty("ip").GetString() == "::1").GetProperty("result");
    Check(interrupted.GetProperty("interrupted").GetInt32() == 1 && interrupted.GetProperty("timeouts").GetInt32() == 0,
        "Stage budget must be reported as an interrupted request rather than a timeout.");
}

static async Task RunnerCancellation()
{
    foreach (var cancelDuringStability in new[] { false, true })
    {
        using var cts = new CancellationTokenSource();
        await using var server = new TestServer(async r =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, r.Token);
        });
        using var runner = new RunnerFixture();
        var config = runner.Configure(StabilityConfig(server), server);
        config.DisableSpeedTest = cancelDuringStability;
        File.WriteAllText(runner.OnlyIp, "previous onlyip");
        File.WriteAllText(runner.Csv, "previous CSV");

        var results = await CfstRunner.RunSpeedTestAsync(config, cts.Token).WaitAsync(TimeSpan.FromSeconds(5));
        Check(cts.IsCancellationRequested && results == null && !CfstRunner.IsRunning,
            "Runner must finish and return null after cancellation during the active GET.");
        Check(File.ReadAllText(runner.OnlyIp) == "previous onlyip" && File.ReadAllText(runner.Csv) == "previous CSV" &&
            File.ReadAllText(runner.Hosts) == RunnerFixture.PreviousHosts, "Cancellation before output must preserve previous files.");
        Check(runner.Event("error").GetProperty("errorCode").GetString() == "CANCELLED" &&
            !runner.Events().Any(e => e.GetProperty("stageName").GetString() is "output" or "done"),
            "Cancellation must report an error and skip normal output stages.");
    }
}
static string Describe(IPInfo candidate)
{
    var r = candidate.Stability;
    return r == null ? "null" : $"{r.Status}, attempts={r.Attempts}, success={r.Successes}, timeout={r.Timeouts}, reset={r.Resets}, tls={r.TlsErrors}, body={r.BodyErrors}, other={r.OtherErrors}";
}

sealed class RunnerFixture : IDisposable
{
    public const string PreviousHosts = "127.0.0.9 kept.example\n";
    readonly string directory = Path.Combine(Path.GetTempPath(), "cfst-regression-" + Guid.NewGuid().ToString("N"));
    readonly Action<string>? oldLog = CfstRunner.LogHandler;
    readonly Action<string>? oldProgress = CfstRunner.ProgressHandler;
    public string Csv => Path.Combine(directory, "result.csv");
    public string OnlyIp => Path.Combine(directory, "onlyip.txt");
    public string Hosts => Path.Combine(directory, "hosts");
    public ConcurrentQueue<string> Progress { get; } = new();

    public RunnerFixture()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Hosts, PreviousHosts);
        CfstRunner.LogHandler = _ => { };
        CfstRunner.ProgressHandler = Progress.Enqueue;
    }

    public Config Configure(Config config, TestServer input)
    {
        config.TcpPingMode = !config.HttpingMode;
        config.PingCount = 1;
        config.PingThreads = 1;
        config.Port = input.Port;
        config.IpRanges = "127.0.0.1/32";
        config.SpeedUrl = input.Url;
        config.OutputFile = Csv;
        config.OnlyIpFile = OnlyIp;
        config.HostsFilePath = Hosts;
        config.HostEntries.Add(new HostEntry { Domain = "kept.example" });
        config.Silent = true;
        config.ShowProgress = true;
        return config;
    }

    public IEnumerable<JsonElement> Events()
    {
        foreach (var line in Progress)
        {
            using var document = JsonDocument.Parse(line);
            yield return document.RootElement.Clone();
        }
    }

    public JsonElement Event(string name) => Events().Single(e => e.GetProperty("stageName").GetString() == name);

    public void Dispose()
    {
        CfstRunner.LogHandler = oldLog;
        CfstRunner.ProgressHandler = oldProgress;
        Directory.Delete(directory, recursive: true);
    }
}

sealed class TestServer : IAsyncDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly TcpListener ipv6Listener;
    readonly CancellationTokenSource stop = new();
    readonly Func<Request, Task> action;
    readonly bool tls;
    readonly X509Certificate2? certificate;
    readonly ConcurrentBag<Task> handlers = new();
    readonly Task acceptLoop;
    int active, maxActive, connections;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public string Url => $"{(tls ? "https" : "http")}://candidate.invalid:{Port}/";
    public ConcurrentQueue<Request> Requests { get; } = new();
    public ConcurrentQueue<string?> SniNames { get; } = new();
    public int Connections => Volatile.Read(ref connections);
    public int MaxActive => Volatile.Read(ref maxActive);

    public TestServer(Func<Request, Task> action, bool tls = false)
    {
        this.action = action;
        this.tls = tls;
        if (tls)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=candidate.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("candidate.invalid");
            request.CertificateExtensions.Add(san.Build());
            certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        }
        listener.Start();
        ipv6Listener = new TcpListener(IPAddress.IPv6Loopback, Port);
        ipv6Listener.Start();
        acceptLoop = Task.WhenAll(Accept(listener), Accept(ipv6Listener));
    }
    async Task Accept(TcpListener acceptListener)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await acceptListener.AcceptTcpClientAsync(stop.Token);
                Interlocked.Increment(ref connections);
                handlers.Add(Handle(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }
    async Task Handle(TcpClient client)
    {
        using (client)
        {
            Stream stream = client.GetStream();
            try
            {
                if (tls)
                {
                    var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                    stream = ssl;
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificateSelectionCallback = (_, name) =>
                        {
                            SniNames.Enqueue(name);
                            return certificate!;
                        },
                    }, stop.Token);
                }
                var header = new List<byte>();
                var one = new byte[1];
                while (header.Count < 16384)
                {
                    if (await stream.ReadAsync(one, stop.Token) == 0) return;
                    header.Add(one[0]);
                    if (header.Count >= 4 && header[^4] == 13 && header[^3] == 10 && header[^2] == 13 && header[^1] == 10) break;
                }
                var text = Encoding.ASCII.GetString(header.ToArray());
                var lines = text.Split("\r\n");
                var first = lines[0].Split(' ');
                var host = lines.FirstOrDefault(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))?[5..].Trim();
                var localIp = ((IPEndPoint)client.Client.LocalEndPoint!).Address;
                var request = new Request(this, client, stream, first[0], first[1], host ?? "", localIp, stop.Token);
                Requests.Enqueue(request);
                var current = Interlocked.Increment(ref active);
                int prior;
                do { prior = Volatile.Read(ref maxActive); }
                while (current > prior && Interlocked.CompareExchange(ref maxActive, current, prior) != prior);
                try { await action(request); }
                finally { Interlocked.Decrement(ref active); }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or System.Security.Authentication.AuthenticationException or SocketException) { }
            finally { await stream.DisposeAsync(); }
        }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        listener.Stop();
        ipv6Listener.Stop();
        await acceptLoop;
        await Task.WhenAll(handlers);
        certificate?.Dispose();
        stop.Dispose();
    }
}
sealed record Request(TestServer Server, TcpClient Client, Stream Stream, string Method, string Path, string Host, IPAddress LocalIp, CancellationToken Token)
{
    public async Task Write(string text) => await Stream.WriteAsync(Encoding.ASCII.GetBytes(text), Token);
    public async Task Reply(int status = 200, int bytes = 1024, string headers = "")
    {
        await Write($"HTTP/1.1 {status} Test\r\nContent-Length: {bytes}\r\nConnection: close\r\nServer: cloudflare\r\nCF-Ray: 123-NRT\r\n{headers}\r\n");
        if (Method != "HEAD" && bytes > 0) await Stream.WriteAsync(new byte[bytes], Token);
    }
}
