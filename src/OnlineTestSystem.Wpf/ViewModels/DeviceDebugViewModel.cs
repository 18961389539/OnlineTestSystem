using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Wpf;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 通道状态。写入成功时记录写入结果，也可用「读取 IO 状态」按 FC01/FC02 回读实际输出与输入；
/// 重连后必须回到 Unknown，不能假定硬件仍保持上次状态。
/// </summary>
public enum DebugChannelState
{
    Unknown,
    On,
    Off
}

/// <summary>调试页顶部操作提示的语义级别：顶部常驻提示条按此着色，成功/警告/错误一目了然。</summary>
public enum DebugNoticeSeverity
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>设备状态总览条的单台设备条目（名称、在线文案、是否在线/是否停用）。</summary>
public sealed record DebugDeviceStatusItem(string Name, string StatusText, bool IsOk, bool IsDisabled);

public partial class DeviceDebugViewModel : ObservableObject
{
    private readonly HardwareManager _hw;
    private readonly SemaphoreSlim _opGate = new(1, 1);
    private CancellationTokenSource? _pageCts;
    private CancellationTokenSource? _realtimeCts;
    private Task? _realtimeLoopTask;
    private AppRuntimeSettings _settings = new();
    private VacuumModelSetting _model = new();
    private PressureUnit _pressureUnit = PressureUnit.KPa;

    // 调试页设定值安全边界：防止误填把危险值直接下发到硬件。
    private const double DcMaxVoltage = 300.0;
    private const double AcMaxVoltage = Pa63000AcPowerSource.MaxVoltage;
    private const double AcMinFrequency = Pa63000AcPowerSource.MinFrequencyHz;
    private const double AcMaxFrequency = Pa63000AcPowerSource.MaxFrequencyHz;
    private const double AcMaxCurrent = SupplyTypeRules.AcCurrentLimitA;
    private const double DcMaxCurrent = SupplyTypeRules.DcCurrentLimitA;
    private const double DefaultPsuVoltage = 24.0;
    private const double DefaultPsuCurrent = 5.0;
    private const double DefaultAcVoltage = 220.0;
    private const double DefaultAcFrequency = 50.0;
    private const double DefaultAcCurrent = 5.0;

    [ObservableProperty] private bool _isKpaUnit = true;
    [ObservableProperty] private bool _isInH2OUnit;
    [ObservableProperty] private string _pressureValue = string.Empty;
    [ObservableProperty] private string _pressureUnitLabel = "kPa";
    [ObservableProperty] private bool _isPressureConnected;
    [ObservableProperty] private string _pressureConnectionText = string.Empty;
    [ObservableProperty] private string _pressureLastReadText = string.Empty;

    [ObservableProperty] private string _temperature = string.Empty;
    [ObservableProperty] private string _humidity = string.Empty;
    [ObservableProperty] private string _atmosphericPressure = string.Empty;
    [ObservableProperty] private bool _isEnvironmentConnected;
    [ObservableProperty] private string _environmentConnectionText = string.Empty;
    [ObservableProperty] private string _environmentLastReadText = string.Empty;

    [ObservableProperty] private string _voltage = string.Empty;
    [ObservableProperty] private string _current = string.Empty;
    [ObservableProperty] private string _power = string.Empty;
    [ObservableProperty] private string _frequency = string.Empty;
    [ObservableProperty] private bool _isElectricConnected;
    [ObservableProperty] private string _electricConnectionText = string.Empty;
    [ObservableProperty] private string _electricLastReadText = string.Empty;

    [ObservableProperty] private string _ioStatus = "Disconnected";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleChannelCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetChannelOnCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetChannelOffCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleIoFunctionCommand))]
    private bool _isIoConnected;

    [ObservableProperty] private int _selectedChannel = 1;

    /// <summary>当前操作结果提示：显示在页面顶部固定提示条（离开首屏也可见），空串时收起。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDebugNotice))]
    private string _debugNotice = string.Empty;

    [ObservableProperty] private DebugNoticeSeverity _debugNoticeSeverity = DebugNoticeSeverity.Info;

    public bool HasDebugNotice => !string.IsNullOrWhiteSpace(DebugNotice);

    /// <summary>输入通道区（X1~X8）默认折叠，降低首屏拥挤；读取 IO 状态后自动展开显示结果。</summary>
    [ObservableProperty] private bool _areInputChannelsExpanded;

    /// <summary>扩展输出通道 Y9~Y16：映射中已分配功能或回读到 ON 时自动展开，其余情况可手动展开。</summary>
    [ObservableProperty] private bool _areExtendedOutputsExpanded;

    /// <summary>顶部设备状态总览：一眼确认各台设备在线/离线/停用。</summary>
    [ObservableProperty] private IReadOnlyList<DebugDeviceStatusItem> _deviceStatusItems = Array.Empty<DebugDeviceStatusItem>();

    /// <summary>
    /// 实时刷新开关：开启后按 <see cref="RealtimePollInterval"/> 周期读取全部仪表与 IO 状态。
    /// 只读取、不自动重连、不弹操作提示；离开页面或关闭开关即停止。
    /// </summary>
    [ObservableProperty] private bool _isRealtimePollingEnabled;

    /// <summary>实时刷新周期；测试可缩短以验证轮询与停止行为。</summary>
    internal TimeSpan RealtimePollInterval { get; set; } = TimeSpan.FromSeconds(1);

    partial void OnIsRealtimePollingEnabledChanged(bool value)
    {
        if (value) StartRealtimePolling();
        else StopRealtimePolling();
    }

    /// <summary>
    /// 任一硬件操作进行中。所有会访问串口/IO 的命令共用一把互斥锁：
    /// 进行中禁用其它会驱动硬件的按钮，避免重复点击/并发下发设定值。
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkCardCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetPressureUnitCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadPressureCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadTempHumiCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadElectricCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadIoStateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadSupplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(TurnOffAllOutputsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReconnectAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleChannelCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetChannelOnCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetChannelOffCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSupplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReconnectDeviceCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisconnectDeviceCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadDeviceCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleIoFunctionCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadPressureInfoCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmPressureZeroCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel1On))]
    private DebugChannelState _channel1State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel2On))]
    private DebugChannelState _channel2State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel3On))]
    private DebugChannelState _channel3State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel4On))]
    private DebugChannelState _channel4State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel5On))]
    private DebugChannelState _channel5State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel6On))]
    private DebugChannelState _channel6State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel7On))]
    private DebugChannelState _channel7State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel8On))]
    private DebugChannelState _channel8State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel9On))]
    private DebugChannelState _channel9State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel10On))]
    private DebugChannelState _channel10State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel11On))]
    private DebugChannelState _channel11State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel12On))]
    private DebugChannelState _channel12State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel13On))]
    private DebugChannelState _channel13State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel14On))]
    private DebugChannelState _channel14State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel15On))]
    private DebugChannelState _channel15State = DebugChannelState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel16On))]
    private DebugChannelState _channel16State = DebugChannelState.Unknown;

    [ObservableProperty] private DebugChannelState _input1State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input2State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input3State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input4State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input5State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input6State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input7State = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _input8State = DebugChannelState.Unknown;

    // 通道标签按当前 IO 通道映射生成（Y1..Y16 / X1..X8 + 功能名）
    [ObservableProperty] private string _channel1Label = "Y1";
    [ObservableProperty] private string _channel2Label = "Y2";
    [ObservableProperty] private string _channel3Label = "Y3";
    [ObservableProperty] private string _channel4Label = "Y4";
    [ObservableProperty] private string _channel5Label = "Y5";
    [ObservableProperty] private string _channel6Label = "Y6";
    [ObservableProperty] private string _channel7Label = "Y7";
    [ObservableProperty] private string _channel8Label = "Y8";
    [ObservableProperty] private string _channel9Label = "Y9";
    [ObservableProperty] private string _channel10Label = "Y10";
    [ObservableProperty] private string _channel11Label = "Y11";
    [ObservableProperty] private string _channel12Label = "Y12";
    [ObservableProperty] private string _channel13Label = "Y13";
    [ObservableProperty] private string _channel14Label = "Y14";
    [ObservableProperty] private string _channel15Label = "Y15";
    [ObservableProperty] private string _channel16Label = "Y16";
    [ObservableProperty] private string _input1Label = "X1";
    [ObservableProperty] private string _input2Label = "X2";
    [ObservableProperty] private string _input3Label = "X3";
    [ObservableProperty] private string _input4Label = "X4";
    [ObservableProperty] private string _input5Label = "X5";
    [ObservableProperty] private string _input6Label = "X6";
    [ObservableProperty] private string _input7Label = "X7";
    [ObservableProperty] private string _input8Label = "X8";

    private IoChannelMapping _ioMap = IoChannelMapping.Default;

    // ── 程控电源调试（v3.5）：PSU 与交流电源各自独立的设定值，带范围校验、互锁与忙碌锁 ──
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleSupplyCommand))]
    private bool _isPowerSupplyConnected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleSupplyCommand))]
    private bool _isAcPowerSourceConnected;

    [ObservableProperty] private string _powerSupplyConnectionText = string.Empty;
    [ObservableProperty] private string _acPowerSourceConnectionText = string.Empty;

    [ObservableProperty] private string _psuVoltageSetpoint = FormatSetpoint(DefaultPsuVoltage);
    [ObservableProperty] private string _psuCurrentLimit = FormatSetpoint(DefaultPsuCurrent);
    [ObservableProperty] private string _acVoltageSetpoint = FormatSetpoint(DefaultAcVoltage);
    [ObservableProperty] private string _acFrequencySetpoint = FormatSetpoint(DefaultAcFrequency);
    [ObservableProperty] private string _acCurrentLimit = FormatSetpoint(DefaultAcCurrent);

    [ObservableProperty] private string _powerSupplyReadout = "—";
    [ObservableProperty] private string _acPowerSourceReadout = "—";

    /// <summary>正在开启/关闭哪台电源；用于 2 秒软启动等待期间给出明确进度提示。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSupplyOperationText))]
    private string _supplyOperationText = string.Empty;

    [ObservableProperty] private bool _isPsuVoltageInvalid;
    [ObservableProperty] private bool _isPsuCurrentInvalid;
    [ObservableProperty] private bool _isAcVoltageInvalid;
    [ObservableProperty] private bool _isAcFrequencyInvalid;
    [ObservableProperty] private bool _isAcCurrentInvalid;

    partial void OnPsuVoltageSetpointChanged(string value) => ValidateSupplySetpoints();
    partial void OnPsuCurrentLimitChanged(string value) => ValidateSupplySetpoints();
    partial void OnAcVoltageSetpointChanged(string value) => ValidateSupplySetpoints();
    partial void OnAcFrequencySetpointChanged(string value) => ValidateSupplySetpoints();
    partial void OnAcCurrentLimitChanged(string value) => ValidateSupplySetpoints();

    public bool HasSupplyOperationText => !string.IsNullOrWhiteSpace(SupplyOperationText);

    public bool IsPsuSetpointsValid => !IsPsuVoltageInvalid && !IsPsuCurrentInvalid;
    public bool IsAcSetpointsValid => !IsAcVoltageInvalid && !IsAcFrequencyInvalid && !IsAcCurrentInvalid;
    public bool HasPsuSetpointError => !IsPsuSetpointsValid;
    public bool HasAcSetpointError => !IsAcSetpointsValid;

    public string PsuSetpointError => IsPsuSetpointsValid
        ? string.Empty
        : Loc.F("MsgPsuSetpointInvalid",
            "PSU setpoints are invalid: voltage must be > 0 and at most {0} V; current limit must be > 0 and at most {1} A.",
            FormatSetpoint(DcMaxVoltage), FormatSetpoint(DcMaxCurrent));

    public string AcSetpointError => IsAcSetpointsValid
        ? string.Empty
        : Loc.F("MsgAcSetpointInvalid",
            "AC source setpoints are invalid: voltage must be > 0 and at most {0} V; frequency must be {1}-{2} Hz; current limit must be > 0 and at most {3} A.",
            FormatSetpoint(AcMaxVoltage), FormatSetpoint(AcMinFrequency), FormatSetpoint(AcMaxFrequency), FormatSetpoint(AcMaxCurrent));

    public string PsuToggleText => Loc.T(PowerSupplyOutputOn ? "BtnSupplyTurnOff" : "BtnSupplyTurnOn",
        PowerSupplyOutputOn ? "Turn output OFF" : "Turn output ON");

    public string AcToggleText => Loc.T(AcPowerSourceOutputOn ? "BtnSupplyTurnOff" : "BtnSupplyTurnOn",
        AcPowerSourceOutputOn ? "Turn output OFF" : "Turn output ON");

    /// <summary>
    /// 当前配方将要使用的供电方案。与主界面、测试引擎、报告取自同一份解析结果，
    /// 现场据此确认「哪一路电源在给产品上电」，不必再靠口头交接。
    /// </summary>
    [ObservableProperty] private string _supplyPlanText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSupplyOutputOn))]
    [NotifyPropertyChangedFor(nameof(PsuToggleText))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSupplyCommand))]
    private bool _powerSupplyOutputOn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSupplyOutputOn))]
    [NotifyPropertyChangedFor(nameof(AcToggleText))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSupplyCommand))]
    private bool _acPowerSourceOutputOn;

    /// <summary>
    /// 电源输出显示状态（ON / OFF / 未知）。未读取、读取失败或设备未连接时显示 N/A，
    /// 不把「还没读到」误显示成「OFF」。
    /// </summary>
    [ObservableProperty] private DebugChannelState _powerSupplyOutputState = DebugChannelState.Unknown;
    [ObservableProperty] private DebugChannelState _acPowerSourceOutputState = DebugChannelState.Unknown;

    /// <summary>任一台程控电源输出处于开启状态（离开调试页/切主题前需要拦截确认）。</summary>
    public bool IsSupplyOutputOn => PowerSupplyOutputOn || AcPowerSourceOutputOn;

    public bool IsChannel1On => Channel1State == DebugChannelState.On;
    public bool IsChannel2On => Channel2State == DebugChannelState.On;
    public bool IsChannel3On => Channel3State == DebugChannelState.On;
    public bool IsChannel4On => Channel4State == DebugChannelState.On;
    public bool IsChannel5On => Channel5State == DebugChannelState.On;
    public bool IsChannel6On => Channel6State == DebugChannelState.On;
    public bool IsChannel7On => Channel7State == DebugChannelState.On;
    public bool IsChannel8On => Channel8State == DebugChannelState.On;
    public bool IsChannel9On => Channel9State == DebugChannelState.On;
    public bool IsChannel10On => Channel10State == DebugChannelState.On;
    public bool IsChannel11On => Channel11State == DebugChannelState.On;
    public bool IsChannel12On => Channel12State == DebugChannelState.On;
    public bool IsChannel13On => Channel13State == DebugChannelState.On;
    public bool IsChannel14On => Channel14State == DebugChannelState.On;
    public bool IsChannel15On => Channel15State == DebugChannelState.On;
    public bool IsChannel16On => Channel16State == DebugChannelState.On;

    public DeviceDebugViewModel(HardwareManager hw, OnlineTestRepository repo)
    {
        _hw = hw;
        _repo = repo;
        var neverRead = Loc.T("MsgDebugNeverRead", "Not read yet");
        PressureLastReadText = neverRead;
        EnvironmentLastReadText = neverRead;
        ElectricLastReadText = neverRead;
        InitializeConnectionItems();
        InitializeSupplyExtras();
        InitializeTrend();
        ApplyIoMapping(IoChannelMapping.Default);
        RefreshStatus();
        ValidateSupplySetpoints();
    }

    private readonly OnlineTestRepository _repo;

    public async Task InitializeAsync()
    {
        // 新一次进入页面：先停掉上一轮可能残留的实时刷新，再取消并释放上一轮的页面级取消源，
        // 然后创建本轮取消源，让离开页面（CleanupAsync）可以立刻取消进行中的首轮后台读取。
        IsRealtimePollingEnabled = false;
        StopRealtimePolling();
        IsSessionRecording = false;
        IsPressureZeroConfirmVisible = false;
        CancelSupplyAutoOffTimer();
        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = new CancellationTokenSource();
        var pageToken = _pageCts.Token;

        var settings = await _repo.GetRuntimeSettingsAsync();
        ApplyIoMapping(IoChannelMapping.FromJson(settings.IoChannelMapJson));
        var model = await _repo.GetActiveModelAsync();
        _settings = settings;
        _model = model;
        // 两台电源各自按当前配方取默认设定值（互不串用，限流不超过设备最大值）。
        ApplySupplySetpointDefaults(model, settings);
        var errors = await _hw.ApplySettingsAsync(settings, settings.TestVoltage);
        RefreshStatus();
        ResetChannelStates();
        PowerSupplyOutputState = DebugChannelState.Unknown;
        AcPowerSourceOutputState = DebugChannelState.Unknown;
        if (errors.Count == 0)
        {
            SetNotice(
                Loc.T("MsgDebugAllReady", "All debug serial devices connected."),
                DebugNoticeSeverity.Success);
        }
        else
        {
            SetNotice(
                Loc.F("MsgDebugOfflineSummary", "{0} device(s) not connected. Check the port settings on System & Ports, then press Link Card / Read again.",
                    errors.Count),
                DebugNoticeSeverity.Warning);
        }
        // 初次电源读数要等两台电源各一轮串口往返（实测约 0.3 s），不阻塞进入调试页：
        // 页面先显示「—」，读数返回后通过属性通知刷新；显式「读取」与切换输出仍会等待读取完成。
        // 通过互斥锁执行，并绑定页面级取消源：离开页面时 CleanupAsync 先取消本轮读取，再等互斥锁，
        // 不会与这轮读取争抢串口，也不会在清理阶段被迟到的读数覆盖状态。
        _ = RunExclusiveAsync(() => RefreshSupplyReadoutCoreAsync(pageToken));
    }

    /// <summary>
    /// 离开调试页前兜底关闭全部输出（两台程控电源 + IO 全部通道）再断开串口。
    /// 返回未能确认关闭的项目列表（空列表表示全部确认关闭），供宿主明确提示现场。
    /// </summary>
    public async Task<IReadOnlyList<string>> CleanupAsync()
    {
        // 先停掉实时刷新并取消仍在进行的页面级后台读取（首轮电源读数），再排队获取互斥锁执行关断：
        // 读取会尽快放弃并释放锁，避免每轮串口往返拖慢离开流程。
        IsRealtimePollingEnabled = false;
        StopRealtimePolling();
        IsSessionRecording = false;
        IsPressureZeroConfirmVisible = false;
        CancelSupplyAutoOffTimer();
        try { _pageCts?.Cancel(); } catch (ObjectDisposedException) { /* 已被新一轮初始化替换 */ }
        await _opGate.WaitAsync();
        IsBusy = true;
        var failures = new List<string>();
        try
        {
            failures.AddRange(await TurnOffAllOutputsCoreAsync(announce: false));
        }
        catch (Exception ex)
        {
            failures.Add(Loc.F("MsgSupplyControlError", "Supply control error: {0}", ex.Message));
        }
        finally
        {
            ResetChannelStates();
            PowerSupplyOutputState = DebugChannelState.Unknown;
            AcPowerSourceOutputState = DebugChannelState.Unknown;
            try { await _hw.DisconnectAllAsync(); } catch { /* 清理阶段尽力断开 */ }
            RefreshStatus();
            SupplyOperationText = string.Empty;
            try { _pageCts?.Dispose(); } catch (ObjectDisposedException) { }
            _pageCts = null;
            IsBusy = false;
            _opGate.Release();
        }
        return failures;
    }

    /// <summary>统一设置顶部操作提示及其语义级别（成功/警告/错误），避免成功与失败用同一种颜色。</summary>
    private void SetNotice(string message, DebugNoticeSeverity severity = DebugNoticeSeverity.Info)
    {
        DebugNoticeSeverity = severity;
        DebugNotice = message;
    }

    /// <summary>
    /// 按当前配方为 PSU / 交流电源分别填充默认设定值：
    /// 生效供电类型对应的那台电源跟随配方限流，另一台保持保守默认值；两者互不影响。
    /// </summary>
    private void ApplySupplySetpointDefaults(VacuumModelSetting? model, AppRuntimeSettings settings)
    {
        double acVoltage = settings.TestVoltage;
        if (!double.IsFinite(acVoltage) || acVoltage <= 0 || acVoltage > AcMaxVoltage)
            acVoltage = DefaultAcVoltage;
        double acFrequency = DefaultAcFrequency;
        double acCurrent = DefaultAcCurrent;
        double psuCurrent = DefaultPsuCurrent;

        if (model != null)
        {
            if (double.IsFinite(model.RatedFrequencyHz)
                && model.RatedFrequencyHz >= AcMinFrequency && model.RatedFrequencyHz <= AcMaxFrequency)
                acFrequency = model.RatedFrequencyHz;

            double limit = model.EffectiveCurrentLimitA;
            if (double.IsFinite(limit) && limit > 0)
            {
                if (model.EffectivePowerSupplyType == PowerSupplyType.Ac)
                    acCurrent = Math.Min(limit, AcMaxCurrent);
                else
                    psuCurrent = Math.Min(limit, DcMaxCurrent);
            }
        }

        PsuVoltageSetpoint = FormatSetpoint(DefaultPsuVoltage);
        PsuCurrentLimit = FormatSetpoint(psuCurrent);
        AcVoltageSetpoint = FormatSetpoint(acVoltage);
        AcFrequencySetpoint = FormatSetpoint(acFrequency);
        AcCurrentLimit = FormatSetpoint(acCurrent);
    }

    private static string FormatSetpoint(double value)
        => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool TryParseSetpoint(string? text, out double value)
    {
        const NumberStyles styles = NumberStyles.Float;
        string trimmed = text?.Trim() ?? string.Empty;
        if (double.TryParse(trimmed, styles, CultureInfo.InvariantCulture, out value)
            || double.TryParse(trimmed, styles, CultureInfo.CurrentCulture, out value))
        {
            return double.IsFinite(value);
        }
        value = 0;
        return false;
    }

    /// <summary>按设备允许范围校验 PSU / 交流电源设定值；非法时由界面标红并禁用「开启输出」。</summary>
    private void ValidateSupplySetpoints()
    {
        IsPsuVoltageInvalid = !TryParseSetpoint(PsuVoltageSetpoint, out double psuVoltage)
                              || psuVoltage <= 0 || psuVoltage > DcMaxVoltage;
        IsPsuCurrentInvalid = !TryParseSetpoint(PsuCurrentLimit, out double psuCurrent)
                              || psuCurrent <= 0 || psuCurrent > DcMaxCurrent;
        IsAcVoltageInvalid = !TryParseSetpoint(AcVoltageSetpoint, out double acVoltage)
                             || acVoltage <= 0 || acVoltage > AcMaxVoltage;
        IsAcFrequencyInvalid = !TryParseSetpoint(AcFrequencySetpoint, out double acFrequency)
                               || acFrequency < AcMinFrequency || acFrequency > AcMaxFrequency;
        IsAcCurrentInvalid = !TryParseSetpoint(AcCurrentLimit, out double acCurrent)
                             || acCurrent <= 0 || acCurrent > AcMaxCurrent;

        OnPropertyChanged(nameof(IsPsuSetpointsValid));
        OnPropertyChanged(nameof(IsAcSetpointsValid));
        OnPropertyChanged(nameof(PsuSetpointError));
        OnPropertyChanged(nameof(AcSetpointError));
        OnPropertyChanged(nameof(HasPsuSetpointError));
        OnPropertyChanged(nameof(HasAcSetpointError));
        ToggleSupplyCommand.NotifyCanExecuteChanged();
        UpdateSupplyDeviationTexts();
    }

    // ── 硬件操作互斥锁：同一时刻只允许一个硬件操作占用串口/IO ──────────

    private bool CanRunOperation() => !IsBusy;

    private bool CanToggleChannel(string? channelStr) => !IsBusy && IsIoConnected;

    private bool CanToggleSupply(string? kind)
    {
        if (IsBusy) return false;
        bool isPsu = string.Equals(kind, "psu", StringComparison.OrdinalIgnoreCase);
        if (isPsu)
        {
            // 关闭输出不受设定值校验限制：即使输入框被改成非法值，也必须能关掉正在输出的电源。
            return IsPowerSupplyConnected && (PowerSupplyOutputOn || IsPsuSetpointsValid);
        }
        return IsAcPowerSourceConnected && (AcPowerSourceOutputOn || IsAcSetpointsValid);
    }

    private async Task RunExclusiveAsync(Func<Task> action)
    {
        // 实时刷新只短暂占用互斥锁且不置 IsBusy；用户操作到来时先置 IsBusy（立即禁用其它按钮，
        // 防止连点），再等当前这一拍刷新释放锁后执行，避免点击被静默丢弃。
        if (IsBusy) return;
        IsBusy = true;
        await _opGate.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            IsBusy = false;
            _opGate.Release();
            CaptureSample();
        }
    }

    // ── 实时刷新 ───────────────────────────────────────────────────────

    private void StartRealtimePolling()
    {
        StopRealtimePolling();
        _realtimeCts = new CancellationTokenSource();
        var token = _realtimeCts.Token;
        // 开启实时刷新时展开输入通道，让 X1~X8 与输出状态同屏可见。
        AreInputChannelsExpanded = true;
        _realtimeLoopTask = RealtimePollLoopAsync(token);
    }

    private void StopRealtimePolling()
    {
        var cts = _realtimeCts;
        _realtimeCts = null;
        _realtimeLoopTask = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    private async Task RealtimePollLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await PollAllInstrumentsOnceAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // 单轮刷新异常不能让实时刷新静默停摆，下一拍继续重试。
                }
                await Task.Delay(RealtimePollInterval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 关闭开关/离开页面：正常退出。
        }
    }

    /// <summary>
    /// 读取全部已连接仪表一次：IO 输入输出、218A 负压、BDSWL 温湿度/气压、ZWD415 电参数、
    /// PSU 与 HEC-1110 读数。不自动重连、不弹操作提示；与用户操作共用互斥锁，忙时跳过本拍。
    /// </summary>
    internal async Task PollAllInstrumentsOnceAsync(CancellationToken ct = default)
    {
        if (IsBusy) return;
        if (!await _opGate.WaitAsync(0, ct)) return;
        try
        {
            await SafePollAsync(() => ReadIoStateCoreAsync(
                announce: false, autoConnect: false, expandInputs: false, ct: ct), ct);
            await SafePollAsync(() => PollPressureAsync(ct), ct);
            await SafePollAsync(() => PollTempHumiAsync(ct), ct);
            await SafePollAsync(() => PollElectricAsync(ct), ct);
            await SafePollAsync(() => RefreshSupplyReadoutCoreAsync(ct), ct);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                RefreshStatus();
                CaptureSample();
            }
            _opGate.Release();
        }
    }

    private static async Task SafePollAsync(Func<Task> read, CancellationToken ct)
    {
        try
        {
            await read();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 单台仪表读取失败/抛异常不阻断其余仪表刷新，状态栏按实际连接状态显示。
        }
    }

    private async Task PollPressureAsync(CancellationToken ct)
    {
        if (!_hw.Pressure.IsConnected) return;
        var sw = Stopwatch.StartNew();
        try
        {
            var val = await _hw.Pressure.ReadPressureAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (val.HasValue)
            {
                _pressureKpa = val.Value;
                PressureValue = val.Value.ToString("0.000");
                RecordReadSuccess(DeviceKind.Pressure, sw);
            }
            else
            {
                RecordReadFailure(DeviceKind.Pressure, ReadFailureMessage(), sw);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.Pressure, ex.Message, sw);
        }
    }

    private async Task PollTempHumiAsync(CancellationToken ct)
    {
        if (!_hw.TempHumi.IsConnected) return;
        var sw = Stopwatch.StartNew();
        try
        {
            var val = await _hw.TempHumi.ReadAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (val.HasValue)
            {
                _temperatureC = val.Value.Temperature;
                _humidityPct = val.Value.Humidity;
                _atmosphericPressureKpa = val.Value.AtmosphericPressure;
                Temperature = val.Value.Temperature.ToString("0.0");
                Humidity = val.Value.Humidity.ToString("0.0");
                AtmosphericPressure = val.Value.AtmosphericPressure.ToString("0.00");
                RecordReadSuccess(DeviceKind.TempHumi, sw);
            }
            else
            {
                RecordReadFailure(DeviceKind.TempHumi, ReadFailureMessage(), sw);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.TempHumi, ex.Message, sw);
        }
    }

    private async Task PollElectricAsync(CancellationToken ct)
    {
        if (!_hw.Electric.IsConnected) return;
        var sw = Stopwatch.StartNew();
        try
        {
            var val = await _hw.Electric.ReadAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (val.HasValue)
            {
                _voltageV = val.Value.Voltage;
                _currentA = val.Value.Current;
                _powerW = val.Value.Power;
                _frequencyHz = val.Value.Frequency;
                Voltage = val.Value.Voltage.ToString("0.00");
                Current = val.Value.Current.ToString("0.00");
                Power = val.Value.Power.ToString("0.00");
                Frequency = val.Value.Frequency.ToString("0");
                RecordReadSuccess(DeviceKind.Electric, sw);
            }
            else
            {
                RecordReadFailure(DeviceKind.Electric, ReadFailureMessage(), sw);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.Electric, ex.Message, sw);
        }
    }

    public void RefreshStatus()
    {
        IsIoConnected = _hw.IO.IsConnected;
        IoStatus = Loc.T(_hw.IO.IsConnected ? "IoConnected" : "IoDisconnected", _hw.IO.IsConnected ? "Connected" : "Disconnected");
        RefreshDeviceConnectionStatuses();
        RefreshSupplyPlan();
    }

    /// <summary>
    /// 刷新「当前配方用哪一路供电」的显示。走的是与引擎、报告同一个解析服务，
    /// 现场看到的设备与状态就是测试时真正会用的那一个。
    /// </summary>
    private void RefreshSupplyPlan()
    {
        var availability = new HardwareAvailability(
            _hw.AcPowerSource.IsConnected,
            _hw.PowerSupply.IsConnected);

        var plan = SupplyPlanResolver.Default.ResolveSupplyPlan(_model, availability, _settings.TestVoltage);

        string device = plan.Device switch
        {
            SupplyDeviceKind.AcPowerSource => Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)"),
            SupplyDeviceKind.DcPowerSupply => Loc.T("SupplyPlanDeviceDc", "PSU (DC)"),
            _ => string.Empty
        };

        string status = plan.IsAvailable
            ? Loc.T("SupplyPlanReady", "ready")
            : Loc.T("SupplyPlanNotReady", "not ready");

        string text = Loc.F("DebugSupplyPlanText", "Recipe supply plan: {0} · {1}", device, status);

        if (plan.HasConfigurationConflict)
        {
            text += " · " + Loc.F(
                "SupplyPlanConflictDetail",
                "The recipe supply type ({0}) conflicts with the battery-product flag; this test runs on the DC supply. Fix the recipe.",
                plan.ConfiguredSupplyType == PowerSupplyType.Ac ? "AC" : "DC");
        }

        SupplyPlanText = text;
    }

    private void RefreshDeviceConnectionStatuses()
    {
        IsPressureConnected = _hw.Pressure.IsConnected;
        PressureConnectionText = Loc.T(IsPressureConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsPressureConnected ? "Connected" : "Disconnected");

        IsEnvironmentConnected = _hw.TempHumi.IsConnected;
        EnvironmentConnectionText = Loc.T(IsEnvironmentConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsEnvironmentConnected ? "Connected" : "Disconnected");

        IsElectricConnected = _hw.Electric.IsConnected;
        ElectricConnectionText = Loc.T(IsElectricConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsElectricConnected ? "Connected" : "Disconnected");

        IsPowerSupplyConnected = _hw.PowerSupply.IsConnected;
        PowerSupplyConnectionText = Loc.T(IsPowerSupplyConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsPowerSupplyConnected ? "Connected" : "Disconnected");
        if (!IsPowerSupplyConnected) PowerSupplyOutputState = DebugChannelState.Unknown;

        IsAcPowerSourceConnected = _hw.AcPowerSource.IsConnected;
        AcPowerSourceConnectionText = Loc.T(IsAcPowerSourceConnected ? "LblDeviceConnected" : "LblDeviceDisconnected", IsAcPowerSourceConnected ? "Connected" : "Disconnected");
        if (!IsAcPowerSourceConnected) AcPowerSourceOutputState = DebugChannelState.Unknown;

        // 顶部设备状态总览：六台设备（IO / 负压 / 温湿度 / 电参 / PSU / 变频电源）一眼确认。
        string connected = Loc.T("LblDeviceConnected", "Connected");
        string disconnected = Loc.T("LblDeviceDisconnected", "Disconnected");
        DeviceStatusItems = new[]
        {
            new DebugDeviceStatusItem("IO板卡", IsIoConnected ? connected : disconnected, IsIoConnected, false),
            new DebugDeviceStatusItem("218A", IsPressureConnected ? connected : disconnected, IsPressureConnected, false),
            new DebugDeviceStatusItem("BDSWL", IsEnvironmentConnected ? connected : disconnected, IsEnvironmentConnected, false),
            new DebugDeviceStatusItem("ZWD415", IsElectricConnected ? connected : disconnected, IsElectricConnected, false),
            new DebugDeviceStatusItem("PSU", IsPowerSupplyConnected ? connected : disconnected, IsPowerSupplyConnected, false),
            new DebugDeviceStatusItem("HEC-1110", IsAcPowerSourceConnected ? connected : disconnected, IsAcPowerSourceConnected, false)
        };
        RefreshDeviceConnectionItems(connected, disconnected);
    }

    // ── 全部重新连接 ──────────────────────────────────────────────────

    /// <summary>
    /// 重新尝试连接所有已启用但离线（或之前连接失败）的设备，并刷新连接状态与已连接设备的读数。
    /// 用于现场接好线/换口后一次性恢复，不必逐个点「连接板卡」或「读取」。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReconnectAllAsync() => RunExclusiveAsync(ReconnectAllCoreAsync);

    private async Task ReconnectAllCoreAsync()
    {
        var settings = await _repo.GetRuntimeSettingsAsync();
        _settings = settings;
        var failed = new List<string>();
        bool ioWasConnected = _hw.IO.IsConnected;

        async Task TryConnectAsync(string displayName, Func<bool> isConnected, Func<Task> connect)
        {
            if (isConnected()) return;
            try { await connect(); }
            catch { /* 连接异常统一按未连接汇总，避免单个设备阻断其余设备重连 */ }
            if (!isConnected()) failed.Add(displayName);
        }

        await TryConnectAsync("IO板卡", () => _hw.IO.IsConnected, () => _hw.IO.ConnectAsync(settings.Com4I4D));
        await TryConnectAsync("218A", () => _hw.Pressure.IsConnected, () => _hw.Pressure.ConnectAsync(settings.Com218A));
        await TryConnectAsync("ZWD415", () => _hw.Electric.IsConnected, () => _hw.Electric.ConnectAsync(settings.ComZWD415));
        await TryConnectAsync("BDSWL", () => _hw.TempHumi.IsConnected, () => _hw.TempHumi.ConnectAsync(settings.ComDwsp));
        await TryConnectAsync("PSU", () => _hw.PowerSupply.IsConnected, () => _hw.PowerSupply.ConnectAsync(settings.ComPowerSupply));
        await TryConnectAsync("HEC-1110", () => _hw.AcPowerSource.IsConnected, () => _hw.AcPowerSource.ConnectAsync(settings.ComAcPowerSource));

        // 新接上的 IO 板卡输出状态未知：清空本地镜像并回读一次实际状态，避免把过期状态当现状。
        bool ioJustConnected = !ioWasConnected && _hw.IO.IsConnected;
        if (ioJustConnected) ResetChannelStates();
        RefreshStatus();
        if (ioJustConnected) await ReadIoStateCoreAsync(announce: false, autoConnect: false, expandInputs: false);
        if (_hw.PowerSupply.IsConnected || _hw.AcPowerSource.IsConnected)
            await RefreshSupplyReadoutCoreAsync();

        if (failed.Count == 0)
            SetNotice(Loc.T("MsgDebugReconnectAllOk", "Devices connected; status refreshed."), DebugNoticeSeverity.Success);
        else
            SetNotice(Loc.F("MsgDebugReconnectAllPartial",
                "Some devices are still not connected: {0}. Check port settings and wiring.", string.Join(", ", failed)),
                DebugNoticeSeverity.Warning);
    }

    // ── 程控电源调试命令 ─────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReadSupplyAsync() => RunExclusiveAsync(async () => await RefreshSupplyReadoutCoreAsync());

    /// <summary>
    /// 全量关闭：两台程控电源输出 + IO 全部 16 路输出（FC0F 批量关断 + FC01 回读确认）。
    /// 返回未能确认关闭的项目（已本地化），空列表表示全部确认关闭。
    /// </summary>
    private async Task<List<string>> TurnOffAllOutputsCoreAsync(bool announce)
    {
        var failures = new List<string>();
        bool psuKnownOn = PowerSupplyOutputOn;
        bool acKnownOn = AcPowerSourceOutputOn;
        bool psuConnected = _hw.PowerSupply.IsConnected;
        bool acConnected = _hw.AcPowerSource.IsConnected;

        // 1) 先断两台程控电源输出（并行）；命令返回值只作参考，最终以回读状态为准。
        async Task TryOffAsync(bool connected, Func<Task<bool>> off)
        {
            if (!connected) return;
            try { await off(); } catch { /* 回读确认会给出失败项 */ }
        }
        await Task.WhenAll(
            TryOffAsync(psuConnected, () => _hw.PowerSupply.SetOutputAsync(false)),
            TryOffAsync(acConnected, () => _hw.AcPowerSource.SetOutputAsync(false)));

        var (psuRead, acRead) = await RefreshSupplyReadoutCoreAsync();

        bool psuConfirmedOff = psuRead == true && !PowerSupplyOutputOn;
        if (!psuConfirmedOff)
        {
            if (psuConnected)
                failures.Add(Loc.T("MsgDebugOutputPsuOffFailed", "PSU output could not be confirmed OFF."));
            else if (psuKnownOn)
                failures.Add(Loc.T("MsgDebugOutputPsuUnconfirmed", "PSU is not connected; its output could not be turned off."));
        }

        bool acConfirmedOff = acRead == true && !AcPowerSourceOutputOn;
        if (!acConfirmedOff)
        {
            if (acConnected)
                failures.Add(Loc.T("MsgDebugOutputAcOffFailed", "HEC-1110 output could not be confirmed OFF."));
            else if (acKnownOn)
                failures.Add(Loc.T("MsgDebugOutputAcUnconfirmed", "HEC-1110 is not connected; its output could not be turned off."));
        }

        // 2) IO 输出全部关闭（FC0F 批量写 + FC01 回读确认）。
        if (_hw.IO.IsConnected)
        {
            bool ioOk;
            try { ioOk = await _hw.IO.SetAllOffAsync(); }
            catch { ioOk = false; }
            if (ioOk)
            {
                SetAllOutputChannelStates(DebugChannelState.Off);
            }
            else
            {
                ResetChannelStates();
                failures.Add(Loc.T("MsgDebugOutputIoOffFailed", "IO output channels could not be confirmed OFF."));
            }
        }
        else
        {
            var stillOn = GetActiveChannelLabels();
            if (stillOn.Count > 0)
            {
                failures.Add(Loc.F("MsgDebugOutputIoUnconfirmed",
                    "IO board is not connected; these output channels could not be turned off: {0}",
                    string.Join(", ", stillOn)));
            }
        }

        RefreshStatus();
        if (announce)
        {
            if (failures.Count == 0)
                SetNotice(Loc.T("MsgDebugAllOutputsOffOk", "All outputs are OFF."), DebugNoticeSeverity.Success);
            else
                SetNotice(Loc.F("MsgDebugAllOutputsOffPartial", "Some outputs could not be turned off: {0}", string.Join("; ", failures)), DebugNoticeSeverity.Error);
        }
        return failures;
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task TurnOffAllOutputsAsync() => RunExclusiveAsync(async () =>
    {
        await TurnOffAllOutputsCoreAsync(announce: true);
    });

    private async Task<bool?> ReadPsuOnceAsync(CancellationToken ct = default)
    {
        if (!_hw.PowerSupply.IsConnected)
        {
            PowerSupplyReadout = "—";
            PowerSupplyOutputState = DebugChannelState.Unknown;
            return null;
        }
        var sw = Stopwatch.StartNew();
        try
        {
            var psu = await _hw.PowerSupply.ReadAsync(ct);
            if (psu.HasValue)
            {
                _psuVoltageV = psu.Value.OutputVoltage;
                _psuCurrentA = psu.Value.OutputCurrent;
                _psuOutputOn = psu.Value.IsOutputOn;
                PowerSupplyOutputOn = psu.Value.IsOutputOn;
                PowerSupplyOutputState = psu.Value.IsOutputOn ? DebugChannelState.On : DebugChannelState.Off;
                PowerSupplyReadout = $"{psu.Value.OutputVoltage:0.00} V / {psu.Value.OutputCurrent:0.00} A / {(psu.Value.IsOutputOn ? "ON" : "OFF")}";
                RecordReadSuccess(DeviceKind.PowerSupply, sw);
                return true;
            }
            RecordReadFailure(DeviceKind.PowerSupply, ReadFailureMessage(), sw);
            PowerSupplyOutputState = DebugChannelState.Unknown;
            PowerSupplyReadout = "ERR";
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.PowerSupply, ex.Message, sw);
            PowerSupplyOutputState = DebugChannelState.Unknown;
            PowerSupplyReadout = "ERR";
            throw;
        }
    }

    private async Task<bool?> ReadAcOnceAsync(CancellationToken ct = default)
    {
        if (!_hw.AcPowerSource.IsConnected)
        {
            AcPowerSourceReadout = "—";
            AcPowerSourceOutputState = DebugChannelState.Unknown;
            return null;
        }
        var sw = Stopwatch.StartNew();
        try
        {
            var ac = await _hw.AcPowerSource.ReadAsync(ct);
            if (ac.HasValue)
            {
                _acVoltageV = ac.Value.VoltageRms;
                _acFrequencyHz = ac.Value.Frequency;
                _acCurrentA = ac.Value.CurrentRms;
                _acOutputOn = ac.Value.IsOutputOn;
                AcPowerSourceOutputOn = ac.Value.IsOutputOn;
                AcPowerSourceOutputState = ac.Value.IsOutputOn ? DebugChannelState.On : DebugChannelState.Off;
                AcPowerSourceReadout = $"{ac.Value.VoltageRms:0.0} V / {ac.Value.Frequency:0.0} Hz / {ac.Value.CurrentRms:0.00} A / {(ac.Value.IsOutputOn ? "ON" : "OFF")}";
                RecordReadSuccess(DeviceKind.AcPowerSource, sw);
                return true;
            }
            RecordReadFailure(DeviceKind.AcPowerSource, ReadFailureMessage(), sw);
            AcPowerSourceOutputState = DebugChannelState.Unknown;
            AcPowerSourceReadout = "ERR";
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.AcPowerSource, ex.Message, sw);
            AcPowerSourceOutputState = DebugChannelState.Unknown;
            AcPowerSourceReadout = "ERR";
            throw;
        }
    }

    /// <summary>
    /// 并行读取两台电源并刷新读数。返回每台设备的回读结果：
    /// true = 读到有效状态，false = 已连接但读取失败，null = 未连接。
    /// </summary>
    private async Task<(bool? Psu, bool? Ac)> RefreshSupplyReadoutCoreAsync(CancellationToken ct = default)
    {
        bool? psu = null, ac = null;
        Task<bool?> psuTask = ReadPsuOnceAsync(ct);
        Task<bool?> acTask = ReadAcOnceAsync(ct);
        try
        {
            await Task.WhenAll(psuTask, acTask);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 页面正在离开：放弃本轮读数，不覆盖提示与状态（清理流程随后会关断并复位状态）。
            return (null, null);
        }
        catch (Exception ex)
        {
            SetNotice(Loc.F("MsgSupplyControlError", "Supply control error: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
        if (psuTask.Status == TaskStatus.RanToCompletion) psu = psuTask.Result;
        if (acTask.Status == TaskStatus.RanToCompletion) ac = acTask.Result;
        if (!ct.IsCancellationRequested)
        {
            UpdateSupplyDeviationTexts();
            EnsureSupplyAutoOffTimer();
            RefreshDeviceConnectionStatuses();
        }
        return (psu, ac);
    }

    [RelayCommand(CanExecute = nameof(CanToggleSupply))]
    private Task ToggleSupplyAsync(string kind) => RunExclusiveAsync(() => ToggleSupplyCoreAsync(kind));

    private async Task ToggleSupplyCoreAsync(string kind)
    {
        bool isPsu = string.Equals(kind, "psu", StringComparison.OrdinalIgnoreCase);
        if (isPsu ? !_hw.PowerSupply.IsConnected : !_hw.AcPowerSource.IsConnected)
        {
            SetNotice(Loc.T("MsgSupplyNotConnected", "No programmable supply connected."), DebugNoticeSeverity.Warning);
            return;
        }

        string deviceName = isPsu ? "PSU" : "HEC-1110";
        bool currentlyOn = isPsu ? PowerSupplyOutputOn : AcPowerSourceOutputOn;
        if (currentlyOn)
        {
            SupplyOperationText = Loc.F("MsgSupplyTurningOff", "Turning off {0} output...", deviceName);
            try
            {
                bool off = isPsu
                    ? await _hw.PowerSupply.SetOutputAsync(false)
                    : await _hw.AcPowerSource.SetOutputAsync(false);
                if (off)
                {
                    string offMessage = Loc.T("MsgSupplyOffOk", "Programmable supply output OFF.");
                    SetNotice(offMessage, DebugNoticeSeverity.Success);
                    RecordOperation($"{deviceName}: {offMessage}");
                }
                else
                {
                    string failMessage = Loc.T("MsgSupplyOnFailed", "Programmable supply control failed.");
                    SetNotice(failMessage, DebugNoticeSeverity.Error);
                    RecordOperation($"{deviceName}: {failMessage}");
                }
            }
            catch (Exception ex)
            {
                SetNotice(Loc.F("MsgSupplyControlError", "Supply control error: {0}", ex.Message), DebugNoticeSeverity.Error);
            }
            finally
            {
                await RefreshSupplyReadoutCoreAsync();
                SupplyOperationText = string.Empty;
            }
            return;
        }

        // 开启前按设备允许范围再次校验（防止绕过按钮状态直接调用命令）。
        double voltage = 0, frequency = 0, current = 0;
        bool valid = isPsu
            ? TryParseSetpoint(PsuVoltageSetpoint, out voltage) && voltage > 0 && voltage <= DcMaxVoltage
              && TryParseSetpoint(PsuCurrentLimit, out current) && current > 0 && current <= DcMaxCurrent
            : TryParseSetpoint(AcVoltageSetpoint, out voltage) && voltage > 0 && voltage <= AcMaxVoltage
              && TryParseSetpoint(AcFrequencySetpoint, out frequency) && frequency >= AcMinFrequency && frequency <= AcMaxFrequency
              && TryParseSetpoint(AcCurrentLimit, out current) && current > 0 && current <= AcMaxCurrent;
        if (!valid)
        {
            SetNotice(isPsu
                ? Loc.F("MsgPsuSetpointInvalid",
                    "PSU setpoints are invalid: voltage must be > 0 and at most {0} V; current limit must be > 0 and at most {1} A.",
                    FormatSetpoint(DcMaxVoltage), FormatSetpoint(DcMaxCurrent))
                : Loc.F("MsgAcSetpointInvalid",
                    "AC source setpoints are invalid: voltage must be > 0 and at most {0} V; frequency must be {1}-{2} Hz; current limit must be > 0 and at most {3} A.",
                    FormatSetpoint(AcMaxVoltage), FormatSetpoint(AcMinFrequency), FormatSetpoint(AcMaxFrequency), FormatSetpoint(AcMaxCurrent)),
                DebugNoticeSeverity.Error);
            return;
        }

        SupplyOperationText = Loc.F("MsgSupplyTurningOn", "Turning on {0}, waiting for output to stabilize...", deviceName);
        try
        {
            // 互锁：先关闭另一台电源输出并确认成功，再设定并开启目标输出
            if (isPsu && _hw.AcPowerSource.IsConnected)
            {
                bool acOff = await _hw.AcPowerSource.SetOutputAsync(false);
                if (!acOff)
                {
                    SetNotice(Loc.F("MsgSupplyInterlockOffFail",
                        "Interlock: failed to turn off the other supply; {0} was not turned ON.", deviceName), DebugNoticeSeverity.Error);
                    return;
                }
            }
            if (!isPsu && _hw.PowerSupply.IsConnected)
            {
                bool psuOff = await _hw.PowerSupply.SetOutputAsync(false);
                if (!psuOff)
                {
                    SetNotice(Loc.F("MsgSupplyInterlockOffFail",
                        "Interlock: failed to turn off the other supply; {0} was not turned ON.", deviceName), DebugNoticeSeverity.Error);
                    return;
                }
            }

            bool ok;
            if (isPsu)
            {
                ok = await _hw.PowerSupply.SetVoltageAsync(voltage)
                     && await _hw.PowerSupply.SetCurrentAsync(current)
                     && await _hw.PowerSupply.SetOutputAsync(true);
            }
            else
            {
                // PA63000 的过流/故障标志是自锁的：不先 CLEAR，重新开输出会一直限流（实测 220V 被折叠到 2.5V）。
                ok = await _hw.AcPowerSource.ClearFaultAsync()
                     && await _hw.AcPowerSource.SetFrequencyAsync(frequency)
                     && await _hw.AcPowerSource.SetVoltageAsync(voltage)
                     && await _hw.AcPowerSource.SetMaxCurrentAsync(current)
                     && await _hw.AcPowerSource.SetOutputAsync(true);
                // 变频电源开输出后有软启动/建立时间，立即读会读到 2.5V 左右的起始值；真机等一下再刷新读数。
                if (ok)
                    await Task.Delay(2000);
            }

            if (ok)
            {
                string onMessage = Loc.T("MsgSupplyOnOk", "Programmable supply output ON.");
                SetNotice(onMessage, DebugNoticeSeverity.Success);
                RecordOperation($"{deviceName}: {onMessage}");
            }
            else
            {
                string failMessage = Loc.T("MsgSupplyOnFailed", "Programmable supply control failed.");
                SetNotice(failMessage, DebugNoticeSeverity.Error);
                RecordOperation($"{deviceName}: {failMessage}");
            }
        }
        catch (Exception ex)
        {
            SetNotice(Loc.F("MsgSupplyControlError", "Supply control error: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
        finally
        {
            await RefreshSupplyReadoutCoreAsync();
            SupplyOperationText = string.Empty;
        }
    }

    private static string FormatLastReadText()
        => Loc.F("MsgDebugLastRead", "Last successful read: {0}", DateTime.Now.ToString("HH:mm:ss"));

    private void SetAllOutputChannelStates(DebugChannelState state)
    {
        Channel1State = state;
        Channel2State = state;
        Channel3State = state;
        Channel4State = state;
        Channel5State = state;
        Channel6State = state;
        Channel7State = state;
        Channel8State = state;
        Channel9State = state;
        Channel10State = state;
        Channel11State = state;
        Channel12State = state;
        Channel13State = state;
        Channel14State = state;
        Channel15State = state;
        Channel16State = state;
        RefreshIoFunctionStates();
    }

    private void ResetChannelStates()
    {
        SetAllOutputChannelStates(DebugChannelState.Unknown);
        Input1State = DebugChannelState.Unknown;
        Input2State = DebugChannelState.Unknown;
        Input3State = DebugChannelState.Unknown;
        Input4State = DebugChannelState.Unknown;
        Input5State = DebugChannelState.Unknown;
        Input6State = DebugChannelState.Unknown;
        Input7State = DebugChannelState.Unknown;
        Input8State = DebugChannelState.Unknown;
    }

    /// <summary>按 FC01/FC02 回读 16 路输出（Y1~Y16）与 8 路输入（X1~X8）的实际状态。</summary>
    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReadIoStateAsync()
        => RunExclusiveAsync(() => ReadIoStateCoreAsync(announce: true, autoConnect: true, expandInputs: true));

    /// <summary>
    /// 回读 IO 状态。<paramref name="announce"/> 为 false 时供实时刷新使用：不自动连接、不弹操作提示；
    /// <paramref name="expandInputs"/> 为 false 时不改变用户当前的输入区折叠选择。
    /// </summary>
    private async Task ReadIoStateCoreAsync(
        bool announce, bool autoConnect, bool expandInputs, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_hw.IO.IsConnected && autoConnect)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.IO.ConnectAsync(settings.Com4I4D, ct);
            }
            if (!_hw.IO.IsConnected)
            {
                string reason = Loc.F("MsgDebugDeviceNotConnected", "{0} is not connected.", "IO板卡");
                RecordReadFailure(DeviceKind.Io, reason, sw);
                if (announce)
                    SetNotice(Loc.T("MsgLinkCardFirst", "Please link the IO board first."), DebugNoticeSeverity.Warning);
                return;
            }

            var inputs = await _hw.IO.ReadInputsAsync(ct);
            var outputs = await _hw.IO.ReadOutputsAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (inputs == null || outputs == null)
            {
                RecordReadFailure(DeviceKind.Io, ReadFailureMessage(), sw);
                if (announce)
                    SetNotice(Loc.T("MsgIoStateReadFail", "Failed to read IO state."), DebugNoticeSeverity.Error);
                return;
            }

            ApplyInputStates(inputs);
            Channel1State = ToDebugState(outputs, 0);
            Channel2State = ToDebugState(outputs, 1);
            Channel3State = ToDebugState(outputs, 2);
            Channel4State = ToDebugState(outputs, 3);
            Channel5State = ToDebugState(outputs, 4);
            Channel6State = ToDebugState(outputs, 5);
            Channel7State = ToDebugState(outputs, 6);
            Channel8State = ToDebugState(outputs, 7);
            Channel9State = ToDebugState(outputs, 8);
            Channel10State = ToDebugState(outputs, 9);
            Channel11State = ToDebugState(outputs, 10);
            Channel12State = ToDebugState(outputs, 11);
            Channel13State = ToDebugState(outputs, 12);
            Channel14State = ToDebugState(outputs, 13);
            Channel15State = ToDebugState(outputs, 14);
            Channel16State = ToDebugState(outputs, 15);
            RefreshIoFunctionStates();
            // 读取后展开输入区，让现场直接看到 X1~X8 的实测状态；
            // Y9~Y16 中任一路实际为 ON 时同时展开扩展输出区，避免隐藏的活动输出被忽略。
            if (expandInputs) AreInputChannelsExpanded = true;
            if (Channel9State == DebugChannelState.On || Channel10State == DebugChannelState.On
                || Channel11State == DebugChannelState.On || Channel12State == DebugChannelState.On
                || Channel13State == DebugChannelState.On || Channel14State == DebugChannelState.On
                || Channel15State == DebugChannelState.On || Channel16State == DebugChannelState.On)
            {
                AreExtendedOutputsExpanded = true;
            }
            RecordReadSuccess(DeviceKind.Io, sw);
            if (announce)
                SetNotice(Loc.T("MsgIoStateRead", "IO state read."), DebugNoticeSeverity.Success);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 实时刷新被关闭/离开页面：静默放弃本轮。
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.Io, ex.Message, sw);
            if (announce)
                SetNotice(Loc.F("MsgIoStateReadError", "IO state read error: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
        finally
        {
            // 读取时可能顺带连接了 IO 板卡：刷新 IsIoConnected，通道开关按钮才能随之启用。
            RefreshStatus();
        }
    }

    private static DebugChannelState ToDebugState(bool[] states, int index)
        => index < states.Length && states[index] ? DebugChannelState.On : DebugChannelState.Off;

    private void SetChannelState(int channel, bool on)
    {
        var state = on ? DebugChannelState.On : DebugChannelState.Off;
        switch (channel)
        {
            case 1: Channel1State = state; break;
            case 2: Channel2State = state; break;
            case 3: Channel3State = state; break;
            case 4: Channel4State = state; break;
            case 5: Channel5State = state; break;
            case 6: Channel6State = state; break;
            case 7: Channel7State = state; break;
            case 8: Channel8State = state; break;
            case 9: Channel9State = state; break;
            case 10: Channel10State = state; break;
            case 11: Channel11State = state; break;
            case 12: Channel12State = state; break;
            case 13: Channel13State = state; break;
            case 14: Channel14State = state; break;
            case 15: Channel15State = state; break;
            case 16: Channel16State = state; break;
        }
        RefreshIoFunctionStates();
    }

    /// <summary>按通道映射刷新 Y1~Y16 / X1~X8 的显示标签（未分配功能的通道显示「备用」）。</summary>
    public void ApplyIoMapping(IoChannelMapping map)
    {
        _ioMap = map;
        var outLabels = new string[IoChannelMapping.OutputChannelCount];
        var outAssigned = new bool[IoChannelMapping.OutputChannelCount];
        var inLabels = new string[IoChannelMapping.InputChannelCount];
        string spare = Loc.T("IoFuncSpare", "Spare");
        for (int i = 0; i < outLabels.Length; i++) outLabels[i] = $"Y{i + 1} {spare}";
        for (int i = 0; i < inLabels.Length; i++) inLabels[i] = $"X{i + 1} {spare}";

        void SetOut(int channel, string key, string fallback)
        {
            if (channel >= 1 && channel <= outLabels.Length)
            {
                outLabels[channel - 1] = $"Y{channel} {Loc.T(key, fallback)}";
                outAssigned[channel - 1] = true;
            }
        }
        void SetIn(int channel, string key, string fallback)
        {
            if (channel >= 1 && channel <= inLabels.Length)
                inLabels[channel - 1] = $"X{channel} {Loc.T(key, fallback)}";
        }

        SetOut(map.DcSupply, "IoFuncDcSupply", "DC");
        SetOut(map.AcSupply, "IoFuncAcSupply", "AC");
        SetOut(map.OpenCylinder, "IoFuncOpenCylinder", "Open cylinder");
        SetOut(map.EtaCylinder, "IoFuncEtaCylinder", "Efficiency cylinder");
        SetOut(map.EtaCylinder2, "IoFuncEtaCylinder2", "Efficiency cylinder 2");
        SetOut(map.EtaCylinder3, "IoFuncEtaCylinder3", "Efficiency cylinder 3");
        SetOut(map.YellowLight, "IoFuncYellowLight", "Yellow light");
        SetOut(map.GreenLight, "IoFuncGreenLight", "Green light");
        SetOut(map.RedLight, "IoFuncRedLight", "Red light");
        SetOut(map.Buzzer, "IoFuncBuzzer", "Buzzer");

        SetIn(map.EmergencyStop, "IoFuncEmergencyStop", "Emergency stop");
        SetIn(map.LeftStart, "IoFuncLeftStart", "Left-hand start");
        SetIn(map.RightStart, "IoFuncRightStart", "Right-hand start");

        Channel1Label = outLabels[0];
        Channel2Label = outLabels[1];
        Channel3Label = outLabels[2];
        Channel4Label = outLabels[3];
        Channel5Label = outLabels[4];
        Channel6Label = outLabels[5];
        Channel7Label = outLabels[6];
        Channel8Label = outLabels[7];
        Channel9Label = outLabels[8];
        Channel10Label = outLabels[9];
        Channel11Label = outLabels[10];
        Channel12Label = outLabels[11];
        Channel13Label = outLabels[12];
        Channel14Label = outLabels[13];
        Channel15Label = outLabels[14];
        Channel16Label = outLabels[15];
        Input1Label = inLabels[0];
        Input2Label = inLabels[1];
        Input3Label = inLabels[2];
        Input4Label = inLabels[3];
        Input5Label = inLabels[4];
        Input6Label = inLabels[5];
        Input7Label = inLabels[6];
        Input8Label = inLabels[7];

        // Y9~Y16 有任一路分配了功能（如默认映射的 Y9/Y10 效率气缸）时自动展开扩展输出区，
        // 避免现场把已接线通道当成「备用」而看不到、点不到。
        bool extendedMapped = false;
        for (int i = 8; i < outAssigned.Length; i++) extendedMapped |= outAssigned[i];
        AreExtendedOutputsExpanded = extendedMapped;
        RebuildIoFunctionItems();
    }

    public string GetChannelLabel(int channel) => channel switch
    {
        1 => Channel1Label,
        2 => Channel2Label,
        3 => Channel3Label,
        4 => Channel4Label,
        5 => Channel5Label,
        6 => Channel6Label,
        7 => Channel7Label,
        8 => Channel8Label,
        9 => Channel9Label,
        10 => Channel10Label,
        11 => Channel11Label,
        12 => Channel12Label,
        13 => Channel13Label,
        14 => Channel14Label,
        15 => Channel15Label,
        16 => Channel16Label,
        _ => $"Y{channel}"
    };

    /// <summary>按当前映射判断四只堵孔气缸（全开 / 效率1 / 效率2 / 效率3）是否有任一路仍处于开启（堵孔）状态。</summary>
    public bool IsCylinderChannelOn()
    {
        var states = new[]
        {
            Channel1State, Channel2State, Channel3State, Channel4State,
            Channel5State, Channel6State, Channel7State, Channel8State,
            Channel9State, Channel10State, Channel11State, Channel12State,
            Channel13State, Channel14State, Channel15State, Channel16State
        };
        bool On(int channel) => channel >= 1 && channel <= states.Length && states[channel - 1] == DebugChannelState.On;
        return On(_ioMap.OpenCylinder) || On(_ioMap.EtaCylinder) || On(_ioMap.EtaCylinder2) || On(_ioMap.EtaCylinder3);
    }

    private List<string> GetActiveChannelLabels()
    {
        var labels = new List<string>();
        Add(Channel1State, Channel1Label);
        Add(Channel2State, Channel2Label);
        Add(Channel3State, Channel3Label);
        Add(Channel4State, Channel4Label);
        Add(Channel5State, Channel5Label);
        Add(Channel6State, Channel6Label);
        Add(Channel7State, Channel7Label);
        Add(Channel8State, Channel8Label);
        Add(Channel9State, Channel9Label);
        Add(Channel10State, Channel10Label);
        Add(Channel11State, Channel11Label);
        Add(Channel12State, Channel12Label);
        Add(Channel13State, Channel13Label);
        Add(Channel14State, Channel14Label);
        Add(Channel15State, Channel15Label);
        Add(Channel16State, Channel16Label);
        return labels;

        void Add(DebugChannelState state, string label)
        {
            if (state == DebugChannelState.On) labels.Add(label);
        }
    }

    /// <summary>
    /// 当前处于 ON 的全部输出（IO 通道按映射标签，程控电源按设备名）。
    /// 离开调试页/退出前的安全拦截据此列出真实仍开启的项目。
    /// </summary>
    public IReadOnlyList<string> GetActiveOutputLabels()
    {
        var active = GetActiveChannelLabels();
        if (PowerSupplyOutputOn) active.Add(Loc.T("SupplyPlanDeviceDc", "PSU (DC)"));
        if (AcPowerSourceOutputOn) active.Add(Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)"));
        return active;
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task LinkCardAsync() => RunExclusiveAsync(LinkCardCoreAsync);

    private async Task LinkCardCoreAsync()
    {
        try
        {
            if (!_hw.IO.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.IO.ConnectAsync(settings.Com4I4D);
            }
            IsIoConnected = _hw.IO.IsConnected;
            IoStatus = Loc.T(_hw.IO.IsConnected ? "IoLinkOk" : "IoConnectFailed", _hw.IO.IsConnected ? "Link OK" : "Connect Failed");
            // 重新链接后硬件实际输出未知，清除本地镜像，避免显示过期状态误导操作。
            if (_hw.IO.IsConnected) ResetChannelStates();
            if (_hw.IO.IsConnected)
                SetNotice(Loc.T("MsgCardReady", "IO board ready."), DebugNoticeSeverity.Success);
            else
                SetNotice(Loc.T("MsgCardFailed", "IO board connection failed."), DebugNoticeSeverity.Error);
        }
        catch (Exception ex)
        {
            IoStatus = Loc.T("IoConnectFailed", "Connect Failed");
            IsIoConnected = false;
            SetNotice(Loc.F("MsgCardError", "IO board connect error: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    /// <summary>
    /// 点选单位即切换：单选按钮反映「仪表当前单位」，切换成功后立即清空旧值并按新单位重读，
    /// 避免出现「数值没变、单位标签变了」的误导；切换失败时把单选按钮拉回真实单位。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task SetPressureUnitAsync(string unitText) => RunExclusiveAsync(() => SetPressureUnitCoreAsync(unitText));

    private async Task SetPressureUnitCoreAsync(string unitText)
    {
        PressureUnit target = string.Equals(unitText, "inH2O", StringComparison.OrdinalIgnoreCase)
            ? PressureUnit.InH2O
            : PressureUnit.KPa;
        if (target == _pressureUnit)
        {
            // 已经处于目标单位：只把单选状态拉回真实单位（不重复下发切换指令）。
            SyncPressureUnitSelection();
            return;
        }

        try
        {
            if (!_hw.Pressure.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Pressure.ConnectAsync(settings.Com218A);
            }
            bool ok = await _hw.Pressure.SwitchUnitAsync(target);
            if (!ok)
            {
                SyncPressureUnitSelection();
                SetNotice(Loc.T("MsgUnitSwitchFailed", "218A unit switch failed."), DebugNoticeSeverity.Error);
                return;
            }

            _pressureUnit = target;
            PressureUnitLabel = target == PressureUnit.KPa ? "kPa" : "In.H2O";
            SyncPressureUnitSelection();
            // 旧读数属于切换前的单位，必须先清空再按新单位重读。
            PressureValue = string.Empty;
            var val = await _hw.Pressure.ReadPressureAsync();
            if (val.HasValue)
            {
                _pressureKpa = val.Value;
                PressureValue = val.Value.ToString("0.000");
                PressureLastReadText = FormatLastReadText();
                SetNotice(Loc.F("MsgUnitSwitched", "218A unit switched to {0}.", PressureUnitLabel), DebugNoticeSeverity.Success);
            }
            else
            {
                PressureValue = "ERR";
                SetNotice(Loc.F("MsgUnitSwitchedReadFailed",
                    "218A unit switched to {0}, but the reading failed. Press Read to retry.", PressureUnitLabel), DebugNoticeSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            SyncPressureUnitSelection();
            SetNotice(Loc.F("MsgUnitSwitchError", "218A switch unit error: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    /// <summary>把两个单位单选按钮同步到仪表当前单位；即使值相同也强制通知，覆盖点击瞬间的本地选中态。</summary>
    private void SyncPressureUnitSelection()
    {
        bool isKpa = _pressureUnit == PressureUnit.KPa;
        if (IsKpaUnit != isKpa) IsKpaUnit = isKpa; else OnPropertyChanged(nameof(IsKpaUnit));
        if (IsInH2OUnit != !isKpa) IsInH2OUnit = !isKpa; else OnPropertyChanged(nameof(IsInH2OUnit));
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReadPressureAsync() => RunExclusiveAsync(() => ReadPressureCoreAsync(announce: true));

    private async Task ReadPressureCoreAsync(bool announce = true)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_hw.Pressure.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Pressure.ConnectAsync(settings.Com218A);
            }
            var val = await _hw.Pressure.ReadPressureAsync();
            if (val.HasValue)
            {
                _pressureKpa = val.Value;
                PressureValue = val.Value.ToString("0.000");
                RecordReadSuccess(DeviceKind.Pressure, sw);
                if (announce)
                    SetNotice(Loc.T("Msg218AReadOk", "218A read OK."), DebugNoticeSeverity.Success);
            }
            else
            {
                PressureValue = "ERR";
                RecordReadFailure(DeviceKind.Pressure, ReadFailureMessage(), sw);
                if (announce)
                    SetNotice(Loc.T("Msg218AReadFail", "218A read failed or timed out."), DebugNoticeSeverity.Error);
            }
        }
        catch (Exception ex)
        {
            PressureValue = "ERR";
            RecordReadFailure(DeviceKind.Pressure, ex.Message, sw);
            if (announce)
                SetNotice(Loc.F("Msg218AReadError", "218A read error: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReadTempHumiAsync() => RunExclusiveAsync(() => ReadTempHumiCoreAsync(announce: true));

    private async Task ReadTempHumiCoreAsync(bool announce = true)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var settings = await _repo.GetRuntimeSettingsAsync();
            _settings = settings;

            if (!_hw.TempHumi.IsConnected)
            {
                await _hw.TempHumi.ConnectAsync(settings.ComDwsp);
            }
            var val = await _hw.TempHumi.ReadAsync();
            if (val.HasValue)
            {
                _temperatureC = val.Value.Temperature;
                _humidityPct = val.Value.Humidity;
                _atmosphericPressureKpa = val.Value.AtmosphericPressure;
                Temperature = val.Value.Temperature.ToString("0.0");
                Humidity = val.Value.Humidity.ToString("0.0");
                AtmosphericPressure = val.Value.AtmosphericPressure.ToString("0.00");
                RecordReadSuccess(DeviceKind.TempHumi, sw);
                if (announce)
                    SetNotice(Loc.T("MsgBdsReadOk", "BDSWL read OK."), DebugNoticeSeverity.Success);
            }
            else
            {
                RecordReadFailure(DeviceKind.TempHumi, ReadFailureMessage(), sw);
                if (announce)
                    SetNotice(Loc.T("MsgBdsReadFail", "BDSWL read failed or timed out."), DebugNoticeSeverity.Error);
                try { await _hw.TempHumi.DisconnectAsync(); } catch { /* 读失败即按未连接处理 */ }
            }
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.TempHumi, ex.Message, sw);
            if (announce)
                SetNotice(Loc.F("MsgBdsReadError", "BDSWL read error: {0}", ex.Message), DebugNoticeSeverity.Error);
            try { await _hw.TempHumi.DisconnectAsync(); } catch { /* 握手失败即按未连接处理 */ }
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunOperation))]
    private Task ReadElectricAsync() => RunExclusiveAsync(() => ReadElectricCoreAsync(announce: true));

    private async Task ReadElectricCoreAsync(bool announce = true)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_hw.Electric.IsConnected)
            {
                var settings = await _repo.GetRuntimeSettingsAsync();
                await _hw.Electric.ConnectAsync(settings.ComZWD415);
            }
            var val = await _hw.Electric.ReadAsync();
            if (val.HasValue)
            {
                _voltageV = val.Value.Voltage;
                _currentA = val.Value.Current;
                _powerW = val.Value.Power;
                _frequencyHz = val.Value.Frequency;
                Voltage = val.Value.Voltage.ToString("0.00");
                Current = val.Value.Current.ToString("0.00");
                Power = val.Value.Power.ToString("0.00");
                Frequency = val.Value.Frequency.ToString("0");
                RecordReadSuccess(DeviceKind.Electric, sw);
                if (announce)
                    SetNotice(Loc.T("MsgMeterReadOk", "ZWD415 read OK."), DebugNoticeSeverity.Success);
            }
            else
            {
                RecordReadFailure(DeviceKind.Electric, ReadFailureMessage(), sw);
                if (announce)
                    SetNotice(Loc.T("MsgMeterReadFail", "ZWD415 read failed or timed out."), DebugNoticeSeverity.Error);
            }
        }
        catch (Exception ex)
        {
            RecordReadFailure(DeviceKind.Electric, ex.Message, sw);
            if (announce)
                SetNotice(Loc.F("MsgMeterReadError", "ZWD415 read error: {0}", ex.Message), DebugNoticeSeverity.Error);
        }
        finally
        {
            RefreshDeviceConnectionStatuses();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleChannel))]
    private Task ToggleChannelAsync(string channelStr) => RunExclusiveAsync(() => ToggleChannelCoreAsync(channelStr));

    private async Task ToggleChannelCoreAsync(string channelStr)
    {
        if (!int.TryParse(channelStr, out int ch)) return;
        await SetChannelCoreAsync(channelStr, !IsChannelOnState(ch));
    }

    private bool IsChannelOnState(int channel) => channel switch
    {
        1 => IsChannel1On,
        2 => IsChannel2On,
        3 => IsChannel3On,
        4 => IsChannel4On,
        5 => IsChannel5On,
        6 => IsChannel6On,
        7 => IsChannel7On,
        8 => IsChannel8On,
        9 => IsChannel9On,
        10 => IsChannel10On,
        11 => IsChannel11On,
        12 => IsChannel12On,
        13 => IsChannel13On,
        14 => IsChannel14On,
        15 => IsChannel15On,
        16 => IsChannel16On,
        _ => false
    };

    [RelayCommand(CanExecute = nameof(CanToggleChannel))]
    private Task SetChannelOnAsync(string channelStr) => RunExclusiveAsync(() => SetChannelCoreAsync(channelStr, true));

    [RelayCommand(CanExecute = nameof(CanToggleChannel))]
    private Task SetChannelOffAsync(string channelStr) => RunExclusiveAsync(() => SetChannelCoreAsync(channelStr, false));

    private async Task SetChannelCoreAsync(string channelStr, bool on)
    {
        if (!int.TryParse(channelStr, out int ch)) return;
        if (!_hw.IO.IsConnected)
        {
            RefreshStatus();
            SetNotice(Loc.T("MsgLinkCardFirst", "Please link the IO board first."), DebugNoticeSeverity.Warning);
            return;
        }

        // 直流/交流供电输出互锁：打开任一路前先关闭另一路；对方关不掉就不打开目标通道。
        if (on && _ioMap.GetInterlockedChannel(ch) is int other)
        {
            bool otherOff = await _hw.IO.SetChannelAsync(other, false);
            if (!otherOff)
            {
                ResetChannelStates();
                SetNotice(Loc.F("MsgChannelInterlockOffFail",
                    "Interlock: channel {0} failed to turn OFF; channel {1} was not turned ON.", other, ch), DebugNoticeSeverity.Error);
                return;
            }
            SetChannelState(other, false);
        }

        bool ok = await _hw.IO.SetChannelAsync(ch, on);
        RefreshStatus();
        if (ok)
        {
            SetChannelState(ch, on);
            string message = Loc.F("MsgChannelSet", "Channel {0} {1}.", ch, on ? "ON" : "OFF");
            SetNotice(message, DebugNoticeSeverity.Success);
            RecordOperation(message);
        }
        else
        {
            // 写入失败时硬件状态不可知，宁可显示 ? 也不显示可能错误的旧状态。
            ResetChannelStates();
            string message = Loc.F("MsgChannelSetFail", "Channel {0} {1} failed.", ch, on ? "ON" : "OFF");
            SetNotice(message, DebugNoticeSeverity.Error);
            RecordOperation(message);
        }
    }
}
