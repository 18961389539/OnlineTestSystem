using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>就绪检查项的状态。Blocked 表示"现在开测会被拦下"，不是"软件崩了"。</summary>
public enum ReadinessLevel
{
    Ready,
    Attention,
    Blocked,
    Unknown
}

/// <summary>一行的状态与说明。<see cref="Detail"/> 里写的是"所以会怎样"，不是复述指标名。</summary>
public sealed record ReadinessCheck(string Key, string Title, ReadinessLevel Level, string Detail)
{
    public bool HasProblem => Level is ReadinessLevel.Attention or ReadinessLevel.Blocked;
}

/// <summary>
/// 就绪灯的输入快照。全部来自既有状态，**这里不查任何服务**：
/// 设备来自 <c>DeviceHealthMonitor.GetSnapshot()</c>，机种/阻断来自主 ViewModel，
/// 环境与打印来自运行时设置，队列长度来自待补存存储。
/// </summary>
public sealed record ReadinessInputs(
    IReadOnlyList<DeviceHealthSnapshot> Devices,
    bool MockMode,
    bool ConfigurationBlocked,
    string ActiveModelName,
    double TemperatureC,
    double HumidityRh,
    double PressureKpa,
    bool UseBarcode,
    bool AutoPrintLabel,
    string PrinterName,
    int PendingRecords);

/// <summary>
/// 开班 / 换型就绪灯。
/// <para>
/// 设计红线：<b>只聚合成既有状态，不新开一套检测逻辑</b>。否则设备健康监控、配置校验器、
/// 就绪灯会变成三份互相矛盾的真相，现场不知道该信哪个。
/// </para>
/// <para>
/// 另一条红线：<b>灯最高到黄，红色只由顶部告警条表达</b>。配置阻断时顶部已经有红条，
/// 这里再红一次，用户会以为是两个故障。
/// </para>
/// </summary>
public sealed partial class ReadinessViewModel : ObservableObject
{
    /// <summary>环境参数的物理区间，与 <c>TestConfigurationValidator</c> 完全一致：越界会被拦在生产之外。</summary>
    private const double MinTemperatureC = -273.0;
    private const double MaxTemperatureC = 200.0;
    private const double MaxHumidityRh = 100.0;
    private const double MaxPressureKpa = 200.0;

    public ObservableCollection<ReadinessCheck> Checks { get; } = new();

    [ObservableProperty] private bool _isExpanded;

    /// <summary>整体状态：只用于决定灯的配色。</summary>
    [ObservableProperty] private ReadinessLevel _overall = ReadinessLevel.Unknown;

    /// <summary>灯旁边的一句话，如「就绪」「注意 · 2 项」「部分未知」。</summary>
    [ObservableProperty] private string _overallText = string.Empty;

    /// <summary>需要处理的项数（Attention + Blocked）。</summary>
    [ObservableProperty] private int _problemCount;

    public bool HasProblem => ProblemCount > 0;

    public string ToggleGlyph => IsExpanded ? "\u25BE" : "\u25B8";

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ToggleGlyph));

    partial void OnProblemCountChanged(int value) => OnPropertyChanged(nameof(HasProblem));

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>按输入重建 5 项检查与整体结论。</summary>
    public void Update(ReadinessInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var checks = new List<ReadinessCheck>(5)
        {
            CheckHardware(inputs),
            CheckActiveModel(inputs),
            CheckEnvironment(inputs),
            CheckPrintAndBarcode(inputs),
            CheckPendingQueue(inputs)
        };

        Checks.Clear();
        foreach (var check in checks) Checks.Add(check);

        ProblemCount = checks.Count(x => x.HasProblem);
        Overall = Aggregate(checks);
        OverallText = DescribeOverall(Overall, ProblemCount);
    }

    private static ReadinessCheck CheckHardware(ReadinessInputs inputs)
    {
        string title = Loc.T("ReadyHardware", "Hardware");

        if (inputs.MockMode)
            return new ReadinessCheck("hardware", title, ReadinessLevel.Unknown,
                Loc.T("ReadyHardwareMock", "Mock mode - real devices are not checked."));

        if (inputs.Devices.Count == 0)
            return new ReadinessCheck("hardware", title, ReadinessLevel.Unknown,
                Loc.T("ReadyHardwareNotDetected", "Devices have not been probed yet."));

        int online = inputs.Devices.Count(x => x.IsConnected);
        int total = inputs.Devices.Count;
        if (online == total)
            return new ReadinessCheck("hardware", title, ReadinessLevel.Ready,
                Loc.F("ReadyHardwareOnline", "{0} of {1} devices online.", online, total));

        return new ReadinessCheck("hardware", title, ReadinessLevel.Blocked,
            Loc.F("ReadyHardwareOffline", "{0} of {1} devices offline. Open Debug to reconnect.",
                total - online, total));
    }

    private static ReadinessCheck CheckActiveModel(ReadinessInputs inputs)
    {
        string title = Loc.T("ReadyModel", "Active model");

        if (string.IsNullOrWhiteSpace(inputs.ActiveModelName))
            return new ReadinessCheck("model", title, ReadinessLevel.Blocked,
                Loc.T("ReadyModelMissing", "No production model selected."));

        // 配置阻断时**不重复报警**：顶部告警条已经是红色并带「前往修复」，这里只交代事实。
        if (inputs.ConfigurationBlocked)
            return new ReadinessCheck("model", title, ReadinessLevel.Blocked,
                Loc.F("ReadyModelBlocked",
                    "{0} - configuration check failed, see the red banner on top.", inputs.ActiveModelName));

        return new ReadinessCheck("model", title, ReadinessLevel.Ready, inputs.ActiveModelName);
    }

    private static ReadinessCheck CheckEnvironment(ReadinessInputs inputs)
    {
        string title = Loc.T("ReadyEnvironment", "Environment");

        bool invalid = !double.IsFinite(inputs.TemperatureC)
                       || inputs.TemperatureC <= MinTemperatureC
                       || inputs.TemperatureC > MaxTemperatureC
                       || !double.IsFinite(inputs.HumidityRh)
                       || inputs.HumidityRh < 0
                       || inputs.HumidityRh > MaxHumidityRh
                       || !double.IsFinite(inputs.PressureKpa)
                       || inputs.PressureKpa <= 0
                       || inputs.PressureKpa > MaxPressureKpa;

        string values = Loc.F("ReadyEnvironmentValues", "{0:0.#} °C · {1:0.#} %RH · {2:0.##} kPa",
            inputs.TemperatureC, inputs.HumidityRh, inputs.PressureKpa);

        return invalid
            ? new ReadinessCheck("environment", title, ReadinessLevel.Attention,
                Loc.F("ReadyEnvironmentInvalid",
                    "{0} - out of range; a test would be blocked.", values))
            : new ReadinessCheck("environment", title, ReadinessLevel.Ready, values);
    }

    private static ReadinessCheck CheckPrintAndBarcode(ReadinessInputs inputs)
    {
        string title = Loc.T("ReadyPrint", "Label and barcode");

        // 这条最容易静默：开了自动打印但没选打印机时，引擎直接 return，标签就是不出来。
        if (inputs.AutoPrintLabel && string.IsNullOrWhiteSpace(inputs.PrinterName))
            return new ReadinessCheck("print", title, ReadinessLevel.Attention,
                Loc.T("ReadyPrintNoPrinter",
                    "Auto print is on but no printer is selected - labels will not be printed."));

        string barcode = inputs.UseBarcode
            ? Loc.T("ReadyBarcodeRequired", "Barcode required")
            : Loc.T("ReadyBarcodeOptional", "Barcode optional");
        string print = inputs.AutoPrintLabel
            ? Loc.F("ReadyPrintEnabled", "auto print to {0}", inputs.PrinterName)
            : Loc.T("ReadyPrintDisabled", "auto print off");

        return new ReadinessCheck("print", title, ReadinessLevel.Ready, $"{barcode} · {print}");
    }

    private static ReadinessCheck CheckPendingQueue(ReadinessInputs inputs)
    {
        string title = Loc.T("ReadyQueue", "Pending records");

        return inputs.PendingRecords > 0
            ? new ReadinessCheck("queue", title, ReadinessLevel.Attention,
                Loc.F("ReadyQueuePending",
                    "{0} record(s) not saved yet. Check the retry banner or Device Ops.", inputs.PendingRecords))
            : new ReadinessCheck("queue", title, ReadinessLevel.Ready,
                Loc.T("ReadyQueueClear", "No pending records."));
    }

    /// <summary>
    /// 聚合：Blocked 与 Attention 都落到灯的黄色（红色留给顶部告警条）；
    /// 只有"全部就绪"才是绿色，任何"还不知道"都用灰色，不冒充正常。
    /// </summary>
    private static ReadinessLevel Aggregate(IReadOnlyList<ReadinessCheck> checks)
    {
        if (checks.Any(x => x.Level == ReadinessLevel.Blocked)) return ReadinessLevel.Attention;
        if (checks.Any(x => x.Level == ReadinessLevel.Attention)) return ReadinessLevel.Attention;
        if (checks.Any(x => x.Level == ReadinessLevel.Unknown)) return ReadinessLevel.Unknown;
        return ReadinessLevel.Ready;
    }

    private static string DescribeOverall(ReadinessLevel level, int problemCount) => level switch
    {
        ReadinessLevel.Ready => Loc.T("ReadyOverallReady", "Ready"),
        ReadinessLevel.Attention => Loc.F("ReadyOverallAttention", "{0} item(s) need attention", problemCount),
        _ => Loc.T("ReadyOverallUnknown", "Partly unknown")
    };
}
