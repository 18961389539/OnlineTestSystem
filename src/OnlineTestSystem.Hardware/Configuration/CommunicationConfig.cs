using System.IO.Ports;
using System.Text.Json;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Probes;

namespace OnlineTestSystem.Hardware.Configuration;

/// <summary>
/// 仓库跟踪的通信参数（communication.json）：端口、波特率、校验位、数据位、停止位、从站地址、协议与启用开关。
/// 启动时由宿主读取并同步到运行设置，保证换机/重装后串口配置不依赖被忽略的本地数据库。
/// </summary>
public sealed class DeviceCommunicationConfig
{
    public Dictionary<string, DeviceSerialConfig> Devices { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGet(DeviceKind kind, out DeviceSerialConfig config)
    {
        foreach (var (key, value) in Devices)
        {
            if (CommunicationDeviceNames.TryResolve(key, out DeviceKind parsed) && parsed == kind)
            {
                config = value;
                return true;
            }
        }

        config = null!;
        return false;
    }
}

/// <summary>单台设备的串口参数。</summary>
public sealed class DeviceSerialConfig
{
    public bool Enabled { get; set; } = true;
    public string Port { get; set; } = string.Empty;
    public int BaudRate { get; set; } = 9600;
    public string Parity { get; set; } = "None";
    public int DataBits { get; set; } = 8;
    public string StopBits { get; set; } = "One";
    public byte SlaveAddress { get; set; } = 1;
    public string Protocol { get; set; } = "ModbusRtu";

    /// <summary>构造运行期串口参数；portOverride 用于保留界面上当前编辑的端口。</summary>
    public SerialConnectionParams ToParams(
        DeviceKind kind,
        string? portOverride = null,
        PowerSupplyProtocol? protocolOverride = null)
        => new(
            string.IsNullOrWhiteSpace(portOverride) ? Port.Trim() : portOverride.Trim(),
            BaudRate,
            Enum.TryParse(Parity, ignoreCase: true, out System.IO.Ports.Parity parity)
                ? parity
                : System.IO.Ports.Parity.None,
            DataBits,
            Enum.TryParse(StopBits, ignoreCase: true, out System.IO.Ports.StopBits stopBits)
                ? stopBits
                : System.IO.Ports.StopBits.One,
            SlaveAddress,
            protocolOverride ?? ResolveProtocol());

    public PowerSupplyProtocol ResolveProtocol()
        => Enum.TryParse(Protocol, ignoreCase: true, out PowerSupplyProtocol protocol)
            ? protocol
            : PowerSupplyProtocol.ModbusRtu;

    public string? Validate(DeviceKind kind)
    {
        if (kind is DeviceKind.Io or DeviceKind.Electric or DeviceKind.Pressure && !Enabled)
            return "device is required and cannot be disabled";

        if (Enabled && string.IsNullOrWhiteSpace(Port))
            return "port is required when enabled";

        if (!string.IsNullOrWhiteSpace(Port) && !IsValidPortName(Port.Trim()))
            return $"invalid port name '{Port}'";

        if (BaudRate <= 0)
            return "baudRate must be > 0";

        if (!Enum.TryParse(Parity, ignoreCase: true, out System.IO.Ports.Parity _))
            return $"invalid parity '{Parity}' (None/Odd/Even/Mark/Space)";

        if (DataBits is < 5 or > 8)
            return "dataBits must be 5..8";

        if (!Enum.TryParse(StopBits, ignoreCase: true, out System.IO.Ports.StopBits stopBits)
            || stopBits == System.IO.Ports.StopBits.None)
            return $"invalid stopBits '{StopBits}' (One/Two/OnePointFive)";

        if (SlaveAddress is < 1 or > 247)
            return "slaveAddress must be 1..247";

        if (kind == DeviceKind.PowerSupply && !Enum.TryParse(Protocol, ignoreCase: true, out PowerSupplyProtocol _))
            return $"invalid protocol '{Protocol}' (ModbusRtu/Scpi)";

        return null;
    }

    internal static bool IsValidPortName(string port)
        => (port.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(port[3..], out int number) && number > 0)
           || port.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase);
}

/// <summary>设备键名解析：同时接受物理设备名（4I4D/218A/...）与 DeviceKind 枚举名。</summary>
internal static class CommunicationDeviceNames
{
    public static bool TryResolve(string? key, out DeviceKind kind)
    {
        switch ((key ?? string.Empty).Trim().ToUpperInvariant())
        {
            case "IO":
            case "4I4D":
                kind = DeviceKind.Io;
                return true;
            case "ELECTRIC":
            case "ZWD415":
                kind = DeviceKind.Electric;
                return true;
            case "PRESSURE":
            case "218A":
                kind = DeviceKind.Pressure;
                return true;
            case "TEMPHUMI":
            case "BDSWL":
                kind = DeviceKind.TempHumi;
                return true;
            case "POWERSUPPLY":
            case "PSU":
                kind = DeviceKind.PowerSupply;
                return true;
            case "ACPOWERSOURCE":
            case "HEC-1110":
            case "HEC1110":
            case "PA63000": // 兼容旧版 communication.json 的设备键
                kind = DeviceKind.AcPowerSource;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}

public static class CommunicationConfigLoader
{
    public const string FileName = "communication.json";

    /// <summary>程序输出目录下的 communication.json（由项目文件从仓库 config/ 复制）。</summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, FileName);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static DeviceCommunicationConfig? LoadOrDefault(string? path = null)
    {
        string resolved = path ?? DefaultPath;
        return File.Exists(resolved) ? Load(resolved) : null;
    }

    public static DeviceCommunicationConfig Load(string path)
        => Parse(File.ReadAllText(path));

    public static DeviceCommunicationConfig Parse(string json)
    {
        DeviceCommunicationConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<DeviceCommunicationConfig>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Communication config JSON is invalid: " + ex.Message, ex);
        }

        if (config == null)
            throw new InvalidDataException("Communication config is empty.");
        Validate(config);
        return config;
    }

    private static void Validate(DeviceCommunicationConfig config)
    {
        if (config.Devices == null || config.Devices.Count == 0)
            throw new InvalidDataException("Communication config has no devices.");

        var seen = new HashSet<DeviceKind>();
        foreach (var (key, entry) in config.Devices)
        {
            if (!CommunicationDeviceNames.TryResolve(key, out DeviceKind kind))
                throw new InvalidDataException($"Unknown device '{key}' in communication config.");
            if (!seen.Add(kind))
                throw new InvalidDataException($"Duplicate device '{key}' in communication config.");
            if (entry == null)
                throw new InvalidDataException($"Device '{key}' entry is empty.");
            string? error = entry.Validate(kind);
            if (error != null)
                throw new InvalidDataException($"Device '{key}': {error}.");
        }
    }
}

/// <summary>把跟踪的通信参数同步到运行设置（端口、启用开关、电源通讯协议）；不改动其他运行设置。</summary>
public static class CommunicationConfigSynchronizer
{
    public static bool Apply(
        AppRuntimeSettings settings,
        DeviceCommunicationConfig config,
        out IReadOnlyList<string> changes)
    {
        var applied = new List<string>();

        void SyncPort(string name, string current, Action<string> setter, DeviceSerialConfig? entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Port)) return;
            string next = entry.Port.Trim();
            if (string.Equals(current?.Trim(), next, StringComparison.OrdinalIgnoreCase)) return;
            setter(next);
            applied.Add($"{name}: {current} -> {next}");
        }

        void SyncEnabled(string name, bool current, Action<bool> setter, bool next)
        {
            if (current == next) return;
            setter(next);
            applied.Add($"{name}: {current} -> {next}");
        }

        DeviceSerialConfig? Entry(DeviceKind kind)
            => config.TryGet(kind, out DeviceSerialConfig entry) ? entry : null;

        var io = Entry(DeviceKind.Io);
        SyncPort(nameof(AppRuntimeSettings.Com4I4D), settings.Com4I4D, v => settings.Com4I4D = v, io);

        var electric = Entry(DeviceKind.Electric);
        SyncPort(nameof(AppRuntimeSettings.ComZWD415), settings.ComZWD415, v => settings.ComZWD415 = v, electric);

        var pressure = Entry(DeviceKind.Pressure);
        SyncPort(nameof(AppRuntimeSettings.Com218A), settings.Com218A, v => settings.Com218A = v, pressure);

        var tempHumi = Entry(DeviceKind.TempHumi);
        SyncPort(nameof(AppRuntimeSettings.ComDwsp), settings.ComDwsp, v => settings.ComDwsp = v, tempHumi);
        if (tempHumi != null)
            SyncEnabled(nameof(AppRuntimeSettings.EnableTempHumiSensor), settings.EnableTempHumiSensor,
                v => settings.EnableTempHumiSensor = v, tempHumi.Enabled);

        var powerSupply = Entry(DeviceKind.PowerSupply);
        SyncPort(nameof(AppRuntimeSettings.ComPowerSupply), settings.ComPowerSupply, v => settings.ComPowerSupply = v, powerSupply);
        if (powerSupply != null)
        {
            SyncEnabled(nameof(AppRuntimeSettings.EnablePowerSupply), settings.EnablePowerSupply,
                v => settings.EnablePowerSupply = v, powerSupply.Enabled);
            var protocol = powerSupply.ResolveProtocol();
            if (settings.PowerSupplyProtocol != protocol)
            {
                var previous = settings.PowerSupplyProtocol;
                settings.PowerSupplyProtocol = protocol;
                applied.Add($"{nameof(AppRuntimeSettings.PowerSupplyProtocol)}: {previous} -> {protocol}");
            }
        }

        var acPowerSource = Entry(DeviceKind.AcPowerSource);
        SyncPort(nameof(AppRuntimeSettings.ComAcPowerSource), settings.ComAcPowerSource, v => settings.ComAcPowerSource = v, acPowerSource);
        if (acPowerSource != null)
            SyncEnabled(nameof(AppRuntimeSettings.EnableAcPowerSource), settings.EnableAcPowerSource,
                v => settings.EnableAcPowerSource = v, acPowerSource.Enabled);

        // 转速采集（老程序 SDD4040）：可选设备，不在 DeviceKind 枚举内，按旧键名直接查找。
        DeviceSerialConfig? rpm = null;
        foreach (var pair in config.Devices)
        {
            if (string.Equals(pair.Key, "RPM", StringComparison.OrdinalIgnoreCase)
                || string.Equals(pair.Key, "SDD4040", StringComparison.OrdinalIgnoreCase))
            {
                rpm = pair.Value;
                break;
            }
        }
        if (rpm != null)
        {
            SyncPort(nameof(AppRuntimeSettings.ComRpm), settings.ComRpm, v => settings.ComRpm = v, rpm);
            SyncEnabled(nameof(AppRuntimeSettings.EnableRpmSensor), settings.EnableRpmSensor,
                v => settings.EnableRpmSensor = v, rpm.Enabled);
        }

        changes = applied;
        return applied.Count > 0;
    }
}
