using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Configuration;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Probes;

namespace OnlineTestSystem.HilProbe;

/// <summary>
/// 真机 HIL 验收探针：沿生产代码路径（communication.json → CommunicationConfigSynchronizer →
/// HardwareManager.ApplySettingsAsync → 真实驱动）完成自动识别、连接、连续只读采样、
/// 单设备断开重连（含 COM2 共享总线引用计数）、错配端口自动纠偏、无设备总线的有界失败、
/// 退出后串口释放检查。
///
/// 安全边界：只调用只读查询；唯一写操作是 218A 在连接握手时切到 kPa（与应用启动完全一致，
/// 由 HardwareManager.ApplySettingsAsync 内部执行）。不触碰 IO 输出、电源输出、气缸等执行机构。
/// 运行前必须关闭 OnlineTestSystem 主程序，否则串口被占用。
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Options.PrintUsage();
            return 2;
        }

        if (options.Help)
        {
            Options.PrintUsage();
            return 0;
        }

        Directory.CreateDirectory(options.OutputDirectory);
        var run = new ProbeRun(options);
        return await run.ExecuteAsync();
    }
}

internal sealed record Options(
    string ConfigPath,
    string OutputDirectory,
    int Samples,
    int MonitorIntervalMs,
    bool SkipRobustness,
    bool Help)
{
    public static Options Parse(string[] args)
    {
        string? config = null;
        string? output = null;
        int samples = 12;
        int interval = 250;
        bool skipRobustness = false;
        bool help = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string Next()
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"Missing value for {arg}");
                return args[++i];
            }

            switch (arg)
            {
                case "--config": config = Next(); break;
                case "--out": output = Next(); break;
                case "--samples": samples = ParsePositiveInt(Next(), "--samples", 1, 10000); break;
                case "--interval-ms": interval = ParsePositiveInt(Next(), "--interval-ms", 0, 60000); break;
                case "--skip-robustness": skipRobustness = true; break;
                case "--help":
                case "-h":
                    help = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown argument: {arg}");
            }
        }

        if (string.IsNullOrWhiteSpace(config))
        {
            string cwdConfig = Path.Combine(Environment.CurrentDirectory, "config", "communication.json");
            config = File.Exists(cwdConfig) ? cwdConfig : CommunicationConfigLoader.DefaultPath;
        }

        output ??= Path.Combine(
            Environment.CurrentDirectory, "artifacts", "hil-acceptance",
            DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

        return new Options(Path.GetFullPath(config), Path.GetFullPath(output), samples, interval, skipRobustness, help);
    }

    private static int ParsePositiveInt(string raw, string name, int min, int max)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            throw new ArgumentException($"{name} must be an integer in {min}..{max}, got '{raw}'");
        return value;
    }

    public static void PrintUsage()
    {
        Console.WriteLine("""
            OnlineTestSystem.HilProbe — 真机 HIL 验收探针（只读采样）

            用法:
              dotnet run --project tools/OnlineTestSystem.HilProbe -c Debug -- [选项]

            选项:
              --config <path>       communication.json 路径（默认 ./config/communication.json）
              --out <dir>           结果输出目录（默认 ./artifacts/hil-acceptance/<时间戳>）
              --samples <n>         每台设备连续采样次数（默认 12）
              --interval-ms <ms>    相邻两次采样之间的间隔毫秒（默认 250）
              --skip-robustness     跳过断开重连 / 错配纠偏 / 离线性检查
              --help, -h            显示本帮助

            退出码: 0 全部通过（允许 WARN/SKIP）；1 存在 FAIL；2 参数或配置错误。

            运行前请关闭 OnlineTestSystem 主程序（串口独占）。
            """);
    }
}

internal sealed record CheckResult(string Id, string Name, string Status, string Detail, double? ElapsedMs);

internal sealed record FrameRecord(string Time, string Message);

internal sealed record DeviceSample(
    DeviceKind Kind, bool Ok, string Value, double ElapsedMs, string? Error,
    IReadOnlyDictionary<string, double>? Metrics);

internal sealed record MetricStat(double Min, double Max, double Mean);

internal sealed record DeviceStats(
    string Device, int Attempts, int Successes, double SuccessRate,
    double LatencyAvgMs, double LatencyMaxMs,
    IReadOnlyDictionary<string, MetricStat> Metrics, IReadOnlyList<string> Failures);

internal sealed class ProbeRun
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Options _opt;
    private readonly List<CheckResult> _checks = new();
    private readonly object _checkGate = new();
    private readonly List<FrameRecord> _frames = new();
    private readonly object _frameGate = new();

    private DeviceCommunicationConfig? _config;
    private Dictionary<DeviceKind, DeviceSerialConfig> _entries = new();
    private readonly Dictionary<string, object?> _sections = new();
    private string? _fatal;
    private string? _configSha;
    private HardwareManager? _hw;
    private HardwareManager? _hw2;

    public ProbeRun(Options opt) => _opt = opt;

    public async Task<int> ExecuteAsync()
    {
        int code;
        try
        {
            code = await RunCoreAsync();
        }
        catch (Exception ex)
        {
            Add("FATAL", "探针未处理异常", "FAIL", $"{ex.GetType().Name}: {ex.Message}");
            _fatal = ex.ToString();
            code = 1;
        }
        finally
        {
            await DisposeManagersAsync();
        }

        return WriteOutputs(code);
    }

    private async Task DisposeManagersAsync()
    {
        if (_hw != null)
        {
            try { await _hw.DisposeAsync(); } catch { /* best effort */ }
            _hw = null;
        }
        if (_hw2 != null)
        {
            try { await _hw2.DisposeAsync(); } catch { /* best effort */ }
            _hw2 = null;
        }
    }

    private async Task<int> RunCoreAsync()
    {
        // ── 0. 配置加载 ──────────────────────────────────────────────
        try
        {
            _configSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_opt.ConfigPath))).ToLowerInvariant();
            _config = CommunicationConfigLoader.Load(_opt.ConfigPath);
        }
        catch (Exception ex)
        {
            Add("CFG-LOAD", "Load communication.json", "FAIL", ex.Message);
            _fatal = ex.Message;
            return 2;
        }

            foreach (var (key, entry) in _config.Devices)
            {
                if (TryMapKind(key, out DeviceKind kind)) _entries[kind] = entry;
            }

            string configSummary = string.Join(", ", _config.Devices.Select(kv =>
                $"{kv.Key}:{(kv.Value.Enabled ? kv.Value.Port : "disabled")}@{kv.Value.BaudRate},{kv.Value.Parity},{kv.Value.DataBits},{kv.Value.StopBits},addr={kv.Value.SlaveAddress},proto={kv.Value.Protocol}"));
            Add("CFG-LOAD", "Load communication.json", "PASS", $"{_config.Devices.Count} 台设备 — {configSummary}");

            var enabledKinds = _entries.Where(kv => kv.Value.Enabled).Select(kv => kv.Key).OrderBy(k => k).ToList();
            var disabledKinds = _entries.Where(kv => !kv.Value.Enabled).Select(kv => kv.Key).OrderBy(k => k).ToList();
            var expectedPorts = enabledKinds.ToDictionary(k => k, k => _entries[k].Port.Trim());

            // ── 1. 环境与端口存在性 ──────────────────────────────────────
            string[] presentPorts = SerialPort.GetPortNames()
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            var missingPorts = expectedPorts.Values.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p => !presentPorts.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray();
            Add("ENV-PORTS", "配置的串口在本机存在",
                missingPorts.Length == 0 ? "PASS" : "FAIL",
                $"本机端口=[{string.Join(",", presentPorts)}] 需要=[{string.Join(",", expectedPorts.Values.Distinct())}]" +
                (missingPorts.Length > 0 ? $" 缺失=[{string.Join(",", missingPorts)}]" : ""));

            // ── 2. 走生产路径：同步配置 + 自动探测 + 连接 ───────────────
            var settings = new AppRuntimeSettings { UseMockHardware = false };
            CommunicationConfigSynchronizer.Apply(settings, _config, out var syncChanges);
            _sections["configSync"] = syncChanges;

            var hw = new HardwareManager { CommunicationConfig = _config };
            _hw = hw;
            hw.FrameLogged += msg => OnFrame("main", msg);

            var initWatch = Stopwatch.StartNew();
            var connectionErrors = await hw.ApplySettingsAsync(settings, ratedVoltage: 220);
            initWatch.Stop();

            var connectedNow = enabledKinds.ToDictionary(k => k, k => hw.IsConnected(k));
            var portsAfter = enabledKinds.ToDictionary(k => k, k => hw.GetPort(k));
            var runtimeParams = hw.RuntimeParams.ToDictionary(
                kv => kv.Key.ToString(),
                kv => new
                {
                    kv.Value.PortName, kv.Value.BaudRate, parity = kv.Value.Parity.ToString(),
                    kv.Value.DataBits, stopBits = kv.Value.StopBits.ToString(), kv.Value.SlaveAddress,
                    protocol = kv.Value.Protocol.ToString()
                });

            _sections["init"] = new
            {
                applyElapsedMs = Math.Round(initWatch.Elapsed.TotalMilliseconds, 1),
                autoDetectSummary = hw.LastAutoDetectSummary,
                connectionErrors,
                connected = connectedNow.ToDictionary(kv => DeviceName(kv.Key), kv => kv.Value),
                portsAfter = portsAfter.ToDictionary(kv => DeviceName(kv.Key), kv => kv.Value),
                disabled = disabledKinds.ToDictionary(k => DeviceName(k), k => !hw.IsConnected(k)),
                runtimeParams
            };

            // 自动识别：LastAutoDetectSummary 只包含探测命中的设备（格式 "Io: ... | Electric: ..."）
            var notDetected = enabledKinds
                .Where(k => !hw.LastAutoDetectSummary.Contains($"{k}: ", StringComparison.Ordinal))
                .Select(DeviceName).ToArray();
            Add("INIT-AUTODETECT", "自动探测命中全部启用设备",
                notDetected.Length == 0 ? "PASS" : "FAIL",
                $"{enabledKinds.Count - notDetected.Length}/{enabledKinds.Count} 命中，耗时 {initWatch.Elapsed.TotalMilliseconds:F0} ms" +
                (notDetected.Length > 0 ? $"；未命中=[{string.Join(",", notDetected)}]" : "") +
                $"；摘要={hw.LastAutoDetectSummary}",
                Math.Round(initWatch.Elapsed.TotalMilliseconds, 1));

            var notConnected = enabledKinds.Where(k => !hw.IsConnected(k)).Select(DeviceName).ToArray();
            Add("INIT-CONNECT-ALL", "全部启用设备已连接且无连接错误",
                notConnected.Length == 0 && connectionErrors.Count == 0 ? "PASS" : "FAIL",
                $"已连接={enabledKinds.Count - notConnected.Length}/{enabledKinds.Count}" +
                (notConnected.Length > 0 ? $"；未连接=[{string.Join(",", notConnected)}]" : "") +
                (connectionErrors.Count > 0 ? $"；错误=[{string.Join(" | ", connectionErrors)}]" : "；连接错误=0"));

            if (disabledKinds.Count > 0)
            {
                var wronglyConnected = disabledKinds.Where(k => hw.IsConnected(k)).Select(DeviceName).ToArray();
                var errorMentionsDisabled = connectionErrors
                    .Where(e => disabledKinds.Any(k => e.Contains(DeviceName(k), StringComparison.OrdinalIgnoreCase))).ToArray();
                Add("INIT-DISABLED-SKIPPED", "未启用设备不连接且不产生错误",
                    wronglyConnected.Length == 0 && errorMentionsDisabled.Length == 0 ? "PASS" : "FAIL",
                    $"未启用=[{string.Join(",", disabledKinds.Select(DeviceName))}] 均未连接" +
                    (wronglyConnected.Length > 0 ? $"；误连接=[{string.Join(",", wronglyConnected)}]" : "") +
                    (errorMentionsDisabled.Length > 0 ? $"；误报错=[{string.Join(" | ", errorMentionsDisabled)}]" : ""));
            }

            // ── 3. 设备只读身份信息 ──────────────────────────────────────
            var identity = await ReadReadOnlyIdentityAsync(hw);
            _sections["identity"] = identity.Values;
            if (enabledKinds.Contains(DeviceKind.Pressure))
            {
                bool ok218 = identity.TryGetValue("218A", out var id218) && id218 != null;
                Add("ID-218A", "218A 只读身份查询 (*IDN? / 单位)", ok218 ? "PASS" : "WARN",
                    ok218 ? FormatIdentity(identity["218A"]) : "未能读取 218A 身份（见 identity 段）");
            }
            if (enabledKinds.Contains(DeviceKind.AcPowerSource))
            {
                bool okAc = identity.TryGetValue("HEC-1110", out var idAc) && idAc != null;
                Add("ID-HEC1110", "HEC-1110 只读序列号查询", okAc ? "PASS" : "WARN",
                    okAc ? FormatIdentity(identity["HEC-1110"]) : "未能读取 HEC-1110 序列号（见 identity 段）");
            }

            // ── 4. 连续只读采样 ──────────────────────────────────────────
            var samplesByKind = enabledKinds.ToDictionary(k => k, _ => new List<DeviceSample>());
            for (int i = 0; i < _opt.Samples; i++)
            {
                foreach (var kind in enabledKinds)
                {
                    var sample = await ReadDeviceAsync(hw, kind, CancellationToken.None);
                    samplesByKind[kind].Add(sample);
                }
                if (i < _opt.Samples - 1 && _opt.MonitorIntervalMs > 0)
                    await Task.Delay(_opt.MonitorIntervalMs);
            }

            var statsList = new List<DeviceStats>();
            foreach (var kind in enabledKinds)
            {
                var stats = BuildStats(kind, samplesByKind[kind]);
                statsList.Add(stats);
                string metricsText = FormatMetrics(stats.Metrics);
                string failText = stats.Failures.Count > 0 ? $"；失败样本={stats.Failures.Count}({string.Join(" / ", stats.Failures.Take(3))})" : "";
                Add($"SAMPLE-{DeviceName(kind)}", $"{DeviceName(kind)} 连续只读采样",
                    stats.SuccessRate >= 1.0 ? "PASS" : "FAIL",
                    $"{stats.Successes}/{stats.Attempts} 成功，延迟均值 {stats.LatencyAvgMs:F1} ms / 最大 {stats.LatencyMaxMs:F1} ms" +
                    (metricsText.Length > 0 ? $"；{metricsText}" : "") + failText);

                if (stats.Metrics.Count > 0)
                {
                    var outOfRange = CheckPlausibility(stats.Metrics);
                    Add($"PLAUSIBLE-{DeviceName(kind)}", $"{DeviceName(kind)} 读数在物理合理范围",
                        outOfRange.Count == 0 ? "PASS" : "WARN",
                        outOfRange.Count == 0 ? "全部指标在预期范围内" : string.Join("；", outOfRange));
                }
            }
            _sections["sampling"] = statsList;

            // ── 5. 健壮性：断开重连 / 共享端口 / 错配纠偏 / 离线有界 ─────
            if (!_opt.SkipRobustness)
            {
                _sections["reconnect"] = await RunReconnectChecksAsync(hw, enabledKinds);
                await hw.DisposeAsync();
                _hw = null;

                _sections["autoCorrect"] = await RunAutoCorrectCheckAsync(expectedPorts, presentPorts);
                if (_hw2 != null)
                {
                    await _hw2.DisposeAsync();
                    _hw2 = null;
                }

                _sections["offline"] = await RunOfflineChecksAsync(presentPorts);
            }
            else
            {
                Add("ROBUSTNESS", "健壮性检查", "SKIP", "已通过 --skip-robustness 跳过");
            }

            // ── 6. 串口释放检查 ──────────────────────────────────────────
            await DisposeManagersAsync();

            var stillBusy = new List<string>();
            foreach (string port in expectedPorts.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var probe = new SerialPort(port, 9600, Parity.None, 8, StopBits.One) { ReadTimeout = 200, WriteTimeout = 200 };
                    probe.Open();
                    probe.Close();
                }
                catch (Exception ex)
                {
                    stillBusy.Add($"{port}: {ex.Message}");
                }
            }
            Add("PORTS-RELEASED", "退出后全部启用串口已释放", stillBusy.Count == 0 ? "PASS" : "FAIL",
                stillBusy.Count == 0 ? $"可重新打开=[{string.Join(",", expectedPorts.Values.Distinct())}]" : string.Join(" | ", stillBusy));

            return 0;
    }

    // ── 采样结果与合理性 ───────────────────────────────────────────────

    private static async Task<DeviceSample> ReadDeviceAsync(HardwareManager hw, DeviceKind kind, CancellationToken outer)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        cts.CancelAfter(TimeSpan.FromMilliseconds(4000));
        CancellationToken ct = cts.Token;
        var sw = Stopwatch.StartNew();
        try
        {
            switch (kind)
            {
                case DeviceKind.Io:
                {
                    var outputs = await hw.IO.ReadOutputsAsync(ct);
                    var inputs = await hw.IO.ReadInputsAsync(ct);
                    sw.Stop();
                    if (outputs == null || inputs == null)
                        return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds,
                            $"no response (outputs={(outputs == null ? "null" : "ok")}, inputs={(inputs == null ? "null" : "ok")})", null);
                    return new DeviceSample(kind, true, $"Y={Bits(outputs)} X={Bits(inputs)}",
                        sw.Elapsed.TotalMilliseconds, null, new Dictionary<string, double>());
                }
                case DeviceKind.Electric:
                {
                    var reading = await hw.Electric.ReadAsync(ct);
                    sw.Stop();
                    if (reading is not { } e)
                        return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, "no response", null);
                    var metrics = new Dictionary<string, double>
                    {
                        ["voltage_v"] = e.Voltage, ["current_a"] = e.Current,
                        ["power_w"] = e.Power, ["frequency_hz"] = e.Frequency
                    };
                    return new DeviceSample(kind, true,
                        $"V={F(e.Voltage)} V, I={F(e.Current)} A, P={F(e.Power)} W, f={F(e.Frequency)} Hz",
                        sw.Elapsed.TotalMilliseconds, null, metrics);
                }
                case DeviceKind.Pressure:
                {
                    var pressure = await hw.Pressure.ReadPressureAsync(ct);
                    sw.Stop();
                    if (pressure is not { } p)
                        return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, "no response", null);
                    return new DeviceSample(kind, true, $"{F(p)} kPa", sw.Elapsed.TotalMilliseconds, null,
                        new Dictionary<string, double> { ["pressure_kpa"] = p });
                }
                case DeviceKind.PowerSupply:
                {
                    var reading = await hw.PowerSupply.ReadAsync(ct);
                    sw.Stop();
                    if (reading is not { } p)
                        return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, "no response", null);
                    var metrics = new Dictionary<string, double>
                    {
                        ["output_voltage_v"] = p.OutputVoltage, ["output_current_a"] = p.OutputCurrent
                    };
                    return new DeviceSample(kind, true,
                        $"V={F(p.OutputVoltage)} V, I={F(p.OutputCurrent)} A, out={(p.IsOutputOn ? "ON" : "OFF")}, " +
                        $"CV={p.IsConstantVoltage}, CC={p.IsConstantCurrent}, fault={p.IsFault}",
                        sw.Elapsed.TotalMilliseconds, null, metrics);
                }
                case DeviceKind.AcPowerSource:
                {
                    var reading = await hw.AcPowerSource.ReadAsync(ct);
                    sw.Stop();
                    if (reading is not { } a)
                        return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, "no response", null);
                    var metrics = new Dictionary<string, double>
                    {
                        ["voltage_rms_v"] = a.VoltageRms, ["current_rms_a"] = a.CurrentRms,
                        ["frequency_hz"] = a.Frequency, ["active_power_w"] = a.ActivePower
                    };
                    return new DeviceSample(kind, true,
                        $"Vrms={F(a.VoltageRms)} V, Irms={F(a.CurrentRms)} A, f={F(a.Frequency)} Hz, P={F(a.ActivePower)} W, " +
                        $"out={(a.IsOutputOn ? "ON" : "OFF")}, highRange={a.IsHighRange}",
                        sw.Elapsed.TotalMilliseconds, null, metrics);
                }
                case DeviceKind.TempHumi:
                {
                    var reading = await hw.TempHumi.ReadAsync(ct);
                    sw.Stop();
                    if (reading is not { } t)
                        return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, "no response", null);
                    var metrics = new Dictionary<string, double>
                    {
                        ["temperature_c"] = t.Temperature, ["humidity_rh"] = t.Humidity, ["pressure_kpa"] = t.AtmosphericPressure
                    };
                    return new DeviceSample(kind, true,
                        $"T={F(t.Temperature)} C, RH={F(t.Humidity)} %, P={F(t.AtmosphericPressure)} kPa",
                        sw.Elapsed.TotalMilliseconds, null, metrics);
                }
                default:
                    return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, "unsupported kind", null);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !outer.IsCancellationRequested)
        {
            sw.Stop();
            return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, "timeout after 4000 ms", null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DeviceSample(kind, false, "", sw.Elapsed.TotalMilliseconds, $"{ex.GetType().Name}: {ex.Message}", null);
        }
    }

    private static DeviceStats BuildStats(DeviceKind kind, List<DeviceSample> samples)
    {
        var ok = samples.Where(s => s.Ok).ToList();
        var metricStats = new Dictionary<string, MetricStat>();
        foreach (string key in ok.Where(s => s.Metrics != null).SelectMany(s => s.Metrics!.Keys).Distinct())
        {
            var values = ok.Where(s => s.Metrics != null && s.Metrics.ContainsKey(key)).Select(s => s.Metrics![key]).ToList();
            if (values.Count > 0)
                metricStats[key] = new MetricStat(values.Min(), values.Max(), values.Average());
        }

        double avgLatency = samples.Count == 0 ? 0 : samples.Average(s => s.ElapsedMs);
        double maxLatency = samples.Count == 0 ? 0 : samples.Max(s => s.ElapsedMs);
        return new DeviceStats(
            DeviceName(kind),
            samples.Count,
            ok.Count,
            samples.Count == 0 ? 0 : Math.Round((double)ok.Count / samples.Count, 4),
            Math.Round(avgLatency, 1),
            Math.Round(maxLatency, 1),
            metricStats,
            samples.Where(s => !s.Ok).Select(s => s.Error ?? "unknown error").Distinct().ToList());
    }

    private static List<string> CheckPlausibility(IReadOnlyDictionary<string, MetricStat> metrics)
    {
        var warnings = new List<string>();
        void Range(string key, double min, double max)
        {
            if (!metrics.TryGetValue(key, out var stat)) return;
            if (stat.Min < min || stat.Max > max)
                warnings.Add($"{key}=[{F(stat.Min)}..{F(stat.Max)}] 超出预期 [{F(min)}..{F(max)}]");
        }

        Range("pressure_kpa", -20, 2000);
        Range("voltage_v", 0, 300);
        Range("current_a", 0, 100);
        Range("power_w", -100, 10000);
        Range("frequency_hz", 0, 65);
        Range("output_voltage_v", 0, 400);
        Range("output_current_a", 0, 100);
        Range("voltage_rms_v", 0, 400);
        Range("current_rms_a", 0, 100);
        Range("active_power_w", -100, 10000);
        Range("temperature_c", -40, 100);
        Range("humidity_rh", 0, 100);
        return warnings;
    }

    // ── 只读身份信息 ────────────────────────────────────────────────────

    private static async Task<Dictionary<string, Dictionary<string, string?>?>> ReadReadOnlyIdentityAsync(HardwareManager hw)
    {
        var result = new Dictionary<string, Dictionary<string, string?>?>();
        if (hw.IsConnected(DeviceKind.Pressure) && hw.Const218ACommunicator is { } comm)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                var id = await comm.ReadIdentityAsync(cts.Token);
                string? fw = await hw.Pressure.ReadFirmwareVersionAsync(cts.Token);
                string? unitName = await comm.ReadUnitNameAsync(cts.Token);
                result["218A"] = new Dictionary<string, string?>
                {
                    ["manufacturer"] = id?.Manufacturer,
                    ["model"] = id?.Model,
                    ["serialNumber"] = id?.SerialNumber,
                    ["productId"] = id?.ProductId,
                    ["softwareVersion"] = id?.SoftwareVersion,
                    ["firmwareVersion"] = fw,
                    ["pressureUnit"] = unitName,
                    ["raw"] = id?.Raw
                };
            }
            catch (Exception ex)
            {
                result["218A"] = new Dictionary<string, string?> { ["error"] = $"{ex.GetType().Name}: {ex.Message}" };
            }
        }

        if (hw.IsConnected(DeviceKind.AcPowerSource))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try
            {
                uint? sn = await hw.AcPowerSource.ReadSerialNumberAsync(cts.Token);
                result["HEC-1110"] = sn.HasValue
                    ? new Dictionary<string, string?> { ["serialNumber"] = sn.Value.ToString(CultureInfo.InvariantCulture) }
                    : null;
            }
            catch (Exception ex)
            {
                result["HEC-1110"] = new Dictionary<string, string?> { ["error"] = $"{ex.GetType().Name}: {ex.Message}" };
            }
        }

        return result;
    }

    private static string FormatIdentity(object? value)
    {
        if (value is not Dictionary<string, string?> dict) return "n/a";
        return string.Join(", ", dict.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).Select(kv => $"{kv.Key}={kv.Value}"));
    }

    // ── 断开重连 ────────────────────────────────────────────────────────

    private async Task<Dictionary<string, object?>> RunReconnectChecksAsync(HardwareManager hw, List<DeviceKind> enabledKinds)
    {
        var results = new Dictionary<string, object?>();
        foreach (var kind in enabledKinds)
        {
            string name = DeviceName(kind);
            var entry = new Dictionary<string, object?>();
            results[name] = entry;
            try
            {
                await DisconnectOneAsync(hw, kind);
                bool dropped = !hw.IsConnected(kind);
                entry["disconnected"] = dropped;

                // COM2 共享总线：ZWD415 断开后，同口的 4I4D 必须仍然在线且可读
                bool peerStillWorks = true;
                if (kind == DeviceKind.Electric && enabledKinds.Contains(DeviceKind.Io))
                {
                    var peerRead = await ReadDeviceAsync(hw, DeviceKind.Io, CancellationToken.None);
                    peerStillWorks = hw.IsConnected(DeviceKind.Io) && peerRead.Ok;
                    entry["sharedPeerIoStillOnline"] = peerStillWorks;
                }

                using var rcts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var sw = Stopwatch.StartNew();
                var reconnect = await hw.ReconnectAsync(kind, rcts.Token);
                sw.Stop();
                entry["reconnectMessage"] = reconnect.Message;
                entry["reconnectElapsedMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);

                bool connected = hw.IsConnected(kind);
                var read = await ReadDeviceAsync(hw, kind, CancellationToken.None);
                entry["connectedAfterReconnect"] = connected;
                entry["readAfterReconnect"] = read.Ok ? read.Value : $"{read.Error}";

                bool pass = dropped && reconnect.Success && connected && read.Ok && peerStillWorks;
                Add($"RECONNECT-{name}", $"{name} 单设备断开后可重连并恢复读数", pass ? "PASS" : "FAIL",
                    $"断开={dropped}；重连结果={reconnect.Success}({reconnect.Message})；重连后读数={(read.Ok ? read.Value : read.Error)}" +
                    (kind == DeviceKind.Electric && enabledKinds.Contains(DeviceKind.Io) ? $"；同口 4I4D 仍在线={peerStillWorks}" : ""),
                    Math.Round(sw.Elapsed.TotalMilliseconds, 1));
            }
            catch (Exception ex)
            {
                entry["error"] = $"{ex.GetType().Name}: {ex.Message}";
                Add($"RECONNECT-{name}", $"{name} 单设备断开后可重连并恢复读数", "FAIL", $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        // 全部重连后做一次全量读取，确认共享端口与各通道都回到正常状态
        var failures = new List<string>();
        foreach (var kind in enabledKinds)
        {
            var read = await ReadDeviceAsync(hw, kind, CancellationToken.None);
            if (!read.Ok || !hw.IsConnected(kind)) failures.Add($"{DeviceName(kind)}: {(read.Ok ? "not connected" : read.Error)}");
        }
        Add("POST-RECONNECT-READ", "全部重连后全量读取正常", failures.Count == 0 ? "PASS" : "FAIL",
            failures.Count == 0 ? $"{enabledKinds.Count}/{enabledKinds.Count} 台可读" : string.Join(" | ", failures));
        return results;
    }

    private static Task DisconnectOneAsync(HardwareManager hw, DeviceKind kind) => kind switch
    {
        DeviceKind.Io => hw.IO.DisconnectAsync(),
        DeviceKind.Pressure => hw.Pressure.DisconnectAsync(),
        DeviceKind.Electric => hw.Electric.DisconnectAsync(),
        DeviceKind.TempHumi => hw.TempHumi.DisconnectAsync(),
        DeviceKind.PowerSupply => hw.PowerSupply.DisconnectAsync(),
        DeviceKind.AcPowerSource => hw.AcPowerSource.DisconnectAsync(),
        _ => Task.CompletedTask
    };

    // ── 错配端口自动纠偏 ─────────────────────────────────────────────────

    private async Task<Dictionary<string, object?>> RunAutoCorrectCheckAsync(
        Dictionary<DeviceKind, string> expectedPorts, string[] presentPorts)
    {
        var result = new Dictionary<string, object?>();
        var targets = new[] { DeviceKind.Pressure, DeviceKind.AcPowerSource }
            .Where(expectedPorts.ContainsKey).ToArray();
        if (targets.Length == 0 || _config == null)
        {
            Add("AUTOCORRECT-PORT", "错配端口自动纠偏", "SKIP", "无可用目标设备或配置为空");
            return result;
        }

        string wrongPort = presentPorts.FirstOrDefault(p => !expectedPorts.Values.Contains(p, StringComparer.OrdinalIgnoreCase)) ?? "COM9";
        var settings = new AppRuntimeSettings { UseMockHardware = false };
        CommunicationConfigSynchronizer.Apply(settings, _config, out _);
        foreach (var kind in targets) SetPort(settings, kind, wrongPort);

        var hw2 = new HardwareManager { CommunicationConfig = _config };
        _hw2 = hw2;
        hw2.FrameLogged += msg => OnFrame("autocorrect", msg);
        var sw = Stopwatch.StartNew();
        var errors = await hw2.ApplySettingsAsync(settings, ratedVoltage: 220);
        sw.Stop();

        var details = new List<string>();
        bool allFixed = true;
        foreach (var kind in targets)
        {
            string actual = hw2.GetPort(kind);
            bool fixedOk = string.Equals(actual, expectedPorts[kind], StringComparison.OrdinalIgnoreCase) && hw2.IsConnected(kind);
            allFixed &= fixedOk;
            details.Add($"{DeviceName(kind)}: 错配 {wrongPort} → 实际 {actual}，已连接={hw2.IsConnected(kind)}");
            result[DeviceName(kind)] = new { configuredWrongPort = wrongPort, expected = expectedPorts[kind], actual, connected = hw2.IsConnected(kind) };
        }
        result["elapsedMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
        result["connectionErrors"] = errors;
        result["autoDetectSummary"] = hw2.LastAutoDetectSummary;

        // 仅检查目标设备是否被自动纠正；其余设备沿用正确端口，若因错误列表产生额外问题单独记录
        Add("AUTOCORRECT-PORT", "错配端口自动纠偏（探测命中后回写并连接）", allFixed ? "PASS" : "FAIL",
            $"将 {string.Join("/", targets.Select(DeviceName))} 故意配到 {wrongPort}；{string.Join("；", details)}；耗时 {sw.Elapsed.TotalMilliseconds:F0} ms",
            Math.Round(sw.Elapsed.TotalMilliseconds, 1));

        var targetReads = new List<string>();
        bool readsOk = true;
        foreach (var kind in targets)
        {
            var read = await ReadDeviceAsync(hw2, kind, CancellationToken.None);
            readsOk &= read.Ok;
            targetReads.Add($"{DeviceName(kind)}={(read.Ok ? read.Value : read.Error)}");
        }
        Add("AUTOCORRECT-READ", "纠偏后目标设备可正常读取", readsOk ? "PASS" : "FAIL", string.Join("；", targetReads));
        return result;
    }

    private static void SetPort(AppRuntimeSettings settings, DeviceKind kind, string port)
    {
        switch (kind)
        {
            case DeviceKind.Io: settings.Com4I4D = port; break;
            case DeviceKind.Pressure: settings.Com218A = port; break;
            case DeviceKind.Electric: settings.ComZWD415 = port; break;
            case DeviceKind.TempHumi: settings.ComDwsp = port; break;
            case DeviceKind.PowerSupply: settings.ComPowerSupply = port; break;
            case DeviceKind.AcPowerSource: settings.ComAcPowerSource = port; break;
        }
    }

    // ── 无设备总线：有界失败 ─────────────────────────────────────────────

    private async Task<Dictionary<string, object?>> RunOfflineChecksAsync(string[] presentPorts)
    {
        var result = new Dictionary<string, object?>();
        string idlePort = presentPorts.Contains("COM1", StringComparer.OrdinalIgnoreCase)
            ? "COM1"
            : presentPorts.FirstOrDefault() ?? "COM9";
        result["idlePort"] = idlePort;

        // ZWD415：直接实例化真实驱动，向空闲端口发只读请求
        {
            var zwd = new Zwd415ElectricMeter { BaudRate = 9600, SlaveAddress = 2 };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var sw = Stopwatch.StartNew();
            bool connectFailed = false;
            string? detail = null;
            bool gotReading = false;
            try
            {
                try
                {
                    await zwd.ConnectAsync(idlePort, cts.Token);
                }
                catch (Exception ex)
                {
                    connectFailed = true;
                    detail = $"connect rejected: {ex.GetType().Name}: {ex.Message}";
                }

                if (!connectFailed)
                {
                    var reading = await zwd.ReadAsync(cts.Token);
                    gotReading = reading != null;
                    detail = reading == null ? "connected; read returned null (no response)" : $"unexpected reading {reading}";
                }
            }
            catch (OperationCanceledException)
            {
                detail = "cancelled by 8 s budget";
            }
            catch (Exception ex)
            {
                detail = $"read threw {ex.GetType().Name}: {ex.Message}";
            }
            finally
            {
                sw.Stop();
                try { await zwd.DisconnectAsync(); } catch { /* best effort */ }
                await zwd.DisposeAsync();
            }

            bool bounded = sw.ElapsedMilliseconds < 8000;
            bool pass = bounded && !gotReading;
            result["zwd415"] = new { port = idlePort, elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1), connectFailed, gotReading, detail };
            Add("OFFLINE-ZWD415", "ZWD415 无设备端口：有界失败且不返回伪读数", pass ? "PASS" : "FAIL",
                $"{idlePort}，耗时 {sw.Elapsed.TotalMilliseconds:F0} ms，{detail}", Math.Round(sw.Elapsed.TotalMilliseconds, 1));
        }

        // 218A：SCPI 查询在无设备时必须在预算内返回 null/明确异常
        {
            var meter = new Const218APressureMeter();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var sw = Stopwatch.StartNew();
            bool connectFailed = false;
            string? detail = null;
            bool gotReading = false;
            try
            {
                try
                {
                    await meter.ConnectAsync(idlePort, cts.Token);
                }
                catch (Exception ex)
                {
                    connectFailed = true;
                    detail = $"connect rejected: {ex.GetType().Name}: {ex.Message}";
                }

                if (!connectFailed)
                {
                    var reading = await meter.ReadPressureAsync(cts.Token);
                    gotReading = reading != null;
                    detail = reading == null ? "connected; read returned null (no response)" : $"unexpected reading {reading}";
                }
            }
            catch (OperationCanceledException)
            {
                detail = "cancelled by 8 s budget";
            }
            catch (Exception ex)
            {
                detail = $"read threw {ex.GetType().Name}: {ex.Message}";
            }
            finally
            {
                sw.Stop();
                try { await meter.DisconnectAsync(); } catch { /* best effort */ }
                await meter.DisposeAsync();
            }

            bool bounded = sw.ElapsedMilliseconds < 8000;
            bool pass = bounded && !gotReading;
            result["const218a"] = new { port = idlePort, elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1), connectFailed, gotReading, detail };
            Add("OFFLINE-218A", "218A 无设备端口：有界失败且不返回伪读数", pass ? "PASS" : "FAIL",
                $"{idlePort}，耗时 {sw.Elapsed.TotalMilliseconds:F0} ms，{detail}", Math.Round(sw.Elapsed.TotalMilliseconds, 1));
        }

        return result;
    }

    // ── 检查与输出 ──────────────────────────────────────────────────────

    private void Add(string id, string name, string status, string detail, double? elapsedMs = null)
    {
        lock (_checkGate) _checks.Add(new CheckResult(id, name, status, detail, elapsedMs));
        Console.WriteLine($"[{status,-4}] {id,-22} {detail}" + (elapsedMs.HasValue ? $"  ({elapsedMs.Value:F0} ms)" : ""));
    }

    private void OnFrame(string source, string message)
    {
        lock (_frameGate)
            _frames.Add(new FrameRecord(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), $"[{source}] {message}"));
    }

    private int WriteOutputs(int intendedExitCode)
    {
        List<CheckResult> snapshot;
        lock (_checkGate) snapshot = _checks.ToList();
        List<FrameRecord> frames;
        lock (_frameGate) frames = _frames.ToList();

        int passed = snapshot.Count(c => c.Status == "PASS");
        int failed = snapshot.Count(c => c.Status == "FAIL");
        int warnings = snapshot.Count(c => c.Status == "WARN");
        int skipped = snapshot.Count(c => c.Status == "SKIP");
        int exitCode = intendedExitCode != 0 ? intendedExitCode : (failed > 0 ? 1 : 0);

        try
        {
            File.WriteAllLines(Path.Combine(_opt.OutputDirectory, "frames.log"),
                frames.Select(f => $"{f.Time} {f.Message}"), new UTF8Encoding(false));

            var report = new Dictionary<string, object?>
            {
                ["tool"] = "OnlineTestSystem.HilProbe",
                ["version"] = "1.0",
                ["generatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
                ["host"] = new
                {
                    machine = Environment.MachineName,
                    user = Environment.UserName,
                    os = RuntimeInformation.OSDescription,
                    framework = RuntimeInformation.FrameworkDescription,
                    processArch = RuntimeInformation.ProcessArchitecture.ToString(),
                    interactive = Environment.UserInteractive
                },
                ["options"] = new
                {
                    configPath = _opt.ConfigPath,
                    configSha256 = _configSha,
                    outputDirectory = _opt.OutputDirectory,
                    samples = _opt.Samples,
                    monitorIntervalMs = _opt.MonitorIntervalMs,
                    skipRobustness = _opt.SkipRobustness
                },
                ["summary"] = new { total = snapshot.Count, passed, failed, warnings, skipped, exitCode },
                ["checks"] = snapshot,
                ["sections"] = _sections,
                ["fatal"] = _fatal,
                ["framesFile"] = "frames.log",
                ["framesCount"] = frames.Count
            };

            string json = JsonSerializer.Serialize(report, JsonOptions);
            File.WriteAllText(Path.Combine(_opt.OutputDirectory, "results.json"), json, new UTF8Encoding(false));

            Console.WriteLine();
            Console.WriteLine($"HIL probe result: {passed} PASS / {failed} FAIL / {warnings} WARN / {skipped} SKIP");
            Console.WriteLine($"Results: {Path.Combine(_opt.OutputDirectory, "results.json")}");
            Console.WriteLine($"Frames : {Path.Combine(_opt.OutputDirectory, "frames.log")} ({frames.Count} lines)");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to write probe outputs: {ex.Message}");
            if (exitCode == 0) exitCode = 1;
        }

        return exitCode;
    }

    // ── 工具函数 ────────────────────────────────────────────────────────

    private static string DeviceName(DeviceKind kind) => kind switch
    {
        DeviceKind.Io => "4I4D",
        DeviceKind.Pressure => "218A",
        DeviceKind.Electric => "ZWD415",
        DeviceKind.TempHumi => "BDSWL",
        DeviceKind.PowerSupply => "PSU",
        DeviceKind.AcPowerSource => "HEC-1110",
        _ => kind.ToString()
    };

    private static bool TryMapKind(string key, out DeviceKind kind)
    {
        switch ((key ?? string.Empty).Trim().ToUpperInvariant())
        {
            case "IO":
            case "4I4D":
                kind = DeviceKind.Io; return true;
            case "ELECTRIC":
            case "ZWD415":
                kind = DeviceKind.Electric; return true;
            case "PRESSURE":
            case "218A":
                kind = DeviceKind.Pressure; return true;
            case "TEMPHUMI":
            case "BDSWL":
                kind = DeviceKind.TempHumi; return true;
            case "POWERSUPPLY":
            case "PSU":
                kind = DeviceKind.PowerSupply; return true;
            case "ACPOWERSOURCE":
            case "HEC-1110":
            case "HEC1110":
            case "PA63000":
                kind = DeviceKind.AcPowerSource; return true;
            default:
                kind = default; return false;
        }
    }

    private static string Bits(bool[] values) => string.Concat(values.Select(b => b ? '1' : '0'));

    private static string F(double value, string format = "0.###") => value.ToString(format, CultureInfo.InvariantCulture);

    private static string FormatMetrics(IReadOnlyDictionary<string, MetricStat> metrics)
    {
        if (metrics.Count == 0) return "";
        return string.Join(", ", metrics.Select(kv =>
            $"{kv.Key} mean={F(kv.Value.Mean)} [min {F(kv.Value.Min)}, max {F(kv.Value.Max)}]"));
    }
}
